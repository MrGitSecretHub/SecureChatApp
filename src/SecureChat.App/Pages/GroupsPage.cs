using Microsoft.Maui.Controls.Shapes;
using SecureChat.App.Services;
using SecureChat.App.Views;
using SecureChat.Core.Contracts;

namespace SecureChat.App.Pages;

/// <summary>Список групповых чатов и пространств в современном стиле.</summary>
public sealed class GroupsPage : ContentPage
{
    private readonly SpaceService _spaces = AppServices.Get<SpaceService>();
    private readonly LocalStore _localStore = AppServices.Get<LocalStore>();
    private readonly AppSession _session = AppServices.Get<AppSession>();
    private readonly VerticalStackLayout _list = new() { Spacing = 8, Padding = new Thickness(0, 0, 0, 24) };
    private readonly List<(string Label, string Type, Button Button)> _chips = new();
    private string _typeFilter = string.Empty;
    private bool _loading;
    private DateTime _lastLoadUtc;
    private string _lastSignature = string.Empty;

    public GroupsPage()
    {
        Title = Loc.T("s_ui_025", "Пространства");
        BackgroundColor = Res("PageBackground");

        var chips = new HorizontalStackLayout { Spacing = 8, Padding = new Thickness(2, 2, 12, 2) };
        foreach (var (label, type) in new[]
                 {
                     (Loc.T("chats_all", "Все"), string.Empty),
                     (Loc.T("group_title", "Группы"), SpaceTypes.Group),
                     (Loc.T("space_filter_channels", "Каналы"), SpaceTypes.Channel),
                     (Loc.T("space_filter_forums", "Форумы"), SpaceTypes.Forum),
                     (Loc.T("space_filter_communities", "Сообщества"), SpaceTypes.Community)
                 })
        {
            var chip = new Button
            {
                Text = label,
                Style = (Style)Application.Current!.Resources["ChipButton"]
            };
            chip.Clicked += (_, _) =>
            {
                _typeFilter = type;
                UpdateChips();
                _ = LoadAsync();
            };
            _chips.Add((label, type, chip));
            chips.Children.Add(chip);
        }

        var chipsScroll = new ScrollView
        {
            Orientation = ScrollOrientation.Horizontal,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Never,
            Content = chips
        };

        var create = new Button
        {
            Text = Loc.T("group_create", "Создать группу"),
            Style = (Style)Application.Current!.Resources["PrimaryButton"],
            ImageSource = "icon_plus_white.png",
            ContentLayout = new Button.ButtonContentLayout(Button.ButtonContentLayout.ImagePosition.Left, 8)
        };
        create.Clicked += OnCreateClicked;

        var listScroll = new ScrollView
        {
            Content = _list,
            VerticalScrollBarVisibility = ScrollBarVisibility.Never,
            VerticalOptions = LayoutOptions.Fill
        };

        var root = new Grid
        {
            RowDefinitions = new RowDefinitionCollection
            {
                new(GridLength.Auto),
                new(GridLength.Auto),
                new(GridLength.Star)
            },
            RowSpacing = 10,
            Padding = new Thickness(12, 8, 12, 0)
        };
        root.Children.Add(chipsScroll);
        Grid.SetRow(chipsScroll, 0);
        root.Children.Add(create);
        Grid.SetRow(create, 1);
        root.Children.Add(listScroll);
        Grid.SetRow(listScroll, 2);
        Content = root;

        UpdateChips();
        _ = LoadAsync();
    }

    private static Color Res(string key) =>
        (Application.Current?.Resources[key] as Color) ?? Colors.Gray;

    private void UpdateChips()
    {
        foreach (var (_, type, button) in _chips)
        {
            var selected = string.Equals(type, _typeFilter, StringComparison.OrdinalIgnoreCase);
            button.Style = (Style)Application.Current!.Resources[selected ? "ChipButtonActive" : "ChipButton"];
        }
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _spaces.Subscribe();
        _spaces.SpaceUpdated += OnSpaceUpdated;
        if (DateTime.UtcNow - _lastLoadUtc > TimeSpan.FromSeconds(45))
        {
            _ = LoadAsync();
        }
    }

    protected override void OnDisappearing()
    {
        _spaces.SpaceUpdated -= OnSpaceUpdated;
        base.OnDisappearing();
    }

    private void OnSpaceUpdated(SpaceDto space) =>
        MainThread.BeginInvokeOnMainThread(() => _ = LoadAsync());

    private static string TypeLabel(string type) => type switch
    {
        var value when string.Equals(value, SpaceTypes.Group, StringComparison.OrdinalIgnoreCase) =>
            Loc.T("rs_040", "Группа"),
        var value when string.Equals(value, SpaceTypes.Channel, StringComparison.OrdinalIgnoreCase) =>
            Loc.T("rs_065", "Канал"),
        var value when string.Equals(value, SpaceTypes.Forum, StringComparison.OrdinalIgnoreCase) =>
            Loc.T("rs_165", "Форум"),
        _ => Loc.T("rs_150", "Сообщество")
    };

    private static string SpaceMembersText(int count) => count <= 0
        ? Loc.T("rs_130", "Пока нет участников.")
        : string.Format(Loc.T("uc_000", "{0} участников"), count);

