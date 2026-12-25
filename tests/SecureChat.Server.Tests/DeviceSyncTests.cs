using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using SecureChat.Core.Contracts;
using SecureChat.Core.Crypto;
using SecureChat.Core.Serialization;
using SecureChat.Server.Controllers;
using SecureChat.Server.Data;
using SecureChat.Server.Hubs;
using SecureChat.Server.Services;
using TcpFrame = SecureChat.Server.Services.TcpFrame;

namespace SecureChat.Server.Tests;

/// <summary>
/// Серверная инфраструктура синхронизации устройств: журнал SyncEvents,
/// контроллер /api/sync/events, метаданные контактов, авто-архив истории,
/// валидация самокопии и TCP-поле selfCopy.
/// </summary>
public sealed class DeviceSyncTests : IAsyncLifetime
{
    private TestServerContext _ctx = null!;

    public async Task InitializeAsync() => _ctx = await TestServerContext.CreateAsync();

    public Task DisposeAsync() => _ctx.DisposeAsync().AsTask();

    // ============================================================
    // DeviceSyncRepository
    // ============================================================

    [Fact]
    public async Task Repository_AppendFetchOrderingCursorLimitAndLatestSeq()
    {
        var userId = Guid.NewGuid().ToString();
        var otherId = Guid.NewGuid().ToString();

        var seqs = new List<long>();
        for (var i = 0; i < 5; i++)
        {
            seqs.Add(await _ctx.Sync.AddEventAsync(
                userId,
                $"evt-{i}",
                i % 2 == 0 ? SyncEventKinds.Incoming : SyncEventKinds.Outgoing,
                $"{{\"n\":{i}}}"));
        }
        var otherSeq1 = await _ctx.Sync.AddEventAsync(otherId, "other-1", SyncEventKinds.Incoming, "{}");
        var otherSeq2 = await _ctx.Sync.AddEventAsync(otherId, "other-2", SyncEventKinds.Incoming, "{}");

        Assert.Equal(seqs.OrderBy(s => s), seqs);
        Assert.True(seqs[0] > 0);
        Assert.True(seqs[4] > seqs[0]);

        var all = await _ctx.Sync.GetEventsAsync(userId, 0, 100);
        Assert.Equal(5, all.Count);
        Assert.Equal(seqs, all.Select(e => e.Seq).ToArray());
        Assert.Equal(Enumerable.Range(0, 5).Select(i => $"evt-{i}"), all.Select(e => e.EventId));
        Assert.Equal(SyncEventKinds.Incoming, all[0].Kind);
        Assert.Equal(SyncEventKinds.Outgoing, all[1].Kind);
        Assert.Equal("{\"n\":4}", all[4].Payload);
        Assert.All(all, e => Assert.True(e.CreatedAtUnixMs > 0));

        // Курсор: строго после Seq, по возрастанию.
        var afterFirstTwo = await _ctx.Sync.GetEventsAsync(userId, all[1].Seq, 100);
        Assert.Equal(all.Skip(2).Select(e => e.Seq), afterFirstTwo.Select(e => e.Seq));

        var afterLast = await _ctx.Sync.GetEventsAsync(userId, all[^1].Seq, 100);
        Assert.Empty(afterLast);

        // Лимит и его границы.
        var two = await _ctx.Sync.GetEventsAsync(userId, 0, 2);
        Assert.Equal(all.Take(2).Select(e => e.Seq), two.Select(e => e.Seq));

        var clampedMin = await _ctx.Sync.GetEventsAsync(userId, 0, 0);
        Assert.Single(clampedMin);

        var clampedNegativeAfterSeq = await _ctx.Sync.GetEventsAsync(userId, -50, 100);
        Assert.Equal(5, clampedNegativeAfterSeq.Count);

        var clampedMax = await _ctx.Sync.GetEventsAsync(userId, 0, 10_000);
        Assert.Equal(5, clampedMax.Count);

        // Изоляция пользователей и LatestSeq.
        Assert.Equal(seqs[^1], await _ctx.Sync.GetLatestSeqAsync(userId));
        Assert.Equal(otherSeq2, await _ctx.Sync.GetLatestSeqAsync(otherId));
        Assert.Equal(0, await _ctx.Sync.GetLatestSeqAsync(Guid.NewGuid().ToString()));

        var otherEvents = await _ctx.Sync.GetEventsAsync(otherId, 0, 100);
        Assert.Equal(new[] { otherSeq1, otherSeq2 }, otherEvents.Select(e => e.Seq).ToArray());
        Assert.Equal(new[] { "other-1", "other-2" }, otherEvents.Select(e => e.EventId).ToArray());
    }

