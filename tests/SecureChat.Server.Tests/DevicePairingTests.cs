using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using SecureChat.Core.Contracts;
using SecureChat.Core.Crypto;
using SecureChat.Server.Controllers;
using SecureChat.Server.Data;

namespace SecureChat.Server.Tests;

public sealed class DevicePairingTests : IAsyncLifetime
{
    private TestServerContext _ctx = null!;

    public async Task InitializeAsync() => _ctx = await TestServerContext.CreateAsync();

    public Task DisposeAsync() => _ctx.DisposeAsync().AsTask();

    private sealed record NewDevice(
        DevicePairingEphemeralKey Key,
        string PollSecretBase64,
        string PollSecretHashBase64);

    private static NewDevice CreateNewDevice()
    {
        var key = DevicePairingCrypto.CreateEphemeralKey();
        var secret = RandomNumberGenerator.GetBytes(32);
        return new NewDevice(
            key,
            Convert.ToBase64String(secret),
            Convert.ToBase64String(SHA256.HashData(secret)));
    }

    private static DeviceInfoDto DefaultDevice() => new()
    {
        DeviceId = "new-device-id",
        DeviceName = "New Phone",
        Platform = "Android",
        AppVersion = "3.18.0"
    };

    private static T OkValue<T>(IActionResult result)
    {
        var ok = Assert.IsType<OkObjectResult>(result);
        return Assert.IsType<T>(ok.Value);
    }

    private async Task<DevicePairingCreateResponse> CreatePairingAsync(
        NewDevice device,
        DeviceInfoDto? info = null)
    {
        var controller = _ctx.CreatePairingController();
        var result = await controller.CreateRequest(
            new DevicePairingCreateRequest
            {
                EphemeralPublicKey = device.Key.PublicKey,
                PollSecretHash = device.PollSecretHashBase64,
                Device = info ?? DefaultDevice()
            },
            CancellationToken.None);
        return OkValue<DevicePairingCreateResponse>(result);
    }

    private DevicePairingController NewPollController(string? secret)
    {
        return _ctx.CreatePairingController(configure: http =>
        {
            if (secret is not null)
            {
                http.Request.Headers["X-Pairing-Secret"] = secret;
            }
        });
    }

    private async Task<(IActionResult Result, DevicePairingController Controller)> PollAsync(
        string pairingId,
        string? secret)
    {
        var controller = NewPollController(secret);
        var result = await controller.GetStatus(pairingId, CancellationToken.None);
        return (result, controller);
    }

    private async Task<IActionResult> ApproveAsync(string pairingId, UserRecord user, string? sessionId)
    {
        return await _ctx.CreatePairingController(user, sessionId)
            .Approve(pairingId, CancellationToken.None);
    }

    private async Task<IActionResult> UploadAsync(
        string pairingId,
        UserRecord user,
        string? sessionId,
        DevicePairingBundleRequest? bundle,
        string? fingerprint,
        Action<HttpContext>? extra = null)
    {
        var controller = _ctx.CreatePairingController(user, sessionId, http =>
        {
            if (fingerprint is not null)
            {
                http.Request.Headers["X-Identity-Fingerprint"] = fingerprint;
            }

            extra?.Invoke(http);
        });
        return await controller.UploadBundle(pairingId, bundle!, CancellationToken.None);
    }

    private static DevicePairingBundleRequest BuildEncryptedBundle(
        string pairingId,
        string newDevicePublicKey,
        string token,
        string sessionId,
        UserRecord user)
    {
        var sender = DevicePairingCrypto.CreateEphemeralKey();
        var bundle = new DevicePairingBundle
        {
            Username = user.Username,
            UserId = user.Id,
            SessionId = sessionId,
            Token = token,
            Identity = IdentityKeys.Create(),
            IssuedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };
        var encrypted = DevicePairingCrypto.Encrypt(
            sender.PrivateKey,
            newDevicePublicKey,
            pairingId,
            JsonSerializer.Serialize(bundle));
        return new DevicePairingBundleRequest
        {
            EphemeralPublicKey = encrypted.EphemeralPublicKey,
            Nonce = encrypted.Nonce,
            Tag = encrypted.Tag,
            Ciphertext = encrypted.Ciphertext
        };
    }

    private static string FingerprintOf(UserRecord user) => Fingerprint.Compute(user.SigningPublicKey);

