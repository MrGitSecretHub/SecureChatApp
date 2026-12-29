using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.IdentityModel.Tokens;
using SecureChat.Core.Contracts;
using SecureChat.Server.Data;
using SecureChat.Server.Hubs;
using SecureChat.Server.Services;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    WebRootPath = ResolveProjectWebRoot()
});

builder.Configuration.AddJsonFile(
    Path.Combine(builder.Environment.ContentRootPath, "appsettings.Local.json"),
    optional: true,
    reloadOnChange: true);

// В production только HTTPS: HTTP-порт нужен лишь для локальной отладки,
// иначе пароли/JWT уходят открытым текстом.
if (builder.Environment.IsDevelopment())
{
    builder.WebHost.UseUrls("http://0.0.0.0:5080", "https://0.0.0.0:5443");
}
else
{
    builder.WebHost.UseUrls("https://0.0.0.0:5443");
}

var jwtSettings = JwtSettings.Load(
    builder.Configuration,
    ServerDataPaths.ResolveDataDirectory(builder.Environment));

builder.Services.AddSingleton(jwtSettings);
builder.Services.AddSingleton<JwtTokenService>();
builder.Services.AddSingleton<PasswordHasher>();
builder.Services.AddSingleton<ChatRepository>();
builder.Services.AddSingleton<DeviceSessionRepository>();
builder.Services.AddSingleton<DeviceSyncRepository>();
builder.Services.AddSingleton<SessionValidator>();
builder.Services.AddSingleton<LiveConnectionRegistry>();
builder.Services.AddSingleton<SpaceRepository>();
builder.Services.AddSingleton<StoryRepository>();
builder.Services.AddSingleton<EnvelopeRouter>();
builder.Services.AddSingleton<PresenceTracker>();
builder.Services.AddSingleton<TcpSessionRegistry>();
builder.Services.AddSingleton<PushNotificationService>();
builder.Services.AddSingleton<TurnCredentialService>();
builder.Services.AddSingleton<SfuTokenService>();
builder.Services.AddSingleton<SfuMetricsService>();
builder.Services.AddSingleton(new GitHubStarProxy("MrGitSecretHub/SecureChatApp"));
builder.Services.AddSingleton(sp => new LoginGuard(
    Path.Combine(ServerDataPaths.ResolveDataDirectory(builder.Environment), "login-guard.json")));
builder.Services.AddHostedService<TcpChatServer>();

builder.Services.AddControllers();
builder.Services
    .AddSignalR(options =>
    {
        options.MaximumReceiveMessageSize = 1024 * 1024;
        options.MaximumParallelInvocationsPerClient = 4;
        options.EnableDetailedErrors = builder.Environment.IsDevelopment();
    })
    .AddJsonProtocol(options =>
    {
        options.PayloadSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    });

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwtSettings.Issuer,
            ValidateAudience = true,
            ValidAudience = jwtSettings.Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(jwtSettings.KeyBytes),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(2),
            NameClaimType = ClaimTypes.Name
        };

        // Токен привязан к версии сессии пользователя и (при наличии sid)
        // к активной строке UserSessions: после смены пароля, logout или
        // «выхода со всех устройств» старые токены перестают работать.
        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                var accessToken = context.Request.Query["access_token"];
                if (!string.IsNullOrEmpty(accessToken) &&
                    context.HttpContext.Request.Path.StartsWithSegments("/hubs/chat"))
                {
                    context.Token = accessToken;
                }
                return Task.CompletedTask;
            },
            OnTokenValidated = async context =>
            {
                var validator = context.HttpContext.RequestServices
                    .GetRequiredService<SessionValidator>();
                var result = await validator.ValidateAsync(
                    context.Principal, context.HttpContext.RequestAborted);
                if (!result.IsValid)
                {
                    context.HttpContext.RequestServices
                        .GetRequiredService<ILoggerFactory>()
                        .CreateLogger("Security")
                        .LogWarning(
                            "HTTP-токен отклонён: {Reason} ({UserId})",
                            result.Error, result.UserId);
                    context.Fail(result.Error ?? "Сессия отозвана.");
                }
            }
        };
    });

builder.Services.AddAuthorization();

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    // Общий лимит на все эндпоинты: 600 запросов в минуту с одного IP.
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 600,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    options.AddPolicy("auth", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    // Создание QR-запросов привязки устройств: отдельный лимит на IP,
    // не пересекающийся с жёстким лимитом "auth" (опрос статуса идёт чаще).
    options.AddPolicy("pairing-create", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
});

// HTTPS для LAN: сертификат с адресами сервера в SAN (App_Data/lan-tls.pfx).
// Без него Kestrel отдаёт dev-сертификат localhost, и клиенты по IP его отклоняют.
var lanCertificate = LanTlsCertificate.TryLoad(ServerDataPaths.ResolveDataDirectory(builder.Environment));

// Безопасный лимит по умолчанию: большие тела разрешены только эндпоинтам
// с явным [RequestSizeLimit] (медиа, архив истории, бэкап identity).
builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = 2L * 1024 * 1024;
    if (lanCertificate is not null)
    {
        options.ConfigureHttpsDefaults(https => https.ServerCertificate = lanCertificate);
    }
});

