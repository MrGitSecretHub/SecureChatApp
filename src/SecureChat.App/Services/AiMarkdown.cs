using System.Text.RegularExpressions;

namespace SecureChat.App.Services;

/// <summary>
/// Минимальный разбор Markdown для ответов ИИ: **жирный**, списки и переносы.
/// Не тянет тяжёлые библиотеки и работает на MAUI Label.
/// </summary>
public static class AiMarkdown
{
    private static readonly Regex Bold = new(@"\*\*(.+?)\*\*", RegexOptions.Compiled);

    public static FormattedString ToFormatted(string text, Color normal, Color bold)
    {
        var result = new FormattedString();
        if (string.IsNullOrWhiteSpace(text)) return result;

        var lines = text.Replace("\r\n", "\n").Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            if (index > 0)
            {
                result.Spans.Add(new Span { Text = "\n", TextColor = normal });
            }

            var line = lines[index];
            var prefix = string.Empty;
            var trimmed = line.TrimStart();

            if (trimmed.StartsWith("- ", StringComparison.Ordinal) ||
                trimmed.StartsWith("* ", StringComparison.Ordinal))
            {
                prefix = "• ";
                trimmed = trimmed[2..];
            }
            else if (trimmed.StartsWith("• ", StringComparison.Ordinal))
            {
                prefix = "• ";
                trimmed = trimmed[2..];
            }

            if (Regex.IsMatch(trimmed, @"^\d+[\.\)]\s"))
            {
                var cut = trimmed.IndexOf(' ');
                prefix = cut >= 0 ? trimmed[..(cut + 1)] : trimmed + " ";
                trimmed = cut >= 0 ? trimmed[(cut + 1)..] : string.Empty;
            }

            if (!string.IsNullOrEmpty(prefix))
            {
                result.Spans.Add(new Span { Text = prefix, TextColor = normal });
            }

            var position = 0;
            foreach (Match match in Bold.Matches(trimmed))
            {
                if (match.Index > position)
                {
                    result.Spans.Add(new Span
                    {
                        Text = trimmed[position..match.Index],
                        TextColor = normal
                    });
                }

                result.Spans.Add(new Span
                {
                    Text = match.Groups[1].Value,
                    TextColor = bold,
                    FontAttributes = FontAttributes.Bold
                });
                position = match.Index + match.Length;
            }

            if (position < trimmed.Length)
            {
                result.Spans.Add(new Span
                {
                    Text = trimmed[position..],
                    TextColor = normal
                });
            }
        }

        return result;
    }
}
