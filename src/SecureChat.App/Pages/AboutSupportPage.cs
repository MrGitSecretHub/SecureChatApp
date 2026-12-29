using SecureChat.App.Services;

namespace SecureChat.App.Pages;

/// <summary>
/// Отдельная страница «О проекте и поддержка»: честное число звёзд GitHub,
/// ссылка на репозиторий и приглашение друзей. Никаких локальных или накрученных счётчиков.
/// </summary>
public sealed class AboutSupportPage : ContentPage
{
    private readonly GitHubStarService _stars = AppServices.Get<GitHubStarService>();
    private readonly Label _starCount = new()
    {
        Text = "…",
        FontSize = 26,
        FontAttributes = FontAttributes.Bold
    };
    private readonly Label _starHint = new()
    {
        FontSize = 12,
        LineBreakMode = LineBreakMode.WordWrap
    };
    private readonly Button _refresh = new() { Text = Loc.T("about_refresh", "Обновить счётчик") };

    public AboutSupportPage()
    {
        Title = Loc.T("about_title", "О проекте и поддержка");
        BackgroundColor = (Color)Application.Current!.Resources["PageBackground"];

        var header = new VerticalStackLayout { Spacing = 4 };
        var title = new Label
        {
            Text = Loc.T("about_project_name", "SecureChat"),
            FontSize = 22,
            FontAttributes = FontAttributes.Bold
        };
        title.SetDynamicResource(Label.TextColorProperty, "TextPrimary");
        header.Children.Add(title);
        var version = new Label
        {
            Text = string.Format(Loc.T("about_version", "Версия {0}"), AppInfo.VersionString),
            FontSize = 12
        };
        version.SetDynamicResource(Label.TextColorProperty, "TextMuted");
        header.Children.Add(version);

        var starCard = CardContent();
        var starTitle = new Label
        {
            Text = Loc.T("about_stars_title", "Звёзды на GitHub"),
            FontAttributes = FontAttributes.Bold,
            FontSize = 15
        };
        starTitle.SetDynamicResource(Label.TextColorProperty, "TextPrimary");
        _starCount.SetDynamicResource(Label.TextColorProperty, "Accent");
        _starHint.SetDynamicResource(Label.TextColorProperty, "TextMuted");
        starCard.Children.Add(starTitle);
        starCard.Children.Add(_starCount);
        starCard.Children.Add(_starHint);

        var starButton = new Button
        {
            Text = Loc.T("about_star_button", "⭐ Поставить звезду на GitHub"),
            Style = (Style)Application.Current.Resources["PrimaryButton"]
        };
        starButton.Clicked += OnStarClicked;
        starCard.Children.Add(starButton);
        _refresh.Style = (Style)Application.Current.Resources["SecondaryButton"];
        _refresh.Clicked += OnRefreshClicked;
        starCard.Children.Add(_refresh);

        var shareCard = CardContent();
        var shareTitle = new Label
        {
            Text = Loc.T("about_share_title", "Рассказать о приложении"),
            FontAttributes = FontAttributes.Bold,
            FontSize = 15
        };
        shareTitle.SetDynamicResource(Label.TextColorProperty, "TextPrimary");
        var shareHint = new Label
        {
            Text = Loc.T("about_share_hint",
                "Ссылка ведёт на страницу релизов. Поделитесь ею с теми, кому нужен мессенджер со своим сервером и E2E."),
            FontSize = 12,
            LineBreakMode = LineBreakMode.WordWrap
        };
        shareHint.SetDynamicResource(Label.TextColorProperty, "TextMuted");
        shareCard.Children.Add(shareTitle);
        shareCard.Children.Add(shareHint);

        var shareButton = new Button
        {
            Text = Loc.T("about_share_button", "Поделиться ссылкой"),
            Style = (Style)Application.Current.Resources["SecondaryButton"]
        };
        shareButton.Clicked += OnShareClicked;
        shareCard.Children.Add(shareButton);

        var copyButton = new Button
        {
            Text = Loc.T("about_copy_link", "Скопировать ссылку"),
            Style = (Style)Application.Current.Resources["SecondaryButton"]
        };
        copyButton.Clicked += OnCopyClicked;
        shareCard.Children.Add(copyButton);

        var linksCard = CardContent();
        var linksTitle = new Label
        {
            Text = Loc.T("about_links_title", "Ссылки"),
            FontAttributes = FontAttributes.Bold,
            FontSize = 15
        };
        linksTitle.SetDynamicResource(Label.TextColorProperty, "TextPrimary");
        linksCard.Children.Add(linksTitle);
        linksCard.Children.Add(LinkButton(Loc.T("about_releases", "Релизы и сборки"), _stars.ReleasesUrl));
        linksCard.Children.Add(LinkButton(Loc.T("about_docs", "Документация"), _stars.DocsUrl));
        linksCard.Children.Add(LinkButton(Loc.T("about_repo", "Репозиторий"), _stars.RepoUrl));

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Spacing = 14,
                Padding = new Thickness(16, 22),
                MaximumWidthRequest = 760,
                Children = { header, Card(starCard), Card(shareCard), Card(linksCard) }
            }
        };

        _ = LoadStarsAsync();
    }

    private static VerticalStackLayout CardContent() => new() { Spacing = 8 };

    private static Border Card(VerticalStackLayout content) => new()
    {
        Style = (Style)Application.Current!.Resources["Card"],
        Padding = 14,
        Content = content
    };

    private static Button LinkButton(string text, string url)
    {
        var button = new Button
        {
            Text = text,
            Style = (Style)Application.Current!.Resources["SecondaryButton"]
        };
        button.Clicked += async (_, _) =>
        {
            try { await Browser.OpenAsync(url, BrowserLaunchMode.SystemPreferred); }
            catch { await Shell.Current.DisplayAlert(text, url, Loc.T("common_ok", "ОК")); }
        };
        return button;
    }

    private async Task LoadStarsAsync(bool force = false)
    {
        _refresh.IsEnabled = false;
        try
        {
            var info = await _stars.GetAsync(force);
            if (info is null)
            {
                _starCount.Text = "—";
                _starHint.Text = Loc.T("about_stars_unavailable",
                    "Не удалось получить число звёзд из GitHub API. Кнопка ниже откроет репозиторий.");
                return;
            }

            _starCount.Text = "★ " + info.Stars.ToString("N0");
            _starHint.Text = Loc.T("about_stars_hint",
                "Число берётся из публичного GitHub API и кэшируется на 1 час.");
        }
        finally
        {
            _refresh.IsEnabled = true;
        }
    }

    private async void OnRefreshClicked(object? sender, EventArgs e) => await LoadStarsAsync(force: true);

    private async void OnStarClicked(object? sender, EventArgs e)
    {
        try { await Browser.OpenAsync(_stars.RepoUrl, BrowserLaunchMode.SystemPreferred); }
        catch { await DisplayAlert(Loc.T("about_title", "О проекте и поддержка"), _stars.RepoUrl, Loc.T("common_ok", "ОК")); }
    }

    private async void OnShareClicked(object? sender, EventArgs e)
    {
        var link = _stars.ReleasesUrl;
        try { await Share.Default.RequestAsync(new ShareTextRequest(link, Loc.T("about_share_title", "Рассказать о приложении"))); }
        catch { await Clipboard.Default.SetTextAsync(link); await DisplayAlert(Loc.T("about_title", "О проекте и поддержка"), link, Loc.T("common_ok", "ОК")); }
    }

    private async void OnCopyClicked(object? sender, EventArgs e)
    {
        await Clipboard.Default.SetTextAsync(_stars.ReleasesUrl);
        await DisplayAlert(Loc.T("about_title", "О проекте и поддержка"),
            Loc.T("about_link_copied", "Ссылка скопирована"), Loc.T("common_ok", "ОК"));
    }
}
