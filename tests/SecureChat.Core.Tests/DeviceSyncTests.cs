using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SecureChat.Core.Contracts;
using SecureChat.Core.Crypto;
using SecureChat.Core.Serialization;

namespace SecureChat.Core.Tests;

public sealed class DeviceSyncTests
{
    [Fact]
    public void Encrypt_Decrypt_RoundTrips_Bytes_And_Text()
    {
        var identity = IdentityKeys.Create();
        var plaintext = Encoding.UTF8.GetBytes("{\"text\":\"Привет, устройства! 🔐\",\"n\":42}");
        var payload = DeviceSyncCrypto.Encrypt(identity, "Alice", plaintext);

        Assert.StartsWith("SCSYNC1:", payload);
        Assert.DoesNotContain("Привет", payload);

        var decrypted = DeviceSyncCrypto.Decrypt(identity, "alice", payload);
        Assert.Equal(plaintext, decrypted);
        Assert.Equal(plaintext, DeviceSyncCrypto.Decrypt(identity, " ALICE ", payload));

        const string text = "История чата: строка 1\nстрока 2";
        var textPayload = DeviceSyncCrypto.EncryptText(identity, "alice", text);
        Assert.Equal(text, DeviceSyncCrypto.DecryptText(identity, "Alice", textPayload));
    }

    [Fact]
    public void Encrypt_Uses_Random_Nonce_For_Same_Input()
    {
        var identity = IdentityKeys.Create();
        var first = DeviceSyncCrypto.EncryptText(identity, "alice", "same");
        var second = DeviceSyncCrypto.EncryptText(identity, "alice", "same");

        Assert.NotEqual(first, second);
        Assert.Equal("same", DeviceSyncCrypto.DecryptText(identity, "alice", first));
        Assert.Equal("same", DeviceSyncCrypto.DecryptText(identity, "alice", second));
    }

    [Fact]
    public void Decrypt_With_Wrong_Username_Or_Wrong_Identity_Throws()
    {
        var alice = IdentityKeys.Create();
        var bob = IdentityKeys.Create();
        var payload = DeviceSyncCrypto.EncryptText(alice, "alice", "secret archive");

        Assert.ThrowsAny<CryptographicException>(() =>
            DeviceSyncCrypto.DecryptText(alice, "bob", payload));
        Assert.ThrowsAny<CryptographicException>(() =>
            DeviceSyncCrypto.DecryptText(bob, "alice", payload));
    }

    [Fact]
    public void Decrypt_Rejects_Tampering_And_Invalid_Format()
    {
        var identity = IdentityKeys.Create();
        var payload = DeviceSyncCrypto.EncryptText(identity, "alice", "payload");

        Assert.Throws<CryptographicException>(() =>
            DeviceSyncCrypto.DecryptText(identity, "alice", "plain-text"));

        // Меняем один символ в base64-части (метка/шифротекст).
        var prefixLength = "SCSYNC1:".Length;
        var raw = Convert.FromBase64String(payload[prefixLength..]);
        raw[^1] ^= 0x01;
        var tampered = "SCSYNC1:" + Convert.ToBase64String(raw);
        Assert.ThrowsAny<CryptographicException>(() =>
            DeviceSyncCrypto.DecryptText(identity, "alice", tampered));

        // Обрезанный payload.
        Assert.ThrowsAny<Exception>(() =>
            DeviceSyncCrypto.DecryptText(identity, "alice", "SCSYNC1:AAAA"));

        // Испорченный nonce/tag: слишком короткие данные.
        Assert.ThrowsAny<CryptographicException>(() =>
            DeviceSyncCrypto.DecryptText(
                identity,
                "alice",
                "SCSYNC1:" + Convert.ToBase64String(new byte[10])));
    }

    [Fact]
    public void Contracts_Have_Expected_Defaults()
    {
        var evt = new SyncEventDto();
        Assert.Equal(0, evt.Seq);
        Assert.Equal(string.Empty, evt.EventId);
        Assert.Equal(string.Empty, evt.Kind);
        Assert.Equal(string.Empty, evt.Payload);
        Assert.Equal(0, evt.CreatedAtUnixMs);

        var response = new SyncEventsResponse();
        Assert.NotNull(response.Events);
        Assert.Empty(response.Events);
        Assert.Equal(0, response.LatestSeq);
        Assert.False(response.HasMore);

        var entry = new ContactMetaEntryDto();
        Assert.Equal(string.Empty, entry.Alias);
        Assert.Equal(string.Empty, entry.Note);
        Assert.False(entry.IsFavorite);
        Assert.Equal(0, entry.UpdatedAtUnixMs);

        var meta = new ContactMetaSyncPayload();
        Assert.Equal(1, meta.Version);
        Assert.NotNull(meta.Contacts);
        Assert.Empty(meta.Contacts);
        Assert.Equal(0, meta.UpdatedAtUnixMs);
        meta.Contacts["MixedCase"] = entry;
        Assert.True(meta.Contacts.ContainsKey("mixedcase"));

        var archiveInfo = new DeviceSyncArchiveInfo();
        Assert.False(archiveInfo.Exists);
        Assert.Equal(0, archiveInfo.Size);
        Assert.Equal(0, archiveInfo.UpdatedAtUnixMs);

        var record = new ContactMetaRecord();
        Assert.Equal(string.Empty, record.Payload);
        Assert.Equal(0, record.UpdatedAtUnixMs);

        Assert.Equal(SyncEventKinds.Incoming, "incoming");
        Assert.Equal(SyncEventKinds.Outgoing, "outgoing");
    }