// Статические файлы (редактор БД) ищем в wwwroot каталога проекта — при запуске
// exe из bin\Release рабочий каталог другой, и файл не находился бы.
static string ResolveProjectWebRoot()
{
    var current = new DirectoryInfo(Directory.GetCurrentDirectory());
    while (current is not null)
    {
        if (File.Exists(Path.Combine(current.FullName, "SecureChat.Server.csproj")))
        {
            return Path.Combine(current.FullName, "wwwroot");
        }

        var repositoryWebRoot = Path.Combine(current.FullName, "src", "SecureChat.Server", "wwwroot");
        if (Directory.Exists(repositoryWebRoot))
        {
            return repositoryWebRoot;
        }

        current = current.Parent;
    }

    var baseWebRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
    if (Directory.Exists(baseWebRoot))
    {
        return baseWebRoot;
    }

    var cwdWebRoot = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot");
    return Directory.Exists(cwdWebRoot) ? cwdWebRoot : baseWebRoot;
}

var app = builder.Build();

app.UseExceptionHandler(errorApp =>
{
    errorApp.Run(async context =>
    {
        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        context.Response.ContentType = "application/json; charset=utf-8";
        await context.Response.WriteAsJsonAsync(new ApiError
        {
            Error = "Внутренняя ошибка сервера."
        });
    });
});

app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    await next();
});

// Учётные данные никогда не должны передаваться в URL (журналы, история, referer).
app.Use(async (context, next) =>
{
    var path = context.Request.Path;
    if (path.StartsWithSegments("/app") || path.StartsWithSegments("/api/auth"))
    {
        var query = context.Request.Query;
        if (query.ContainsKey("password") || query.ContainsKey("pass") || query.ContainsKey("pwd") ||
            query.ContainsKey("authSecret") || query.ContainsKey("auth_secret") || query.ContainsKey("password2"))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            context.Response.ContentType = "application/json; charset=utf-8";
            context.Response.Headers["Cache-Control"] = "no-store";
            await context.Response.WriteAsync("{\"error\":\"Учётные данные нельзя передавать в URL.\"}");
            return;
        }
    }
    await next();
});

app.UseRateLimiter();

if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

// PWA-клиент /app: строгий CSP только для веб-клиента.
const string WebCsp =
    "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data: blob:; media-src 'self' blob:; " +
    "worker-src 'self' blob:; " +
    "connect-src 'self' ws: wss: https://api.openai.com https://api.deepseek.com https://openrouter.ai " +
    "https://api.groq.com https://api.mistral.ai https://api.together.xyz https://open.bigmodel.cn " +
    "https://dashscope.aliyuncs.com https://oai.endpoints.kepler.ai.cloud.ovh.net " +
    "http://localhost:* https://localhost:* http://127.0.0.1:* https://127.0.0.1:*; " +
    "object-src 'none'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'";

app.Use(async (context, next) =>
{
    if (context.Request.Path == "/app")
    {
        context.Response.Redirect("/app/");
        return;
    }

    await next();
});

app.UseDefaultFiles();

// Статические файлы (в том числе админский редактор БД /admin/db.html и PWA /app/).
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = context =>
    {
        if (context.Context.Request.Path.StartsWithSegments("/app"))
        {
            context.Context.Response.Headers["Content-Security-Policy"] = WebCsp;
        }
    }
});

app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/app"))
    {
        context.Response.Headers["Content-Security-Policy"] = WebCsp;
    }

    await next();
});

app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/api/health", () => Results.Ok(new
{
    status = "ok",
    serverTime = DateTimeOffset.UtcNow,
    version = ServerVersion.Current,
    minClientVersion = ServerVersion.MinClientVersion
}));

static string InvitePage(
    string title,
    string subtitle,
    string deepLink,
    bool valid,
    string webInviteToken = "")
{
    static string E(string value) => System.Net.WebUtility.HtmlEncode(value);
    var open = valid
        ? $"<a class=\"btn\" href=\"{E(deepLink)}\">Открыть в SecureChat</a>"
        : "<p class=\"warn\">Приглашение недействительно или отозвано.</p>";
    var web = valid && !string.IsNullOrWhiteSpace(webInviteToken)
        ? $"<a class=\"btn secondary\" href=\"/app/?invite={E(Uri.EscapeDataString(webInviteToken))}\">Открыть в браузере (Web)</a>"
        : string.Empty;
    return $$"""
        <!doctype html>
        <html lang="ru">
        <head>
          <meta charset="utf-8">
          <meta name="viewport" content="width=device-width, initial-scale=1">
          <meta name="referrer" content="no-referrer">
          <title>SecureChat</title>
          <style>
            :root { color-scheme: dark; }
            body { margin: 0; min-height: 100vh; display: grid; place-items: center;
                   font-family: system-ui, -apple-system, Segoe UI, Roboto, sans-serif;
                   background: #0f1b1c; color: #e8f4f2; }
            main { width: min(92vw, 420px); padding: 28px 24px; text-align: center;
                   background: #162628; border: 1px solid #243c3f; border-radius: 18px; }
            .logo { width: 64px; height: 64px; margin: 0 auto 16px; border-radius: 18px;
                    display: grid; place-items: center; font-weight: 800; font-size: 22px;
                    background: #1e88c9; color: #fff; }
            h1 { margin: 0 0 8px; font-size: 22px; }
            p { margin: 0 0 18px; color: #9db7b6; line-height: 1.45; }
            .warn { color: #ffb86b; }
            .btn { display: block; padding: 12px 16px; margin: 8px 0; border-radius: 12px;
                   background: #1e88c9; color: #fff; text-decoration: none; font-weight: 600; }
            .btn.secondary { background: #243c3f; }
            .hint { margin-top: 14px; font-size: 12px; color: #7f9998; }
          </style>
        </head>
        <body>
          <main>
            <div class="logo">SC</div>
            <h1>{{E(title)}}</h1>
            <p>{{E(subtitle)}}</p>
            {{open}}
            {{web}}
            <a class="btn secondary" href="https://github.com/MrGitSecretHub/SecureChatApp/releases/latest">Скачать SecureChat</a>
            <p class="hint">Если приложение не установлено, скачайте его и откройте ссылку снова.</p>
          </main>
        </body>
        </html>
        """;
}

