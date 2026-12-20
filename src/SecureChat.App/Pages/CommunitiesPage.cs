using System.Collections.ObjectModel;
using Microsoft.Maui.Controls.Shapes;
using SecureChat.App.Services;
using SecureChat.App.Views;
using SecureChat.Core.Contracts;

namespace SecureChat.App.Pages;

/// <summary>Каталог публичных сообществ.</summary>
public sealed class CommunitiesPage : ContentPage
{
    private readonly SpaceService _spaces = AppServices.Get<SpaceService>();
    private readonly ObservableCollection<SpaceVm> _items = new();
    private readonly List<SpaceVm> _all = new();
    private readonly SearchBar _search;
    private bool _loaded;

    public CommunitiesPage()
    {
        Title = Loc.T("community_catalog", "Community catalog");
        BackgroundColor = Res("PageBackground");

        _search = new SearchBar
        {
            Placeholder = Loc.T("community_search_channels", "Search channels"),
            Margin = new Thickness(0, 0, 0, 6)
        };
        _search.TextChanged += (_, _) => Filter();

        var list = new CollectionView
        {
            ItemsSource = _items,
            SelectionMode = SelectionMode.Single,
            Margin = new Thickness(0, 2, 0, 0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Never,
            EmptyView = new Label
            {
                Text = Loc.T("space_empty", "Пространств пока нет."),
                FontSize = 14,
                HorizontalTextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 32, 0, 0)
            }
        };
        if (list.EmptyView is Label empty)
        {
            empty.SetDynamicResource(Label.TextColorProperty, "TextMuted");
        }
        list.SelectionChanged += OnSelectionChanged;
        list.ItemTemplate = new DataTemplate(() =>
        {
            var grid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitionCollection
                {
                    new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)
                },
                ColumnSpacing = 12
            };

            var avatar = new Border
            {
                WidthRequest = 46,
                HeightRequest = 46,
                StrokeThickness = 0,
                VerticalOptions = LayoutOptions.Center,
                BackgroundColor = Res("AccentSoft"),
                StrokeShape = new RoundRectangle { CornerRadius = 14 }
            };
            avatar.SetBinding(Border.BackgroundColorProperty, nameof(SpaceVm.AvatarColor));
            var initial = new Label
            {
                FontSize = 18,
                FontAttributes = FontAttributes.Bold,
                TextColor = Colors.White,
                HorizontalTextAlignment = TextAlignment.Center,
                VerticalTextAlignment = TextAlignment.Center
            };
            initial.SetBinding(Label.TextProperty, nameof(SpaceVm.Initial));
            avatar.Content = initial;
            grid.Add(avatar, 0, 0);

            var stack = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
            var name = new Label
            {
                FontSize = 15,
                FontAttributes = FontAttributes.Bold,
                LineBreakMode = LineBreakMode.TailTruncation
            };
            name.SetDynamicResource(Label.TextColorProperty, "TextPrimary");
            name.SetBinding(Label.TextProperty, nameof(SpaceVm.Name));
            var meta = new Label
            {
                FontSize = 12,
                LineBreakMode = LineBreakMode.TailTruncation
            };
            meta.SetDynamicResource(Label.TextColorProperty, "TextMuted");
            meta.SetBinding(Label.TextProperty, nameof(SpaceVm.MembersText));
            var preview = new Label
            {
                FontSize = 13,
                MaxLines = 1,
                LineBreakMode = LineBreakMode.TailTruncation
            };
            preview.SetDynamicResource(Label.TextColorProperty, "TextSecondary");
            preview.SetBinding(Label.TextProperty, nameof(SpaceVm.PreviewLine));
            stack.Add(name);
            stack.Add(meta);
            stack.Add(preview);
            grid.Add(stack, 1, 0);
            Grid.SetColumn(stack, 1);

            var chevron = new Image
            {
                Source = "icon_chevron_right.png",
                WidthRequest = 18,
                HeightRequest = 18,
                VerticalOptions = LayoutOptions.Center,
                Opacity = 0.7
            };
            grid.Add(chevron, 2, 0);
            Grid.SetColumn(chevron, 2);

            return new Border
            {
                Style = (Style)Application.Current!.Resources["Card"],
                Padding = new Thickness(10, 9),
                Margin = new Thickness(0, 2),
                Content = grid
            };
        });

        Content = new Grid
        {
            RowDefinitions = new RowDefinitionCollection { new(GridLength.Auto), new(GridLength.Star) },
            RowSpacing = 4,
            Padding = new Thickness(12, 8, 12, 0),
            Children = { _search, list }
        };
        Grid.SetRow(list, 1);
    }

    private static Color Res(string key) =>
        (Application.Current?.Resources[key] as Color) ?? Colors.Gray;

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_loaded) return;
        _loaded = true;
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            var spaces = await _spaces.ListAsync();
            _all.Clear();
            foreach (var dto in spaces.Where(s =>
                         s.Type == SpaceTypes.Community && s.IsPublic && !s.IsHidden))
            {
                _all.Add(SpaceVm.From(dto));
            }
            Filter();
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("common_error", "Error"), ex.Message, "OK");
        }
    }

    private void Filter()
    {
        var query = _search.Text?.Trim() ?? string.Empty;
        _items.Clear();
        foreach (var item in _all.Where(x =>
                     query.Length == 0 ||
                     x.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                     x.Description.Contains(query, StringComparison.OrdinalIgnoreCase)))
        {
            _items.Add(item);
        }
    }

    private async void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.CurrentSelection.FirstOrDefault() is not SpaceVm space) return;
        if (space.IsJoinable)
        {
            var join = await DisplayAlert(
                space.Name,
                Loc.T("community_join", "Join"),
                Loc.T("community_join", "Join"), Loc.T("common_cancel", "Cancel"));
            if (join && !await _spaces.JoinAsync(space.Id)) return;
        }
        await Navigation.PushAsync(new SpaceChatPage(
            space.Id, space.Name, space.Type, space.CanPost));
    }
}
