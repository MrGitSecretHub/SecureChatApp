using System.Collections.ObjectModel;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using SecureChat.App.Services;

namespace SecureChat.App.Pages;

public partial class ContactsPage : ContentPage
{
    private readonly ChatManager _chatManager = AppServices.Get<ChatManager>();
    private readonly ObservableCollection<ContactVm> _contacts = new();
    private bool _subscribed;

    public ContactsPage()
    {
        InitializeComponent();
        ContactsView.ItemsSource = _contacts;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        if (!_subscribed)
        {
            _subscribed = true;
            _chatManager.ConversationsChanged += OnConversationsChanged;
        }

        await RefreshAsync();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();

        if (_subscribed)
        {
            _subscribed = false;
            _chatManager.ConversationsChanged -= OnConversationsChanged;
        }
    }

    private void OnConversationsChanged() =>
        MainThread.BeginInvokeOnMainThread(async () => await RefreshAsync());

    private async Task RefreshAsync()
    {
        if (!AppServices.Get<AppSession>().IsAuthenticated)
        {
            return;
        }

        var conversations = await _chatManager.GetConversationsAsync();
        _contacts.Clear();
        foreach (var conversation in conversations.OrderBy(
                     item => item.Username,
                     StringComparer.OrdinalIgnoreCase))
        {
            _contacts.Add(new ContactVm
            {
                Username = conversation.Username,
                Nickname = conversation.Nickname,
                Tag = conversation.Tag,
                Fingerprint = conversation.Fingerprint,
                KeysChanged = conversation.KeysChanged
            });
        }
    }

    private async void OnMyQrClicked(object sender, EventArgs e)
    {
        await Navigation.PushAsync(new ContactQrPage());
    }

    private async void OnScanQrClicked(object sender, EventArgs e)
    {
        await Navigation.PushAsync(new ScanContactQrPage());
    }

    private async void OnMyLinkClicked(object sender, EventArgs e)
    {
        var session = AppServices.Get<AppSession>();
        if (string.IsNullOrWhiteSpace(session.Username))
        {
            return;
        }

        var link = DeepLink.BuildUserLink(session.ServerUrl, session.Username);
        var text = string.Format(
            Loc.T("invite_chat_text", "Напиши мне в SecureChat: {0}"), link);

        var options = new List<string>
        {
            Loc.T("common_copy", "Копировать"),
            Loc.T("qr_share", "Поделиться")
        };
        if (InviteSms.IsSupported)
        {
            options.Add(Loc.T("invite_sms", "Пригласить по SMS"));
        }

        var choice = await DisplayActionSheet(
            Loc.T("invite_my_chat", "Моя ссылка на чат"),
            Loc.T("common_cancel", "Отмена"),
            null,
            options.ToArray());
        if (choice == Loc.T("common_copy", "Копировать"))
        {
            await Clipboard.Default.SetTextAsync(text);
            await DisplayAlert(
                Loc.T("rs_135", "Пригласить"),
                Loc.T("fx_007", "Ссылка скопирована."),
                "OK");
            return;
        }

        if (choice == Loc.T("invite_sms", "Пригласить по SMS"))
        {
            await SendInviteSmsAsync(text);
            return;
        }

        if (choice == Loc.T("qr_share", "Поделиться"))
        {
            try
            {
                await Share.Default.RequestAsync(new ShareTextRequest
                {
                    Title = Loc.T("invite_my_chat", "Моя ссылка на чат"),
                    Text = text
                });
            }
            catch { }
        }
    }

    private async void OnInviteAppClicked(object sender, EventArgs e)
    {
        var text = string.Format(
            Loc.T("invite_app_text", "Присоединяйся ко мне в SecureChat: {0}"),
            DeepLink.AppInviteLink);
        var options = new List<string>
        {
            Loc.T("qr_share", "Поделиться"),
            Loc.T("common_copy", "Копировать")
        };
        if (InviteSms.IsSupported)
        {
            options.Add(Loc.T("invite_sms", "Пригласить по SMS"));
        }

        var choice = await DisplayActionSheet(
            Loc.T("invite_app", "Пригласить в SecureChat"),
            Loc.T("common_cancel", "Отмена"),
            null,
            options.ToArray());

        if (choice == Loc.T("invite_sms", "Пригласить по SMS"))
        {
            await SendInviteSmsAsync(text);
            return;
        }

        if (choice == Loc.T("common_copy", "Копировать"))
        {
            await Clipboard.Default.SetTextAsync(text);
            await DisplayAlert(
                Loc.T("invite_app", "Пригласить в SecureChat"),
                Loc.T("fx_007", "Ссылка скопирована."),
                "OK");
            return;
        }

        if (choice == Loc.T("qr_share", "Поделиться"))
        {
            try
            {
                await Share.Default.RequestAsync(new ShareTextRequest
                {
                    Title = Loc.T("invite_app", "Пригласить в SecureChat"),
                    Text = text
                });
            }
            catch
            {
                await Clipboard.Default.SetTextAsync(text);
                await DisplayAlert(
                    Loc.T("invite_app", "Пригласить в SecureChat"),
                    Loc.T("fx_007", "Ссылка скопирована."),
                    "OK");
            }
        }
    }

