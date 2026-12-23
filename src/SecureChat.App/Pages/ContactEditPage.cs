using SecureChat.App.Services;

namespace SecureChat.App.Pages;

/// <summary>
/// Редактор локального имени и заметки контакта. Данные хранятся только
/// на этом устройстве и не отправляются на сервер.
/// </summary>
public sealed class ContactEditPage : ContentPage
{
    private readonly ChatManager _chatManager = AppServices.Get<ChatManager>();
    private readonly string _username;
    private readonly Entry _aliasEntry;
    private readonly Editor _noteEditor;
    private readonly Label _statusLabel;
    private readonly Button _saveButton;
    private readonly Button _clearButton;
    private readonly Button _cancelButton;
    private bool _loaded;
    private bool _busy;

    public ContactEditPage(string username)
    {
        _username = username?.Trim() ?? string.Empty;
        Title = Loc.T("contact_edit_title", "Контакт");

        var cardStyle = TryGetStyle("Card");
        var headingStyle = TryGetStyle("H1");
        var captionStyle = TryGetStyle("Caption");
        var fieldStyle = TryGetStyle("FieldLabel");

        var heading = new Label
        {
            Text = Loc.T("contact_edit_title", "Контакт"),
            Style = headingStyle
        };
        var subtitle = new Label
        {
            Text = string.IsNullOrWhiteSpace(_username)
                ? string.Empty
                : "@" + _username.TrimStart('@'),
            FontSize = 13,
            TextColor = Res("Accent", Color.FromArgb("#2F81F7")),
            LineBreakMode = LineBreakMode.TailTruncation
        };
        var privacyHint = new Label
        {
            Text = Loc.T(
                "contact_edit_privacy_hint",
                "Имя и заметка видны только вам на этом устройстве и не синхронизируются с сервером."),
            Style = captionStyle
        };

        _aliasEntry = new Entry
        {
            Placeholder = Loc.T("contact_alias_placeholder", "Как называть контакт (только у вас)"),
            MaxLength = LocalStore.LocalAliasMaxLength,
            ClearButtonVisibility = ClearButtonVisibility.WhileEditing,
            IsSpellCheckEnabled = false
        };
        _noteEditor = new Editor
        {
            Placeholder = Loc.T("contact_note_placeholder", "Заметка о контакте (видна только вам)"),
            MaxLength = LocalStore.LocalNoteMaxLength,
            HeightRequest = 150,
            AutoSize = EditorAutoSizeOption.Disabled
        };

        var aliasLabel = new Label
        {
            Text = Loc.T("contact_alias_label", "Локальное имя"),
            Style = fieldStyle
        };
        var aliasHint = new Label
        {
            Text = string.Format(
                Loc.T("contact_alias_limit_hint", "До {0} символов. Пустое поле — использовать имя из профиля."),
                LocalStore.LocalAliasMaxLength),
            Style = captionStyle,
            FontSize = 11
        };
        var noteLabel = new Label
        {
            Text = Loc.T("contact_note_label", "Заметка"),
            Style = fieldStyle
        };
        var noteHint = new Label
        {
            Text = string.Format(
                Loc.T("contact_note_limit_hint", "До {0} символов."),
                LocalStore.LocalNoteMaxLength),
            Style = captionStyle,
            FontSize = 11
        };

        _statusLabel = new Label
        {
            FontSize = 13,
            LineBreakMode = LineBreakMode.WordWrap,
            IsVisible = false
        };

        _saveButton = MakeButton(Loc.T("contact_edit_save", "Сохранить"), "PrimaryButton");
        _saveButton.Clicked += OnSaveClicked;
        _clearButton = MakeButton(Loc.T("contact_edit_clear", "Очистить"), "SecondaryButton");
        _clearButton.Clicked += OnClearClicked;
        _cancelButton = MakeButton(Loc.T("common_cancel", "Отмена"), "GhostButton");
        _cancelButton.Clicked += async (_, _) => await CloseAsync();

        var buttons = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new(GridLength.Star),
                new(GridLength.Star)
            },
            ColumnSpacing = 10
        };
        buttons.Add(_saveButton, 0, 0);
        buttons.Add(_clearButton, 1, 0);

        var form = new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                aliasLabel,
                _aliasEntry,
                aliasHint,
                new BoxView { HeightRequest = 4, Opacity = 0 },
                noteLabel,
                _noteEditor,
                noteHint
            }
        };

        var card = new Border
        {
            Style = cardStyle,
            Content = new VerticalStackLayout
            {
                Spacing = 10,
                Children =
                {
                    heading,
                    subtitle,
                    privacyHint,
                    new BoxView { HeightRequest = 1, Color = Res("BorderColor", Color.FromArgb("#263444")), Margin = new Thickness(0, 4) },
                    form
                }
            }
        };

        var root = new VerticalStackLayout
        {
            Padding = new Thickness(16, 14, 16, 28),
            Spacing = 12,
            MaximumWidthRequest = 760,
            HorizontalOptions = LayoutOptions.Center,
            Children =
            {
                card,
                _statusLabel,
                buttons,
                _cancelButton
            }
        };

        Content = new ScrollView { Content = root };
    }

    /// <summary>Логин редактируемого контакта.</summary>
    public string Username => _username;

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (string.IsNullOrWhiteSpace(_username))
        {
            ShowStatus(Loc.T("contact_edit_not_found", "Контакт не найден."), isError: true);
            SetEditable(false);
            return;
        }

        if (IsSelf)
        {
            ShowStatus(
                Loc.T("contact_edit_self_unavailable", "Локальные заметки недоступны для «Избранного»."),
                isError: true);
            SetEditable(false);
            return;
        }

        try
        {
            var conversation = await _chatManager.GetConversationAsync(_username);
            if (conversation is null)
            {
                ShowStatus(Loc.T("contact_edit_not_found", "Контакт не найден."), isError: true);
                SetEditable(false);
                return;
            }

            _aliasEntry.Text = conversation.LocalAlias ?? string.Empty;
            _noteEditor.Text = conversation.LocalNote ?? string.Empty;
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
            ShowStatus(ex.Message, isError: true);
            SetEditable(false);
        }
    }

    private bool IsSelf =>
        string.Equals(_username, ChatManager.SelfChatUsername, StringComparison.OrdinalIgnoreCase);

    private async void OnSaveClicked(object sender, EventArgs e) => await SaveAsync();

    private async void OnClearClicked(object sender, EventArgs e) => await ClearAsync();

    private async Task SaveAsync()
    {
        if (_busy)
        {
            return;
        }

        ShowStatus(string.Empty);
        if (IsSelf)
        {
            ShowStatus(
                Loc.T("contact_edit_self_unavailable", "Локальные заметки недоступны для «Избранного»."),
                isError: true);
            return;
        }

        var alias = _aliasEntry.Text?.Trim() ?? string.Empty;
        var note = _noteEditor.Text?.Trim() ?? string.Empty;
        if (alias.Length > LocalStore.LocalAliasMaxLength)
        {
            ShowStatus(
                string.Format(
                    Loc.T("contact_edit_alias_too_long", "Имя не должно превышать {0} символов."),
                    LocalStore.LocalAliasMaxLength),
                isError: true);
            return;
        }
        if (note.Length > LocalStore.LocalNoteMaxLength)
        {
            ShowStatus(
                string.Format(
                    Loc.T("contact_edit_note_too_long", "Заметка не должна превышать {0} символов."),
                    LocalStore.LocalNoteMaxLength),
                isError: true);
            return;
        }

        _busy = true;
        SetEditable(false);
        try
        {
            var aliasSaved = await _chatManager.SetContactAliasAsync(_username, alias);
            var noteSaved = await _chatManager.SetContactNoteAsync(_username, note);
            if (!aliasSaved || !noteSaved)
            {
                ShowStatus(Loc.T("contact_edit_save_failed", "Не удалось сохранить изменения."), isError: true);
                return;
            }

            await CloseAsync();
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
            ShowStatus(ex.Message, isError: true);
        }
        finally
        {
            _busy = false;
            SetEditable(true);
        }
    }

    private async Task ClearAsync()
    {
        if (_busy)
        {
            return;
        }

        ShowStatus(string.Empty);
        if (IsSelf)
        {
            ShowStatus(
                Loc.T("contact_edit_self_unavailable", "Локальные заметки недоступны для «Избранного»."),
                isError: true);
            return;
        }

        _busy = true;
        SetEditable(false);
        try
        {
            var aliasSaved = await _chatManager.SetContactAliasAsync(_username, string.Empty);
            var noteSaved = await _chatManager.SetContactNoteAsync(_username, string.Empty);
            if (!aliasSaved || !noteSaved)
            {
                ShowStatus(Loc.T("contact_edit_save_failed", "Не удалось сохранить изменения."), isError: true);
                return;
            }

            _aliasEntry.Text = string.Empty;
            _noteEditor.Text = string.Empty;
            await CloseAsync();
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
            ShowStatus(ex.Message, isError: true);
        }
        finally
        {
            _busy = false;
            SetEditable(true);
        }
    }

    private void SetEditable(bool enabled)
    {
        _aliasEntry.IsEnabled = enabled;
        _noteEditor.IsEnabled = enabled;
        _saveButton.IsEnabled = enabled;
        _clearButton.IsEnabled = enabled;
        _cancelButton.IsEnabled = enabled;
    }

    private void ShowStatus(string message, bool isError = false)
    {
        _statusLabel.Text = message;
        _statusLabel.IsVisible = !string.IsNullOrWhiteSpace(message);
        _statusLabel.TextColor = isError
            ? Res("Danger", Colors.IndianRed)
            : Res("TextMuted", Color.FromArgb("#8C9BAA"));
    }

    private async Task CloseAsync()
    {
        var stack = Navigation.NavigationStack;
        if (stack.Count > 0 && ReferenceEquals(stack[^1], this))
        {
            await Navigation.PopAsync();
            return;
        }

        if (Navigation.ModalStack.Contains(this))
        {
            await Navigation.PopModalAsync();
        }
    }

    private static Button MakeButton(string text, string styleKey)
    {
        var button = new Button { Text = text };
        var style = TryGetStyle(styleKey);
        if (style is not null)
        {
            button.Style = style;
        }
        return button;
    }

    private static Style? TryGetStyle(string key) =>
        Application.Current?.Resources.TryGetValue(key, out var value) == true
            ? value as Style
            : null;

    private static Color Res(string key, Color fallback) =>
        Application.Current?.Resources.TryGetValue(key, out var value) == true && value is Color color
            ? color
            : fallback;
}
