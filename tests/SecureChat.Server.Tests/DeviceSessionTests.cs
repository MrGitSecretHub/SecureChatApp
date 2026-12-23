using System.IdentityModel.Tokens.Jwt;
using System.Net.Sockets;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SecureChat.Core.Contracts;
using SecureChat.Core.Crypto;
using SecureChat.Server.Controllers;
using SecureChat.Server.Data;
using SecureChat.Server.Services;

namespace SecureChat.Server.Tests;

public sealed class DeviceSessionTests : IAsyncLifetime
{
    private TestServerContext _ctx = null!;

    public async Task InitializeAsync() => _ctx = await TestServerContext.CreateAsync();

    public Task DisposeAsync() => _ctx.DisposeAsync().AsTask();

    private static T OkValue<T>(IActionResult result)
    {
        var ok = Assert.IsType<OkObjectResult>(result);
        return Assert.IsType<T>(ok.Value);
    }

    [Fact]
    public async Task RegisterAndRepeatedLogin_CreateNewSessions_WithNormalizedDevice()
    {
        var longName = "  " + new string('A', 100) + "  ";
        var (user, register, secret, _) = await _ctx.RegisterAsync("alice", new DeviceInfoDto
        {
            DeviceId = "  dev-1  ",
            DeviceName = longName,
            Platform = "  Windows  ",
            AppVersion = "  1.2.3  "
        });

        Assert.False(string.IsNullOrWhiteSpace(register.SessionId));
        Assert.Equal(32, register.SessionId!.Length);
        Assert.All(register.SessionId!, ch => Assert.True(char.IsAsciiHexDigit(ch)));

        var firstValidation = await _ctx.ValidateTokenAsync(register.Token);
        Assert.True(firstValidation.IsValid);
        Assert.Equal(register.SessionId, firstValidation.SessionId);

        var list1 = OkValue<SessionListResponse>(await _ctx
            .CreateSessionsController(user, register.SessionId)
            .List(CancellationToken.None));
        Assert.Equal(register.SessionId, list1.CurrentSessionId);
        var only = Assert.Single(list1.Sessions);
        Assert.Equal(register.SessionId, only.Id);
        Assert.Equal("dev-1", only.DeviceId);
        Assert.Equal(64, only.DeviceName.Length);
        Assert.Equal(new string('A', 64), only.DeviceName);
        Assert.Equal("Windows", only.Platform);
        Assert.Equal("1.2.3", only.AppVersion);
        Assert.True(only.IsCurrent);
        Assert.True(only.CreatedAtUnixMs > 0);
        Assert.True(only.LastSeenAtUnixMs >= only.CreatedAtUnixMs);

        // Повторный вход с тем же DeviceId — всегда новая сессия/строка/sid.
        var login = await _ctx.LoginAsync("alice", secret, new DeviceInfoDto
        {
            DeviceId = "dev-1",
            DeviceName = "Phone",
            Platform = "Android",
            AppVersion = "2.0"
        });
        Assert.False(string.IsNullOrWhiteSpace(login.SessionId));
        Assert.NotEqual(register.SessionId, login.SessionId);

        var sessionA = await _ctx.Sessions.GetSessionAsync(register.SessionId!);
        var sessionB = await _ctx.Sessions.GetSessionAsync(login.SessionId!);
        Assert.NotNull(sessionA);
        Assert.NotNull(sessionB);
        Assert.NotNull(sessionA!.RevokedAtUnixMs);
        Assert.Equal("replaced", sessionA.RevokedReason);
        Assert.Null(sessionB!.RevokedAtUnixMs);
        Assert.Equal(register.SessionId, sessionA.Id);
        Assert.Equal(login.SessionId, sessionB.Id);

        Assert.False((await _ctx.ValidateTokenAsync(register.Token)).IsValid);
        Assert.True((await _ctx.ValidateTokenAsync(login.Token)).IsValid);

        var list2 = OkValue<SessionListResponse>(await _ctx
            .CreateSessionsController(user, login.SessionId)
            .List(CancellationToken.None));
        Assert.Single(list2.Sessions);
        Assert.Equal(login.SessionId, list2.CurrentSessionId);
        Assert.True(list2.Sessions.Single(s => s.IsCurrent).Id == login.SessionId);
        Assert.All(list2.Sessions, s => Assert.Equal("dev-1", s.DeviceId));

        // Вход без метаданных устройства — пустые значения, не падает.
        var third = await _ctx.LoginAsync("alice", secret, null);
        Assert.NotEqual(login.SessionId, third.SessionId);
        var list3 = OkValue<SessionListResponse>(await _ctx
            .CreateSessionsController(user, third.SessionId)
            .List(CancellationToken.None));
        Assert.Equal(2, list3.Sessions.Count);
        var thirdInfo = list3.Sessions.Single(s => s.Id == third.SessionId);
        Assert.Equal(string.Empty, thirdInfo.DeviceId);
        Assert.Equal(string.Empty, thirdInfo.DeviceName);
        Assert.Equal(string.Empty, thirdInfo.Platform);
        Assert.Equal(string.Empty, thirdInfo.AppVersion);
    }

