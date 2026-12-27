using SecureChat.App.Services;

namespace SecureChat.App.Pages;

/// <summary>Результат вложения в AI-чат: текст с маркировкой и опциональное медиа.</summary>
public sealed record AiAttachmentResult(string Text, AiChatAttachment? Attachment = null);

/// <summary>
/// Подготовка структурированного вложения для ИИ: код, статья, цитата,
/// текстовый файл, статья по ссылке, изображение или PDF.
/// </summary>
public sealed class AiAttachmentPage : ContentPage
{
    private static readonly string[] Kinds =
    {
        "code", "article", "quote", "file", "url", "image", "pdf"
    };

    private readonly WebSearchService _web = new();
    private readonly TaskCompletionSource<AiAttachmentResult?> _done = new();
    private readonly Picker _kind = new() { Title = Loc.T("ai_attach_kind", "Тип вложения") };
    private readonly Entry _meta = new() { Placeholder = "Язык / заголовок / автор / имя файла", IsVisible = false };
    private readonly Entry _source = new() { Placeholder = "Источник (URL, необязательно)", IsVisible = false };
    private readonly Editor _text = new()
    {
        Placeholder = Loc.T("ai_attach_text_hint", "Вставьте текст, код или цитату…"),
        AutoSize = EditorAutoSizeOption.TextChanges,
        MinimumHeightRequest = 170,
        MaximumHeightRequest = 360
    };
    private readonly Button _pickFile = new()
    {
        Text = Loc.T("ai_attach_pick_file", "📎 Выбрать файл"),
        IsVisible = false
    };
    private readonly Button _loadUrl = new()
    {
        Text = Loc.T("ai_attach_load_url", "🌐 Загрузить текст статьи"),
        IsVisible = false
    };
    private readonly Image _preview = new()
    {
        HeightRequest = 140,
        Aspect = Aspect.AspectFit,
        IsVisible = false
    };
    private readonly Label _status = new()
    {
        FontSize = 12,
        LineBreakMode = LineBreakMode.WordWrap,
        TextColor = (Color)Application.Current!.Resources["TextMuted"]
    };
    private readonly Button _insert = new()
    {
        Text = Loc.T("ai_attach_insert", "Вставить в запрос"),
        Style = (Style)Application.Current!.Resources["PrimaryButton"]
    };

    private byte[]? _pickedBytes;
    private string _pickedName = string.Empty;
    private string _pickedContentType = string.Empty;