    [Fact]
    public async Task Repository_PrunesEventsOlderThan30Days()
    {
        var userId = Guid.NewGuid().ToString();
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        // Старое событие добавляется (prune выполняется до вставки)...
        var oldSeq = await _ctx.Sync.AddEventAsync(
            userId, "old", SyncEventKinds.Incoming, "{}",
            now - DeviceSyncRepository.EventRetentionMs - 60_000);
        Assert.Equal(oldSeq, await _ctx.Sync.GetLatestSeqAsync(userId));

        // ...и удаляется при следующей записи (opportunistic prune).
        var freshSeq = await _ctx.Sync.AddEventAsync(
            userId, "fresh", SyncEventKinds.Outgoing, "{\"fresh\":true}");

        var events = await _ctx.Sync.GetEventsAsync(userId, 0, 100);
        var only = Assert.Single(events);
        Assert.Equal("fresh", only.EventId);
        Assert.Equal(freshSeq, only.Seq);
        Assert.True(freshSeq > oldSeq);
        Assert.Equal(freshSeq, await _ctx.Sync.GetLatestSeqAsync(userId));

        // Явная очистка по cutoff.
        await _ctx.Sync.AddEventAsync(
            userId, "old-2", SyncEventKinds.Incoming, "{}", now - DeviceSyncRepository.EventRetentionMs - 1_000);
        var deleted = await _ctx.Sync.PruneOlderThanAsync(now - DeviceSyncRepository.EventRetentionMs);
        Assert.Equal(1, deleted);
        Assert.Equal("fresh", Assert.Single(await _ctx.Sync.GetEventsAsync(userId, 0, 100)).EventId);
    }

    [Fact]
    public async Task Repository_DeviceState_StoreFetchDeleteAndPurgeOnUserDelete()
    {
        var (user, _, _, _) = await _ctx.RegisterAsync("devstate1");
        const string payload = "SCSYNC1:AAAA";

        var saved = await _ctx.Sync.PutDeviceStateAsync(user.Id, "device-a", "state", payload);
        Assert.True(saved.UpdatedAtUnixMs > 0);
        var fetched = await _ctx.Sync.GetDeviceStateAsync(user.Id, "device-a", "state");
        Assert.NotNull(fetched);
        Assert.Equal(payload, fetched!.Payload);
        Assert.Equal("state", fetched.Kind);

        await _ctx.Sync.PutDeviceStateAsync(user.Id, "device-b", "state", "SCSYNC1:BBBB");
        var all = await _ctx.Sync.GetDeviceStatesAsync(user.Id, 0, 10);
        Assert.Equal(2, all.Count);
        Assert.Contains(all, r => r.DeviceId == "device-a" && r.Payload == payload);
        Assert.Contains(all, r => r.DeviceId == "device-b");
        Assert.Single(await _ctx.Sync.GetDeviceStatesAsync(user.Id, 0, 1));
        Assert.Empty(await _ctx.Sync.GetDeviceStatesAsync(user.Id, long.MaxValue - 1, 10));
        Assert.Empty(await _ctx.Sync.GetDeviceStatesAsync(Guid.NewGuid().ToString(), 0, 10));

        Assert.True(await _ctx.Sync.DeleteDeviceStateAsync(user.Id, "device-a", "state"));
        Assert.False(await _ctx.Sync.DeleteDeviceStateAsync(user.Id, "device-a", "state"));
        Assert.Null(await _ctx.Sync.GetDeviceStateAsync(user.Id, "device-a", "state"));

        // Удаление пользователя должно очищать DeviceState через триггер.
        Assert.True(await _ctx.Chats.DeleteUserAsync(user.Id));
        Assert.Empty(await _ctx.Sync.GetDeviceStatesAsync(user.Id, 0, 100));
    }

    [Fact]
    public async Task Repository_PurgeExpiredMessages_UsesEnvelopeExpireAt()
    {
        var (sender, _, _, _) = await _ctx.RegisterAsync("ttlsender");
        var (recipient, _, _, _) = await _ctx.RegisterAsync("ttlrecipient");
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        string BuildEnvelope(string id, long? expireAt)
        {
            return ChatJson.Serialize(new EncryptedEnvelope
            {
                Id = id,
                SenderId = sender.Id,
                SenderUsername = sender.Username,
                RecipientId = recipient.Id,
                RecipientUsername = recipient.Username,
                SentAtUnixMs = now,
                SenderEphemeralPublicKey = "epk",
                Nonce = "nonce",
                Ciphertext = "cipher",
                Tag = "tag",
                Signature = "sig",
                ExpireAtUnixMs = expireAt
            });
        }

        var expiredJson = BuildEnvelope("expired-1", now - 1_000);
        var freshJson = BuildEnvelope("fresh-1", now + 60_000);
        var permanentJson = BuildEnvelope("permanent-1", null);
        Assert.Equal(now - 1_000, DeviceSyncRepository.TryGetExpireAtUnixMs(expiredJson));
        Assert.Equal(0, DeviceSyncRepository.TryGetExpireAtUnixMs(permanentJson));
        Assert.Equal(0, DeviceSyncRepository.TryGetExpireAtUnixMs("not-json"));
        Assert.Equal(0, DeviceSyncRepository.TryGetExpireAtUnixMs("{\"other\":1}"));

        Assert.True(await _ctx.Chats.SaveMessageAsync("expired-1", sender.Id, recipient.Id, expiredJson));
        Assert.True(await _ctx.Chats.SaveMessageAsync("fresh-1", sender.Id, recipient.Id, freshJson));
        Assert.True(await _ctx.Chats.SaveMessageAsync("permanent-1", sender.Id, recipient.Id, permanentJson));

        var deleted = await _ctx.Sync.PurgeExpiredMessagesAsync(now);
        Assert.Equal(1, deleted);

        var pending = await _ctx.Chats.GetPendingAsync(recipient.Id);
        Assert.Equal(new[] { "fresh-1", "permanent-1" }, pending.Select(p => p.Id).OrderBy(id => id).ToArray());
    }