    [Fact]
    public void Contracts_RoundTrip_With_CamelCase_Json()
    {
        var response = new SyncEventsResponse
        {
            LatestSeq = 7,
            HasMore = true,
            Events =
            {
                new SyncEventDto
                {
                    Seq = 7,
                    EventId = "evt-1",
                    Kind = SyncEventKinds.Outgoing,
                    Payload = "{\"id\":\"m1\"}",
                    CreatedAtUnixMs = 123456789
                }
            }
        };

        var json = JsonSerializer.Serialize(
            response, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Contains("\"latestSeq\":7", json);
        Assert.Contains("\"hasMore\":true", json);
        Assert.Contains("\"eventId\":\"evt-1\"", json);
        Assert.Contains("\"createdAtUnixMs\":123456789", json);

        var back = JsonSerializer.Deserialize<SyncEventsResponse>(
            json, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(back);
        Assert.Equal(7, back!.LatestSeq);
        Assert.True(back.HasMore);
        Assert.Single(back.Events);
        Assert.Equal("evt-1", back.Events[0].EventId);
        Assert.Equal(SyncEventKinds.Outgoing, back.Events[0].Kind);

        var meta = new ContactMetaSyncPayload
        {
            UpdatedAtUnixMs = 555,
            Contacts =
            {
                ["Bob"] = new ContactMetaEntryDto
                {
                    Alias = "Боб",
                    Note = "заметка",
                    IsFavorite = true,
                    UpdatedAtUnixMs = 555
                }
            }
        };
        var metaJson = ChatJson.Serialize(meta);
        Assert.Contains("\"contacts\":", metaJson);
        Assert.Contains("\"updatedAtUnixMs\":555", metaJson);

        var metaBack = ChatJson.Deserialize<ContactMetaSyncPayload>(metaJson);
        Assert.Equal(1, metaBack.Version);
        Assert.Equal(555, metaBack.UpdatedAtUnixMs);
        Assert.True(metaBack.Contacts.ContainsKey("Bob"));
        var bob = metaBack.Contacts["Bob"];
        Assert.Equal("Боб", bob.Alias);
        Assert.Equal("заметка", bob.Note);
        Assert.True(bob.IsFavorite);
        Assert.Equal(555, bob.UpdatedAtUnixMs);
    }

    [Fact]
    public void MessagePayload_SyncPeer_Fields_Default_Null_And_RoundTrip()
    {
        var plain = new MessagePayload { Text = "hi" };
        Assert.Null(plain.SyncPeerUsername);
        Assert.Null(plain.SyncPeerUserId);

        var selfCopy = new MessagePayload
        {
            Text = "hi",
            Kind = MessageKinds.Text,
            SyncPeerUsername = "bob",
            SyncPeerUserId = "user-bob"
        };
        var json = ChatJson.Serialize(selfCopy);
        Assert.Contains("\"syncPeerUsername\":\"bob\"", json);
        Assert.Contains("\"syncPeerUserId\":\"user-bob\"", json);

        var restored = ChatJson.Deserialize<MessagePayload>(json);
        Assert.Equal("bob", restored.SyncPeerUsername);
        Assert.Equal("user-bob", restored.SyncPeerUserId);
        Assert.Equal("hi", restored.Text);
    }

    [Fact]
    public void DeviceSyncCrypto_Works_With_SelfCopy_Envelope()
    {
        // Проверяем сценарий self-copy: конверт зашифрован самому себе тем же
        // ключом идентичности, а внутри — метка реального собеседника.
        var identity = IdentityKeys.Create();
        const string peerUsername = "bob";
        const string peerUserId = "u-bob";
        const string selfId = "u-alice";
        const string selfUsername = "alice";

        using var signingKey = identity.CreateSigningKey();
        var payload = new MessagePayload
        {
            Text = "secret",
            Kind = MessageKinds.Text,
            SyncPeerUsername = peerUsername,
            SyncPeerUserId = peerUserId
        };
        var envelope = MessageCrypto.EncryptPayload(
            "msg-1",
            selfId,
            selfUsername,
            selfId,
            selfUsername,
            123456,
            payload,
            identity.EncryptionPublicKey,
            signingKey);

        var envelopeJson = ChatJson.Serialize(envelope);
        var restoredEnvelope = ChatJson.Deserialize<EncryptedEnvelope>(envelopeJson);
        var restoredPayload = MessageCrypto.DecryptPayload(
            restoredEnvelope,
            identity.EncryptionPrivateKey,
            identity.SigningPublicKey);

        Assert.Equal("secret", restoredPayload.Text);
        Assert.Equal(peerUsername, restoredPayload.SyncPeerUsername);
        Assert.Equal(peerUserId, restoredPayload.SyncPeerUserId);
        Assert.Equal("msg-1", restoredEnvelope.Id);
        Assert.Equal(selfId, restoredEnvelope.SenderId);
        Assert.Equal(selfId, restoredEnvelope.RecipientId);
    }
}
