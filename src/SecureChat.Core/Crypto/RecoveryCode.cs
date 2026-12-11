using System.Security.Cryptography;
using System.Text;

namespace SecureChat.Core.Crypto;

/// <summary>
/// Резервный код восстановления доступа. Генерируется один раз при регистрации
/// (или перевыпуске), показывается пользователю и хранится на сервере только
/// в виде хеша. Позволяет сбросить пароль без e-mail и SMTP.
/// </summary>
public static class RecoveryCode
{
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ"; // Crockford base32
    private const int Bytes = 16; // 128 бит энтропии

    /// <summary>Создаёт код вида XXXX-XXXX-XXXX-XXXX-XXXX-XXXX-XXXX (28 символов).</summary>
    public static string Generate()
    {
        var data = RandomNumberGenerator.GetBytes(Bytes); // 128 бит = 26 символов base32
        var builder = new StringBuilder(32);
        var buffer = 0;
        var bits = 0;

        foreach (var value in data)
        {
            buffer = (buffer << 8) | value;
            bits += 8;
            while (bits >= 5)
            {
                bits -= 5;
                builder.Append(Alphabet[(buffer >> bits) & 0x1F]);
            }
        }

        if (bits > 0)
        {
            builder.Append(Alphabet[(buffer << (5 - bits)) & 0x1F]);
        }

        // Группируем по 4 символа для удобного переписывания.
        var raw = builder.ToString();
        var grouped = new StringBuilder(raw.Length + raw.Length / 4);
        for (var index = 0; index < raw.Length; index += 4)
        {
            if (grouped.Length > 0) grouped.Append('-');
            grouped.Append(raw, index, Math.Min(4, raw.Length - index));
        }
        return grouped.ToString();
    }

    /// <summary>Приводит ввод к каноническому виду: без пробелов и дефисов, верхний регистр.</summary>
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;

        var builder = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (ch is '-' or ' ' or '\t' or '\r' or '\n') continue;
            var upper = char.ToUpperInvariant(ch);
            // Частые ошибки ручного ввода.
            upper = upper switch
            {
                'O' => '0',
                'I' => '1',
                'L' => '1',
                _ => upper
            };
            builder.Append(upper);
        }
        return builder.ToString();
    }
}