    public AiAttachmentPage(string? initialKind = null)
    {
        Title = Loc.T("ai_attach_title", "Вложение для ИИ");

        var labels = new[]
        {
            Loc.T("ai_attach_code", "Код с языком"),
            Loc.T("ai_attach_article", "Статья"),
            Loc.T("ai_attach_quote", "Цитата"),
            Loc.T("ai_attach_text_file", "Текстовый файл"),
            Loc.T("ai_attach_url", "Ссылка на статью"),
            Loc.T("ai_attach_image", "Изображение"),
            Loc.T("ai_attach_pdf", "PDF"),
        };
        foreach (var label in labels) _kind.Items.Add(label);
        var index = initialKind is null ? -1 : Array.IndexOf(Kinds, initialKind);
        _kind.SelectedIndex = index < 0 ? 0 : index;
        _kind.SelectedIndexChanged += (_, _) => UpdateMode();

        _pickFile.Clicked += async (_, _) => await PickFileAsync();
        _loadUrl.Clicked += async (_, _) => await LoadUrlAsync();
        _insert.Clicked += async (_, _) => await InsertAsync();

        var cancel = new Button
        {
            Text = Loc.T("common_cancel", "Отмена"),
            Style = (Style)Application.Current!.Resources["SecondaryButton"]
        };
        cancel.Clicked += async (_, _) => await CancelAsync();

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Spacing = 10,
                Padding = 18,
                Children =
                {
                    new Label
                    {
                        Text = Loc.T("ai_attach_hint",
                            "Вложение будет добавлено в запрос и отправлено выбранному провайдеру ИИ. Не добавляйте пароли и приватные ключи."),
                        FontSize = 12,
                        LineBreakMode = LineBreakMode.WordWrap,
                        TextColor = (Color)Application.Current!.Resources["TextMuted"]
                    },
                    new Label { Text = Loc.T("ai_attach_kind", "Тип вложения") },
                    _kind,
                    _meta,
                    _source,
                    _pickFile,
                    _loadUrl,
                    _preview,
                    _text,
                    _status,
                    new HorizontalStackLayout
                    {
                        Spacing = 8,
                        Children = { _insert, cancel }
                    }
                }
            }
        };

        UpdateMode();
    }

    public Task<AiAttachmentResult?> WaitForResultAsync() => _done.Task;

    private string CurrentKind => _kind.SelectedIndex >= 0 && _kind.SelectedIndex < Kinds.Length
        ? Kinds[_kind.SelectedIndex]
        : "code";

    private void SetStatus(string text, bool error = false)
    {
        _status.Text = text;
        _status.TextColor = error
            ? (Color)Application.Current!.Resources["Danger"]
            : (Color)Application.Current!.Resources["TextMuted"];
    }

    private void UpdateMode()
    {
        _pickedBytes = null;
        _pickedName = string.Empty;
        _pickedContentType = string.Empty;
        _preview.Source = null;
        _preview.IsVisible = false;
        _source.Text = string.Empty;
        _source.IsVisible = false;
        SetStatus(string.Empty);

        switch (CurrentKind)
        {
            case "code":
                _meta.IsVisible = true;
                _meta.Placeholder = Loc.T("ai_attach_lang", "Язык (csharp, python, js, sql…)");
                _text.IsVisible = true;
                _text.Placeholder = Loc.T("ai_attach_code_hint", "Вставьте фрагмент кода…");
                _pickFile.IsVisible = false;
                _loadUrl.IsVisible = false;
                break;
            case "article":
                _meta.IsVisible = true;
                _meta.Placeholder = Loc.T("ai_attach_title_hint", "Заголовок статьи");
                _source.IsVisible = true;
                _text.IsVisible = true;
                _text.Placeholder = Loc.T("ai_attach_article_hint", "Вставьте текст статьи…");
                _pickFile.IsVisible = false;
                _loadUrl.IsVisible = false;
                break;
            case "quote":
                _meta.IsVisible = true;
                _meta.Placeholder = Loc.T("ai_attach_author", "Автор или источник цитаты");
                _text.IsVisible = true;
                _text.Placeholder = Loc.T("ai_attach_quote_hint", "Вставьте цитату…");
                _pickFile.IsVisible = false;
                _loadUrl.IsVisible = false;
                break;
            case "file":
                _meta.IsVisible = true;
                _meta.Placeholder = Loc.T("ai_attach_filename", "Имя файла (заполнится при выборе)");
                _source.IsVisible = false;
                _text.IsVisible = true;
                _text.Placeholder = Loc.T("ai_attach_file_hint", "Содержимое текстового файла…");
                _pickFile.IsVisible = true;
                _pickFile.Text = Loc.T("ai_attach_pick_text", "📎 Выбрать текстовый файл");
                _loadUrl.IsVisible = false;
                break;
            case "url":
                _meta.IsVisible = false;
                _source.IsVisible = true;
                _source.Placeholder = Loc.T("ai_attach_url_hint", "https://example.com/article");
                _text.IsVisible = true;
                _text.Placeholder = Loc.T("ai_attach_loaded_article", "Текст статьи появится после загрузки…");
                _pickFile.IsVisible = false;
                _loadUrl.IsVisible = true;
                break;
            case "image":
            case "pdf":
                _meta.IsVisible = false;
                _source.IsVisible = false;
                _text.IsVisible = false;
                _pickFile.IsVisible = true;
                _pickFile.Text = CurrentKind == "image"
                    ? Loc.T("ai_attach_pick_image", "🖼 Выбрать изображение")
                    : Loc.T("ai_attach_pick_pdf", "📕 Выбрать PDF");
                _loadUrl.IsVisible = false;
                break;
        }
    }

    private async Task PickFileAsync()
    {
        try
        {
            var file = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = CurrentKind == "image"
                    ? Loc.T("ai_attach_pick_image", "🖼 Выбрать изображение")
                    : Loc.T("ai_attach_pick_file", "📎 Выбрать файл"),
                FileTypes = CurrentKind == "image" ? FilePickerFileType.Images : null
            });
            if (file is null) return;
            await using var stream = await file.OpenReadAsync();
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory);
            var bytes = memory.ToArray();

            if (CurrentKind == "file")
            {
                if (bytes.Length > 1024 * 1024)
                {
                    SetStatus(Loc.T("ai_attach_text_too_large", "Текстовый файл: максимум 1 МБ."), true);
                    return;
                }
                if (bytes.Contains((byte)0))
                {
                    SetStatus(Loc.T("ai_attach_not_text", "Похоже, это бинарный файл. Используйте изображение или PDF."), true);
                    return;
                }
                _text.Text = System.Text.Encoding.UTF8.GetString(bytes);
                _meta.Text = file.FileName;
                _pickedBytes = null;
                SetStatus($"{file.FileName} · {FormatSize(bytes.Length)}");
                return;
            }

            if (bytes.Length > 3 * 1024 * 1024)
            {
                SetStatus(Loc.T("ai_attach_media_too_large", "Максимальный размер вложения — 3 МБ."), true);
                return;
            }
            var isPdf = CurrentKind == "pdf";
            var ext = Path.GetExtension(file.FileName ?? string.Empty).ToLowerInvariant();
            if (isPdf && ext != ".pdf" && !string.Equals(file.ContentType, "application/pdf", StringComparison.OrdinalIgnoreCase))
            {
                SetStatus(Loc.T("ai_attach_pdf_only", "Выберите файл PDF."), true);
                return;
            }
            _pickedBytes = bytes;
            _pickedName = string.IsNullOrWhiteSpace(file.FileName)
                ? (isPdf ? "document.pdf" : "image.jpg")
                : file.FileName;
            _pickedContentType = string.IsNullOrWhiteSpace(file.ContentType)
                ? (isPdf ? "application/pdf" : "image/jpeg")
                : file.ContentType;
            if (!isPdf)
            {
                _preview.Source = ImageSource.FromStream(() => new MemoryStream(bytes));
                _preview.IsVisible = true;
            }
            else
            {
                _preview.IsVisible = false;
            }
            SetStatus($"{_pickedName} · {FormatSize(bytes.Length)}");
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, true);
        }
    }

    private async Task LoadUrlAsync()
    {
        var url = _source.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(url))
        {
            SetStatus(Loc.T("ai_attach_enter_url", "Укажите ссылку на статью."), true);
            return;
        }
        SetStatus(Loc.T("ai_attach_loading", "Загружаю текст статьи…"));
        var article = await _web.FetchArticleAsync(url);
        if (article is null)
        {
            SetStatus(Loc.T("ai_attach_load_failed", "Не удалось загрузить статью. Можно вставить текст вручную."), true);
            return;
        }
        _meta.Text = article.Title;
        _text.Text = article.Text;
        SetStatus(Loc.T("ai_attach_loaded", "Текст статьи загружен и готов к отправке."));
    }

    private async Task InsertAsync()
    {
        var kind = CurrentKind;
        if (kind is "image" or "pdf")
        {
            if (_pickedBytes is null || _pickedBytes.Length == 0)
            {
                SetStatus(Loc.T("ai_attach_select_media", "Сначала выберите файл."), true);
                return;
            }
            var label = kind == "image" ? "Изображение" : "PDF";
            var text = $"\n[📎 {label}: {_pickedName}]\n";
            var attachment = new AiChatAttachment(kind, _pickedName, _pickedContentType,
                Convert.ToBase64String(_pickedBytes));
            Finish(new AiAttachmentResult(text, attachment));
            return;
        }

        var body = _text.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(body))
        {
            SetStatus(Loc.T("ai_attach_empty", "Добавьте текст вложения."), true);
            return;
        }

        var meta = _meta.Text?.Trim() ?? string.Empty;
        var source = _source.Text?.Trim() ?? string.Empty;
        string result;
        switch (kind)
        {
            case "code":
                var lang = SafeCodeLang(meta);
                result = $"\n```{lang}\n{body}\n```\n";
                break;
            case "article":
            case "url":
                var title = string.IsNullOrWhiteSpace(meta) ? "Статья" : meta;
                result = $"\n### {Loc.T("ai_attach_article_label", "Статья")}: {title}\n" +
                    (string.IsNullOrWhiteSpace(source) ? string.Empty : $"Источник: {source}\n") +
                    $"\n{body}\n";
                break;
            case "quote":
                var quoted = string.Join("\n", body.Split('\n').Select(line => "> " + line));
                result = "\n" + quoted +
                    (string.IsNullOrWhiteSpace(meta) ? string.Empty : $"\n> — {meta}") + "\n";
                break;
            default:
                var name = string.IsNullOrWhiteSpace(meta) ? "файл.txt" : meta;
                var fileLang = SafeCodeLang(Path.GetExtension(name).TrimStart('.'));
                result = $"\n### {Loc.T("ai_attach_file_label", "Файл")}: {name}\n```{fileLang}\n{body}\n```\n";
                break;
        }
        Finish(new AiAttachmentResult(result));
    }

    private static string SafeCodeLang(string? raw)
    {
        var lang = (raw ?? string.Empty).Trim().ToLowerInvariant();
        if (lang.Length == 0) return "text";
        return RegexSafe(lang) ? lang : "text";
    }

    private static bool RegexSafe(string value) =>
        value.All(ch => char.IsLetterOrDigit(ch) || ch is '+' or '#' or '-' or '_');

    private static string FormatSize(long bytes) =>
        bytes >= 1024 * 1024 ? $"{bytes / (1024.0 * 1024.0):0.##} МБ" : $"{bytes / 1024.0:0.#} КБ";

    private void Finish(AiAttachmentResult? result)
    {
        _done.TrySetResult(result);
        _ = Navigation.PopModalAsync();
    }

    private async Task CancelAsync()
    {
        _done.TrySetResult(null);
        await Navigation.PopModalAsync();
    }

    protected override bool OnBackButtonPressed()
    {
        _done.TrySetResult(null);
        return base.OnBackButtonPressed();
    }
}
