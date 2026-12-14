using System.Collections.ObjectModel;
using SecureChat.App.Services;

namespace SecureChat.App.Pages;

/// <summary>Выбор модели ИИ: поиск, текущая модель и переход в настройки.
/// Возвращает имя модели или <see cref="SettingsSentinel"/>.</summary>
public sealed class AiModelPickerPage : ContentPage
{
    public const string SettingsSentinel = "__ai_settings__";

    private readonly AiService _ai;
    private readonly AiSettingsService _settings;
    private readonly TaskCompletionSource<string?> _result =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ObservableCollection<ModelRow> _all = new();
    private readonly ObservableCollection<ModelRow> _filtered = new();
    private readonly Label _status = new()
    {
        FontSize = 12,
        TextColor = (Color)Application.Current!.Resources["TextMuted"],
        Margin = new Thickness(2, 0, 0, 4)
    };
    private readonly ActivityIndicator _spinner = new()
    {
        IsRunning = true,
        IsVisible = true,
        WidthRequest = 22,
        HeightRequest = 22,
        Color = (Color)Application.Current!.Resources["Accent"]
    };
    private readonly CollectionView _list;
    private string _query = string.Empty;

    public AiModelPickerPage(AiService ai, AiSettingsService settings)
    {
        _ai = ai;
        _settings = settings;
        Title = Loc.T("ai_model", "Модель");
        BackgroundColor = (Color)Application.Current!.Resources["PageBackground"];

        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new(), new(GridLength.Auto), new(GridLength.Auto)
            },
            ColumnSpacing = 4,
            Padding = new Thickness(16, 10)
        };
        var titles = new VerticalStackLayout { Spacing = 1 };
        titles.Children.Add(new Label
        {
            Text = Loc.T("ai_model", "Модель"),
            FontSize = 18,
            FontAttributes = FontAttributes.Bold,
            TextColor = (Color)Application.Current!.Resources["TextPrimary"]
        });
        titles.Children.Add(new Label
        {
            Text = _settings.Provider.Display,
            FontSize = 12,
            TextColor = (Color)Application.Current!.Resources["TextMuted"]
        });
        header.Children.Add(titles);

        var settingsButton = new Button
        {
            Text = "⚙",
            FontSize = 18,
            Style = (Style)Application.Current!.Resources["IconButton"]
        };
        ToolTipProperties.SetText(settingsButton, Loc.T("common_settings", "Настройки"));
        settingsButton.Clicked += async (_, _) =>
        {
            _result.TrySetResult(SettingsSentinel);
            await Navigation.PopModalAsync();
        };
        header.Children.Add(settingsButton);
        Grid.SetColumn(settingsButton, 1);

        var close = new Button
        {
            Text = "✕",
            FontSize = 16,
            Style = (Style)Application.Current!.Resources["IconButton"]
        };
        close.Clicked += async (_, _) =>
        {
            _result.TrySetResult(null);
            await Navigation.PopModalAsync();
        };
        header.Children.Add(close);
        Grid.SetColumn(close, 2);

        var search = new SearchBar
        {
            Placeholder = Loc.T("common_search", "Поиск"),
            Margin = new Thickness(14, 2, 14, 6),
            BackgroundColor = (Color)Application.Current!.Resources["SurfaceAlt"]
        };
        search.TextChanged += (_, e) =>
        {
            _query = e.NewTextValue?.Trim() ?? string.Empty;
            ApplyFilter();
        };

        _list = new CollectionView
        {
            ItemsSource = _filtered,
            SelectionMode = SelectionMode.Single,
            ItemsLayout = new LinearItemsLayout(ItemsLayoutOrientation.Vertical)
            {
                ItemSpacing = 2
            },
            EmptyView = new Label
            {
                Text = Loc.T("ui_087", "Ничего не найдено"),
                FontSize = 13,
                TextColor = (Color)Application.Current!.Resources["TextMuted"],
                HorizontalTextAlignment = TextAlignment.Center,
                Margin = new Thickness(20, 32)
            },
            ItemTemplate = BuildTemplate()
        };
        _list.SelectionChanged += async (_, e) =>
        {
            if (e.CurrentSelection.FirstOrDefault() is not ModelRow row)
            {
                return;
            }

            _list.SelectedItem = null;
            _result.TrySetResult(row.Name);
            await Navigation.PopModalAsync();
        };

        var statusRow = new HorizontalStackLayout
        {
            Spacing = 8,
            Padding = new Thickness(16, 2, 16, 2),
            Children = { _spinner, _status }
        };
        _status.Text = Loc.T("ai_load_models", "Загрузка моделей…");

        Content = new Grid
        {
            RowDefinitions = new RowDefinitionCollection
            {
                new(GridLength.Auto),
                new(GridLength.Auto),
                new(GridLength.Auto),
                new()
            },
            Children =
            {
                header,
                search,
                statusRow,
                _list
            }
        };
        Grid.SetRow(search, 1);
        Grid.SetRow(statusRow, 2);
        Grid.SetRow(_list, 3);

        _ = LoadAsync();
    }

    public Task<string?> Result => _result.Task;

    private async Task LoadAsync()
    {
        try
        {
            var models = await _ai.GetModelsAsync();
            _all.Clear();
            foreach (var model in models
                         .Where(item => !string.IsNullOrWhiteSpace(item))
                         .Distinct(StringComparer.Ordinal)
                         .OrderBy(item => item, StringComparer.OrdinalIgnoreCase))
            {
                _all.Add(new ModelRow(model, string.Equals(model, _settings.Model, StringComparison.Ordinal)));
            }

            _spinner.IsRunning = false;
            _spinner.IsVisible = false;
            _status.Text = string.Format(
                Loc.T("ai_models_loaded_fmt", "Моделей: {0}"),
                _all.Count);
            ApplyFilter();
        }
        catch (Exception ex)
        {
            _spinner.IsRunning = false;
            _spinner.IsVisible = false;
            _status.Text = ex.Message;
            _status.TextColor = (Color)Application.Current!.Resources["Danger"];
        }
    }

    private void ApplyFilter()
    {
        _filtered.Clear();
        foreach (var row in _all)
        {
            if (string.IsNullOrWhiteSpace(_query) ||
                row.Name.Contains(_query, StringComparison.OrdinalIgnoreCase))
            {
                _filtered.Add(row);
            }
        }
    }

    private static DataTemplate BuildTemplate() => new(() =>
    {
        var name = new Label
        {
            FontSize = 14,
            VerticalOptions = LayoutOptions.Center,
            LineBreakMode = LineBreakMode.TailTruncation
        };
        name.SetBinding(Label.TextProperty, nameof(ModelRow.Name));
        name.SetDynamicResource(Label.TextColorProperty, "TextPrimary");

        var mark = new Label
        {
            FontSize = 16,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center
        };
        mark.SetBinding(Label.TextProperty, nameof(ModelRow.Mark));
        mark.SetDynamicResource(Label.TextColorProperty, "Accent");

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new(GridLength.Star), new(GridLength.Auto)
            },
            ColumnSpacing = 10,
            Padding = new Thickness(14, 11)
        };
        grid.Children.Add(name);
        grid.Children.Add(mark);
        Grid.SetColumn(mark, 1);

        var border = new Border
        {
            StrokeThickness = 0,
            Padding = 0,
            Content = grid
        };
        border.StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle
        {
            CornerRadius = 10
        };
        border.SetDynamicResource(Border.BackgroundColorProperty, "Surface");
        return border;
    });

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _result.TrySetResult(null);
    }

    private sealed record ModelRow(string Name, bool IsCurrent)
    {
        public string Mark => IsCurrent ? "✓" : string.Empty;
    }
}