    [Fact]
    public async Task RevokeSession_InvalidatesOnlyOwnerSession_AndAbortsLiveConnections()
    {
        var (user, first, secret, _) = await _ctx.RegisterAsync("alice", new DeviceInfoDto
        {
            DeviceId = "dev-a",
            DeviceName = "Phone A"
        });
        var second = await _ctx.LoginAsync("alice", secret, new DeviceInfoDto
        {
            DeviceId = "dev-b",
            DeviceName = "Phone B"
        });

        var signalRAborted = false;
        Assert.True(_ctx.Live.RegisterSignalR(
            user.Id, first.SessionId, "conn-a", () => signalRAborted = true));
        var tcpSession = new TcpSession(new TcpClient(), new MemoryStream());
        Assert.True(_ctx.Live.RegisterTcp(user.Id, first.SessionId, tcpSession));

        var controller = _ctx.CreateSessionsController(user, first.SessionId);
        var revokeResult = await controller.Revoke(first.SessionId!, CancellationToken.None);
        Assert.IsType<NoContentResult>(revokeResult);
        Assert.True(signalRAborted);
        Assert.True(tcpSession.IsAborted);
        tcpSession.Dispose();

        Assert.False((await _ctx.ValidateTokenAsync(first.Token)).IsValid);
        Assert.True((await _ctx.ValidateTokenAsync(second.Token)).IsValid);

        var stored = await _ctx.Sessions.GetSessionAsync(first.SessionId!);
        Assert.NotNull(stored);
        Assert.NotNull(stored!.RevokedAtUnixMs);

        // Повторный отзыв и чужая/несуществующая сессия — 404.
        Assert.IsType<NotFoundObjectResult>(
            await controller.Revoke(first.SessionId!, CancellationToken.None));
        Assert.IsType<NotFoundObjectResult>(
            await controller.Revoke("ffffffffffffffffffffffffffffffff", CancellationToken.None));
        Assert.IsType<NotFoundObjectResult>(
            await controller.Revoke("bad id", CancellationToken.None));

        var (bob, bobAuth, _, _) = await _ctx.RegisterAsync("bob", new DeviceInfoDto { DeviceId = "bob-dev" });
        var aliceController = _ctx.CreateSessionsController(user, second.SessionId);
        Assert.IsType<NotFoundObjectResult>(
            await aliceController.Revoke(bobAuth.SessionId!, CancellationToken.None));
        Assert.True((await _ctx.ValidateTokenAsync(bobAuth.Token)).IsValid);

        var list = OkValue<SessionListResponse>(await aliceController.List(CancellationToken.None));
        Assert.Equal(second.SessionId, list.CurrentSessionId);
        var remaining = Assert.Single(list.Sessions);
        Assert.Equal(second.SessionId, remaining.Id);
        Assert.True(remaining.IsCurrent);

        // Сессия другого пользователя, подставленная в токен, отклоняется.
        var foreignToken = _ctx.Tokens.CreateToken(bob, second.SessionId);
        Assert.False((await _ctx.ValidateTokenAsync(foreignToken)).IsValid);
        Assert.Equal("bob", (await _ctx.Chats.GetUserByIdAsync(bob.Id))!.Username);
    }

