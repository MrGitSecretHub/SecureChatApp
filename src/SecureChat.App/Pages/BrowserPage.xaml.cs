using SecureChat.App.Services;

namespace SecureChat.App.Pages;

/// <summary>Встроенный браузер на WebView: открытие ссылок из чатов и сообществ.
/// На ПК — единая верхняя панель, на Android — адресная строка сверху
/// и плавающая панель навигации снизу.</summary>
public partial class BrowserPage : ContentPage
{
    private const string HomeUrl = "https://example.com";
    private string? _currentUrl;
    private readonly List<string> _tabs = new() { HomeUrl };
    private int _activeTab;
    private readonly ActivityIndicator _loading = new()
    {
        IsRunning = false,
        IsVisible = false,
        WidthRequest = 20,
        HeightRequest = 20
    };

    public BrowserPage()
    {
        InitializeComponent();
        RebuildTabs();
    }

    public BrowserPage(string url) : this()
    {
        AddressEntry.Text = url;
    }

    private void RebuildTabs()
    {
        TabsStrip.Children.Clear();

        for (var i = 0; i < _tabs.Count; i++)
        {
            var index = i;
            var title = ShortTabTitle(_tabs[i]);
            var label = new Label
            {
                Text = title,
                FontSize = 12,
                LineBreakMode = LineBreakMode.TailTruncation,
                VerticalOptions = LayoutOptions.Center,
                TextColor = (Color)Application.Current!.Resources[
                    i == _activeTab ? "AccentText" : "TextPrimary"]
            };
            var select = new TapGestureRecognizer();
            select.Tapped += (_, _) => SelectTab(index);
            label.GestureRecognizers.Add(select);

            var close = new Button
            {
                Text = "✕",
                FontSize = 11,
                WidthRequest = 22,
                Padding = 0,
                BackgroundColor = Colors.Transparent,
                TextColor = (Color)Application.Current!.Resources["TextMuted"]
            };
            close.Clicked += (_, _) => CloseTab(index);

            var tab = new Border
            {
                StrokeThickness = 0,
                Padding = new Thickness(8, 3),
                BackgroundColor = i == _activeTab
                    ? (Color)Application.Current!.Resources["Accent"]
                    : (Color)Application.Current!.Resources["Surface"],
                Content = new HorizontalStackLayout
                {
                    Spacing = 4,
                    Children = { label, close }
                }
            };
            TabsStrip.Children.Add(tab);
        }

        var add = new Button
        {
            Text = "＋",
            FontSize = 16,
            WidthRequest = 32,
            Padding = 0,
            BackgroundColor = Colors.Transparent,
            TextColor = (Color)Application.Current!.Resources["Accent"]
        };
        add.Clicked += (_, _) => NewTab();
        TabsStrip.Children.Add(add);
        TabsStrip.Children.Add(_loading);
    }

    private static string ShortTabTitle(string url)
    {
        var raw = Uri.TryCreate(url, UriKind.Absolute, out var uri)
            ? uri.Host + uri.PathAndQuery
            : url;
        return raw.Length > 26 ? raw[..26] + "…" : raw;
    }

    private void SelectTab(int index)
    {
        if (index < 0 || index >= _tabs.Count) return;
        _activeTab = index;
        AddressEntry.Text = _tabs[index];
        Navigate(_tabs[index]);
        RebuildTabs();
    }

    private void NewTab()
    {
        _tabs.Add(HomeUrl);
        _activeTab = _tabs.Count - 1;
        AddressEntry.Text = HomeUrl;
        Navigate(HomeUrl);
        RebuildTabs();
    }

    private void CloseTab(int index)
    {
        if (_tabs.Count <= 1) return;
        _tabs.RemoveAt(index);
        if (_activeTab >= _tabs.Count) _activeTab = _tabs.Count - 1;
        AddressEntry.Text = _tabs[_activeTab];
        Navigate(_tabs[_activeTab]);
        RebuildTabs();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (string.IsNullOrWhiteSpace(AddressEntry.Text))
        {
            AddressEntry.Text = HomeUrl;
        }

        Navigate(AddressEntry.Text);
    }

