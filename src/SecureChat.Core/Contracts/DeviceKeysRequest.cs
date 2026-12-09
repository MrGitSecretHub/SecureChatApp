namespace SecureChat.Core.Contracts;

/// <summary>Смена ключей устройства при входе с нового устройства.</summary>
public sealed class DeviceKeysRequest
{
    public string EncryptionPublicKey { get; set; } = string.Empty;
    public string SigningPublicKey { get; set; } = string.Empty;
}