    private async Task SetPairingExpiredInDbAsync(string pairingId)
    {
        await using var connection = new SqliteConnection($"Data Source={_ctx.DatabasePath};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            "UPDATE DevicePairingRequests SET ExpiresAtUnixMs = $expired WHERE Id = $id;";
        command.Parameters.AddWithValue("$expired", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 1000);
        command.Parameters.AddWithValue("$id", pairingId);
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
    }

    private static string CacheControl(DevicePairingController controller) =>
        controller.HttpContext.Response.Headers["Cache-Control"].ToString();

    [Fact]
    public async Task CreateRequest_ValidatesKeysAndHash_AndReturnsContract()
    {
        var device = CreateNewDevice();
        var anonymous = _ctx.CreatePairingController();

        // Некорректный публичный ключ.
        var badKey = await anonymous.CreateRequest(
            new DevicePairingCreateRequest
            {
                EphemeralPublicKey = "not-a-valid-key",
                PollSecretHash = device.PollSecretHashBase64
            },
            CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(badKey);

        // Хеш не 32 байта.
        var badHash = await anonymous.CreateRequest(
            new DevicePairingCreateRequest
            {
                EphemeralPublicKey = device.Key.PublicKey,
                PollSecretHash = Convert.ToBase64String(new byte[16])
            },
            CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(badHash);

        // Хеш не base64.
        var badHashFormat = await anonymous.CreateRequest(
            new DevicePairingCreateRequest
            {
                EphemeralPublicKey = device.Key.PublicKey,
                PollSecretHash = "!!!not-base64!!!"
            },
            CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(badHashFormat);

        // Валидный запрос.
        var created = await CreatePairingAsync(device, new DeviceInfoDto
        {
            DeviceId = " dev-1 ",
            DeviceName = "  " + new string('B', 100) + "  ",
            Platform = " iOS ",
            AppVersion = " 1.0 "
        });
        Assert.Equal(32, created.PairingId.Length);
        Assert.All(created.PairingId, ch => Assert.True(char.IsAsciiHexDigit(ch)));
        Assert.Equal(1000, created.PollIntervalMs);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Assert.InRange(created.ExpiresAtUnixMs, now + 175_000, now + 185_000);

        var row = await _ctx.Sessions.GetPairingAsync(created.PairingId);
        Assert.NotNull(row);
        Assert.Equal(PairingStatuses.Pending, row!.Status);
        Assert.Equal(SHA256.HashData(Convert.FromBase64String(device.PollSecretBase64)), row.PollSecretHash);
        Assert.Equal("dev-1", row.DeviceId);
        Assert.Equal(new string('B', 64), row.DeviceName);
        Assert.Equal("iOS", row.Platform);
        Assert.Equal("1.0", row.AppVersion);
        Assert.Null(row.ApprovedByUserId);
        Assert.Null(row.BundleJson);

        // Info требует аутентификацию; анонимный вызов отклоняется.
        Assert.IsType<UnauthorizedResult>(
            await _ctx.CreatePairingController().GetInfo(created.PairingId, CancellationToken.None));

        var (user, _, _, _) = await _ctx.RegisterAsync("alice");
        var infoResult = await _ctx.CreatePairingController(user)
            .GetInfo(created.PairingId, CancellationToken.None);
        var info = OkValue<DevicePairingInfoDto>(infoResult);
        Assert.Equal(created.PairingId, info.PairingId);
        Assert.Equal(device.Key.PublicKey, info.EphemeralPublicKey);
        Assert.Equal(new string('B', 64), info.DeviceName);
        Assert.Equal("iOS", info.Platform);
        Assert.Equal("1.0", info.AppVersion);
        Assert.Equal(created.ExpiresAtUnixMs, info.ExpiresAtUnixMs);
        Assert.Equal("pending", info.Status);
    }

    [Fact]
    public async Task Pairing_FullFlow_Approve_BundleUpload_OneTimeClaim_AndTokenLifecycle()
    {
        var (alice, aliceAuth, _, _) = await _ctx.RegisterAsync("alice", new DeviceInfoDto
        {
            DeviceId = "approver-device",
            DeviceName = "Approver Laptop",
            Platform = "Windows",
            AppVersion = "3.17"
        });
        var (bob, bobAuth, _, _) = await _ctx.RegisterAsync("bob", new DeviceInfoDto
        {
            DeviceId = "bob-device",
            DeviceName = "Bob PC"
        });

        var newDevice = CreateNewDevice();
        var created = await CreatePairingAsync(newDevice, new DeviceInfoDto
        {
            DeviceId = "new-phone-1",
            DeviceName = "  New Phone  ",
            Platform = "Android",
            AppVersion = "3.18.0"
        });

        // Одобрение: анонимный вызов невозможен.
        Assert.IsType<UnauthorizedResult>(
            await _ctx.CreatePairingController().Approve(created.PairingId, CancellationToken.None));

        var approveResult = await ApproveAsync(created.PairingId, alice, aliceAuth.SessionId);
        var approve = OkValue<DevicePairingApproveResponse>(approveResult);
        Assert.False(string.IsNullOrWhiteSpace(approve.Token));
        Assert.Equal(32, approve.SessionId.Length);
        Assert.NotEqual(aliceAuth.SessionId, approve.SessionId);
        Assert.Equal(created.ExpiresAtUnixMs, approve.ExpiresAtUnixMs);

        // Токен новой сессии НЕ работает до загрузки бандла: строки UserSessions ещё нет.
        Assert.Null(await _ctx.Sessions.GetSessionAsync(approve.SessionId));
        Assert.False((await _ctx.ValidateTokenAsync(approve.Token)).IsValid);

        // Повторное одобрение — 409.
        Assert.IsType<ConflictObjectResult>(
            await ApproveAsync(created.PairingId, alice, aliceAuth.SessionId));

        // Опрос после одобрения: status=approved, bundle=null.
        var (approvedPoll, approvedPollController) = await PollAsync(
            created.PairingId, newDevice.PollSecretBase64);
        var approvedStatus = OkValue<DevicePairingStatusResponse>(approvedPoll);
        Assert.Equal("approved", approvedStatus.Status);
        Assert.Null(approvedStatus.Bundle);
        Assert.Equal(created.ExpiresAtUnixMs, approvedStatus.ExpiresAtUnixMs);
        Assert.Equal("no-store", CacheControl(approvedPollController));

        // Info доступен и для approved, но не для ready (проверим ниже).
        var approvedInfo = OkValue<DevicePairingInfoDto>(await _ctx
            .CreatePairingController(alice)
            .GetInfo(created.PairingId, CancellationToken.None));
        Assert.Equal("approved", approvedInfo.Status);

        var validBundle = BuildEncryptedBundle(
            created.PairingId,
            newDevice.Key.PublicKey,
            approve.Token,
            approve.SessionId,
            alice);

        // Чужой пользователь (не подтверждавший запрос) получает Forbid.
        var bobUpload = await UploadAsync(
            created.PairingId, bob, bobAuth.SessionId, validBundle, FingerprintOf(bob));
        Assert.IsType<ForbidResult>(bobUpload);
        Assert.Null(await _ctx.Sessions.GetSessionAsync(approve.SessionId));

        // Без отпечатка / с неверным отпечатком — Forbid.
        Assert.IsType<ForbidResult>(await UploadAsync(
            created.PairingId, alice, aliceAuth.SessionId, validBundle, fingerprint: null));
        Assert.IsType<ForbidResult>(await UploadAsync(
            created.PairingId, alice, aliceAuth.SessionId, validBundle, "00 00 00 00 00 00 00 00"));

        // Некорректные поля бандла — BadRequest.
        Assert.IsType<BadRequestObjectResult>(await UploadAsync(
            created.PairingId, alice, aliceAuth.SessionId,
            new DevicePairingBundleRequest
            {
                EphemeralPublicKey = "bad-key",
                Nonce = validBundle.Nonce,
                Tag = validBundle.Tag,
                Ciphertext = validBundle.Ciphertext
            },
            FingerprintOf(alice)));
        Assert.IsType<BadRequestObjectResult>(await UploadAsync(
            created.PairingId, alice, aliceAuth.SessionId,
            new DevicePairingBundleRequest
            {
                EphemeralPublicKey = validBundle.EphemeralPublicKey,
                Nonce = Convert.ToBase64String(new byte[11]),
                Tag = validBundle.Tag,
                Ciphertext = validBundle.Ciphertext
            },
            FingerprintOf(alice)));
        Assert.IsType<BadRequestObjectResult>(await UploadAsync(
            created.PairingId, alice, aliceAuth.SessionId,
            new DevicePairingBundleRequest
            {
                EphemeralPublicKey = validBundle.EphemeralPublicKey,
                Nonce = validBundle.Nonce,
                Tag = Convert.ToBase64String(new byte[15]),
                Ciphertext = validBundle.Ciphertext
            },
            FingerprintOf(alice)));
        Assert.IsType<BadRequestObjectResult>(await UploadAsync(
            created.PairingId, alice, aliceAuth.SessionId,
            new DevicePairingBundleRequest
            {
                EphemeralPublicKey = validBundle.EphemeralPublicKey,
                Nonce = validBundle.Nonce,
                Tag = validBundle.Tag,
                Ciphertext = string.Empty
            },
            FingerprintOf(alice)));
        Assert.IsType<BadRequestObjectResult>(await UploadAsync(
            created.PairingId, alice, aliceAuth.SessionId,
            new DevicePairingBundleRequest
            {
                EphemeralPublicKey = validBundle.EphemeralPublicKey,
                Nonce = validBundle.Nonce,
                Tag = validBundle.Tag,
                Ciphertext = "%%%not-base64%%%"
            },
            FingerprintOf(alice)));

        // Валидная загрузка: отпечаток сравнивается без учёта регистра.
        var uploadResult = await UploadAsync(
            created.PairingId, alice, aliceAuth.SessionId, validBundle,
            FingerprintOf(alice).ToLowerInvariant());
        var uploadOk = Assert.IsType<OkObjectResult>(uploadResult);
        Assert.True(JsonSerializer.SerializeToElement(uploadOk.Value).GetProperty("ok").GetBoolean());

        // Сессия создана с метаданными из запроса привязки (не от подтверждающего устройства).
        var newSession = await _ctx.Sessions.GetSessionAsync(approve.SessionId);
        Assert.NotNull(newSession);
        Assert.Equal(alice.Id, newSession!.UserId);
        Assert.Equal("new-phone-1", newSession.DeviceId);
        Assert.Equal("New Phone", newSession.DeviceName);
        Assert.Equal("Android", newSession.Platform);
        Assert.Equal("3.18.0", newSession.AppVersion);
        Assert.Null(newSession.RevokedAtUnixMs);
        Assert.True(newSession.CreatedAtUnixMs > 0);
        Assert.True(newSession.LastSeenUnixMs > 0);

        var sessionValidation = await _ctx.ValidateTokenAsync(approve.Token);
        Assert.True(sessionValidation.IsValid);
        Assert.Equal(approve.SessionId, sessionValidation.SessionId);

        var listWithApprover = OkValue<SessionListResponse>(await _ctx
            .CreateSessionsController(alice, aliceAuth.SessionId)
            .List(CancellationToken.None));
        Assert.Equal(2, listWithApprover.Sessions.Count);
        var pairedSession = listWithApprover.Sessions.Single(s => s.Id == approve.SessionId);
        Assert.False(pairedSession.IsCurrent);
        Assert.Equal("new-phone-1", pairedSession.DeviceId);
        Assert.Equal("New Phone", pairedSession.DeviceName);
        Assert.Equal(aliceAuth.SessionId, listWithApprover.CurrentSessionId);

        // Повторная загрузка бандла — 409, дубля сессии нет.
        Assert.IsType<ConflictObjectResult>(await UploadAsync(
            created.PairingId, alice, aliceAuth.SessionId, validBundle, FingerprintOf(alice)));

        // Info для ready больше не отдаётся.
        Assert.IsType<NotFoundObjectResult>(await _ctx
            .CreatePairingController(alice)
            .GetInfo(created.PairingId, CancellationToken.None));

        // Опрос с неверным секретом — 404, бандл не расходуется.
        var (wrongPoll, _) = await PollAsync(created.PairingId, CreateNewDevice().PollSecretBase64);
        Assert.IsType<NotFoundObjectResult>(wrongPoll);
        var stillReady = await _ctx.Sessions.GetPairingAsync(created.PairingId);
        Assert.NotNull(stillReady);
        Assert.Equal(PairingStatuses.Ready, stillReady!.Status);

        // Первый корректный опрос отдаёт бандл.
        var (readyPoll, readyPollController) = await PollAsync(
            created.PairingId, newDevice.PollSecretBase64);
        var readyStatus = OkValue<DevicePairingStatusResponse>(readyPoll);
        Assert.Equal("ready", readyStatus.Status);
        Assert.Equal(created.ExpiresAtUnixMs, readyStatus.ExpiresAtUnixMs);
        Assert.NotNull(readyStatus.Bundle);
        Assert.Equal(validBundle.EphemeralPublicKey, readyStatus.Bundle!.EphemeralPublicKey);
        Assert.Equal(validBundle.Nonce, readyStatus.Bundle.Nonce);
        Assert.Equal(validBundle.Tag, readyStatus.Bundle.Tag);
        Assert.Equal(validBundle.Ciphertext, readyStatus.Bundle.Ciphertext);
        Assert.Equal("no-store", CacheControl(readyPollController));

        // Новое устройство расшифровывает бандл своим одноразовым приватным ключом.
        var plaintext = DevicePairingCrypto.Decrypt(
            newDevice.Key.PrivateKey, readyStatus.Bundle, created.PairingId);
        using (var doc = JsonDocument.Parse(plaintext))
        {
            Assert.Equal(approve.SessionId, doc.RootElement.GetProperty("SessionId").GetString());
            Assert.Equal(approve.Token, doc.RootElement.GetProperty("Token").GetString());
            Assert.Equal(alice.Id, doc.RootElement.GetProperty("UserId").GetString());
            Assert.Equal("alice", doc.RootElement.GetProperty("Username").GetString());
        }

        // Повторный опрос — 404 (одноразовая выдача), запись удалена.
        var (secondPoll, _) = await PollAsync(created.PairingId, newDevice.PollSecretBase64);
        Assert.IsType<NotFoundObjectResult>(secondPoll);
        Assert.Null(await _ctx.Sessions.GetPairingAsync(created.PairingId));

        // После получения бандла сессия и токен продолжают работать.
        Assert.True((await _ctx.ValidateTokenAsync(approve.Token)).IsValid);

        // Approve/upload после consumption — 404.
        Assert.IsType<NotFoundObjectResult>(
            await ApproveAsync(created.PairingId, alice, aliceAuth.SessionId));
        Assert.IsType<NotFoundObjectResult>(await UploadAsync(
            created.PairingId, alice, aliceAuth.SessionId, validBundle, FingerprintOf(alice)));
    }

    [Fact]
    public async Task PollAndDelete_WithoutOrWithWrongSecret_ReturnSame404()
    {
        var newDevice = CreateNewDevice();
        var created = await CreatePairingAsync(newDevice);
        var otherSecret = CreateNewDevice().PollSecretBase64;

        var (noHeader, noHeaderController) = await PollAsync(created.PairingId, null);
        var (wrongSecret, _) = await PollAsync(created.PairingId, otherSecret);
        var (invalidBase64, _) = await PollAsync(created.PairingId, "!!!");
        var (unknownId, _) = await PollAsync(new string('f', 32), newDevice.PollSecretBase64);
        var (malformedId, _) = await PollAsync("not-an-id", newDevice.PollSecretBase64);

        var errors = new[] { noHeader, wrongSecret, invalidBase64, unknownId, malformedId };
        string? firstError = null;
        foreach (var result in errors)
        {
            var notFound = Assert.IsType<NotFoundObjectResult>(result);
            var error = Assert.IsType<ApiError>(notFound.Value).Error;
            firstError ??= error;
            Assert.Equal(firstError, error);
        }
        Assert.Equal("no-store", CacheControl(noHeaderController));

        // Секрет не раскрывается в info/status.
        var (user, _, _, _) = await _ctx.RegisterAsync("alice");
        var infoResult = await _ctx.CreatePairingController(user)
            .GetInfo(created.PairingId, CancellationToken.None);
        var infoJson = JsonSerializer.Serialize(OkValue<DevicePairingInfoDto>(infoResult));
        Assert.DoesNotContain(newDevice.PollSecretBase64, infoJson, StringComparison.Ordinal);
        Assert.DoesNotContain(newDevice.PollSecretHashBase64, infoJson, StringComparison.Ordinal);

        // DELETE: без секрета/с неверным секретом — 404; с верным — 204.
        Assert.IsType<NotFoundObjectResult>(await _ctx.CreatePairingController()
            .DeleteRequest(created.PairingId, CancellationToken.None));
        Assert.IsType<NotFoundObjectResult>(await _ctx
            .CreatePairingController(configure: http =>
                http.Request.Headers["X-Pairing-Secret"] = otherSecret)
            .DeleteRequest(created.PairingId, CancellationToken.None));

        var deleteController = _ctx.CreatePairingController(configure: http =>
            http.Request.Headers["X-Pairing-Secret"] = newDevice.PollSecretBase64);
        Assert.IsType<NoContentResult>(
            await deleteController.DeleteRequest(created.PairingId, CancellationToken.None));
        Assert.Null(await _ctx.Sessions.GetPairingAsync(created.PairingId));
        Assert.IsType<NotFoundObjectResult>(await _ctx
            .CreatePairingController(configure: http =>
                http.Request.Headers["X-Pairing-Secret"] = newDevice.PollSecretBase64)
            .DeleteRequest(created.PairingId, CancellationToken.None));
    }

    [Fact]
    public async Task DeleteRequest_ReadyPairing_RemovesSessionAndAbortsConnection()
    {
        var (alice, aliceAuth, _, _) = await _ctx.RegisterAsync("alice");
        var newDevice = CreateNewDevice();
        var created = await CreatePairingAsync(newDevice);
        var approve = OkValue<DevicePairingApproveResponse>(
            await ApproveAsync(created.PairingId, alice, aliceAuth.SessionId));
        var bundle = BuildEncryptedBundle(
            created.PairingId, newDevice.Key.PublicKey, approve.Token, approve.SessionId, alice);
        Assert.IsType<OkObjectResult>(await UploadAsync(
            created.PairingId, alice, aliceAuth.SessionId, bundle, FingerprintOf(alice)));
        Assert.True((await _ctx.ValidateTokenAsync(approve.Token)).IsValid);

        var aborted = false;
        Assert.True(_ctx.Live.RegisterSignalR(
            alice.Id, approve.SessionId, "paired-conn", () => aborted = true));

        var deleteController = _ctx.CreatePairingController(configure: http =>
            http.Request.Headers["X-Pairing-Secret"] = newDevice.PollSecretBase64);
        Assert.IsType<NoContentResult>(
            await deleteController.DeleteRequest(created.PairingId, CancellationToken.None));

        Assert.True(aborted);
        Assert.Null(await _ctx.Sessions.GetPairingAsync(created.PairingId));
        Assert.Null(await _ctx.Sessions.GetSessionAsync(approve.SessionId));
        Assert.False((await _ctx.ValidateTokenAsync(approve.Token)).IsValid);

        var (pollAfterDelete, _) = await PollAsync(created.PairingId, newDevice.PollSecretBase64);
        Assert.IsType<NotFoundObjectResult>(pollAfterDelete);
    }

    [Fact]
    public async Task ExpiredPairings_AreRejected_NotClaimable_AndReadySessionRemoved()
    {
        var (alice, aliceAuth, _, _) = await _ctx.RegisterAsync("alice");

        // 1) Просроченный pending, созданный сразу с истёкшим сроком.
        var expiredDevice = CreateNewDevice();
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var expiredId = Guid.NewGuid().ToString("N");
        await _ctx.Sessions.CreatePairingAsync(
            new DevicePairingCreateRequest
            {
                EphemeralPublicKey = expiredDevice.Key.PublicKey,
                PollSecretHash = expiredDevice.PollSecretHashBase64,
                Device = DefaultDevice()
            },
            expiredId,
            Convert.FromBase64String(expiredDevice.PollSecretHashBase64),
            now - 200_000,
            now - 1000);

        var (expiredPoll, expiredPollController) = await PollAsync(
            expiredId, expiredDevice.PollSecretBase64);
        Assert.IsType<NotFoundObjectResult>(expiredPoll);
        Assert.Equal("no-store", CacheControl(expiredPollController));
        Assert.Null(await _ctx.Sessions.GetPairingAsync(expiredId));

        // Повторно вставим просроченный, проверим info/approve/bundle.
        await _ctx.Sessions.CreatePairingAsync(
            new DevicePairingCreateRequest
            {
                EphemeralPublicKey = expiredDevice.Key.PublicKey,
                PollSecretHash = expiredDevice.PollSecretHashBase64,
                Device = DefaultDevice()
            },
            expiredId,
            Convert.FromBase64String(expiredDevice.PollSecretHashBase64),
            now - 200_000,
            now - 1000);
        Assert.IsType<NotFoundObjectResult>(await _ctx
            .CreatePairingController(alice)
            .GetInfo(expiredId, CancellationToken.None));
        Assert.IsType<NotFoundObjectResult>(
            await ApproveAsync(expiredId, alice, aliceAuth.SessionId));
        Assert.IsType<NotFoundObjectResult>(await UploadAsync(
            expiredId, alice, aliceAuth.SessionId,
            BuildEncryptedBundle(expiredId, expiredDevice.Key.PublicKey, "t", "s", alice),
            FingerprintOf(alice)));

        // 2) Просроченный ready: сессия должна быть удалена, токен инвалидирован.
        var readyDevice = CreateNewDevice();
        var readyCreated = await CreatePairingAsync(readyDevice);
        var readyApprove = OkValue<DevicePairingApproveResponse>(
            await ApproveAsync(readyCreated.PairingId, alice, aliceAuth.SessionId));
        var readyBundle = BuildEncryptedBundle(
            readyCreated.PairingId, readyDevice.Key.PublicKey,
            readyApprove.Token, readyApprove.SessionId, alice);
        Assert.IsType<OkObjectResult>(await UploadAsync(
            readyCreated.PairingId, alice, aliceAuth.SessionId, readyBundle, FingerprintOf(alice)));
        Assert.True((await _ctx.ValidateTokenAsync(readyApprove.Token)).IsValid);
        Assert.NotNull(await _ctx.Sessions.GetSessionAsync(readyApprove.SessionId));

        await SetPairingExpiredInDbAsync(readyCreated.PairingId);
        var (expiredReadyPoll, _) = await PollAsync(
            readyCreated.PairingId, readyDevice.PollSecretBase64);
        Assert.IsType<NotFoundObjectResult>(expiredReadyPoll);
        Assert.Null(await _ctx.Sessions.GetPairingAsync(readyCreated.PairingId));
        Assert.Null(await _ctx.Sessions.GetSessionAsync(readyApprove.SessionId));
        Assert.False((await _ctx.ValidateTokenAsync(readyApprove.Token)).IsValid);

        // 3) Просроченный approved: загрузка бандла отклоняется, сессия не создаётся.
        var approvedDevice = CreateNewDevice();
        var approvedCreated = await CreatePairingAsync(approvedDevice);
        var approvedApprove = OkValue<DevicePairingApproveResponse>(
            await ApproveAsync(approvedCreated.PairingId, alice, aliceAuth.SessionId));
        var approvedBundle = BuildEncryptedBundle(
            approvedCreated.PairingId, approvedDevice.Key.PublicKey,
            approvedApprove.Token, approvedApprove.SessionId, alice);
        await SetPairingExpiredInDbAsync(approvedCreated.PairingId);
        Assert.IsType<NotFoundObjectResult>(await UploadAsync(
            approvedCreated.PairingId, alice, aliceAuth.SessionId,
            approvedBundle, FingerprintOf(alice)));
        Assert.Null(await _ctx.Sessions.GetPairingAsync(approvedCreated.PairingId));
        Assert.Null(await _ctx.Sessions.GetSessionAsync(approvedApprove.SessionId));
        Assert.False((await _ctx.ValidateTokenAsync(approvedApprove.Token)).IsValid);
    }

    [Fact]
    public async Task BundleCiphertext_16KiBAllowed_LargerRejected()
    {
        var (alice, aliceAuth, _, _) = await _ctx.RegisterAsync("alice");
        var newDevice = CreateNewDevice();

        // Ровно 16384 байта — допустимо (сервер не расшифровывает).
        var createdOk = await CreatePairingAsync(newDevice);
        var approveOk = OkValue<DevicePairingApproveResponse>(
            await ApproveAsync(createdOk.PairingId, alice, aliceAuth.SessionId));
        var maxBundle = new DevicePairingBundleRequest
        {
            EphemeralPublicKey = CreateNewDevice().Key.PublicKey,
            Nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(12)),
            Tag = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)),
            Ciphertext = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16 * 1024))
        };
        Assert.IsType<OkObjectResult>(await UploadAsync(
            createdOk.PairingId, alice, aliceAuth.SessionId, maxBundle, FingerprintOf(alice)));
        Assert.NotNull(await _ctx.Sessions.GetSessionAsync(approveOk.SessionId));

