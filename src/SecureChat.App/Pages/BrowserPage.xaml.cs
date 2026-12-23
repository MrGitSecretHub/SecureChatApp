using System.Text.Json;
using SecureChat.App.Services;

namespace SecureChat.App.Pages;

/// <summary>Встроенный браузер: отдельный WebView и история на каждой вкладке,
/// стартовый экран, явные состояния загрузки/ошибки и нормализация URL.</summary>
public partial class BrowserPage : ContentPage
{
    private const string SearchPrefix = "https://yandex.ru/search/?text=";

    private sealed class BrowserTab
    {
        public BrowserTab()
        {
            View = new WebView
            {
                BackgroundColor = (Color)Application.Current!.Resources["PageBackground"],
                HorizontalOptions = LayoutOptions.Fill,
                VerticalOptions = LayoutOptions.Fill
            };
        }

        public WebView View { get; }
        public string Url { get; set; } = string.Empty;
        public string? LastAttemptUrl { get; set; }
        public bool IsLoading { get; set; }
        public bool HasError { get; set; }
        public string ErrorTitle { get; set; } = string.Empty;
        public string ErrorCaption { get; set; } = string.Empty;
    }

    private readonly List<BrowserTab> _tabs = new();
    private int _activeTab;
    private bool _opened;
    private IDispatcherTimer? _watchdog;

    private BrowserTab ActiveTab => _tabs[_activeTab];
    private WebView ActiveView => ActiveTab.View;

    public BrowserPage()
    {
        InitializeComponent();
        // Собственная панель браузера важнее системной: адресная строка
        // должна быть видна на Android, а не под nav bar оболочки.
        Shell.SetNavBarIsVisible(this, false);
        SetStateTexts();
        AddTab();
        RebuildTabs();
        AddressEntry.Text = string.Empty;
        ShowStartState();
    }

    public BrowserPage(string url) : this()
    {
        AddressEntry.Text = url;
        ActiveTab.LastAttemptUrl = url;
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
        StartTitle.Text = Loc.T("ui_003", "Браузер");
        StartCaption.Text = Loc.T("browser_start_caption",
            "Введите адрес или поисковый запрос. Ссылки из чатов открываются здесь.");
        ErrorTitle.Text = Loc.T("uc_033", "Не удалось открыть");
        ErrorCaption.Text = Loc.T("browser_error_caption",
            "Проверьте адрес и подключение, затем повторите.");
    }

    private BrowserTab AddTab()
    {
        var tab = new BrowserTab();
        tab.View.IsVisible = false;
        tab.View.Navigating += async (_, e) => await OnTabNavigatingAsync(tab, e);
        tab.View.Navigated += (_, e) => OnTabNavigated(tab, e);
        WebViewHost.Children.Add(tab.View);
        _tabs.Add(tab);
        _activeTab = _tabs.Count - 1;
        ActivateVisibleTab();
        return tab;
    }

    private void ActivateVisibleTab()
    {
        for (var i = 0; i < _tabs.Count; i++)
        {
            _tabs[i].View.IsVisible = i == _activeTab;
        }
    }