    [Fact]
    public async Task RevokeOthers_InvalidatesAllOldTokens_AndReturnsWorkingFreshSession()
    {
        var (user, first, secret, _) = await _ctx.RegisterAsync("alice", new DeviceInfoDto
        {
            DeviceId = "dev-a",
            DeviceName = "Phone A",
            Platform = "Android",
            AppVersion = "3.0"
        });
        var second = await _ctx.LoginAsync("alice", secret, new DeviceInfoDto
        {
            DeviceId = "dev-b",
            DeviceName = "Phone B",
            Platform = "iOS",
            AppVersion = "3.1"
        });
        var third = await _ctx.LoginAsync("alice", secret, new DeviceInfoDto
        {
            DeviceId = "dev-c",
            DeviceName = "Phone C"
        });
        var legacyToken = _ctx.Tokens.CreateToken(user);
        Assert.True((await _ctx.ValidateTokenAsync(legacyToken)).IsLegacyToken);

        var aborted = 0;
        Assert.True(_ctx.Live.RegisterSignalR(user.Id, first.SessionId, "c1", () => aborted++));
        Assert.True(_ctx.Live.RegisterSignalR(user.Id, second.SessionId, "c2", () => aborted++));
        Assert.True(_ctx.Live.RegisterSignalR(user.Id, null, "legacy", () => aborted++));

        // Текущая сессия — second; тело запроса не передано => копируем её метаданные.
        var result = await _ctx.CreateSessionsController(user, second.SessionId)
            .RevokeOthers(null, CancellationToken.None);
        var response = OkValue<RevokeOtherSessionsResponse>(result);
        Assert.False(string.IsNullOrWhiteSpace(response.Token));
        Assert.False(string.IsNullOrWhiteSpace(response.SessionId));
        Assert.NotEqual(first.SessionId, response.SessionId);
        Assert.NotEqual(second.SessionId, response.SessionId);
        Assert.NotEqual(third.SessionId, response.SessionId);
        Assert.Equal(3, aborted);

        Assert.False((await _ctx.ValidateTokenAsync(first.Token)).IsValid);
        Assert.False((await _ctx.ValidateTokenAsync(second.Token)).IsValid);
        Assert.False((await _ctx.ValidateTokenAsync(third.Token)).IsValid);
        Assert.False((await _ctx.ValidateTokenAsync(legacyToken)).IsValid);

        var validation = await _ctx.ValidateTokenAsync(response.Token);
        Assert.True(validation.IsValid);
        Assert.Equal(response.SessionId, validation.SessionId);

        var list = OkValue<SessionListResponse>(await _ctx
            .CreateSessionsController(user, response.SessionId)
            .List(CancellationToken.None));
        var fresh = Assert.Single(list.Sessions);
        Assert.Equal(response.SessionId, fresh.Id);
        Assert.True(fresh.IsCurrent);
        Assert.Equal("dev-b", fresh.DeviceId);
        Assert.Equal("Phone B", fresh.DeviceName);
        Assert.Equal("iOS", fresh.Platform);
        Assert.Equal("3.1", fresh.AppVersion);

        // С телом DeviceInfoDto — новая сессия получает метаданные из тела.
        var overrideDevice = new DeviceInfoDto
        {
            DeviceId = " dev-d ",
            DeviceName = "  New Phone  ",
            Platform = " Windows ",
            AppVersion = " 4.0 "
        };
        var secondResponse = OkValue<RevokeOtherSessionsResponse>(
            await _ctx.CreateSessionsController(user, response.SessionId)
                .RevokeOthers(overrideDevice, CancellationToken.None));
        Assert.True((await _ctx.ValidateTokenAsync(secondResponse.Token)).IsValid);
        Assert.False((await _ctx.ValidateTokenAsync(response.Token)).IsValid);

        var listAfterOverride = OkValue<SessionListResponse>(await _ctx
            .CreateSessionsController(user, secondResponse.SessionId)
            .List(CancellationToken.None));
        var overridden = Assert.Single(listAfterOverride.Sessions);
        Assert.Equal("dev-d", overridden.DeviceId);
        Assert.Equal("New Phone", overridden.DeviceName);
        Assert.Equal("Windows", overridden.Platform);
        Assert.Equal("4.0", overridden.AppVersion);
    }