    [Fact]
    public async Task DeleteUser_RemovesSyncEventsAndContactMeta()
    {
        var (user, _, _, _) = await _ctx.RegisterAsync("deletesync");
        await _ctx.Sync.AddEventAsync(user.Id, "evt", SyncEventKinds.Incoming, "{}");
        await _ctx.Sync.PutContactMetaAsync(user.Id, "SCSYNC1:AAAA");

        Assert.True(await _ctx.Chats.DeleteUserAsync(user.Id));

        Assert.Empty(await _ctx.Sync.GetEventsAsync(user.Id, 0, 100));
        Assert.Equal(0, await _ctx.Sync.GetLatestSeqAsync(user.Id));
        Assert.Null(await _ctx.Sync.GetContactMetaAsync(user.Id));
    }

    // ============================================================
    // SyncController
    // ============================================================

    [Fact]
    public async Task SyncController_RequiresAuth_AndClampsQueryAndComputesHasMore()
    {
        var (user, _, _, _) = await _ctx.RegisterAsync("syncuser");
        var (other, _, _, _) = await _ctx.RegisterAsync("syncother");

        for (var i = 0; i < 5; i++)
        {
            await _ctx.Sync.AddEventAsync(user.Id, $"e{i}", SyncEventKinds.Incoming, $"{{\"i\":{i}}}");
        }
        await _ctx.Sync.AddEventAsync(other.Id, "other", SyncEventKinds.Incoming, "{}");

        // Без аутентификации.
        var anonymous = new SyncController(_ctx.Sync)
        {
            ControllerContext = TestServerContext.NewControllerContext(null)
        };
        Assert.IsType<UnauthorizedResult>(await anonymous.Events(0, 200, CancellationToken.None));

        var controller = NewSyncController(user);
        var firstResult = await controller.Events(0, 2, CancellationToken.None);
        var firstOk = Assert.IsType<OkObjectResult>(firstResult);
        var first = Assert.IsType<SyncEventsResponse>(firstOk.Value);
        Assert.Equal(2, first.Events.Count);
        Assert.Equal(1, first.Events[0].Seq);
        Assert.Equal(2, first.Events[1].Seq);
        Assert.Equal(5, first.LatestSeq); // только события этого пользователя
        Assert.True(first.HasMore);
        Assert.Equal("no-store", controller.Response.Headers["Cache-Control"].ToString());

        // Следующая страница.
        var second = Assert.IsType<SyncEventsResponse>(
            Assert.IsType<OkObjectResult>(
                await controller.Events(first.Events[^1].Seq, 2, CancellationToken.None)).Value);
        Assert.Equal(new long[] { 3, 4 }, second.Events.Select(e => e.Seq).ToArray());
        Assert.Equal(5, second.LatestSeq);
        Assert.True(second.HasMore);

        // Последняя страница: меньше limit → HasMore=false.
        var last = Assert.IsType<SyncEventsResponse>(
            Assert.IsType<OkObjectResult>(
                await controller.Events(second.Events[^1].Seq, 2, CancellationToken.None)).Value);
        Assert.Single(last.Events);
        Assert.Equal(5, last.Events[0].Seq);
        Assert.Equal(5, last.LatestSeq);
        Assert.False(last.HasMore);

        // Курсор за последним событием → пусто, HasMore=false.
        var afterEnd = Assert.IsType<SyncEventsResponse>(
            Assert.IsType<OkObjectResult>(
                await controller.Events(5, 200, CancellationToken.None)).Value);
        Assert.Empty(afterEnd.Events);
        Assert.Equal(5, afterEnd.LatestSeq);
        Assert.False(afterEnd.HasMore);

        // Отрицательный afterSeq → 0; limit 0 → 1; limit 10000 → 500 (но событий мало).
        var clampedMin = Assert.IsType<SyncEventsResponse>(
            Assert.IsType<OkObjectResult>(
                await controller.Events(-10, 0, CancellationToken.None)).Value);
        Assert.Single(clampedMin.Events);
        Assert.Equal(1, clampedMin.Events[0].Seq);
        Assert.True(clampedMin.HasMore);

        var clampedMax = Assert.IsType<SyncEventsResponse>(
            Assert.IsType<OkObjectResult>(
                await controller.Events(-10, 10_000, CancellationToken.None)).Value);
        Assert.Equal(5, clampedMax.Events.Count); // только события этого пользователя
        Assert.Equal(5, clampedMax.LatestSeq);
        Assert.False(clampedMax.HasMore);
        Assert.DoesNotContain(clampedMax.Events, e => e.EventId == "other");
    }