    private void RebuildTabs()
    {
        TabsStrip.Children.Clear();

        for (var i = 0; i < _tabs.Count; i++)
        {
            var index = i;
            var label = new Label
            {
                Text = ShortTabTitle(_tabs[i].Url),
                FontSize = 13,
                LineBreakMode = LineBreakMode.TailTruncation,
                VerticalOptions = LayoutOptions.Center,
                TextColor = Res(i == _activeTab ? "Accent" : "TextPrimary")
            };
            var select = new TapGestureRecognizer();
            select.Tapped += (_, _) => SelectTab(index);
            label.GestureRecognizers.Add(select);

            var close = new Button
            {
                ImageSource = "icon_close_light.png",
                WidthRequest = 26,
                HeightRequest = 26,
                MinimumWidthRequest = 26,
                MinimumHeightRequest = 26,
                Padding = 0,
                BackgroundColor = Colors.Transparent
            };
            close.Clicked += (_, _) => CloseTab(index);

            var tab = new Border
            {
                StrokeThickness = i == _activeTab ? 1 : 0,
                Stroke = i == _activeTab ? Res("Accent") : Colors.Transparent,
                Padding = new Thickness(10, 4),
                BackgroundColor = Res(i == _activeTab ? "AccentSoft" : "Surface"),
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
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
            ImageSource = "icon_plus.png",
            WidthRequest = 32,
            HeightRequest = 32,
            Padding = 0,
            BackgroundColor = Res("AccentSoft"),
            CornerRadius = 16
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
        if (index < 0 || index >= _tabs.Count || index == _activeTab)
        {
            return;
        }

        _watchdog?.Stop();
        SetLoading(false);
        _activeTab = index;
        ActivateVisibleTab();
        RebuildTabs();
        RefreshActiveTabState();
    }

    private void NewTab()
    {
        _watchdog?.Stop();
        SetLoading(false);
        AddTab();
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

        _watchdog?.Stop();
        SetLoading(false);
        var closingActive = index == _activeTab;
        var tab = _tabs[index];
        WebViewHost.Children.Remove(tab.View);
        _tabs.RemoveAt(index);

        if (_tabs.Count == 0)
        {
            AddTab();
            AddressEntry.Text = string.Empty;
            ShowStartState();
            RebuildTabs();
            return;
        }

        if (index < _activeTab)
        {
            _activeTab--;
        }
        else if (closingActive)
        {
            _activeTab = Math.Min(index, _tabs.Count - 1);
        }

        ActivateVisibleTab();
        RebuildTabs();
        RefreshActiveTabState();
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
            await ShowErrorAsync(Loc.T("browser_error_caption",
                "Проверьте адрес и подключение, затем повторите."));
            return;
        }

        AddressEntry.Text = normalized;
        ActiveTab.Url = normalized;
        ActiveTab.LastAttemptUrl = normalized;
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
                Loc.T("uc_056", "Офлайн"),
                Loc.T("browser_error_caption",
                    "Проверьте адрес и подключение, затем повторите."));
            return;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            await ShowErrorAsync(Loc.T("browser_error_caption",
                "Проверьте адрес и подключение, затем повторите."));
            return;
        }

        var tab = ActiveTab;
        tab.Url = uri.ToString();
        tab.LastAttemptUrl = uri.ToString();
        tab.HasError = false;
        tab.IsLoading = true;
        SetLoading(true);
        ErrorState.IsVisible = false;
        StartState.IsVisible = false;