    private async void OnNavigate(object? sender, EventArgs e)
    {
        var text = AddressEntry.Text?.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        if (!text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !text.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (text.Contains('.', StringComparison.Ordinal) && !text.Contains(' ', StringComparison.Ordinal))
            {
                text = "https://" + text;
            }
            else
            {
                text = "https://www.google.com/search?q=" + Uri.EscapeDataString(text);
            }

            AddressEntry.Text = text;
        }

        _tabs[_activeTab] = text;
        RebuildTabs();
        _loading.IsVisible = true;
        _loading.IsRunning = true;

        try
        {
            Navigate(text);
        }
        catch (Exception ex)
        {
            await this.ShowErrorAsync(ex);
        }
    }

    private void Navigate(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            BrowserWebView.Source = new UrlWebViewSource { Url = uri.ToString() };
        }
    }

    private void OnBackClicked(object sender, EventArgs e)
    {
        if (BrowserWebView.CanGoBack)
        {
            BrowserWebView.GoBack();
        }
    }

    private void OnForwardClicked(object sender, EventArgs e)
    {
        if (BrowserWebView.CanGoForward)
        {
            BrowserWebView.GoForward();
        }
    }

    private void OnReloadClicked(object sender, EventArgs e)
    {
        BrowserWebView.Reload();
    }

    private void OnHomeClicked(object sender, EventArgs e)
    {
        AddressEntry.Text = HomeUrl;
        Navigate(HomeUrl);
    }

    private async void OnOpenExternalClicked(object sender, EventArgs e)
    {
        var url = _currentUrl ?? AddressEntry.Text;
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            await Launcher.Default.OpenAsync(uri);
        }
    }

    private async void OnMenuClicked(object sender, EventArgs e)
    {
        var action = await DisplayActionSheet(
            Loc.T("browser_menu", "Действия"),
            Loc.T("common_cancel", "Отмена"),
            null,
            Loc.T("browser_new_tab", "Новая вкладка"),
            Loc.T("browser_close_tab", "Закрыть вкладку"),
            Loc.T("browser_copy_link", "Копировать ссылку"),
            Loc.T("browser_home", "Домашняя страница"),
            Loc.T("browser_external", "Открыть в системном браузере"));

        if (string.Equals(action, Loc.T("browser_new_tab", "Новая вкладка"), StringComparison.Ordinal))
        {
            NewTab();
        }
        else if (string.Equals(action, Loc.T("browser_close_tab", "Закрыть вкладку"), StringComparison.Ordinal))
        {
            CloseTab(_activeTab);
        }
        else if (string.Equals(action, Loc.T("browser_copy_link", "Копировать ссылку"), StringComparison.Ordinal))
        {
            var url = _currentUrl ?? AddressEntry.Text;
            if (!string.IsNullOrWhiteSpace(url))
            {
                await Clipboard.Default.SetTextAsync(url);
            }
        }
        else if (string.Equals(action, Loc.T("browser_home", "Домашняя страница"), StringComparison.Ordinal))
        {
            OnHomeClicked(sender, e);
        }
        else if (string.Equals(action, Loc.T("browser_external", "Открыть в системном браузере"), StringComparison.Ordinal))
        {
            OnOpenExternalClicked(sender, e);
        }
    }

    private async void OnNavigating(object sender, WebNavigatingEventArgs e)
    {
        if (e.Cancel)
        {
            return;
        }

        // Внешние ссылки (например, Telegram) открываем системным браузером,
        // а встроенный WebView оставляем только для обычных страниц.
        if (!e.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
            !e.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            e.Cancel = true;
            if (Uri.TryCreate(e.Url, UriKind.Absolute, out var uri))
            {
                await Launcher.Default.OpenAsync(uri);
            }
        }
    }

    private void OnNavigated(object sender, WebNavigationEventArgs e)
    {
        _currentUrl = e.Url;
        if (e.Url is not null)
        {
            _tabs[_activeTab] = e.Url;
            if (AddressEntry.Text != e.Url)
            {
                AddressEntry.Text = e.Url;
            }
            RebuildTabs();
        }

        _loading.IsRunning = false;
        _loading.IsVisible = false;

        // Индикатор безопасности: замок для HTTPS, глобус для HTTP.
        SecurityIcon.Text = e.Url?.StartsWith("https://", StringComparison.OrdinalIgnoreCase) == true
            ? "🔒"
            : "🌐";

        // Доступность кнопок на обеих панелях.
        foreach (var button in new[] { TopBackButton, BottomBackButton })
        {
            button.IsEnabled = BrowserWebView.CanGoBack;
        }
        foreach (var button in new[] { TopForwardButton, BottomForwardButton })
        {
            button.IsEnabled = BrowserWebView.CanGoForward;
        }
    }
}