app.MapGet("/invite/{token}", async (
    string token,
    [FromServices] SpaceRepository spaces,
    CancellationToken cancellationToken) =>
{
    var invite = await spaces.GetInviteAsync(token, cancellationToken);
    if (invite is null || invite.RevokedAtUnixMs > 0)
    {
        return Results.Content(
            InvitePage("Приглашение недействительно", "Ссылка отозвана или пространство больше не существует.", string.Empty, false),
            "text/html; charset=utf-8");
    }

    var title = $"Приглашение в «{invite.SpaceName}»";
    var subtitle = string.IsNullOrWhiteSpace(invite.InviterUsername)
        ? $"Участников: {invite.MemberCount}"
        : $"Вас приглашает @{invite.InviterUsername} · участников: {invite.MemberCount}";
    var deepLink = $"securechat://invite/{Uri.EscapeDataString(token)}";
    return Results.Content(
        InvitePage(title, subtitle, deepLink, true, token),
        "text/html; charset=utf-8");
});

app.MapGet("/u/{username}", (string username) =>
{
    var safe = System.Net.WebUtility.HtmlEncode(username);
    var deepLink = $"securechat://u/{Uri.EscapeDataString(username)}";
    return Results.Content(
        InvitePage($"Написать @{username}", "Откройте личный чат в SecureChat.", deepLink, true),
        "text/html; charset=utf-8");
});

app.MapGet("/download", () => Results.Redirect(
    "https://github.com/MrGitSecretHub/SecureChatApp/releases/latest"));

app.MapControllers();
app.MapHub<ChatHub>("/hubs/chat");

await app.Services.GetRequiredService<ChatRepository>().InitializeAsync();
await app.Services.GetRequiredService<DeviceSessionRepository>().InitializeAsync();
await app.Services.GetRequiredService<DeviceSyncRepository>().InitializeAsync();
await app.Services.GetRequiredService<SpaceRepository>().InitializeAsync();
await app.Services.GetRequiredService<StoryRepository>().InitializeAsync();

app.Logger.LogInformation(
    "SecureChat server запущен. JWT issuer={Issuer}, audience={Audience}",
    jwtSettings.Issuer,
    jwtSettings.Audience);

app.Logger.LogInformation(
    "HTTPS-сертификат: {Source}",
    lanCertificate is null
        ? "dev-сертификат localhost (для LAN выполните tools/New-LanTlsCertificate.ps1)"
        : $"LAN-сертификат ({lanCertificate.Subject}, до {lanCertificate.NotAfter:yyyy-MM-dd})");

// Выводим все доступные сетевые адреса для подключения клиентов (LAN, Wi-Fi, Ethernet и т.д.)
try
{
    var localAddresses = new List<string> { "127.0.0.1" };
    foreach (var iface in NetworkInterface.GetAllNetworkInterfaces())
    {
        if (iface.OperationalStatus != OperationalStatus.Up)
            continue;
        if (iface.NetworkInterfaceType == NetworkInterfaceType.Loopback)
            continue;

        foreach (var addr in iface.GetIPProperties().UnicastAddresses)
        {
            if (addr.Address.AddressFamily != AddressFamily.InterNetwork)
                continue;
            if (IPAddress.IsLoopback(addr.Address))
                continue;

            localAddresses.Add(addr.Address.ToString());
        }
    }

    Console.WriteLine("Доступные адреса сервера:");
    foreach (var ip in localAddresses.Distinct())
    {
        Console.WriteLine($"  HTTP:  http://{ip}:5080");
        Console.WriteLine($"  HTTPS: https://{ip}:5443");
        Console.WriteLine($"  TCP:   tcp://{ip}:5444");
    }
}
catch (Exception ex)
{
    app.Logger.LogWarning(ex, "Не удалось получить список сетевых адресов");
}

app.Run();

public partial class Program;