    [Fact]
    public async Task RevokeOthers_FromLegacyToken_CreatesFreshSession_AndKillsLegacyToken()
    {
        var (user, _, _, _) = await _ctx.RegisterAsync("alice", new DeviceInfoDto { DeviceId = "old" });
        var legacyToken = _ctx.Tokens.CreateToken(user);
        Assert.True((await _ctx.ValidateTokenAsync(legacyToken)).IsLegacyToken);

        // Эмулируем запрос к SessionsController с легаси-токеном (claims без sid).
        var sessionsController = _ctx.CreateSessionsController(user, sessionId: null);
        var response = OkValue<RevokeOtherSessionsResponse>(
            await sessionsController.RevokeOthers(null, CancellationToken.None));

        Assert.True((await _ctx.ValidateTokenAsync(response.Token)).IsValid);
        Assert.False((await _ctx.ValidateTokenAsync(legacyToken)).IsValid);
        var session = await _ctx.Sessions.GetSessionAsync(response.SessionId);
        Assert.NotNull(session);
        Assert.Equal(string.Empty, session!.DeviceName);
    }

    [Fact]
    public async Task Logout_RevokesOnlyCurrentSession_AndLegacyLogoutIsNoOp()
    {
        var (user, first, secret, _) = await _ctx.RegisterAsync("alice", new DeviceInfoDto
        {
            DeviceId = "a",
            DeviceName = "Phone A"
        });
        var second = await _ctx.LoginAsync("alice", secret, new DeviceInfoDto
        {
            DeviceId = "b",
            DeviceName = "Phone B"
        });

        var logoutCurrent = await _ctx.CreateAuthController(user, first.SessionId)
            .Logout(CancellationToken.None);
        Assert.IsType<NoContentResult>(logoutCurrent);
        Assert.False((await _ctx.ValidateTokenAsync(first.Token)).IsValid);
        Assert.True((await _ctx.ValidateTokenAsync(second.Token)).IsValid);

        // Отзыв уже отозванной сессии — идемпотентный 204.
        Assert.IsType<NoContentResult>(
            await _ctx.CreateAuthController(user, first.SessionId).Logout(CancellationToken.None));

        // Легаси-токен без sid: logout — no-op 204, токен остаётся валидным.
        var legacyToken = _ctx.Tokens.CreateToken(user);
        Assert.IsType<NoContentResult>(
            await _ctx.CreateAuthController(user, sessionId: null).Logout(CancellationToken.None));
        Assert.True((await _ctx.ValidateTokenAsync(legacyToken)).IsValid);

        var legacyLogoutCurrent = await _ctx.CreateAuthController(user, second.SessionId)
            .Logout(CancellationToken.None);
        Assert.IsType<NoContentResult>(legacyLogoutCurrent);
        Assert.False((await _ctx.ValidateTokenAsync(second.Token)).IsValid);
        Assert.Empty(await _ctx.Sessions.ListActiveSessionsAsync(user.Id));
    }