    // ============================================================
    // ContactMetaController
    // ============================================================

    [Fact]
    public async Task ContactMeta_PutGetDelete_ValidatesFingerprintPrefixAndSize()
    {
        var (user, _, _, keys) = await _ctx.RegisterAsync("metauser");
        var fingerprint = Fingerprint.Compute(user.SigningPublicKey);
        var payload = DeviceSyncCrypto.EncryptText(keys.Value, user.Username, "{\"contacts\":{}}");
        Assert.StartsWith("SCSYNC1:", payload);

        var hub = new FakeHubContext();

        // GET отсутствующей записи → 204.
        var getController = NewContactMetaController(user, hub);
        Assert.IsType<NoContentResult>(await getController.Get(CancellationToken.None));
        Assert.Equal("no-store", getController.Response.Headers["Cache-Control"].ToString());

        // PUT без отпечатка и с неверным отпечатком → Forbid.
        var noFp = NewContactMetaController(user, hub);
        Assert.IsType<ForbidResult>(await noFp.Put(
            new ContactMetaPutRequest { Payload = payload }, CancellationToken.None));

        var wrongFp = NewContactMetaController(user, hub, "0000");
        Assert.IsType<ForbidResult>(await wrongFp.Put(
            new ContactMetaPutRequest { Payload = payload }, CancellationToken.None));
        Assert.Null(await _ctx.Sync.GetContactMetaAsync(user.Id));

        // Плохой префикс и пустой payload → BadRequest.
        var valid = NewContactMetaController(user, hub, fingerprint);
        Assert.IsType<BadRequestObjectResult>(await valid.Put(
            new ContactMetaPutRequest { Payload = "OTHER1:AAAA" }, CancellationToken.None));
        Assert.IsType<BadRequestObjectResult>(await valid.Put(
            new ContactMetaPutRequest { Payload = string.Empty }, CancellationToken.None));
        Assert.Null(await _ctx.Sync.GetContactMetaAsync(user.Id));

        // Превышение 262_144 символов → BadRequest.
        var tooLong = "SCSYNC1:" + new string('A', ContactMetaController.MaxPayloadChars);
        Assert.True(tooLong.Length > ContactMetaController.MaxPayloadChars);
        Assert.IsType<BadRequestObjectResult>(await valid.Put(
            new ContactMetaPutRequest { Payload = tooLong }, CancellationToken.None));
        Assert.Null(await _ctx.Sync.GetContactMetaAsync(user.Id));

        // Валидный PUT (ровно максимальный размер тоже принимается).
        var maxPayload = "SCSYNC1:" + new string('B', ContactMetaController.MaxPayloadChars - 8);
        Assert.Equal(ContactMetaController.MaxPayloadChars, maxPayload.Length);
        var putResult = await NewContactMetaController(user, hub, fingerprint).Put(
            new ContactMetaPutRequest { Payload = maxPayload }, CancellationToken.None);
        var saved = Assert.IsType<ContactMetaRecord>(
            Assert.IsType<OkObjectResult>(putResult).Value);
        Assert.Equal(maxPayload, saved.Payload);
        Assert.True(saved.UpdatedAtUnixMs > 0);
        Assert.Contains(hub.Calls, c => c.UserId == user.Id && c.Method == "SyncAvailable");

        // GET возвращает сохранённое.
        var getAfterPut = NewContactMetaController(user, hub);
        var fetched = Assert.IsType<ContactMetaRecord>(
            Assert.IsType<OkObjectResult>(await getAfterPut.Get(CancellationToken.None)).Value);
        Assert.Equal(maxPayload, fetched.Payload);
        Assert.Equal(saved.UpdatedAtUnixMs, fetched.UpdatedAtUnixMs);
        Assert.Equal("no-store", getAfterPut.Response.Headers["Cache-Control"].ToString());

        // Повторный PUT обновляет запись (upsert), а не плодит строки.
        var update = Assert.IsType<ContactMetaRecord>(
            Assert.IsType<OkObjectResult>(await NewContactMetaController(user, hub, fingerprint).Put(
                new ContactMetaPutRequest { Payload = payload }, CancellationToken.None)).Value);
        Assert.Equal(payload, update.Payload);
        Assert.Equal(payload, (await _ctx.Sync.GetContactMetaAsync(user.Id))!.Payload);

        // DELETE → 204, затем GET → 204.
        var deleteController = NewContactMetaController(user, hub);
        Assert.IsType<NoContentResult>(await deleteController.Delete(CancellationToken.None));
        Assert.IsType<NoContentResult>(
            await NewContactMetaController(user, hub).Get(CancellationToken.None));
        Assert.Null(await _ctx.Sync.GetContactMetaAsync(user.Id));
    }

