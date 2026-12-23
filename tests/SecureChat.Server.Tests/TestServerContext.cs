using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;
using SecureChat.Core.Contracts;
using SecureChat.Core.Crypto;
using SecureChat.Server.Controllers;
using SecureChat.Server.Data;
using SecureChat.Server.Services;

namespace SecureChat.Server.Tests;

/// <summary>
/// Временное окружение сервера для интеграционных тестов сессий и QR-привязки:
/// настоящие SQLite-репозитории, JWT-сервисы и контроллеры без HTTP-хоста.
/// Временные файлы создаются только внутри .tmp каталога проекта.
/// </summary>
public sealed class TestServerContext : IAsyncDisposable
{
    public string DirectoryPath { get; }
    public string DatabasePath { get; }
    public IConfiguration Configuration { get; }
    public IHostEnvironment Environment { get; }

    public JwtSettings Jwt { get; }
    public JwtTokenService Tokens { get; }
    public PasswordHasher Hasher { get; }
    public LoginGuard Guard { get; }
    public ChatRepository Chats { get; }
    public DeviceSessionRepository Sessions { get; }
    public DeviceSyncRepository Sync { get; private set; } = null!;
    public SpaceRepository Spaces { get; private set; } = null!;
    public StoryRepository Stories { get; private set; } = null!;
    public SessionValidator Validator { get; }
    public LiveConnectionRegistry Live { get; }
    public PresenceTracker Presence { get; }