    [Fact]
    public async Task ChangePassword_CreatesFreshValidSession_AndInvalidatesOldOnes()
    {
        var (user, first, oldSecret, _) = await _ctx.RegisterAsync("alice", new DeviceInfoDto
        {
            DeviceId = "dev-phone",
            DeviceName = "My Phone",
            Platform = "Android",
            AppVersion = "3.2"
        });
        var second = await _ctx.LoginAsync("alice", oldSecret, new DeviceInfoDto
        {
            DeviceId = "dev-laptop",
            DeviceName = "Laptop"
        });
        var legacy = _ctx.Tokens.CreateToken(user);
        var newSecret = AuthSecret.Derive("NewPassw0rd!45", "alice");

        var changeResult = await _ctx.CreateAuthController(user, first.SessionId)
            .ChangePassword(
                new ChangePasswordRequest
                {
                    CurrentAuthSecret = oldSecret,
                    NewAuthSecret = newSecret
                },
                CancellationToken.None);
        var change = OkValue<ChangePasswordResponse>(changeResult);
        Assert.False(string.IsNullOrWhiteSpace(change.Token));
        Assert.False(string.IsNullOrWhiteSpace(change.SessionId));
        Assert.NotEqual(first.SessionId, change.SessionId);
        Assert.NotEqual(second.SessionId, change.SessionId);

        Assert.False((await _ctx.ValidateTokenAsync(first.Token)).IsValid);
        Assert.False((await _ctx.ValidateTokenAsync(second.Token)).IsValid);
        Assert.False((await _ctx.ValidateTokenAsync(legacy)).IsValid);

        var validation = await _ctx.ValidateTokenAsync(change.Token);
        Assert.True(validation.IsValid);
        Assert.Equal(change.SessionId, validation.SessionId);

        var list = OkValue<SessionListResponse>(await _ctx
            .CreateSessionsController(user, change.SessionId)
            .List(CancellationToken.None));
        var fresh = Assert.Single(list.Sessions);
        Assert.Equal(change.SessionId, fresh.Id);
        Assert.True(fresh.IsCurrent);
        // Метаданные скопированы с текущего устройства (first), а не с другого.
        Assert.Equal("dev-phone", fresh.DeviceId);
        Assert.Equal("My Phone", fresh.DeviceName);
        Assert.Equal("Android", fresh.Platform);
        Assert.Equal("3.2", fresh.AppVersion);

        var oldSessionRow = await _ctx.Sessions.GetSessionAsync(first.SessionId!);
        Assert.NotNull(oldSessionRow!.RevokedAtUnixMs);

        // Старый пароль больше не подходит, новый — работает.
        var badLogin = await _ctx.CreateAnonymousAuthController().Login(
            new LoginRequest { Username = "alice", AuthSecret = oldSecret },
            CancellationToken.None);
        Assert.IsType<UnauthorizedObjectResult>(badLogin);
        var goodLogin = await _ctx.LoginAsync("alice", newSecret);
        Assert.True((await _ctx.ValidateTokenAsync(goodLogin.Token)).IsValid);
    }

    [Fact]
    public async Task ChangePassword_FromLegacyToken_CreatesFreshSession()
    {
        var (user, _, oldSecret, _) = await _ctx.RegisterAsync("alice");
        var newSecret = AuthSecret.Derive("NewPassw0rd!46", "alice");
        var legacy = _ctx.Tokens.CreateToken(user);

        var result = await _ctx.CreateAuthController(user, sessionId: null)
            .ChangePassword(
                new ChangePasswordRequest
                {
                    CurrentAuthSecret = oldSecret,
                    NewAuthSecret = newSecret
                },
                CancellationToken.None);
        var response = OkValue<ChangePasswordResponse>(result);
        Assert.False(string.IsNullOrWhiteSpace(response.SessionId));
        Assert.True((await _ctx.ValidateTokenAsync(response.Token)).IsValid);
        Assert.False((await _ctx.ValidateTokenAsync(legacy)).IsValid);

        var session = await _ctx.Sessions.GetSessionAsync(response.SessionId!);
        Assert.NotNull(session);
        Assert.Equal(string.Empty, session!.DeviceId);
        Assert.Equal(string.Empty, session.DeviceName);
    }

