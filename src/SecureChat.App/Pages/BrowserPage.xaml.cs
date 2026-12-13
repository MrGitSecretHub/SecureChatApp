using SecureChat.App.Services;

namespace SecureChat.App.Pages;

/// <summary>Встроенный браузер на WebView: стартовый экран, явные состояния
/// загрузки/ошибки, нормализация URL и история навигации.</summary>
public partial class BrowserPage : ContentPage
{
    private const string SearchPrefix = "https://duckduckgo.com/?q=";
    private string? _currentUrl;
    private string? _lastAttemptUrl;
    private readonly List<string> _tabs = new() { string.Empty };
    private int _activeTab;
    private bool _opened;
    private IDispatcherTimer? _watchdog;

    public BrowserPage()
    {
        InitializeComponent();
        SetStateTexts();
        RebuildTabs();
        UpdateNavigationButtons();
        AddressEntry.Text = string.Empty;
        ShowStartState();
    }

    public BrowserPage(string url) : this()
    {
        AddressEntry.Text = url;
        _lastAttemptUrl = url;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (_opened)
        {
            return;
        }

        _opened = true;
        if (!string.IsNullOrWhiteSpace(AddressEntry.Text))
        {
            _ = NavigateFromAddressAsync();
        }
    }

    private void SetStateTexts()
    {
        StartTitle.Text = Loc.T("browser_start_title", "Встроенный браузер");
        StartCaption.Text = Loc.T("browser_start_caption",
            "Введите адрес или поисковый запрос. Ссылки из чатов открываются здесь.");
        ErrorTitle.Text = Loc.T("browser_error_title", "Не удалось открыть страницу");
        ErrorCaption.Text = Loc.T("browser_error_caption",
            "Проверьте подключение и адрес, затем повторите.");
    }

    private void RebuildTabs()
    {
        TabsStrip.Children.Clear();

        for (var i = 0; i < _tabs.Count; i++)
        {
            var index = i;
            var label = new Label
            {
                Text = ShortTabTitle(_tabs[i]),
                FontSize = 12,
                LineBreakMode = LineBreakMode.TailTruncation,
                VerticalOptions = LayoutOptions.Center,
                TextColor = Res(i == _activeTab ? "AccentText" : "TextPrimary")
            };
            var select = new TapGestureRecognizer();
            select.Tapped += (_, _) => SelectTab(index);
            label.GestureRecognizers.Add(select);

            var close = new Button
            {
                Text = "✕",
                FontSize = 10,
                WidthRequest = 24,
                HeightRequest = 24,
                MinimumWidthRequest = 24,
                MinimumHeightRequest = 24,
                Padding = 0,
                BackgroundColor = Colors.Transparent,
                TextColor = Res("TextMuted")
            };
            close.Clicked += (_, _) => CloseTab(index);

            var tab = new Border
            {
                StrokeThickness = i == _activeTab ? 1 : 0,
                Stroke = i == _activeTab ? Res("Accent") : Colors.Transparent,
                Padding = new Thickness(8, 2),
                BackgroundColor = Res(i == _activeTab ? "AccentSoft" : "Surface"),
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
            HeightRequest = 32,
            Padding = 0,
            BackgroundColor = Colors.Transparent,
            TextColor = Res("Accent")
        };
        add.Clicked += (_, _) => NewTab();
        TabsStrip.Children.Add(add);
    }

    private static string ShortTabTitle(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return Loc.T("browser_new_tab", "Новая вкладка");
        }

        var raw = Uri.TryCreate(url, UriKind.Absolute, out var uri)
            ? uri.Host + uri.PathAndQuery
            : url;
        return raw.Length > 26 ? raw[..26] + "…" : raw;
    }

    private void SelectTab(int index)
    {
        if (index < 0 || index >= _tabs.Count)
        {
            return;
        }

        _activeTab = index;
        RebuildTabs();
        var url = _tabs[index];
        if (string.IsNullOrWhiteSpace(url))
        {
            ShowStartState();
            return;
        }

        AddressEntry.Text = url;
        _ = NavigateAsync(url);
    }

    private void NewTab()
    {
        _tabs.Add(string.Empty);
        _activeTab = _tabs.Count - 1;
        AddressEntry.Text = string.Empty;
        ShowStartState();
        RebuildTabs();
    }

