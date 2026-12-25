using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.Maui.Controls.Shapes;
using SecureChat.App.Services;
using SecureChat.App.Views;

namespace SecureChat.App.Pages;

/// <summary>
/// Модальный выбор получателей для пересылки: поиск, мультивыбор и возврат
/// списка логинов. При отмене или системной кнопке «Назад» возвращается пустой список.
/// </summary>
public sealed class ForwardPickerPage : ContentPage
{
    private readonly TaskCompletionSource<IReadOnlyList<string>> _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ChatManager _chatManager = AppServices.Get<ChatManager>();
    private readonly List<RecipientRow> _all = new();
    private readonly ObservableCollection<RecipientRow> _filtered = new();
    private readonly HashSet<string> _preselect;
    private readonly string? _excludeUsername;
    private readonly string _sendActionFormat;

    private readonly Label _counterLabel;
    private readonly Button _selectAllButton;
    private readonly Button _sendButton;
    private readonly Label _emptyLabel;
    private readonly ActivityIndicator _spinner;

    private string _query = string.Empty;
    private bool _loading = true;
    private bool _loadFailed;
    private bool _closed;

    private ForwardPickerPage(
        string? excludeUsername,
        string? title,
        IReadOnlyCollection<string>? preselect,
        string? hint,
        string? sendActionFormat)
    {
        _excludeUsername = string.IsNullOrWhiteSpace(excludeUsername)
            ? null
            : excludeUsername.Trim();
        _preselect = new HashSet<string>(
            (preselect ?? Array.Empty<string>())
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name.Trim()),
            StringComparer.OrdinalIgnoreCase);
        _sendActionFormat = string.IsNullOrWhiteSpace(sendActionFormat)
            ? Loc.T("forward_send_fmt", "Переслать ({0})")
            : sendActionFormat;

        var pageTitle = string.IsNullOrWhiteSpace(title)
            ? Loc.T("forward_picker_title", "Переслать")
            : title.Trim();
        Title = pageTitle;
        this.SetDynamicResource(BackgroundColorProperty, "PageBackground");
        Shell.SetNavBarIsVisible(this, false);
        NavigationPage.SetHasNavigationBar(this, false);

        // Шапка: заголовок и отмена.
        var titleLabel = new Label
        {
            Text = pageTitle,
            FontSize = 20,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center,
            LineBreakMode = LineBreakMode.TailTruncation
        };
        titleLabel.SetDynamicResource(Label.TextColorProperty, "TextPrimary");