    [Fact]
    public async Task RevokeAll_RevokesAllSessions_AndAbortsAllUserLiveConnections()
    {
        var (user, first, secret, _) = await _ctx.RegisterAsync("alice", new DeviceInfoDto { DeviceId = "a" });
        var second = await _ctx.LoginAsync("alice", secret, new DeviceInfoDto { DeviceId = "b" });
        var legacy = _ctx.Tokens.CreateToken(user);

        var abortedFirst = false;
        var abortedSecond = false;
        var abortedLegacy = false;
        Assert.True(_ctx.Live.RegisterSignalR(user.Id, first.SessionId, "c1", () => abortedFirst = true));
        Assert.True(_ctx.Live.RegisterSignalR(user.Id, second.SessionId, "c2", () => abortedSecond = true));
        Assert.True(_ctx.Live.RegisterSignalR(user.Id, null, "c3", () => abortedLegacy = true));
        var tcp = new TcpSession(new TcpClient(), new MemoryStream());
        Assert.True(_ctx.Live.RegisterTcp(user.Id, second.SessionId, tcp));

        var result = await _ctx.CreateAuthController(user, first.SessionId)
            .RevokeAll(CancellationToken.None);
        Assert.IsType<NoContentResult>(result);
        Assert.True(abortedFirst);
        Assert.True(abortedSecond);
        Assert.True(abortedLegacy);
        Assert.True(tcp.IsAborted);
        tcp.Dispose();

        Assert.Empty(await _ctx.Sessions.ListActiveSessionsAsync(user.Id));
        Assert.False((await _ctx.ValidateTokenAsync(first.Token)).IsValid);
        Assert.False((await _ctx.ValidateTokenAsync(second.Token)).IsValid);
        Assert.False((await _ctx.ValidateTokenAsync(legacy)).IsValid);

        // Чужой пользователь не затронут.
        var (_, bobAuth, _, _) = await _ctx.RegisterAsync("bob", new DeviceInfoDto { DeviceId = "b" });
        Assert.True((await _ctx.ValidateTokenAsync(bobAuth.Token)).IsValid);
    }

    [Fact]
    public async Task RecoverPassword_RevokesSessionsAndInvalidatesTokens()
    {
        var (user, first, _, _) = await _ctx.RegisterAsync("alice");
        Assert.False(string.IsNullOrWhiteSpace(first.RecoveryCode));
        var second = await _ctx.LoginAsync("alice", AuthSecret.Derive("Passw0rd!23", "alice"));
        var newSecret = AuthSecret.Derive("RecoveredPassw0rd!77", "alice");

        var recoverResult = await _ctx.CreateAnonymousAuthController().Recover(
            new RecoverRequest
            {
                Username = "alice",
                RecoveryCode = first.RecoveryCode!,
                NewAuthSecret = newSecret
            },
            CancellationToken.None);
        var recovered = OkValue<RecoverResponse>(recoverResult);
        Assert.False(string.IsNullOrWhiteSpace(recovered.RecoveryCode));

        Assert.False((await _ctx.ValidateTokenAsync(first.Token)).IsValid);
        Assert.False((await _ctx.ValidateTokenAsync(second.Token)).IsValid);
        Assert.Empty(await _ctx.Sessions.ListActiveSessionsAsync(user.Id));

        var login = await _ctx.LoginAsync("alice", newSecret, new DeviceInfoDto { DeviceId = "new" });
        Assert.True((await _ctx.ValidateTokenAsync(login.Token)).IsValid);
    }

