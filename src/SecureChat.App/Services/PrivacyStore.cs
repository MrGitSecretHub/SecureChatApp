using System.Globalization;
using System.Text.Json;
using SecureChat.Core.Crypto;

namespace SecureChat.App.Services;

/// <summary>
/// Настройки конфиденциальности устройства. Хранятся в зашифрованном SecretStore
/// и применяются при запуске, при отправке статусов и при приёме сообщений.
/// </summary>
public static class PrivacyStore
{
    private const string BlockedKey = "privacy.blocked";
    private const string PasscodeSaltKey = "privacy.passcode.salt";
    private const string PasscodeHashKey = "privacy.passcode.hash";
    private const string PasscodeVersionKey = "privacy.passcode.version";
    private const string PasscodeVersionPin4 = "pin4";
    private const string AutoLockMinutesKey = "privacy.lock.timeout";
    public const int DefaultAutoLockMinutes = 1;
    public static readonly int[] AutoLockOptions = { 0, 1, 5, 15, -1 };

    public static async Task LoadAsync(AppSession session, SecretStore secrets)
    {
        session.HideOnlineStatus = await ReadFlagAsync(secrets, "privacy.hideOnline", false);
        session.HideReadReceipts = await ReadFlagAsync(secrets, "privacy.hideRead", false);
        session.ShowTypingStatus = await ReadFlagAsync(secrets, "privacy.typing", true);
        session.ShowNotificationPreview = await ReadFlagAsync(secrets, "privacy.preview", true);
        session.SoundsEnabled = await ReadFlagAsync(secrets, "privacy.sounds", true);
        session.RingtoneId = Ringtones.Normalize(await secrets.GetAsync("privacy.ringtone"));
        session.CallRingtoneId = CallRingtones.Normalize(await secrets.GetAsync("privacy.callRingtone"));
        session.AcceptOnlyFromContacts = await ReadFlagAsync(secrets, "privacy.contactsOnly", false);

        var blockedJson = await secrets.GetAsync(BlockedKey);
        session.BlockedUsernames = string.IsNullOrWhiteSpace(blockedJson)
            ? new List<string>()
            : JsonSerializer.Deserialize<List<string>>(blockedJson) ?? new List<string>();
    }

    public static async Task SaveAsync(AppSession session, SecretStore secrets)
    {
        await WriteFlagAsync(secrets, "privacy.hideOnline", session.HideOnlineStatus);
        await WriteFlagAsync(secrets, "privacy.hideRead", session.HideReadReceipts);
        await WriteFlagAsync(secrets, "privacy.typing", session.ShowTypingStatus);
        await WriteFlagAsync(secrets, "privacy.preview", session.ShowNotificationPreview);
        await WriteFlagAsync(secrets, "privacy.sounds", session.SoundsEnabled);
        await secrets.SetAsync("privacy.ringtone", session.RingtoneId);
        await secrets.SetAsync("privacy.callRingtone", CallRingtones.Normalize(session.CallRingtoneId));
        await WriteFlagAsync(secrets, "privacy.contactsOnly", session.AcceptOnlyFromContacts);
        await secrets.SetAsync(BlockedKey, JsonSerializer.Serialize(session.BlockedUsernames));
    }

    public static async Task<bool> HasPasscodeAsync(SecretStore secrets) =>
        !string.IsNullOrEmpty(await secrets.GetAsync(PasscodeHashKey));

    /// <summary>Старый код произвольной длины (до перехода на 4-значный PIN).</summary>
    public static async Task<bool> IsLegacyPasscodeAsync(SecretStore secrets)
    {
        if (!await HasPasscodeAsync(secrets))
        {
            return false;
        }

        var version = await secrets.GetAsync(PasscodeVersionKey);
        return !string.Equals(version, PasscodeVersionPin4, StringComparison.Ordinal);
    }

    public static bool IsPinFormat(string? passcode) =>
        passcode is { Length: 4 } && passcode.All(char.IsAsciiDigit);

    /// <summary>Простые PIN-коды, которые легко подобрать (0000, 1234, 1212 и т.п.).</summary>
    public static bool IsWeakPin(string passcode)
    {
        if (!IsPinFormat(passcode))
        {
            return true;
        }

        var digits = passcode.Select(c => c - '0').ToArray();
        if (digits.Distinct().Count() == 1)
        {
            return true;
        }

        var ascending = true;
        var descending = true;
        for (var i = 1; i < digits.Length; i++)
        {
            if (digits[i] - digits[i - 1] != 1) ascending = false;
            if (digits[i] - digits[i - 1] != -1) descending = false;
        }

        if (ascending || descending)
        {
            return true;
        }

        // 1212, 2323 и т.п.
        return digits[0] == digits[2] && digits[1] == digits[3];
    }

    public static async Task SetPasscodeAsync(SecretStore secrets, string passcode)
    {
        if (!IsPinFormat(passcode))
        {
            throw new ArgumentException("PIN-код должен состоять из 4 цифр.", nameof(passcode));
        }

        var (salt, hash) = await Task.Run(() => PasscodeHasher.Create(passcode));
        await secrets.SetAsync(PasscodeSaltKey, salt);
        await secrets.SetAsync(PasscodeHashKey, hash);
        await secrets.SetAsync(PasscodeVersionKey, PasscodeVersionPin4);
    }

    public static async Task RemovePasscodeAsync(SecretStore secrets)
    {
        await secrets.RemoveAsync(PasscodeSaltKey);
        await secrets.RemoveAsync(PasscodeHashKey);
        await secrets.RemoveAsync(PasscodeVersionKey);
    }

    public static async Task<int> GetAutoLockMinutesAsync(SecretStore secrets)
    {
        var raw = await secrets.GetAsync(AutoLockMinutesKey);
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes) &&
               AutoLockOptions.Contains(minutes)
            ? minutes
            : DefaultAutoLockMinutes;
    }

    public static Task SetAutoLockMinutesAsync(SecretStore secrets, int minutes) =>
        secrets.SetAsync(
            AutoLockMinutesKey,
            AutoLockOptions.Contains(minutes)
                ? minutes.ToString(CultureInfo.InvariantCulture)
                : DefaultAutoLockMinutes.ToString(CultureInfo.InvariantCulture));

    public static async Task<bool> VerifyPasscodeAsync(SecretStore secrets, string passcode)
    {
        var salt = await secrets.GetAsync(PasscodeSaltKey);
        var hash = await secrets.GetAsync(PasscodeHashKey);
        if (salt is null || hash is null)
        {
            return false;
        }

        return await Task.Run(() => PasscodeHasher.Verify(passcode, salt, hash));
    }

    private static async Task<bool> ReadFlagAsync(SecretStore secrets, string key, bool fallback)
    {
        var value = await secrets.GetAsync(key);
        return value is null ? fallback : value == "1";
    }

    private static Task WriteFlagAsync(SecretStore secrets, string key, bool value) =>
        secrets.SetAsync(key, value ? "1" : "0");
}