    private void CloseTab(int index)
    {
        if (index < 0 || index >= _tabs.Count)
        {
            return;
        }

        _tabs.RemoveAt(index);
        if (_tabs.Count == 0)
        {
            _tabs.Add(string.Empty);
            _activeTab = 0;
            ShowStartState();
        }
        else
        {
            _activeTab = Math.Min(_activeTab, _tabs.Count - 1);
            SelectTab(_activeTab);
        }

        RebuildTabs();
    }

    private async void OnNavigate(object? sender, EventArgs e) =>
        await NavigateFromAddressAsync();

    private async Task NavigateFromAddressAsync()
    {
        var text = AddressEntry.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var normalized = NormalizeInput(text);
        if (normalized is null)
        {
            await ShowErrorAsync(Loc.T("browser_invalid_url", "Некорректный адрес."));
            return;
        }

        AddressEntry.Text = normalized;
        _tabs[_activeTab] = normalized;
        _lastAttemptUrl = normalized;
        RebuildTabs();
        await NavigateAsync(normalized);
    }

    private static string? NormalizeInput(string text)
    {
        if (Uri.TryCreate(text, UriKind.Absolute, out var absolute) &&
            (absolute.Scheme == Uri.UriSchemeHttp || absolute.Scheme == Uri.UriSchemeHttps))
        {
            return absolute.ToString();
        }

        if (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return Uri.TryCreate(text, UriKind.Absolute, out var uri) ? uri.ToString() : null;
        }

        if (!text.Contains(' ', StringComparison.Ordinal) &&
            text.Contains('.', StringComparison.Ordinal))
        {
            return Uri.TryCreate("https://" + text, UriKind.Absolute, out var uri)
                ? uri.ToString()
                : null;
        }

        return SearchPrefix + Uri.EscapeDataString(text);
    }

    private async Task NavigateAsync(string url)
    {
        if (Connectivity.Current.NetworkAccess != NetworkAccess.Internet)
        {
            ShowErrorState(
                Loc.T("browser_offline_title", "Нет подключения к интернету"),
                Loc.T("browser_offline_caption", "Проверьте сеть и повторите."));
            return;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            await ShowErrorAsync(Loc.T("browser_invalid_url", "Некорректный адрес."));
            return;
        }

        _lastAttemptUrl = uri.ToString();
        SetLoading(true);
        ErrorState.IsVisible = false;
        StartState.IsVisible = false;

        try
        {
            BrowserWebView.Source = new UrlWebViewSource { Url = uri.ToString() };
            StartWatchdog();
        }
        catch (Exception ex)
        {
            await ShowErrorAsync(ex.Message);
        }
    }

    private void StartWatchdog()
    {
        _watchdog?.Stop();
        _watchdog = Dispatcher.CreateTimer();
        _watchdog.Interval = TimeSpan.FromSeconds(20);
        _watchdog.Tick += (_, _) =>
        {
            _watchdog?.Stop();
            if (AddressSpinner.IsRunning)
            {
                SetLoading(false);
                ShowErrorState(
                    Loc.T("browser_timeout_title", "Страница не загрузилась"),
                    Loc.T("browser_timeout_caption", "Сервер не ответил. Попробуйте снова."));
            }
        };
        _watchdog.Start();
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
        var target = _lastAttemptUrl ?? _currentUrl;
        if (string.IsNullOrWhiteSpace(target))
        {
            return;
        }

        SetLoading(true);
        ErrorState.IsVisible = false;
        BrowserWebView.Source = new UrlWebViewSource { Url = target };
        StartWatchdog();
    }

    private void OnHomeClicked(object sender, EventArgs e)
    {
        _tabs[_activeTab] = string.Empty;
        AddressEntry.Text = string.Empty;
        _currentUrl = null;
        ShowStartState();
        RebuildTabs();
    }

    private async void OnRetryClicked(object sender, EventArgs e)
    {
        var target = _lastAttemptUrl ?? _currentUrl;
        if (!string.IsNullOrWhiteSpace(target))
        {
            await NavigateAsync(target);
            return;
        }

        ShowStartState();
    }