    [Fact]
    public async Task LegacyTokenWithoutSid_IsAcceptedUntilTokenVersionChanges()
    {
        var (user, _, secret, _) = await _ctx.RegisterAsync("alice");
        var legacyToken = _ctx.Tokens.CreateToken(user);

        var parsed = new JwtSecurityTokenHandler().ReadJwtToken(legacyToken);
        Assert.DoesNotContain(
            parsed.Claims,
            c => c.Type == "sid" || c.Type.EndsWith("/sid", StringComparison.OrdinalIgnoreCase));

        var legacyValidation = await _ctx.ValidateTokenAsync(legacyToken);
        Assert.True(legacyValidation.IsValid);
        Assert.True(legacyValidation.IsLegacyToken);

        // Смена пароля увеличивает TokenVersion и убивает легаси-токен.
        var newSecret = AuthSecret.Derive("NewPassw0rd!88", "alice");
        var change = await _ctx.CreateAuthController(user, null).ChangePassword(
            new ChangePasswordRequest { CurrentAuthSecret = secret, NewAuthSecret = newSecret },
            CancellationToken.None);
        Assert.IsType<OkObjectResult>(change);
        Assert.False((await _ctx.ValidateTokenAsync(legacyToken)).IsValid);
    }

    [Fact]
    public async Task Sessions_PersistAfterRepositoryReinitialization()
    {
        var (user, auth, _, _) = await _ctx.RegisterAsync("alice", new DeviceInfoDto
        {
            DeviceId = "dev-persist",
            DeviceName = "Persistent Phone"
        });

        var secondRepository = _ctx.CreateSecondarySessionRepository();
        await secondRepository.InitializeAsync();
        // Повторная инициализация существующей БД безопасна (IF NOT EXISTS / миграция).
        await secondRepository.InitializeAsync();

        var active = await secondRepository.ListActiveSessionsAsync(user.Id);
        var session = Assert.Single(active);
        Assert.Equal(auth.SessionId, session.Id);
        Assert.Equal("dev-persist", session.DeviceId);
        Assert.Equal("Persistent Phone", session.DeviceName);

        var secondValidator = new SessionValidator(_ctx.Chats, secondRepository);
        var handler = new JwtSecurityTokenHandler();
        var principal = handler.ValidateToken(auth.Token, new Microsoft.IdentityModel.Tokens.TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = _ctx.Jwt.Issuer,
            ValidateAudience = true,
            ValidAudience = _ctx.Jwt.Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new Microsoft.IdentityModel.Tokens.SymmetricSecurityKey(_ctx.Jwt.KeyBytes),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(1)
        }, out _);
        var validation = await secondValidator.ValidateAsync(principal);
        Assert.True(validation.IsValid);
        Assert.Equal(auth.SessionId, validation.SessionId);

        // Сессия, созданная через второй экземпляр репозитория, видна первому.
        var created = await secondRepository.CreateSessionAsync(user.Id, new DeviceInfoDto { DeviceId = "dev-2" });
        var all = await _ctx.Sessions.ListActiveSessionsAsync(user.Id);
        Assert.Equal(2, all.Count);
        Assert.Contains(all, s => s.Id == created.Id);
    }

    [Fact]
    public async Task DeleteAccount_RemovesSessions_AndInvalidatesTokens()
    {
        var (user, first, secret, _) = await _ctx.RegisterAsync("alice", new DeviceInfoDto { DeviceId = "a" });
        var second = await _ctx.LoginAsync("alice", secret, new DeviceInfoDto { DeviceId = "b" });
        var aborted = false;
        Assert.True(_ctx.Live.RegisterSignalR(user.Id, second.SessionId, "conn", () => aborted = true));

        var result = await _ctx.CreateAuthController(user, first.SessionId)
            .DeleteAccount(new DeleteAccountRequest { AuthSecret = secret }, CancellationToken.None);
        Assert.IsType<NoContentResult>(result);
        Assert.True(aborted);

        Assert.Null(await _ctx.Chats.GetUserByIdAsync(user.Id));
        Assert.Null(await _ctx.Sessions.GetSessionAsync(first.SessionId!));
        Assert.Null(await _ctx.Sessions.GetSessionAsync(second.SessionId!));
        Assert.Empty(await _ctx.Sessions.ListActiveSessionsAsync(user.Id));
        Assert.False((await _ctx.ValidateTokenAsync(first.Token)).IsValid);
        Assert.False((await _ctx.ValidateTokenAsync(second.Token)).IsValid);
    }
}
