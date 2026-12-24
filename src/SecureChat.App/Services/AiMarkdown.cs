using System.Text;
using System.Text.RegularExpressions;

namespace SecureChat.App.Services;

/// <summary>
/// Облегчённый рендеринг Markdown в MAUI FormattedString:
/// заголовки, списки, цитаты, таблицы, блоки кода, ссылки, **жирный**, *курсив*, `код`, ~~зачёркнутый~~.
/// </summary>
public static class AiMarkdown
{
    private static string MonoFont =>
        DeviceInfo.Platform == DevicePlatform.WinUI ? "Consolas" : "monospace";

    private static readonly Regex HeadingRegex = new(@"^(#{1,6})\s+(.*)$", RegexOptions.Compiled);
    private static readonly Regex OrderedListRegex = new(@"^(\d+)[\.)]\s+(.*)$", RegexOptions.Compiled);

    public static FormattedString ToFormatted(string text, Color normal, Color accent)
    {
        var result = new FormattedString();
        if (string.IsNullOrWhiteSpace(text)) return result;

        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var inCode = false;

        void AddNewLine()
        {
            if (result.Spans.Count > 0)
            {
                result.Spans.Add(new Span { Text = "\n", TextColor = normal });
            }
        }

        for (var index = 0; index < lines.Length; index++)
        {
            var rawLine = lines[index];
            var trimmedStart = rawLine.TrimStart();

            if (trimmedStart.StartsWith("```", StringComparison.Ordinal))
            {
                AddNewLine();
                inCode = !inCode;
                continue;
            }

            if (inCode)
            {
                AddNewLine();
                result.Spans.Add(new Span
                {
                    Text = rawLine.Length == 0 ? " " : rawLine,
                    TextColor = normal,
                    FontFamily = MonoFont,
                    FontSize = 13
                });
                continue;
            }

            var trimmed = rawLine.Trim();
            if (trimmed.Length == 0)
            {
                AddNewLine();
                continue;
            }

            // Горизонтальная линия
            if (Regex.IsMatch(trimmed, @"^([-*_])\1{2,}$"))
            {
                AddNewLine();
                result.Spans.Add(new Span { Text = "────────────", TextColor = accent, FontSize = 12 });
                continue;
            }

            // Заголовок
            var heading = HeadingRegex.Match(trimmed);
            if (heading.Success)
            {
                AddNewLine();
                var level = heading.Groups[1].Value.Length;
                var size = level switch { 1 => 20, 2 => 18, 3 => 16, _ => 15 };
                AppendInline(result, heading.Groups[2].Value.Trim(), normal, accent,
                    FontAttributes.Bold, size, TextDecorations.None);
                continue;
            }

            // Цитата
            if (trimmed.StartsWith(">", StringComparison.Ordinal))
            {
                var quote = trimmed.Length > 1 ? trimmed[1..].TrimStart() : string.Empty;
                AddNewLine();
                result.Spans.Add(new Span { Text = "│ ", TextColor = accent, FontAttributes = FontAttributes.Bold });
                AppendInline(result, quote, normal, accent, FontAttributes.Italic, 14, TextDecorations.None);
                continue;
            }

            // Таблица
            if (trimmed.StartsWith("|", StringComparison.Ordinal) && trimmed.EndsWith("|", StringComparison.Ordinal) &&
                trimmed.Count(ch => ch == '|') >= 2)
            {
                if (IsTableSeparator(trimmed))
                {
                    continue;
                }
                var cells = trimmed.Trim('|').Split('|').Select(cell => cell.Trim()).ToArray();
                var isHeader = index + 1 < lines.Length && IsTableSeparator(lines[index + 1].Trim());
                var row = string.Join(" │ ", cells);
                AddNewLine();
                AppendInline(result, row, normal, accent,
                    isHeader ? FontAttributes.Bold : FontAttributes.None, 13, TextDecorations.None, mono: true);
                continue;
            }

            // Списки
            var indent = rawLine.Length - rawLine.TrimStart().Length;
            var indentText = indent > 0 ? new string(' ', Math.Min(indent, 8)) : string.Empty;
            var task = Regex.Match(trimmedStart, @"^[-*+]\s+\[([ xX])\]\s+(.*)$");
            if (task.Success)
            {
                AddNewLine();
                result.Spans.Add(new Span
                {
                    Text = indentText + (task.Groups[1].Value.Trim().Length > 0 ? "☑ " : "☐ "),
                    TextColor = accent,
                    FontAttributes = FontAttributes.Bold
                });
                AppendInline(result, task.Groups[2].Value, normal, accent, FontAttributes.None, 15, TextDecorations.None);
                continue;
            }
            if (trimmedStart.StartsWith("- ", StringComparison.Ordinal) ||
                trimmedStart.StartsWith("* ", StringComparison.Ordinal) ||
                trimmedStart.StartsWith("+ ", StringComparison.Ordinal) ||
                trimmedStart.StartsWith("• ", StringComparison.Ordinal))
            {
                AddNewLine();
                result.Spans.Add(new Span { Text = indentText + "• ", TextColor = accent, FontAttributes = FontAttributes.Bold });
                AppendInline(result, trimmedStart[2..], normal, accent, FontAttributes.None, 15, TextDecorations.None);
                continue;
            }
            var ordered = OrderedListRegex.Match(trimmedStart);
            if (ordered.Success)
            {
                AddNewLine();
                result.Spans.Add(new Span
                {
                    Text = indentText + ordered.Groups[1].Value + ". ",
                    TextColor = accent,
                    FontAttributes = FontAttributes.Bold
                });
                AppendInline(result, ordered.Groups[2].Value, normal, accent, FontAttributes.None, 15, TextDecorations.None);
                continue;
            }

            // Обычная строка/абзац
            AddNewLine();
            AppendInline(result, rawLine.TrimEnd(), normal, accent, FontAttributes.None, 15, TextDecorations.None);
        }

        return result;
    }