        // 16385 байт — BadRequest, сессия не создаётся.
        var deviceTooBig = CreateNewDevice();
        var createdBig = await CreatePairingAsync(deviceTooBig);
        var approveBig = OkValue<DevicePairingApproveResponse>(
            await ApproveAsync(createdBig.PairingId, alice, aliceAuth.SessionId));
        var tooBigBundle = new DevicePairingBundleRequest
        {
            EphemeralPublicKey = CreateNewDevice().Key.PublicKey,
            Nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(12)),
            Tag = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)),
            Ciphertext = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16 * 1024 + 1))
        };
        Assert.IsType<BadRequestObjectResult>(await UploadAsync(
            createdBig.PairingId, alice, aliceAuth.SessionId, tooBigBundle, FingerprintOf(alice)));
        Assert.Null(await _ctx.Sessions.GetSessionAsync(approveBig.SessionId));
        Assert.False((await _ctx.ValidateTokenAsync(approveBig.Token)).IsValid);
    }

    [Fact]
    public async Task RevokeAll_ChangePassword_AndRecover_CancelApprovedAndReadyPairings()
    {
        // revoke-all
        var (alice, aliceAuth, aliceSecret, _) = await _ctx.RegisterAsync("alice");
        var deviceApproved = CreateNewDevice();
        var pApproved = await CreatePairingAsync(deviceApproved);
        OkValue<DevicePairingApproveResponse>(
            await ApproveAsync(pApproved.PairingId, alice, aliceAuth.SessionId));

        var deviceReady = CreateNewDevice();
        var pReady = await CreatePairingAsync(deviceReady);
        var readyApprove = OkValue<DevicePairingApproveResponse>(
            await ApproveAsync(pReady.PairingId, alice, aliceAuth.SessionId));
        var readyBundle = BuildEncryptedBundle(
            pReady.PairingId, deviceReady.Key.PublicKey, readyApprove.Token, readyApprove.SessionId, alice);
        Assert.IsType<OkObjectResult>(await UploadAsync(
            pReady.PairingId, alice, aliceAuth.SessionId, readyBundle, FingerprintOf(alice)));
        Assert.True((await _ctx.ValidateTokenAsync(readyApprove.Token)).IsValid);

        var aborted = false;
        Assert.True(_ctx.Live.RegisterSignalR(
            alice.Id, readyApprove.SessionId, "ready-conn", () => aborted = true));

        var revokeAll = await _ctx.CreateAuthController(alice, aliceAuth.SessionId)
            .RevokeAll(CancellationToken.None);
        Assert.IsType<NoContentResult>(revokeAll);
        Assert.True(aborted);
        Assert.Null(await _ctx.Sessions.GetPairingAsync(pApproved.PairingId));
        Assert.Null(await _ctx.Sessions.GetPairingAsync(pReady.PairingId));
        Assert.Null(await _ctx.Sessions.GetSessionAsync(readyApprove.SessionId));
        Assert.False((await _ctx.ValidateTokenAsync(readyApprove.Token)).IsValid);

        var (pollApproved, _) = await PollAsync(pApproved.PairingId, deviceApproved.PollSecretBase64);
        Assert.IsType<NotFoundObjectResult>(pollApproved);
        var (pollReady, _) = await PollAsync(pReady.PairingId, deviceReady.PollSecretBase64);
        Assert.IsType<NotFoundObjectResult>(pollReady);
        Assert.IsType<NotFoundObjectResult>(await UploadAsync(
            pApproved.PairingId, alice, aliceAuth.SessionId,
            BuildEncryptedBundle(
                pApproved.PairingId, deviceApproved.Key.PublicKey,
                "token", "session", alice),
            FingerprintOf(alice)));

        // password reset (recover)
        var (bob, bobAuth, _, _) = await _ctx.RegisterAsync("bob");
        var bobRecoveryCode = (await _ctx.LoginAsync("bob", AuthSecret.Derive("Passw0rd!23", "bob"))).RecoveryCode
            ?? bobAuth.RecoveryCode!;
        var bobDevice = CreateNewDevice();
        var bobPairing = await CreatePairingAsync(bobDevice);
        OkValue<DevicePairingApproveResponse>(
            await ApproveAsync(bobPairing.PairingId, bob, bobAuth.SessionId));

        var recoverResult = await _ctx.CreateAnonymousAuthController().Recover(
            new RecoverRequest
            {
                Username = "bob",
                RecoveryCode = bobRecoveryCode,
                NewAuthSecret = AuthSecret.Derive("BobNewPassw0rd!99", "bob")
            },
            CancellationToken.None);
        Assert.IsType<OkObjectResult>(recoverResult);
        Assert.Null(await _ctx.Sessions.GetPairingAsync(bobPairing.PairingId));
        Assert.False((await _ctx.ValidateTokenAsync(bobAuth.Token)).IsValid);
        Assert.Empty(await _ctx.Sessions.ListActiveSessionsAsync(bob.Id));
        var (bobPoll, _) = await PollAsync(bobPairing.PairingId, bobDevice.PollSecretBase64);
        Assert.IsType<NotFoundObjectResult>(bobPoll);

        // change-password
        var (carol, carolAuth, carolSecret, _) = await _ctx.RegisterAsync("carol");
        var carolDevice = CreateNewDevice();
        var carolPairing = await CreatePairingAsync(carolDevice);
        var carolApproved = OkValue<DevicePairingApproveResponse>(
            await ApproveAsync(carolPairing.PairingId, carol, carolAuth.SessionId));

        var newCarolSecret = AuthSecret.Derive("CarolNewPassw0rd!55", "carol");
        var change = OkValue<ChangePasswordResponse>(await _ctx
            .CreateAuthController(carol, carolAuth.SessionId)
            .ChangePassword(
                new ChangePasswordRequest
                {
                    CurrentAuthSecret = carolSecret,
                    NewAuthSecret = newCarolSecret
                },
                CancellationToken.None));
        Assert.True((await _ctx.ValidateTokenAsync(change.Token)).IsValid);
        Assert.Null(await _ctx.Sessions.GetPairingAsync(carolPairing.PairingId));
        Assert.Null(await _ctx.Sessions.GetSessionAsync(carolApproved.SessionId));
        var (carolPoll, _) = await PollAsync(carolPairing.PairingId, carolDevice.PollSecretBase64);
        Assert.IsType<NotFoundObjectResult>(carolPoll);
        Assert.IsType<NotFoundObjectResult>(await UploadAsync(
            carolPairing.PairingId, carol, change.SessionId,
            BuildEncryptedBundle(
                carolPairing.PairingId, carolDevice.Key.PublicKey,
                carolApproved.Token, carolApproved.SessionId, carol),
            FingerprintOf(carol)));
    }

    [Fact]
    public async Task DeleteAccount_CleansSessionsAndPairings()
    {
        var (alice, aliceAuth, aliceSecret, _) = await _ctx.RegisterAsync("alice", new DeviceInfoDto
        {
            DeviceId = "alice-device",
            DeviceName = "Alice Laptop"
        });

        // Готовая привязка (сессия уже в UserSessions).
        var readyDevice = CreateNewDevice();
        var readyRequest = await CreatePairingAsync(readyDevice);
        var readyApprove = OkValue<DevicePairingApproveResponse>(
            await ApproveAsync(readyRequest.PairingId, alice, aliceAuth.SessionId));
        var readyBundle = BuildEncryptedBundle(
            readyRequest.PairingId, readyDevice.Key.PublicKey,
            readyApprove.Token, readyApprove.SessionId, alice);
        Assert.IsType<OkObjectResult>(await UploadAsync(
            readyRequest.PairingId, alice, aliceAuth.SessionId, readyBundle, FingerprintOf(alice)));

        // Одобренная, но ещё без бандла.
        var approvedDevice = CreateNewDevice();
        var approvedRequest = await CreatePairingAsync(approvedDevice);
        var approvedApprove = OkValue<DevicePairingApproveResponse>(
            await ApproveAsync(approvedRequest.PairingId, alice, aliceAuth.SessionId));

        var deleteResult = await _ctx.CreateAuthController(alice, aliceAuth.SessionId)
            .DeleteAccount(new DeleteAccountRequest { AuthSecret = aliceSecret }, CancellationToken.None);
        Assert.IsType<NoContentResult>(deleteResult);

        Assert.Null(await _ctx.Chats.GetUserByIdAsync(alice.Id));
        Assert.Null(await _ctx.Sessions.GetSessionAsync(aliceAuth.SessionId!));
        Assert.Null(await _ctx.Sessions.GetSessionAsync(readyApprove.SessionId));
        Assert.Empty(await _ctx.Sessions.ListActiveSessionsAsync(alice.Id));
        Assert.Null(await _ctx.Sessions.GetPairingAsync(readyRequest.PairingId));
        Assert.Null(await _ctx.Sessions.GetPairingAsync(approvedRequest.PairingId));
        Assert.False((await _ctx.ValidateTokenAsync(aliceAuth.Token)).IsValid);
        Assert.False((await _ctx.ValidateTokenAsync(readyApprove.Token)).IsValid);

        var (readyPoll, _) = await PollAsync(readyRequest.PairingId, readyDevice.PollSecretBase64);
        Assert.IsType<NotFoundObjectResult>(readyPoll);
        var (approvedPoll, _) = await PollAsync(approvedRequest.PairingId, approvedDevice.PollSecretBase64);
        Assert.IsType<NotFoundObjectResult>(approvedPoll);
        Assert.IsType<NotFoundObjectResult>(await UploadAsync(
            approvedRequest.PairingId, alice, approvedApprove.SessionId,
            BuildEncryptedBundle(
                approvedRequest.PairingId, approvedDevice.Key.PublicKey,
                approvedApprove.Token, approvedApprove.SessionId, alice),
            FingerprintOf(alice)));
    }

    [Fact]
    public async Task BundleUpload_RequiresApprovedStatusAndValidIds()
    {
        var (alice, aliceAuth, _, _) = await _ctx.RegisterAsync("alice");
        var device = CreateNewDevice();
        var created = await CreatePairingAsync(device);
        var bundle = BuildEncryptedBundle(
            created.PairingId, device.Key.PublicKey, "token", "session", alice);

        // Бандл до одобрения — 409.
        Assert.IsType<ConflictObjectResult>(await UploadAsync(
            created.PairingId, alice, aliceAuth.SessionId, bundle, FingerprintOf(alice)));

        // Неизвестные/некорректные id — 404.
        Assert.IsType<NotFoundObjectResult>(await UploadAsync(
            new string('f', 32), alice, aliceAuth.SessionId, bundle, FingerprintOf(alice)));
        Assert.IsType<NotFoundObjectResult>(await _ctx
            .CreatePairingController(alice)
            .GetInfo(new string('f', 32), CancellationToken.None));
        Assert.IsType<NotFoundObjectResult>(
            await ApproveAsync(new string('f', 32), alice, aliceAuth.SessionId));
        Assert.IsType<NotFoundObjectResult>(
            await ApproveAsync("bad-id", alice, aliceAuth.SessionId));
        Assert.IsType<NotFoundObjectResult>(await _ctx
            .CreatePairingController(alice)
            .GetInfo("bad-id", CancellationToken.None));

        // Одобрение, затем попытка второго пользователя одобрить — 409.
        var approved = OkValue<DevicePairingApproveResponse>(
            await ApproveAsync(created.PairingId, alice, aliceAuth.SessionId));
        var (bob, _, _, _) = await _ctx.RegisterAsync("bob");
        Assert.IsType<ConflictObjectResult>(
            await ApproveAsync(created.PairingId, bob, "bob-session-id"));
        Assert.Null(await _ctx.Sessions.GetSessionAsync(approved.SessionId));
    }
}