    [Fact]
    public async Task ContactMeta_Unauthenticated_ReturnsUnauthorized()
    {
        var controller = new ContactMetaController(_ctx.Sync, _ctx.Chats)
        {
            ControllerContext = TestServerContext.NewControllerContext(null)
        };
        Assert.IsType<UnauthorizedResult>(await controller.Get(CancellationToken.None));
        Assert.IsType<UnauthorizedResult>(await controller.Put(
            new ContactMetaPutRequest { Payload = "SCSYNC1:AAAA" }, CancellationToken.None));
        Assert.IsType<UnauthorizedResult>(await controller.Delete(CancellationToken.None));
    }

    // ============================================================
    // HistoryController: автоматический архив sync
    // ============================================================

    [Fact]
    public async Task HistorySync_InfoGetPutDelete_ValidatesFingerprintAndNotifies()
    {
        var (user, _, _, _) = await _ctx.RegisterAsync("historyuser");
        var fingerprint = Fingerprint.Compute(user.SigningPublicKey);
        var autoPath = Path.Combine(
            ServerDataPaths.ResolveDataDirectory(_ctx.Environment),
            "history",
            user.Id + ".auto.bin");
        var hub = new FakeHubContext();

        // Изначально файла нет.
        var info0 = Assert.IsType<DeviceSyncArchiveInfo>(
            Assert.IsType<OkObjectResult>(
                NewHistoryController(user, hub).SyncInfo()).Value);
        Assert.False(info0.Exists);
        Assert.Equal(0, info0.Size);
        Assert.Equal(0, info0.UpdatedAtUnixMs);
        Assert.IsType<NoContentResult>(NewHistoryController(user, hub).DownloadSync());

        var data = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };

        // Без/с неверным отпечатком → Forbid, файл не создаётся.
        Assert.IsType<ForbidResult>(await UploadSyncAsync(user, hub, data, headerValue: null));
        Assert.IsType<ForbidResult>(await UploadSyncAsync(user, hub, data, headerValue: "bad-fp"));
        Assert.False(File.Exists(autoPath));

        // Пустое тело → BadRequest.
        var emptyController = NewHistoryController(user, hub, ctx =>
        {
            ctx.Request.Headers["X-Identity-Fingerprint"] = fingerprint;
            ctx.Request.Body = new MemoryStream(Array.Empty<byte>());
        });
        Assert.IsType<BadRequestObjectResult>(await emptyController.UploadSync(CancellationToken.None));
        Assert.False(File.Exists(autoPath));

        // Валидный PUT.
        var putResult = await UploadSyncAsync(user, hub, data, headerValue: fingerprint);
        var info = Assert.IsType<DeviceSyncArchiveInfo>(
            Assert.IsType<OkObjectResult>(putResult).Value);
        Assert.True(info.Exists);
        Assert.Equal(data.Length, info.Size);
        Assert.True(info.UpdatedAtUnixMs > 0);
        Assert.True(File.Exists(autoPath));
        Assert.Equal(data, await File.ReadAllBytesAsync(autoPath));
        Assert.Contains(hub.Calls, c => c.UserId == user.Id && c.Method == "SyncAvailable");

        // Info и GET sync.
        var infoController = NewHistoryController(user, hub);
        var info1 = Assert.IsType<DeviceSyncArchiveInfo>(
            Assert.IsType<OkObjectResult>(infoController.SyncInfo()).Value);
        Assert.True(info1.Exists);
        Assert.Equal(data.Length, info1.Size);
        Assert.True(info1.UpdatedAtUnixMs > 0);
        Assert.Equal("no-store", infoController.Response.Headers["Cache-Control"].ToString());

        var getController = NewHistoryController(user, hub);
        var fileResult = Assert.IsType<PhysicalFileResult>(
            getController.DownloadSync());
        Assert.Equal(autoPath, fileResult.FileName);
        Assert.Equal("no-store", getController.Response.Headers["Cache-Control"].ToString());

        // Повторный PUT атомарно заменяет файл.
        var data2 = new byte[] { 9, 9, 9 };
        var put2 = Assert.IsType<DeviceSyncArchiveInfo>(
            Assert.IsType<OkObjectResult>(
                await UploadSyncAsync(user, hub, data2, headerValue: fingerprint)).Value);
        Assert.Equal(data2.Length, put2.Size);
        Assert.Equal(data2, await File.ReadAllBytesAsync(autoPath));