    private static bool IsTableSeparator(string line)
    {
        if (line.Length == 0) return false;
        foreach (var ch in line)
        {
            if (ch != '|' && ch != '-' && ch != ':' && ch != ' ' && ch != '\t') return false;
        }
        return line.Contains('-');
    }

    private static void AppendInline(
        FormattedString output,
        string text,
        Color normal,
        Color accent,
        FontAttributes attributes,
        double fontSize,
        TextDecorations decorations,
        bool mono = false)
    {
        if (string.IsNullOrEmpty(text)) return;
        var plain = new StringBuilder();
        var index = 0;

        void Flush()
        {
            if (plain.Length == 0) return;
            output.Spans.Add(new Span
            {
                Text = plain.ToString(),
                TextColor = normal,
                FontAttributes = attributes,
                FontSize = fontSize,
                TextDecorations = decorations,
                FontFamily = mono ? MonoFont : null
            });
            plain.Clear();
        }

        while (index < text.Length)
        {
            var ch = text[index];

            // Экранирование
            if (ch == '\\' && index + 1 < text.Length)
            {
                plain.Append(text[index + 1]);
                index += 2;
                continue;
            }

            // Inline-код
            if (ch == '`')
            {
                var end = text.IndexOf('`', index + 1);
                if (end > index + 1)
                {
                    Flush();
                    output.Spans.Add(new Span
                    {
                        Text = text[(index + 1)..end],
                        TextColor = accent,
                        FontFamily = MonoFont,
                        FontSize = Math.Max(12, fontSize - 1),
                        FontAttributes = attributes,
                        TextDecorations = decorations
                    });
                    index = end + 1;
                    continue;
                }
            }

            // Ссылка / изображение: [текст](url) или ![alt](url)
            if (ch == '[' || (ch == '!' && index + 1 < text.Length && text[index + 1] == '['))
            {
                var start = ch == '!' ? index + 1 : index;
                var close = text.IndexOf(']', start + 1);
                if (close > start && close + 1 < text.Length && text[close + 1] == '(')
                {
                    var paren = text.IndexOf(')', close + 2);
                    if (paren > close + 1)
                    {
                        Flush();
                        var label = text[(start + 1)..close];
                        var linkUrl = text[(close + 2)..paren].Trim();
                        var linkSpan = new Span
                        {
                            Text = string.IsNullOrWhiteSpace(label) ? linkUrl : label,
                            TextColor = accent,
                            FontAttributes = attributes | FontAttributes.Bold,
                            FontSize = fontSize,
                            TextDecorations = decorations | TextDecorations.Underline
                        };
                        if (Uri.TryCreate(linkUrl, UriKind.Absolute, out var linkUri) &&
                            (linkUri.Scheme == Uri.UriSchemeHttp || linkUri.Scheme == Uri.UriSchemeHttps))
                        {
                            linkSpan.GestureRecognizers.Add(new TapGestureRecognizer
                            {
                                Command = new Command(async () =>
                                {
                                    try { await Launcher.Default.OpenAsync(linkUri); }
                                    catch { }
                                })
                            });
                        }
                        output.Spans.Add(linkSpan);
                        index = paren + 1;
                        continue;
                    }
                }
            }

            // **жирный** / __жирный__
            if ((ch == '*' || ch == '_') && index + 1 < text.Length && text[index + 1] == ch)
            {
                var marker = ch;
                var close = text.IndexOf(new string(marker, 2), index + 2, StringComparison.Ordinal);
                if (close > index + 2)
                {
                    Flush();
                    AppendInline(output, text[(index + 2)..close], normal, accent,
                        attributes | FontAttributes.Bold, fontSize, decorations, mono);
                    index = close + 2;
                    continue;
                }
            }

            // ~~зачёркнутый~~
            if (ch == '~' && index + 1 < text.Length && text[index + 1] == '~')
            {
                var close = text.IndexOf("~~", index + 2, StringComparison.Ordinal);
                if (close > index + 2)
                {
                    Flush();
                    AppendInline(output, text[(index + 2)..close], normal, accent,
                        attributes, fontSize, decorations | TextDecorations.Strikethrough, mono);
                    index = close + 2;
                    continue;
                }
            }

            // *курсив* / _курсив_
            if ((ch == '*' || ch == '_') && index + 1 < text.Length && !char.IsWhiteSpace(text[index + 1]))
            {
                var marker = ch;
                var close = text.IndexOf(marker, index + 1);
                if (close > index + 1 && !char.IsWhiteSpace(text[close - 1]))
                {
                    Flush();
                    AppendInline(output, text[(index + 1)..close], normal, accent,
                        attributes | FontAttributes.Italic, fontSize, decorations, mono);
                    index = close + 1;
                    continue;
                }
            }

            plain.Append(ch);
            index++;
        }
        Flush();
    }
}