        var cancelButton = new Button
        {
            Text = Loc.T("common_cancel", "Отмена"),
            Style = AppStyle("GhostButton"),
            VerticalOptions = LayoutOptions.Center,
            Padding = new Thickness(12, 8),
            MinimumHeightRequest = 38
        };
        cancelButton.Clicked += OnCancelClicked;

        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 8,
            Padding = new Thickness(0, 0, 0, 6)
        };
        header.Children.Add(titleLabel);
        header.Children.Add(cancelButton);
        Grid.SetColumn(cancelButton, 1);

        // Поиск по отображаемому имени, логину и тегу.
        var search = new SearchBar
        {
            Placeholder = Loc.T("forward_search_placeholder", "Поиск по имени или @username"),
            Margin = new Thickness(0, 2, 0, 6)
        };
        search.TextChanged += (_, e) =>
        {
            _query = e.NewTextValue?.Trim() ?? string.Empty;
            ApplyFilter();
        };

        var hintLabel = new Label
        {
            Text = string.IsNullOrWhiteSpace(hint)
                ? Loc.T("forward_picker_hint", "Можно выбрать один или несколько чатов")
                : hint.Trim(),
            FontSize = 11,
            LineBreakMode = LineBreakMode.WordWrap,
            Margin = new Thickness(4, 0, 4, 4)
        };
        hintLabel.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        _emptyLabel = new Label
        {
            Text = Loc.T("forward_loading", "Загрузка…"),
            FontSize = 13,
            HorizontalTextAlignment = TextAlignment.Center,
            LineBreakMode = LineBreakMode.WordWrap
        };
        _emptyLabel.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        _spinner = new ActivityIndicator
        {
            IsRunning = true,
            IsVisible = true,
            WidthRequest = 24,
            HeightRequest = 24,
            HorizontalOptions = LayoutOptions.Center
        };
        _spinner.SetDynamicResource(ActivityIndicator.ColorProperty, "Accent");

        var emptyView = new VerticalStackLayout
        {
            Spacing = 10,
            Padding = new Thickness(20, 36),
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Children = { _spinner, _emptyLabel }
        };

        var list = new CollectionView
        {
            ItemsSource = _filtered,
            SelectionMode = SelectionMode.None,
            ItemsLayout = new LinearItemsLayout(ItemsLayoutOrientation.Vertical)
            {
                ItemSpacing = 6
            },
            EmptyView = emptyView,
            ItemTemplate = new DataTemplate(BuildRecipientTemplate)
        };

        // Подвал: счётчик выбранных и кнопка пересылки.
        _counterLabel = new Label
        {
            FontSize = 13,
            VerticalOptions = LayoutOptions.Center,
            LineBreakMode = LineBreakMode.TailTruncation
        };
        _counterLabel.SetDynamicResource(Label.TextColorProperty, "TextSecondary");

        _sendButton = new Button
        {
            Style = AppStyle("PrimaryButton"),
            MinimumWidthRequest = 150,
            HeightRequest = 46,
            Padding = new Thickness(18, 10)
        };
        _sendButton.Clicked += OnSendClicked;

        _selectAllButton = new Button
        {
            Text = Loc.T("forward_select_all_short", "Все"),
            Style = AppStyle("GhostButton"),
            VerticalOptions = LayoutOptions.Center,
            Padding = new Thickness(10, 8),
            MinimumHeightRequest = 38,
            FontSize = 12
        };
        _selectAllButton.Clicked += OnSelectAllClicked;

        var footer = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 8,
            Padding = new Thickness(0, 8, 0, 0)
        };
        footer.Children.Add(_counterLabel);
        footer.Children.Add(_selectAllButton);
        footer.Children.Add(_sendButton);
        Grid.SetColumn(_selectAllButton, 1);
        Grid.SetColumn(_sendButton, 2);

        var rootPadding = OperatingSystem.IsAndroid()
            ? new Thickness(16, 24, 16, 20)
            : new Thickness(16, 16, 16, 20);

        var root = new Grid
        {
            RowDefinitions = new RowDefinitionCollection
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto)
            },
            RowSpacing = 4,
            Padding = rootPadding
        };
        root.Children.Add(header);
        root.Children.Add(search);
        root.Children.Add(hintLabel);
        root.Children.Add(list);
        root.Children.Add(footer);
        Grid.SetRow(search, 1);
        Grid.SetRow(hintLabel, 2);
        Grid.SetRow(list, 3);
        Grid.SetRow(footer, 4);

        Content = root;

        UpdateEmptyText();
        UpdateFooter();
        _ = LoadAsync();
    }

    /// <summary>
    /// Открывает выбор получателей и возвращает логины выбранных чатов.
    /// Пустой список — пользователь отменил выбор или закрыл страницу.
    /// </summary>
    public static async Task<IReadOnlyList<string>> ShowAsync(
        INavigation navigation,
        string? excludeUsername = null,
        string? title = null,
        IReadOnlyCollection<string>? preselect = null,
        string? hint = null,
        string? sendActionFormat = null)
    {
        ArgumentNullException.ThrowIfNull(navigation);
        var page = new ForwardPickerPage(excludeUsername, title, preselect, hint, sendActionFormat);
        await navigation.PushModalAsync(page, animated: true);
        return await page._completion.Task;
    }

    private async Task LoadAsync()
    {
        try
        {
            var conversations = await _chatManager.GetConversationsAsync();
            var rows = conversations
                .Where(IsEligible)
                .GroupBy(conversation => conversation.Username.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .Select(conversation =>
                {
                    var username = conversation.Username.Trim();
                    var displayName = string.IsNullOrWhiteSpace(conversation.DisplayName)
                        ? username
                        : conversation.DisplayName.Trim();
                    return new RecipientRow(
                        username,
                        displayName,
                        conversation.Tag?.Trim() ?? string.Empty,
                        _preselect.Contains(username),
                        OnRowSelectionChanged);
                })
                .OrderBy(row => row.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(row => row.Username, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            _all.Clear();
            _all.AddRange(rows);
            _loadFailed = false;
        }
        catch
        {
            _all.Clear();
            _loadFailed = true;
        }
        finally
        {
            _loading = false;
            _spinner.IsRunning = false;
            _spinner.IsVisible = false;
            ApplyFilter();
            UpdateFooter();
        }
    }

    private bool IsEligible(StoredConversation conversation)
    {
        var username = conversation.Username?.Trim();
        if (string.IsNullOrWhiteSpace(username))
        {
            return false;
        }

        if (string.Equals(username, ChatManager.SelfChatUsername, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (_excludeUsername is not null &&
            string.Equals(username, _excludeUsername, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    private void ApplyFilter()
    {
        _filtered.Clear();
        foreach (var row in _all)
        {
            if (_query.Length == 0 || row.Matches(_query))
            {
                _filtered.Add(row);
            }
        }

        UpdateEmptyText();
        UpdateFooter();
    }

    private void UpdateEmptyText()
    {
        if (_loading)
        {
            _emptyLabel.Text = Loc.T("forward_loading", "Загрузка…");
            return;
        }

        if (_loadFailed)
        {
            _emptyLabel.Text = Loc.T("forward_load_failed", "Не удалось загрузить список чатов");
            return;
        }

        _emptyLabel.Text = _all.Count == 0 && _query.Length == 0
            ? Loc.T("rs_101", "Нет других чатов для пересылки.")
            : Loc.T("ui_087", "Ничего не найдено");
    }

    private void OnRowSelectionChanged(RecipientRow row) => UpdateFooter();

    private void OnSelectAllClicked(object? sender, EventArgs e)
    {
        if (_filtered.Count == 0)
        {
            return;
        }

        var select = !_filtered.All(row => row.IsSelected);
        foreach (var row in _filtered.ToList())
        {
            row.IsSelected = select;
        }
        UpdateFooter();
    }

    private void UpdateFooter()
    {
        var count = _all.Count(row => row.IsSelected);
        _counterLabel.Text = string.Format(
            Loc.T("forward_selected_fmt", "Выбрано: {0}"),
            count);
        _sendButton.Text = string.Format(_sendActionFormat, count);
        _sendButton.IsEnabled = count > 0;

        if (_selectAllButton is null)
        {
            return;
        }

        var allVisibleSelected = _filtered.Count > 0 && _filtered.All(row => row.IsSelected);
        _selectAllButton.Text = allVisibleSelected
            ? Loc.T("forward_clear_selection_short", "Сброс")
            : Loc.T("forward_select_all_short", "Все");
        _selectAllButton.IsEnabled = _filtered.Count > 0;
    }

    private void OnSendClicked(object? sender, EventArgs e)
    {
        if (_closed)
        {
            return;
        }

        var selected = _all
            .Where(row => row.IsSelected)
            .Select(row => row.Username)
            .ToList();
        if (selected.Count == 0)
        {
            return;
        }

        Complete(selected);
    }

    private void OnCancelClicked(object? sender, EventArgs e) =>
        Complete(Array.Empty<string>());

    protected override bool OnBackButtonPressed()
    {
        Complete(Array.Empty<string>());
        return true;
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        if (_closed)
        {
            return;
        }

        _closed = true;
        _completion.TrySetResult(Array.Empty<string>());
    }

    private void Complete(IReadOnlyList<string> result)
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        _ = CloseAsync(result);
    }

    private async Task CloseAsync(IReadOnlyList<string> result)
    {
        try
        {
            await Navigation.PopModalAsync(animated: true);
        }
        catch
        {
            // Страница могла быть уже закрыта системной кнопкой «Назад» или окном.
        }
        finally
        {
            _completion.TrySetResult(result);
        }
    }

    private static DataTemplate BuildRecipientTemplate() => new(() =>
    {
        var check = new CheckBox
        {
            VerticalOptions = LayoutOptions.Center,
            HorizontalOptions = LayoutOptions.Center,
            InputTransparent = true,
            MinimumWidthRequest = 40
        };
        check.SetDynamicResource(CheckBox.ColorProperty, "Accent");
        check.SetBinding(
            CheckBox.IsCheckedProperty,
            new Binding(nameof(RecipientRow.IsSelected), BindingMode.TwoWay));

        var initial = new Label
        {
            FontSize = 15,
            FontAttributes = FontAttributes.Bold,
            HorizontalTextAlignment = TextAlignment.Center,
            VerticalTextAlignment = TextAlignment.Center,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center
        };
        initial.SetDynamicResource(Label.TextColorProperty, "AccentText");
        initial.SetBinding(Label.TextProperty, nameof(RecipientRow.Initial));

        var avatar = new Border
        {
            WidthRequest = 40,
            HeightRequest = 40,
            StrokeThickness = 0,
            Padding = 0,
            StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(20) },
            Content = initial,
            VerticalOptions = LayoutOptions.Center
        };
        avatar.SetBinding(VisualElement.BackgroundColorProperty, nameof(RecipientRow.AvatarColor));

        var displayName = new Label
        {
            FontSize = 15,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.TailTruncation,
            MaxLines = 1
        };
        displayName.SetDynamicResource(Label.TextColorProperty, "TextPrimary");
        displayName.SetBinding(Label.TextProperty, nameof(RecipientRow.DisplayName));

        var username = new Label
        {
            FontSize = 12,
            LineBreakMode = LineBreakMode.TailTruncation,
            MaxLines = 1
        };
        username.SetDynamicResource(Label.TextColorProperty, "TextMuted");
        username.SetBinding(Label.TextProperty, nameof(RecipientRow.UsernameTag));

        var names = new VerticalStackLayout
        {
            Spacing = 1,
            VerticalOptions = LayoutOptions.Center,
            Children = { displayName, username }
        };

        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star)
            },
            ColumnSpacing = 8,
            Padding = new Thickness(8, 8, 12, 8)
        };
        row.Children.Add(check);
        row.Children.Add(avatar);
        row.Children.Add(names);
        Grid.SetColumn(avatar, 1);
        Grid.SetColumn(names, 2);

        // Тап по строке переключает выбор; CheckBox только отражает состояние
        // (InputTransparent), поэтому двойного переключения не происходит.
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) =>
        {
            if (row.BindingContext is RecipientRow item)
            {
                item.IsSelected = !item.IsSelected;
            }
        };
        row.GestureRecognizers.Add(tap);

        var card = new Border
        {
            StrokeThickness = 0,
            Padding = 0,
            StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(12) },
            Content = row
        };
        card.SetDynamicResource(BackgroundColorProperty, "Surface");
        return card;
    });

    private static Style? AppStyle(string key)
    {
        var resources = Application.Current?.Resources;
        if (resources is not null &&
            resources.TryGetValue(key, out var value) &&
            value is Style style)
        {
            return style;
        }

        return null;
    }

    /// <summary>Строка списка получателей; хранит состояние выбора между фильтрами.</summary>
    private sealed class RecipientRow : INotifyPropertyChanged
    {
        private readonly Action<RecipientRow> _onSelectionChanged;
        private bool _isSelected;

        public RecipientRow(
            string username,
            string displayName,
            string tag,
            bool isSelected,
            Action<RecipientRow> onSelectionChanged)
        {
            Username = username;
            DisplayName = displayName;
            Tag = tag;
            _isSelected = isSelected;
            _onSelectionChanged = onSelectionChanged;
        }

        public string Username { get; }

        public string DisplayName { get; }

        public string Tag { get; }

        public string UsernameTag => "@" + Username;

        private string TagText => string.IsNullOrWhiteSpace(Tag) ? string.Empty : "@" + Tag;

        public string Initial => GetInitial(DisplayName, Username);

        public Color AvatarColor => ContactAvatar.ColorFor(Username);

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected == value)
                {
                    return;
                }

                _isSelected = value;
                OnPropertyChanged();
                _onSelectionChanged(this);
            }
        }

        public bool Matches(string query)
        {
            const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
            var tagText = TagText;
            return DisplayName.Contains(query, comparison)
                || Username.Contains(query, comparison)
                || Tag.Contains(query, comparison)
                || UsernameTag.Contains(query, comparison)
                || (tagText.Length > 0 && tagText.Contains(query, comparison));
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

        private static string GetInitial(string displayName, string username)
        {
            foreach (var value in new[] { displayName, username })
            {
                var text = value.TrimStart('@', ' ').Trim();
                if (text.Length > 0)
                {
                    return char.ToUpperInvariant(text[0]).ToString();
                }
            }

            return "?";
        }
    }
}