    private async Task LoadAsync()
    {
        if (_loading) return;
        _loading = true;
        try
        {
            var listTask = _spaces.ListAsync();
            var unreadTask = _localStore.GetSpaceUnreadCountsAsync(
                _session.User?.Id ?? string.Empty);

            await Task.WhenAll(listTask, unreadTask);
            var unreadBySpace = await unreadTask;

            var groups = listTask.Result
                .Where(item => string.IsNullOrWhiteSpace(_typeFilter) ||
                    string.Equals(item.Type, _typeFilter, StringComparison.OrdinalIgnoreCase))
                .GroupBy(item => item.Id, StringComparer.Ordinal)
                .Select(group => group.First())
                .OrderByDescending(item => item.LastMessageAtUnixMs)
                .ToList();

            var signature = _typeFilter + "|" + string.Join("|", groups.Select(group =>
            {
                unreadBySpace.TryGetValue(group.Id, out var unread);
                var avatar = group.AvatarBase64 ?? string.Empty;
                return $"{group.Id}:{group.Name}:{group.MemberCount}:{group.LastMessageAtUnixMs}:{unread}:{group.CallsEnabled}:{group.Description?.Length ?? 0}:{avatar.Length}:{StringComparer.Ordinal.GetHashCode(avatar)}";
            }));
            if (signature == _lastSignature)
            {
                _lastLoadUtc = DateTime.UtcNow;
                return;
            }

            _lastSignature = signature;
            _lastLoadUtc = DateTime.UtcNow;
            _list.Children.Clear();
            if (groups.Count == 0)
            {
                _list.Children.Add(BuildEmptyState());
                return;
            }

            foreach (var group in groups)
            {
                unreadBySpace.TryGetValue(group.Id, out var unread);
                _list.Children.Add(BuildRow(group, unread));
            }
        }
        catch (Exception ex)
        {
            if (_list.Children.Count == 0)
            {
                var error = new Label
                {
                    Text = ex.Message,
                    FontSize = 12,
                    HorizontalTextAlignment = TextAlignment.Center,
                    Margin = new Thickness(0, 24, 0, 0)
                };
                error.SetDynamicResource(Label.TextColorProperty, "TextMuted");
                _list.Children.Add(error);
            }
        }
        finally
        {
            _loading = false;
        }
    }

    private View BuildEmptyState()
    {
        var stack = new VerticalStackLayout
        {
            Spacing = 10,
            Padding = new Thickness(24, 48, 24, 24),
            HorizontalOptions = LayoutOptions.Center
        };
        stack.Children.Add(new Image
        {
            Source = "nav_groups.png",
            WidthRequest = 52,
            HeightRequest = 52,
            HorizontalOptions = LayoutOptions.Center,
            Opacity = 0.8
        });
        var title = new Label
        {
            Text = Loc.T("space_empty", "Пространств пока нет."),
            FontSize = 17,
            FontAttributes = FontAttributes.Bold,
            HorizontalTextAlignment = TextAlignment.Center
        };
        title.SetDynamicResource(Label.TextColorProperty, "TextPrimary");
        stack.Children.Add(title);
        var hint = new Label
        {
            Text = Loc.T("group_create", "Создать группу"),
            FontSize = 13,
            HorizontalTextAlignment = TextAlignment.Center
        };
        hint.SetDynamicResource(Label.TextColorProperty, "TextMuted");
        stack.Children.Add(hint);
        return stack;
    }

    private View BuildRow(SpaceDto space, int unread)
    {
        var preview = string.IsNullOrWhiteSpace(space.LastMessageText)
            ? Loc.T("vs_nomessages", "Нет сообщений")
            : MessagePreview.Build(space.LastMessageText, 90);
        var time = ConversationVm.FormatTime(space.LastMessageAtUnixMs);
        var initial = string.IsNullOrWhiteSpace(space.Name)
            ? "?"
            : space.Name.Trim()[..1].ToUpperInvariant();

        var avatar = new Border
        {
            WidthRequest = 48,
            HeightRequest = 48,
            StrokeThickness = 0,
            BackgroundColor = SpaceAvatar.ColorFor(space.Id),
            VerticalOptions = LayoutOptions.Center,
            StrokeShape = new RoundRectangle { CornerRadius = 15 }
        };
        avatar.Content = new Grid
        {
            Children =
            {
                new Label
                {
                    Text = initial,
                    FontSize = 18,
                    FontAttributes = FontAttributes.Bold,
                    TextColor = Colors.White,
                    HorizontalTextAlignment = TextAlignment.Center,
                    VerticalTextAlignment = TextAlignment.Center
                }
            }
        };
        if (!string.IsNullOrWhiteSpace(space.AvatarBase64))
        {
            try
            {
                var image = new Image
                {
                    Source = SafeImageSource.FromBytes(Convert.FromBase64String(space.AvatarBase64)),
                    Aspect = Aspect.AspectFill,
                    WidthRequest = 48,
                    HeightRequest = 48,
                    HorizontalOptions = LayoutOptions.Center,
                    VerticalOptions = LayoutOptions.Center
                };
                ((Grid)avatar.Content).Children.Add(image);
            }
            catch (FormatException)
            {
                // Повреждённый аватар — остаётся буква.
            }
        }

        var title = new Label
        {
            Text = space.Name,
            FontSize = 15,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.TailTruncation,
            VerticalOptions = LayoutOptions.Center
        };
        title.SetDynamicResource(Label.TextColorProperty, "TextPrimary");

        var typePill = new Border
        {
            BackgroundColor = Res("AccentSoft"),
            StrokeThickness = 0,
            Padding = new Thickness(7, 2),
            VerticalOptions = LayoutOptions.Center,
            StrokeShape = new RoundRectangle { CornerRadius = 9 }
        };
        var typeLabel = new Label
        {
            Text = TypeLabel(space.Type),
            FontSize = 10,
            FontAttributes = FontAttributes.Bold
        };
        typeLabel.SetDynamicResource(Label.TextColorProperty, "Accent");
        typePill.Content = typeLabel;

        var titleRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection { new(GridLength.Star), new(GridLength.Auto) },
            ColumnSpacing = 6
        };
        titleRow.Children.Add(title);
        titleRow.Children.Add(typePill);
        Grid.SetColumn(typePill, 1);

