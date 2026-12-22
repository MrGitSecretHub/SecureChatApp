using System.Security.Cryptography;
using SecureChat.Core.Contracts;
using SecureChat.Core.Crypto;

namespace SecureChat.Core.Tests;

public sealed class DevicePairingTests
{
    [Fact]
    public void Encrypt_Decrypt_RoundTrips_With_DeviceBundle()
    {
        var newDevice = DevicePairingCrypto.CreateEphemeralKey();
        var trusted = DevicePairingCrypto.CreateEphemeralKey();
        var pairingId = Guid.NewGuid().ToString("N");
        var identity = IdentityKeys.Create();
        var payload = new DevicePairingBundle
        {
            Username = "alice",
            UserId = Guid.NewGuid().ToString("N"),
            SessionId = Guid.NewGuid().ToString("N"),
            Token = "header.payload.signature",
            Identity = identity,
            IssuedAtUnixMs = 123456789
        };
        var json = System.Text.Json.JsonSerializer.Serialize(
            payload, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));

        var encrypted = DevicePairingCrypto.Encrypt(
            trusted.PrivateKey, newDevice.PublicKey, pairingId, json);
        var decrypted = DevicePairingCrypto.Decrypt(
            newDevice.PrivateKey, encrypted, pairingId);

        Assert.Equal(json, decrypted);
    }

    [Fact]
    public void Decrypt_Rejects_Tampering_And_Wrong_Pairing()
    {
        var newDevice = DevicePairingCrypto.CreateEphemeralKey();
        var trusted = DevicePairingCrypto.CreateEphemeralKey();
        const string pairingId = "0123456789abcdef0123456789abcdef";
        var encrypted = DevicePairingCrypto.Encrypt(
            trusted.PrivateKey, newDevice.PublicKey, pairingId, "{\"secret\":true}");

        Assert.ThrowsAny<CryptographicException>(() =>
            DevicePairingCrypto.Decrypt(newDevice.PrivateKey, new DevicePairingEncryptedBundle
            {
                EphemeralPublicKey = encrypted.EphemeralPublicKey,
                Nonce = encrypted.Nonce,
                Tag = encrypted.Tag,
                Ciphertext = encrypted.Ciphertext[..^4] + "AAAA"
            }, pairingId));

        Assert.ThrowsAny<CryptographicException>(() =>
            DevicePairingCrypto.Decrypt(newDevice.PrivateKey, encrypted, "another-pairing-id"));
    }

    [Fact]
    public void Sas_Is_Six_Digits_And_Matches_On_Both_Devices()
    {
        var newDevice = DevicePairingCrypto.CreateEphemeralKey();
        var trusted = DevicePairingCrypto.CreateEphemeralKey();
        const string pairingId = "abcdef0123456789abcdef0123456789";

        var onTrusted = DevicePairingCrypto.DeriveSas(
            trusted.PrivateKey, newDevice.PublicKey, pairingId);
        var onNew = DevicePairingCrypto.DeriveSas(
            newDevice.PrivateKey, trusted.PublicKey, pairingId);

        Assert.Equal(onTrusted, onNew);
        Assert.Matches("^[0-9]{6}$", onTrusted);
        Assert.NotEqual(
            onTrusted,
            DevicePairingCrypto.DeriveSas(trusted.PrivateKey, newDevice.PublicKey, "other"));
    }

    [Fact]
    public void QrPayload_Encodes_And_Decodes()
    {
        var key = DevicePairingCrypto.CreateEphemeralKey();
        var payload = new DevicePairingQrPayload
        {
            ServerUrl = "https://chat.example.org:5443",
            PairingId = Guid.NewGuid().ToString("N"),
            EphemeralPublicKey = key.PublicKey
        };

        var encoded = payload.Encode();
        Assert.StartsWith(DevicePairingQrPayload.Prefix, encoded);

        var decoded = DevicePairingQrPayload.TryDecode(encoded);
        Assert.NotNull(decoded);
        Assert.Equal(payload.ServerUrl, decoded!.ServerUrl);
        Assert.Equal(payload.PairingId, decoded.PairingId);
        Assert.Equal(payload.EphemeralPublicKey, decoded.EphemeralPublicKey);
    }

    [Theory]
    [InlineData("")]
    [InlineData("https://example.org")]
    [InlineData("securechat:pair:not-base64!")]
    [InlineData("securechat:pair:AAAA")]
    public void QrPayload_Rejects_Invalid_Input(string raw)
    {
        Assert.Null(DevicePairingQrPayload.TryDecode(raw));
    }

    [Fact]
    public void QrPayload_Rejects_UserInfo_And_Bad_Keys()
    {
        var key = DevicePairingCrypto.CreateEphemeralKey();
        var payload = new DevicePairingQrPayload
        {
            ServerUrl = "https://user@chat.example.org",
            PairingId = Guid.NewGuid().ToString("N"),
            EphemeralPublicKey = key.PublicKey
        };
        Assert.Null(DevicePairingQrPayload.TryDecode(payload.Encode()));

        payload.ServerUrl = "ftp://chat.example.org";
        Assert.Null(DevicePairingQrPayload.TryDecode(payload.Encode()));

        payload.ServerUrl = "https://chat.example.org";
        payload.EphemeralPublicKey = Convert.ToBase64String(new byte[91]);
        Assert.Null(DevicePairingQrPayload.TryDecode(payload.Encode()));
    }
}
