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
    private const string HideOnlineKey = "privacy.hideOnline";
    private const string HideReadKey = "privacy.hideRead";
    private const string TypingKey = "privacy.typing";
    private const string PreviewKey = "privacy.preview";
    private const string SoundsKey = "privacy.sounds";
    private const string RingtoneKey = "privacy.ringtone";
    private const string CallRingtoneKey = "privacy.callRingtone";
    private const string ContactsOnlyKey = "privacy.contactsOnly";
    private const string PasscodeSaltKey = "privacy.passcode.salt";
    private const string PasscodeHashKey = "privacy.passcode.hash";
    private const string PasscodeVersionKey = "privacy.passcode.version";
    private const string PasscodeVersionPin4 = "pin4";
    private const string AutoLockMinutesKey = "privacy.lock.timeout";
    public const int DefaultAutoLockMinutes = 1;
    public static readonly int[] AutoLockOptions = { 0, 1, 5, 15, -1 };

    public static async Task LoadAsync(AppSession session, SecretStore secrets)
    {
        var values = await secrets.GetManyAsync(new[]
        {
            HideOnlineKey,
            HideReadKey,
            TypingKey,
            PreviewKey,
            SoundsKey,
            RingtoneKey,
            CallRingtoneKey,
            ContactsOnlyKey,
            BlockedKey
        });

        session.HideOnlineStatus = ReadFlag(values, HideOnlineKey, false);
        session.HideReadReceipts = ReadFlag(values, HideReadKey, false);
        session.ShowTypingStatus = ReadFlag(values, TypingKey, true);
        session.ShowNotificationPreview = ReadFlag(values, PreviewKey, true);
        session.SoundsEnabled = ReadFlag(values, SoundsKey, true);
        session.RingtoneId = Ringtones.Normalize(Read(values, RingtoneKey));
        session.CallRingtoneId = CallRingtones.Normalize(Read(values, CallRingtoneKey));
        session.AcceptOnlyFromContacts = ReadFlag(values, ContactsOnlyKey, false);

        var blockedJson = Read(values, BlockedKey);
        session.BlockedUsernames = string.IsNullOrWhiteSpace(blockedJson)
            ? new List<string>()
            : JsonSerializer.Deserialize<List<string>>(blockedJson) ?? new List<string>();
    }

    public static async Task SaveAsync(AppSession session, SecretStore secrets)
    {
        var payload = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [HideOnlineKey] = WriteFlag(session.HideOnlineStatus),
            [HideReadKey] = WriteFlag(session.HideReadReceipts),
            [TypingKey] = WriteFlag(session.ShowTypingStatus),
            [PreviewKey] = WriteFlag(session.ShowNotificationPreview),
            [SoundsKey] = WriteFlag(session.SoundsEnabled),
            [RingtoneKey] = session.RingtoneId,
            [CallRingtoneKey] = CallRingtones.Normalize(session.CallRingtoneId),
            [ContactsOnlyKey] = WriteFlag(session.AcceptOnlyFromContacts),
            [BlockedKey] = JsonSerializer.Serialize(session.BlockedUsernames)
        };
        await secrets.SetManyAsync(payload);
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
        await secrets.SetManyAsync(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [PasscodeSaltKey] = salt,
            [PasscodeHashKey] = hash,
            [PasscodeVersionKey] = PasscodeVersionPin4
        });
    }

    public static async Task RemovePasscodeAsync(SecretStore secrets)
    {
        await secrets.RemoveManyAsync(new[]
        {
            PasscodeSaltKey,
            PasscodeHashKey,
            PasscodeVersionKey
        });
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
        var values = await secrets.GetManyAsync(new[] { PasscodeSaltKey, PasscodeHashKey });
        var salt = Read(values, PasscodeSaltKey);
        var hash = Read(values, PasscodeHashKey);
        if (salt is null || hash is null)
        {
            return false;
        }

        return await Task.Run(() => PasscodeHasher.Verify(passcode, salt, hash));
    }

    private static string? Read(IReadOnlyDictionary<string, string?> values, string key) =>
        values.TryGetValue(key, out var value) ? value : null;

    private static bool ReadFlag(
        IReadOnlyDictionary<string, string?> values,
        string key,
        bool fallback)
    {
        var value = Read(values, key);
        return value is null ? fallback : value == "1";
    }

    private static string WriteFlag(bool value) => value ? "1" : "0";
}