        var previewLabel = new Label
        {
            Text = preview,
            FontSize = 13,
            MaxLines = 1,
            LineBreakMode = LineBreakMode.TailTruncation
        };
        previewLabel.SetDynamicResource(Label.TextColorProperty, "TextSecondary");

        var meta = new Label
        {
            Text = SpaceMembersText(space.MemberCount) +
                   (space.TopicCount > 0 ? " · " + string.Format(Loc.T("rs_009", "{0} тем"), space.TopicCount) : string.Empty),
            FontSize = 11,
            MaxLines = 1,
            LineBreakMode = LineBreakMode.TailTruncation
        };
        meta.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        var text = new VerticalStackLayout
        {
            Spacing = 2,
            VerticalOptions = LayoutOptions.Center,
            Children = { titleRow, previewLabel, meta }
        };

        var right = new VerticalStackLayout
        {
            Spacing = 6,
            HorizontalOptions = LayoutOptions.End,
            VerticalOptions = LayoutOptions.Center
        };
        var timeLabel = new Label
        {
            Text = time,
            FontSize = 11,
            HorizontalTextAlignment = TextAlignment.End
        };
        timeLabel.SetDynamicResource(Label.TextColorProperty, "TextMuted");
        right.Children.Add(timeLabel);

        if (unread > 0)
        {
            var badge = new Border
            {
                BackgroundColor = Res("Accent"),
                StrokeThickness = 0,
                Padding = new Thickness(7, 2),
                HorizontalOptions = LayoutOptions.End,
                StrokeShape = new RoundRectangle { CornerRadius = 10 }
            };
            var unreadLabel = new Label
            {
                Text = unread > 99 ? "99+" : unread.ToString(),
                FontSize = 11,
                FontAttributes = FontAttributes.Bold,
                TextColor = Colors.White
            };
            unreadLabel.SetDynamicResource(Label.TextColorProperty, "AccentText");
            badge.Content = unreadLabel;
            right.Children.Add(badge);
        }

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)
            },
            ColumnSpacing = 12
        };
        grid.Children.Add(avatar);
        grid.Children.Add(text);
        Grid.SetColumn(text, 1);
        grid.Children.Add(right);
        Grid.SetColumn(right, 2);

        var row = new Border
        {
            Style = (Style)Application.Current!.Resources["Card"],
            Padding = new Thickness(10, 9),
            Margin = new Thickness(0, 1),
            Content = grid
        };
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) =>
        {
            try
            {
                await Navigation.PushAsync(new SpaceChatPage(
                    space.Id, space.Name, space.Type, space.CanPost));
            }
            catch (Exception ex)
            {
                CrashLog.Step($"open space error: {ex.Message}");
                await this.ShowErrorAsync(ex);
            }
        };
        row.GestureRecognizers.Add(tap);
        return row;
    }

    private async void OnCreateClicked(object? sender, EventArgs e)
    {
        await Navigation.PushAsync(new SpaceCreatePage());
    }

    private async void OnCreateGroupLegacyClicked(object? sender, EventArgs e)
    {
        var name = await DisplayPromptAsync(
            Loc.T("group_create", "Создать группу"),
            Loc.T("group_name", "Название группы"));
        if (string.IsNullOrWhiteSpace(name)) return;

        var membersRaw = await DisplayPromptAsync(
            Loc.T("group_create", "Создать группу"),
            Loc.T("group_members", "Логины участников через запятую"));
        var members = (membersRaw ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(item => item.TrimStart('@'))
            .ToList();

        try
        {
            var space = await _spaces.CreateAsync(
                name.Trim(), SpaceTypes.Group, string.Empty, isPublic: false, members);
            if (space is not null)
            {
                await Navigation.PushAsync(new SpaceChatPage(
                    space.Id, space.Name, space.Type, space.CanPost));
            }
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("common_error", "Ошибка"), ex.Message, "OK");
        }
    }
}