    private async Task SendInviteSmsAsync(string text)
    {
        if (!await InviteSms.TrySendAsync(text))
        {
            await Clipboard.Default.SetTextAsync(text);
            await DisplayAlert(
                Loc.T("rs_135", "Пригласить"),
                Loc.T("fx_007", "Ссылка скопирована."),
                "OK");
        }
    }

    private async void OnOpenInviteLinkClicked(object sender, EventArgs e)
    {
        var raw = await DisplayPromptAsync(
            Loc.T("invite_open_link", "Открыть ссылку"),
            Loc.T("invite_open_hint", "Вставьте ссылку-приглашение или ссылку на чат."),
            Loc.T("ui_097", "Открыть"),
            Loc.T("common_cancel", "Отмена"),
            keyboard: Keyboard.Url);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return;
        }

        if (!App.HandleIncomingLink(raw.Trim()))
        {
            await DisplayAlert(
                Loc.T("invite_open_link", "Открыть ссылку"),
                Loc.T("invite_invalid", "Приглашение недействительно или отозвано."),
                "OK");
            return;
        }

        await InviteLinkHandler.TryProcessPendingAsync(this, AppServices.Get<SpaceService>());
    }

    private async void OnAddClicked(object sender, EventArgs e)
    {
        var username = UsernameEntry.Text?.Trim() ?? string.Empty;
        if (username.Length < 3)
        {
            await DisplayAlert("Контакты", Loc.T("uc_005", "Введите имя пользователя."), "OK");
            return;
        }

        AddButton.IsEnabled = false;

        try
        {
            var conversation = await _chatManager.AddContactAsync(username);
            UsernameEntry.Text = string.Empty;
            await RefreshAsync();
            await Navigation.PushAsync(new ChatPage(conversation.Username));
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("uc_026", "Не удалось добавить контакт"), ex.Message, "OK");
        }
        finally
        {
            AddButton.IsEnabled = true;
        }
    }

    private async void OnContactSelected(object sender, SelectionChangedEventArgs e)
    {
        if (e.CurrentSelection.FirstOrDefault() is not ContactVm contact)
        {
            return;
        }

        ContactsView.SelectedItem = null;
        await Navigation.PushAsync(new ChatPage(contact.Username));
    }

    private async void OnOpenChatClicked(object sender, EventArgs e)
    {
        if (sender is not Button { CommandParameter: ContactVm contact })
        {
            return;
        }

        await Navigation.PushAsync(new ChatPage(contact.Username));
    }
}

public sealed class ContactVm
{
    public required string Username { get; init; }
    public string Nickname { get; init; } = string.Empty;
    public string Tag { get; init; } = string.Empty;
    public required string Fingerprint { get; init; }
    public bool KeysChanged { get; init; }
    public Color AvatarColor => SecureChat.App.Views.ContactAvatar.ColorFor(Username);

    public string Initial => string.IsNullOrWhiteSpace(Username)
        ? "?"
        : Username[..1].ToUpperInvariant();

    public string PublicTag => "@" + (string.IsNullOrWhiteSpace(Tag) ? Username : Tag);

    public string DisplayName => string.Equals(Username, ChatManager.SelfChatUsername, StringComparison.OrdinalIgnoreCase)
        ? Username
        : !string.IsNullOrWhiteSpace(Nickname)
            ? Nickname
            : PublicTag;

    /// <summary>Короткий отпечаток для компактной строки списка; полный — в чате/профиле.</summary>
    public string FingerprintShort
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Fingerprint))
            {
                return "—";
            }

            var groups = Enumerable.Range(0, (Fingerprint.Length + 3) / 4)
                .Select(i => Fingerprint.Substring(i * 4, Math.Min(4, Fingerprint.Length - i * 4)));
            var formatted = string.Join(" ", groups);
            return formatted.Length <= 27 ? formatted : formatted[..24] + "…";
        }
    }
}