        // Обычный парольный бэкап {userId}.bin не затронут.
        var binPath = Path.Combine(
            ServerDataPaths.ResolveDataDirectory(_ctx.Environment),
            "history",
            user.Id + ".bin");
        Assert.False(File.Exists(binPath));

        // DELETE sync → 204; info показывает отсутствие; GET → 204.
        Assert.IsType<NoContentResult>(NewHistoryController(user, hub).DeleteSync());
        Assert.False(File.Exists(autoPath));
        var infoDeleted = Assert.IsType<DeviceSyncArchiveInfo>(
            Assert.IsType<OkObjectResult>(
                NewHistoryController(user, hub).SyncInfo()).Value);
        Assert.False(infoDeleted.Exists);
        Assert.IsType<NoContentResult>(NewHistoryController(user, hub).DownloadSync());
        Assert.IsType<NoContentResult>(NewHistoryController(user, hub).DeleteSync());

        // Анонимный доступ → Unauthorized.
        var anonymous = new HistoryController(_ctx.Environment, _ctx.Chats)
        {
            ControllerContext = TestServerContext.NewControllerContext(null)
        };
        Assert.IsType<UnauthorizedResult>(anonymous.SyncInfo());
        Assert.IsType<UnauthorizedResult>(anonymous.DownloadSync());
        Assert.IsType<UnauthorizedResult>(anonymous.DeleteSync());
    }

    [Fact]
    public async Task HistorySync_RejectsArchiveLargerThan32Mb()
    {
        var (user, _, _, _) = await _ctx.RegisterAsync("historybig");
        var fingerprint = Fingerprint.Compute(user.SigningPublicKey);
        var autoPath = Path.Combine(
            ServerDataPaths.ResolveDataDirectory(_ctx.Environment),
            "history",
            user.Id + ".auto.bin");
        Assert.Equal(32L * 1024 * 1024, HistoryController.MaxArchiveBytes);

        var controller = NewHistoryController(user, null, ctx =>
        {
            ctx.Request.Headers["X-Identity-Fingerprint"] = fingerprint;
            ctx.Request.Body = new RepeatedByteStream(HistoryController.MaxArchiveBytes + 1);
        });

        var result = await controller.UploadSync(CancellationToken.None);
        var status = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status413PayloadTooLarge, status.StatusCode);
        Assert.False(File.Exists(autoPath));

        // Временные файлы не остались.
        var dir = Path.GetDirectoryName(autoPath)!;
        if (Directory.Exists(dir))
        {
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
        }
    }

    // ============================================================
    // DeviceSyncValidator (валидация selfCopy для ChatHub/TCP)
    // ============================================================

    [Fact]
    public async Task SelfCopyValidator_AcceptsValidAndRejectsWrongIdSenderRecipientSignatureOversize()
    {
        var (alice, _, _, aliceKeys) = await _ctx.RegisterAsync("valalice");
        var (bob, _, _, bobKeys) = await _ctx.RegisterAsync("valbob");
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        const string id = "msg-1";

        EncryptedEnvelope BuildOuter(string messageId = id)
        {
            using var signing = aliceKeys.Value.CreateSigningKey();
            return MessageCrypto.EncryptPayload(
                messageId, alice.Id, alice.Username, bob.Id, bob.Username, now,
                new MessagePayload { Text = "hello" },
                bobKeys.Value.EncryptionPublicKey, signing);
        }

        EncryptedEnvelope BuildSelfCopy(
            string messageId = id,
            string text = "hello",
            UserRecord? sender = null,
            IdentityKeys? senderKeys = null,
            string? recipientId = null,
            string? recipientUsername = null)
        {
            var actualSender = sender ?? alice;
            var actualKeys = senderKeys ?? aliceKeys.Value;
            var recipient = recipientId ?? actualSender.Id;
            var recipientName = recipientUsername ?? actualSender.Username;
            var recipientEncryptionKey = recipient == bob.Id
                ? bobKeys.Value.EncryptionPublicKey
                : actualKeys.EncryptionPublicKey;
            using var signing = actualKeys.CreateSigningKey();
            return MessageCrypto.EncryptPayload(
                messageId,
                actualSender.Id,
                actualSender.Username,
                recipient,
                recipientName,
                now,
                new MessagePayload
                {
                    Text = text,
                    SyncPeerUserId = bob.Id,
                    SyncPeerUsername = bob.Username
                },
                recipientEncryptionKey,
                signing);
        }

        // Валидная самокопия.
        var outer = BuildOuter();
        var selfCopy = BuildSelfCopy();
        var valid = DeviceSyncValidator.ValidateSelfCopy(outer, selfCopy, alice);
        Assert.True(valid.IsValid);
        Assert.Null(valid.Error);
        Assert.NotNull(valid.SerializedPayload);
        Assert.Equal(ChatJson.Serialize(selfCopy), valid.SerializedPayload);
        Assert.True(valid.SerializedPayload!.Length <= DeviceSyncValidator.MaxEnvelopeBytes);

        // Null.
        Assert.False(DeviceSyncValidator.ValidateSelfCopy(outer, null, alice).IsValid);

        // Неверный Id.
        var wrongId = DeviceSyncValidator.ValidateSelfCopy(BuildOuter(), BuildSelfCopy("msg-2"), alice);
        Assert.False(wrongId.IsValid);
        Assert.NotNull(wrongId.Error);

        // Неверный отправитель (подписан Бобом, ожидаем Алису).
        var wrongSender = DeviceSyncValidator.ValidateSelfCopy(
            outer, BuildSelfCopy(sender: bob, senderKeys: bobKeys.Value), alice);
        Assert.False(wrongSender.IsValid);
        Assert.NotNull(wrongSender.Error);

        // Неверное имя отправителя.
        var wrongSenderName = BuildSelfCopy();
        wrongSenderName.SenderUsername = bob.Username;
        Assert.False(DeviceSyncValidator.ValidateSelfCopy(outer, wrongSenderName, alice).IsValid);

        // Неверный получатель (внешний конверт на Боба вместо себя).
        var wrongRecipient = DeviceSyncValidator.ValidateSelfCopy(
            outer,
            BuildSelfCopy(recipientId: bob.Id, recipientUsername: bob.Username),
            alice);
        Assert.False(wrongRecipient.IsValid);
        Assert.NotNull(wrongRecipient.Error);

        // Неверное имя получателя.
        var wrongRecipientName = BuildSelfCopy(recipientUsername: bob.Username);
        Assert.False(DeviceSyncValidator.ValidateSelfCopy(outer, wrongRecipientName, alice).IsValid);

        // Неверная подпись.
        var badSignature = BuildSelfCopy();
        badSignature.Signature = Convert.ToBase64String(new byte[64]);
        var signatureResult = DeviceSyncValidator.ValidateSelfCopy(outer, badSignature, alice);
        Assert.False(signatureResult.IsValid);
        Assert.NotNull(signatureResult.Error);

        // Слишком большой сериализованный конверт (> 100_000 символов).
        var oversizeSelfCopy = BuildSelfCopy(text: new string('x', 90_000));
        Assert.True(ChatJson.Serialize(oversizeSelfCopy).Length > DeviceSyncValidator.MaxEnvelopeBytes);
        Assert.True(MessageCrypto.VerifyEnvelope(oversizeSelfCopy, alice.SigningPublicKey));
        var oversize = DeviceSyncValidator.ValidateSelfCopy(outer, oversizeSelfCopy, alice);
        Assert.False(oversize.IsValid);
        Assert.NotNull(oversize.Error);
    }

    // ============================================================
    // TCP wire: необязательное поле selfCopy
    // ============================================================

    [Fact]
    public void TcpFrame_SelfCopy_OptionalJsonObject_AndSyncAvailableFrame()
    {
        var envelope = SampleEnvelope("msg-1");
        var selfCopy = SampleEnvelope("msg-1");

        var frame = new TcpFrame
        {
            Type = "send",
            Envelope = envelope,
            SelfCopy = selfCopy
        };

        var json = Encoding.UTF8.GetString(TcpSession.Serialize(frame));
        using (var doc = JsonDocument.Parse(json))
        {
            var root = doc.RootElement;
            Assert.Equal("send", root.GetProperty("type").GetString());
            Assert.True(root.TryGetProperty("selfCopy", out var selfElement));
            Assert.Equal(JsonValueKind.Object, selfElement.ValueKind);
            Assert.Equal("msg-1", selfElement.GetProperty("id").GetString());
            Assert.Equal("sender-id", selfElement.GetProperty("senderId").GetString());
            Assert.Equal("cipher", selfElement.GetProperty("ciphertext").GetString());
        }

        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true
        };
        var roundTrip = JsonSerializer.Deserialize<TcpFrame>(json, options);
        Assert.NotNull(roundTrip);
        Assert.NotNull(roundTrip!.SelfCopy);
        Assert.Equal("msg-1", roundTrip.SelfCopy!.Id);
        Assert.Equal("cipher", roundTrip.SelfCopy.Ciphertext);
        Assert.Equal("sig", roundTrip.SelfCopy.Signature);

        // Старый кадр без selfCopy: поле не пишется, читается с SelfCopy == null.
        var oldJson = Encoding.UTF8.GetString(TcpSession.Serialize(new TcpFrame
        {
            Type = "send",
            Envelope = envelope
        }));
        Assert.DoesNotContain("\"selfCopy\"", oldJson);
        var oldFrame = JsonSerializer.Deserialize<TcpFrame>(oldJson, options);
        Assert.NotNull(oldFrame);
        Assert.Null(oldFrame!.SelfCopy);
        Assert.Equal("msg-1", oldFrame.Envelope!.Id);

        // Кадр уведомления синхронизации.
        var notifyJson = Encoding.UTF8.GetString(
            TcpSession.Serialize(new TcpFrame { Type = TcpSessionRegistry.SyncAvailableFrameType }));
        using var notifyDoc = JsonDocument.Parse(notifyJson);
        Assert.Equal("syncAvailable", notifyDoc.RootElement.GetProperty("type").GetString());
    }

    // ============================================================
    // Helpers
    // ============================================================

    private static EncryptedEnvelope SampleEnvelope(string id) => new()
    {
        Id = id,
        SenderId = "sender-id",
        SenderUsername = "sender",
        RecipientId = "recipient-id",
        RecipientUsername = "recipient",
        SentAtUnixMs = 1_700_000_000_000,
        SenderEphemeralPublicKey = "eph",
        Nonce = "nonce",
        Ciphertext = "cipher",
        Tag = "tag",
        Signature = "sig"
    };

    private SyncController NewSyncController(UserRecord user) =>
        new(_ctx.Sync)
        {
            ControllerContext = TestServerContext.NewControllerContext(
                TestServerContext.UserClaims(user, null))
        };

    private ContactMetaController NewContactMetaController(
        UserRecord user,
        IHubContext<ChatHub>? hub = null,
        string? fingerprint = null)
    {
        var controller = new ContactMetaController(_ctx.Sync, _ctx.Chats, hub)
        {
            ControllerContext = TestServerContext.NewControllerContext(
                TestServerContext.UserClaims(user, null),
                ctx =>
                {
                    if (fingerprint is not null)
                    {
                        ctx.Request.Headers["X-Identity-Fingerprint"] = fingerprint;
                    }
                })
        };
        return controller;
    }

    private HistoryController NewHistoryController(
        UserRecord user,
        IHubContext<ChatHub>? hub = null,
        Action<HttpContext>? configure = null) =>
        new(_ctx.Environment, _ctx.Chats, hub)
        {
            ControllerContext = TestServerContext.NewControllerContext(
                TestServerContext.UserClaims(user, null), configure)
        };

    private async Task<IActionResult> UploadSyncAsync(
        UserRecord user,
        IHubContext<ChatHub>? hub,
        byte[] body,
        string? headerValue)
    {
        var controller = NewHistoryController(user, hub, ctx =>
        {
            if (headerValue is not null)
            {
                ctx.Request.Headers["X-Identity-Fingerprint"] = headerValue;
            }
            ctx.Request.Body = new MemoryStream(body);
        });
        return await controller.UploadSync(CancellationToken.None);
    }

    /// <summary>Поток заданной длины без выделения памяти (для проверки лимита 32 МБ).</summary>
    private sealed class RepeatedByteStream : Stream
    {
        private readonly long _length;
        private long _position;

        public RepeatedByteStream(long length) => _length = length;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _length;
        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var remaining = _length - _position;
            if (remaining <= 0) return 0;
            var n = (int)Math.Min(count, remaining);
            Array.Fill(buffer, (byte)0x5A, offset, n);
            _position += n;
            return n;
        }

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            var remaining = _length - _position;
            if (remaining <= 0) return ValueTask.FromResult(0);
            var n = (int)Math.Min(buffer.Length, remaining);
            buffer.Span[..n].Fill(0x5A);
            _position += n;
            return ValueTask.FromResult(n);
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    // ============================================================
    // Fake IHubContext<ChatHub>
    // ============================================================

    private sealed class FakeHubContext : IHubContext<ChatHub>
    {
        public List<(string UserId, string Method, object?[] Args)> Calls { get; } = new();
        public IHubClients Clients => new FakeHubClients(this);
        public IGroupManager Groups => new FakeGroupManager();
    }

    private sealed class FakeHubClients : IHubClients
    {
        private readonly FakeHubContext _owner;

        public FakeHubClients(FakeHubContext owner) => _owner = owner;

        public IClientProxy All => new RecordingProxy(_owner, string.Empty);
        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => All;
        public IClientProxy Client(string connectionId) => All;
        public IClientProxy Clients(IReadOnlyList<string> connectionIds) => All;
        public IClientProxy Group(string groupName) => All;
        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => All;
        public IClientProxy Groups(IReadOnlyList<string> groupNames) => All;
        public IClientProxy User(string userId) => new RecordingProxy(_owner, userId);
        public IClientProxy Users(IReadOnlyList<string> userIds) => All;
    }

    private sealed class RecordingProxy : IClientProxy
    {
        private readonly FakeHubContext _owner;
        private readonly string _userId;

        public RecordingProxy(FakeHubContext owner, string userId)
        {
            _owner = owner;
            _userId = userId;
        }

        public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
        {
            _owner.Calls.Add((_userId, method, args));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeGroupManager : IGroupManager
    {
        public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