        try
        {
            tab.View.Source = new UrlWebViewSource { Url = uri.ToString() };
            StartWatchdog();
        }
        catch (Exception ex)
        {
            tab.IsLoading = false;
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
            if (!ActiveTab.IsLoading)
            {
                return;
            }

            ActiveTab.IsLoading = false;
            SetLoading(false);
            var title = Loc.T("uc_033", "Не удалось открыть");
            var caption = Loc.T("browser_error_caption",
                "Проверьте адрес и подключение, затем повторите.");
            ActiveTab.HasError = true;
            ActiveTab.ErrorTitle = title;
            ActiveTab.ErrorCaption = caption;
            ShowErrorState(title, caption);
        };
        _watchdog.Start();
    }

    private async void OnBackClicked(object sender, EventArgs e)
    {
        if (ActiveView.CanGoBack)
        {
            ActiveView.GoBack();
            return;
        }

        if (Navigation.NavigationStack.Count > 1)
        {
            await Navigation.PopAsync();
            return;
        }

        if (Shell.Current is not null)
        {
            await Shell.Current.GoToAsync("..");
        }
    }

    private void OnForwardClicked(object sender, EventArgs e)
    {
        if (ActiveView.CanGoForward)
        {
            ActiveView.GoForward();
        }
    }

    private async void OnReloadClicked(object sender, EventArgs e)
    {
        var target = ActiveTab.LastAttemptUrl ?? ActiveTab.Url;
        if (string.IsNullOrWhiteSpace(target))
        {
            return;
        }

        await NavigateAsync(target);
    }

    private void OnHomeClicked(object sender, EventArgs e)
    {
        var tab = ActiveTab;
        tab.Url = string.Empty;
        tab.LastAttemptUrl = null;
        tab.HasError = false;
        tab.IsLoading = false;
        AddressEntry.Text = string.Empty;
        tab.View.Source = new UrlWebViewSource { Url = "about:blank" };
        ShowStartState();
        RebuildTabs();
    }

    private async void OnRetryClicked(object sender, EventArgs e)
    {
        var target = ActiveTab.LastAttemptUrl ?? ActiveTab.Url;
        if (!string.IsNullOrWhiteSpace(target))
        {
            await NavigateAsync(target);
            return;
        }

        ShowStartState();
    }

    private async void OnOpenExternalClicked(object sender, EventArgs e)
    {
        var url = ActiveTab.Url;
        if (string.IsNullOrWhiteSpace(url))
        {
            url = AddressEntry.Text;
        }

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
            Loc.T("browser_find", "Найти на странице"),
            Loc.T("browser_new_tab", "Новая вкладка"),
            Loc.T("browser_close_tab", "Закрыть вкладку"),
            Loc.T("browser_copy_link", "Копировать ссылку"),
            Loc.T("browser_home", "Домашняя страница"),
            Loc.T("browser_external", "Открыть в системном браузере"));

        if (string.Equals(action, Loc.T("browser_find", "Найти на странице"), StringComparison.Ordinal))
        {
            FindBar.IsVisible = true;
            FindStatus.Text = "—";
            FindEntry.Focus();
            return;
        }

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
            var url = ActiveTab.Url;
            if (string.IsNullOrWhiteSpace(url))
            {
                url = AddressEntry.Text;
            }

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

    private async Task<string?> TryEvaluateScriptAsync(string script)
    {
        if (string.IsNullOrWhiteSpace(ActiveTab.Url) ||
            ActiveView.Handler?.PlatformView is null)
        {
            return null;
        }

        try
        {
            return await ActiveView.EvaluateJavaScriptAsync(script);
        }
        catch
        {
            // WebView2 ещё не готов или страница закрыта — поиск просто недоступен.
            return null;
        }
    }

    private void OnFindCloseClicked(object sender, EventArgs e)
    {
        FindBar.IsVisible = false;
        FindEntry.Text = string.Empty;
        FindStatus.Text = "—";
        _ = TryEvaluateScriptAsync(
            "(() => { try { window.getSelection().removeAllRanges(); } catch (e) {} return true; })()");
    }

    private void OnFindTextChanged(object sender, TextChangedEventArgs e) =>
        _ = FindInPageAsync(backwards: false);

    private void OnFindNextClicked(object sender, EventArgs e) =>
        _ = FindInPageAsync(backwards: false);

    private void OnFindPreviousClicked(object sender, EventArgs e) =>
        _ = FindInPageAsync(backwards: true);

    private async Task FindInPageAsync(bool backwards)
    {
        var query = FindEntry.Text?.Trim() ?? string.Empty;
        if (query.Length == 0)
        {
            FindStatus.Text = "—";
            return;
        }

        var literal = JsonSerializer.Serialize(query);
        var script =
            $"(() => {{ try {{ window.getSelection().removeAllRanges(); }} catch (e) {{}} " +
            $"return window.find({literal}, false, {backwards.ToString().ToLowerInvariant()}, true); }})()";
        var result = await TryEvaluateScriptAsync(script);
        FindStatus.Text = string.Equals(result?.Trim(), "true", StringComparison.OrdinalIgnoreCase)
            ? "✓"
            : "—";
    }

    private async Task OnTabNavigatingAsync(BrowserTab tab, WebNavigatingEventArgs e)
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
            if (ReferenceEquals(tab, ActiveTab) && tab.IsLoading)
            {
                SetLoading(true);
            }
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

    private void OnTabNavigated(BrowserTab tab, WebNavigatedEventArgs e)
    {
        tab.IsLoading = false;
        if (ReferenceEquals(tab, ActiveTab))
        {
            _watchdog?.Stop();
            SetLoading(false);
            UpdateNavigationButtons();
        }

        if (e.Result is WebNavigationResult.Failure or WebNavigationResult.Timeout)
        {
            var title = Loc.T("uc_033", "Не удалось открыть");
            var caption = Loc.T("browser_error_caption",
                "Проверьте адрес и подключение, затем повторите.");
            tab.HasError = true;
            tab.ErrorTitle = title;
            tab.ErrorCaption = caption;
            if (ReferenceEquals(tab, ActiveTab))
            {
                ShowErrorState(title, caption);
            }
            return;
        }

        if (e.Result == WebNavigationResult.Cancel)
        {
            if (ReferenceEquals(tab, ActiveTab))
            {
                if (string.IsNullOrWhiteSpace(tab.Url))
                {
                    ShowStartState();
                }
                else
                {
                    ShowContentState();
                }
            }
            return;
        }

        if (string.Equals(e.Url, "about:blank", StringComparison.OrdinalIgnoreCase))
        {
            tab.Url = string.Empty;
            tab.HasError = false;
            if (ReferenceEquals(tab, ActiveTab))
            {
                AddressEntry.Text = string.Empty;
                ShowStartState();
            }
            RebuildTabs();
            return;
        }

        tab.HasError = false;
        tab.Url = e.Url ?? tab.Url;
        tab.LastAttemptUrl = tab.Url;
        RebuildTabs();

        if (!ReferenceEquals(tab, ActiveTab))
        {
            return;
        }

        ShowContentState();
        if (!string.IsNullOrWhiteSpace(tab.Url) && !AddressEntry.IsFocused)
        {
            AddressEntry.Text = tab.Url;
        }
        UpdateSecurityIcon(tab.Url);
        UpdateNavigationButtons();
    }

    private void RefreshActiveTabState()
    {
        var tab = ActiveTab;
        AddressEntry.Text = tab.Url;
        UpdateSecurityIcon(tab.Url);

        if (tab.HasError)
        {
            ShowErrorState(
                string.IsNullOrWhiteSpace(tab.ErrorTitle)
                    ? Loc.T("uc_033", "Не удалось открыть")
                    : tab.ErrorTitle,
                string.IsNullOrWhiteSpace(tab.ErrorCaption)
                    ? Loc.T("browser_error_caption",
                        "Проверьте адрес и подключение, затем повторите.")
                    : tab.ErrorCaption);
            return;
        }

        if (string.IsNullOrWhiteSpace(tab.Url) && !tab.IsLoading)
        {
            ShowStartState();
            return;
        }

        ShowContentState();
        SetLoading(tab.IsLoading);
        if (tab.IsLoading)
        {
            StartWatchdog();
        }
        UpdateNavigationButtons();
    }

    private void UpdateSecurityIcon(string? url)
    {
        var secure = url?.StartsWith("https://", StringComparison.OrdinalIgnoreCase) == true;
        SecurityIcon.Text = secure ? "🔒" : "🌐";
        SecurityIcon.TextColor = Res(secure ? "Success" : "TextMuted");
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
        var tab = ActiveTab;
        tab.HasError = true;
        tab.ErrorTitle = Loc.T("uc_033", "Не удалось открыть");
        tab.ErrorCaption = message;
        ShowErrorState(tab.ErrorTitle, message);
        await Task.CompletedTask;
    }

    private void SetLoading(bool loading)
    {
        AddressSpinner.IsVisible = loading;
        AddressSpinner.IsRunning = loading;
    }

    private void UpdateNavigationButtons()
    {
        var canBack = _tabs.Count > 0 && ActiveView.CanGoBack;
        var canForward = _tabs.Count > 0 && ActiveView.CanGoForward;

        // Верхняя стрелка — выход из браузера/шаг назад по истории и должна
        // быть доступна всегда; нижняя — только навигация внутри веб-страницы.
        TopBackButton.IsEnabled = true;
        BottomBackButton.IsEnabled = canBack;
        foreach (var button in new[] { TopForwardButton, BottomForwardButton })
        {
            button.IsEnabled = canForward;
        }
    }

    protected override bool OnBackButtonPressed()
    {
        if (_tabs.Count > 0 && ActiveView.CanGoBack)
        {
            ActiveView.GoBack();
            return true;
        }

        return base.OnBackButtonPressed();
    }

    private static Color Res(string key) =>
        (Color)Application.Current!.Resources[key];
}