    private async void OnOpenExternalClicked(object sender, EventArgs e)
    {
        var url = _currentUrl ?? AddressEntry.Text;
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            try
            {
                await Launcher.Default.OpenAsync(uri);
            }
            catch (Exception ex)
            {
                await DisplayAlert(Loc.T("common_error", "Ошибка"), ex.Message, "OK");
            }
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
                await DisplayAlert(
                    Loc.T("browser_menu", "Действия"),
                    Loc.T("browser_copied", "Ссылка скопирована"),
                    "OK");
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

        var url = e.Url ?? string.Empty;
        if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("about:", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("blob:", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        // mailto:, tel:, intent: и прочие схемы — во внешнее приложение.
        e.Cancel = true;
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            try
            {
                await Launcher.Default.OpenAsync(uri);
            }
            catch
            {
                // Нет приложения для этой схемы — просто игнорируем.
            }
        }
    }

    private void OnNavigated(object sender, WebNavigatedEventArgs e)
    {
        _watchdog?.Stop();
        SetLoading(false);

        if (e.Result is WebNavigationResult.Failure or WebNavigationResult.Timeout)
        {
            ShowErrorState(
                Loc.T("browser_error_title", "Не удалось открыть страницу"),
                e.Result == WebNavigationResult.Timeout
                    ? Loc.T("browser_timeout_caption", "Сервер не ответил. Попробуйте снова.")
                    : Loc.T("browser_error_caption", "Проверьте подключение и адрес, затем повторите."));
            return;
        }

        if (e.Result == WebNavigationResult.Cancel)
        {
            if (string.IsNullOrWhiteSpace(_currentUrl))
            {
                ShowStartState();
            }
            return;
        }

        ShowContentState();
        _currentUrl = e.Url;
        if (!string.IsNullOrWhiteSpace(e.Url))
        {
            _tabs[_activeTab] = e.Url;
            _lastAttemptUrl = e.Url;
            if (AddressEntry.Text != e.Url && !AddressEntry.IsFocused)
            {
                AddressEntry.Text = e.Url;
            }
            RebuildTabs();
        }

        SecurityIcon.Text = e.Url?.StartsWith("https://", StringComparison.OrdinalIgnoreCase) == true
            ? "🔒"
            : "🔓";
        SecurityIcon.TextColor = Res(e.Url?.StartsWith("https://", StringComparison.OrdinalIgnoreCase) == true
            ? "Success"
            : "Warning");
        UpdateNavigationButtons();
    }

    private void ShowStartState()
    {
        _watchdog?.Stop();
        SetLoading(false);
        StartState.IsVisible = true;
        ErrorState.IsVisible = false;
        SecurityIcon.Text = "🌐";
        SecurityIcon.TextColor = Res("TextMuted");
        UpdateNavigationButtons();
    }

    private void ShowContentState()
    {
        StartState.IsVisible = false;
        ErrorState.IsVisible = false;
    }

    private void ShowErrorState(string title, string caption)
    {
        _watchdog?.Stop();
        SetLoading(false);
        ErrorTitle.Text = title;
        ErrorCaption.Text = caption;
        StartState.IsVisible = false;
        ErrorState.IsVisible = true;
    }

    private async Task ShowErrorAsync(string message)
    {
        ShowErrorState(Loc.T("browser_error_title", "Не удалось открыть страницу"), message);
        await Task.CompletedTask;
    }

    private void SetLoading(bool loading)
    {
        AddressSpinner.IsVisible = loading;
        AddressSpinner.IsRunning = loading;
    }

    private void UpdateNavigationButtons()
    {
        foreach (var button in new[] { TopBackButton, BottomBackButton })
        {
            button.IsEnabled = BrowserWebView.CanGoBack;
        }
        foreach (var button in new[] { TopForwardButton, BottomForwardButton })
        {
            button.IsEnabled = BrowserWebView.CanGoForward;
        }
    }

    protected override bool OnBackButtonPressed()
    {
        if (BrowserWebView.CanGoBack)
        {
            BrowserWebView.GoBack();
            return true;
        }

        return base.OnBackButtonPressed();
    }

    private static Color Res(string key) =>
        (Color)Application.Current!.Resources[key];
}