    private TestServerContext(string directoryPath)
    {
        DirectoryPath = directoryPath;
        DatabasePath = Path.Combine(directoryPath, "test.db");

        Configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Chat"] = $"Data Source={DatabasePath};Pooling=False"
            })
            .Build();
        Environment = new TestHostEnvironment { ContentRootPath = directoryPath };

        Jwt = new JwtSettings
        {
            Issuer = "SecureChat.Tests",
            Audience = "SecureChat.Tests",
            KeyBytes = Encoding.UTF8.GetBytes(new string('k', 64))
        };
        Tokens = new JwtTokenService(Jwt);
        Hasher = new PasswordHasher();
        Guard = new LoginGuard();
        Chats = new ChatRepository(Configuration, Environment, NullLogger<ChatRepository>.Instance);
        Sessions = new DeviceSessionRepository(
            Configuration, Environment, NullLogger<DeviceSessionRepository>.Instance);
        Validator = new SessionValidator(Chats, Sessions);
        Live = new LiveConnectionRegistry();
        Presence = new PresenceTracker();
    }

    public static async Task<TestServerContext> CreateAsync()
    {
        var root = FindProjectRoot();
        var directory = Path.Combine(
            root, ".tmp", "device-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        var context = new TestServerContext(directory);
        context.Spaces = new SpaceRepository(
            context.Configuration, context.Environment, NullLogger<SpaceRepository>.Instance);
        context.Stories = new StoryRepository(context.Configuration, context.Environment);
        context.Sync = new DeviceSyncRepository(
            context.Configuration, context.Environment, NullLogger<DeviceSyncRepository>.Instance);
        await context.Chats.InitializeAsync();
        await context.Sessions.InitializeAsync();
        await context.Sync.InitializeAsync();
        await context.Spaces.InitializeAsync();
        await context.Stories.InitializeAsync();
        return context;
    }

    private static string FindProjectRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "SecureChatApp.sln")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        return Directory.GetCurrentDirectory();
    }

    public async Task<(UserRecord User, AuthResponse Auth, string AuthSecret, IdentityKeysHolder Keys)>
        RegisterAsync(string username, DeviceInfoDto? device = null)
    {
        var secret = AuthSecret.Derive("Passw0rd!23", username);
        var keys = IdentityKeys.Create();
        var controller = CreateAnonymousAuthController();
        var result = await controller.Register(
            new RegisterRequest
            {
                Username = username,
                AuthSecret = secret,
                EncryptionPublicKey = keys.EncryptionPublicKey,
                SigningPublicKey = keys.SigningPublicKey,
                Device = device
            },
            CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var auth = Assert.IsType<AuthResponse>(ok.Value);
        var user = await Chats.GetUserByIdAsync(auth.User.Id)
            ?? throw new InvalidOperationException("Пользователь не создан.");
        return (user, auth, secret, new IdentityKeysHolder(keys));
    }

    public async Task<AuthResponse> LoginAsync(
        string username,
        string authSecret,
        DeviceInfoDto? device = null)
    {
        var controller = CreateAnonymousAuthController();
        var result = await controller.Login(
            new LoginRequest
            {
                Username = username,
                AuthSecret = authSecret,
                Device = device
            },
            CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        return Assert.IsType<AuthResponse>(ok.Value);
    }

    public AuthController CreateAuthController(
        UserRecord user,
        string? sessionId = null,
        Action<HttpContext>? configure = null) =>
        new(Chats, Hasher, Tokens, Guard, NullLogger<AuthController>.Instance, Sessions, Live)
        {
            ControllerContext = NewControllerContext(
                UserClaims(user, sessionId), configure)
        };

    public AuthController CreateAnonymousAuthController() =>
        new(Chats, Hasher, Tokens, Guard, NullLogger<AuthController>.Instance, Sessions, Live)
        {
            ControllerContext = NewControllerContext(null)
        };

    public SessionsController CreateSessionsController(
        UserRecord user,
        string? sessionId = null,
        Action<HttpContext>? configure = null) =>
        new(Chats, Sessions, Tokens, Live)
        {
            ControllerContext = NewControllerContext(
                UserClaims(user, sessionId), configure)
        };

    public DevicePairingController CreatePairingController(
        UserRecord? user = null,
        string? sessionId = null,
        Action<HttpContext>? configure = null) =>
        new(Sessions, Chats, Tokens, NullLogger<DevicePairingController>.Instance, Live)
        {
            ControllerContext = NewControllerContext(
                user is null ? null : UserClaims(user, sessionId), configure)
        };

    public static ControllerContext NewControllerContext(
        IEnumerable<Claim>? claims,
        Action<HttpContext>? configure = null)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.User = claims is null
            ? new ClaimsPrincipal(new ClaimsIdentity())
            : new ClaimsPrincipal(new ClaimsIdentity(claims, "Test"));
        configure?.Invoke(httpContext);
        return new ControllerContext { HttpContext = httpContext };
    }

    public static IEnumerable<Claim> UserClaims(UserRecord user, string? sessionId)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id),
            new(ClaimTypes.Name, user.Username)
        };
        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            claims.Add(new Claim("sid", sessionId));
        }

        return claims;
    }

    public async Task<SessionValidationResult> ValidateTokenAsync(string token)
    {
        var handler = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler();
        var parameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = Jwt.Issuer,
            ValidateAudience = true,
            ValidAudience = Jwt.Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Jwt.KeyBytes),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(1)
        };
        var principal = handler.ValidateToken(token, parameters, out _);
        return await Validator.ValidateAsync(principal);
    }

    public DeviceSessionRepository CreateSecondarySessionRepository() =>
        new(Configuration, Environment, NullLogger<DeviceSessionRepository>.Instance);

    public ValueTask DisposeAsync()
    {
        try
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(DirectoryPath))
            {
                Directory.Delete(DirectoryPath, recursive: true);
            }
        }
        catch (IOException)
        {
            // Временный каталог может быть занят SQLite — ОС почистит его позже.
        }
        catch (UnauthorizedAccessException)
        {
            // Аналогично.
        }

        return ValueTask.CompletedTask;
    }

    private sealed class TestHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";
        public string ApplicationName { get; set; } = "SecureChat.Server.Tests";
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    /// <summary>Обёртка, чтобы не тащить using SecureChat.Core.Crypto в каждый тест.</summary>
    public sealed record IdentityKeysHolder(SecureChat.Core.Crypto.IdentityKeys Value);
}
