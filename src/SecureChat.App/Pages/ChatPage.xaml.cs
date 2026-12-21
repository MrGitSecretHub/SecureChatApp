using SecureChat.App.Services;

namespace SecureChat.App.Pages;

public partial class ChatPage : ContentPage
{
    private readonly string _username;
    private readonly string? _scrollToMessageId;
    private readonly IReadOnlyList<SharedIncomingFile>? _sharedFiles;
    private bool _closing;

    public ChatPage(
        string username,
        string? scrollToMessageId = null,
        IReadOnlyList<SharedIncomingFile>? sharedFiles = null)
    {
        _username = username;
        _scrollToMessageId = scrollToMessageId;
        _sharedFiles = sharedFiles;
        InitializeComponent();
        Title = username;
        Chat.CloseRequested += OnCloseRequested;
        Chat.SettingsRequested += OnSettingsRequested;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        try
        {
            CrashLog.Step($"ChatPage.OnAppearing user={_username}");
            await Chat.OpenAsync(_username, _scrollToMessageId);
            if (_sharedFiles is { Count: > 0 })
            {
                await Chat.StageSharedFilesAsync(_sharedFiles);
            }
            Title = Chat.Username ?? _username;
            CrashLog.Step("ChatPage.OpenAsync completed");
        }
        catch (InvalidOperationException ex)
        {
            // Контакт удалён, переписка очищена или ещё не загружена
            // (например, на новом устройстве без истории).
            CrashLog.Step($"ChatPage contact unavailable user={_username}: {ex.Message}");
            await CloseUnavailableChatAsync();
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
            await DisplayAlert(
                Loc.T("chat_unavailable_title", "Чат"),
                ex.Message,
                Loc.T("common_ok", "OK"));
            await PopChatAsync();
        }
    }

    private async Task CloseUnavailableChatAsync()
    {
        await DisplayAlert(
            Loc.T("chat_unavailable_title", "Чат"),
            Loc.T("chat_unavailable_body",
                "Чат недоступен: контакт не найден или переписка удалена."),
            Loc.T("common_ok", "OK"));
        await PopChatAsync();
    }

    private async Task PopChatAsync()
    {
        if (_closing || Navigation.NavigationStack.Count <= 1)
        {
            return;
        }

        _closing = true;
        try
        {
            await Navigation.PopAsync();
        }
        finally
        {
            _closing = false;
        }
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        Chat.Close();
    }

    private async void OnCloseRequested()
    {
        if (Navigation.NavigationStack.Count > 1)
        {
            await Navigation.PopAsync();
        }
    }

    private async void OnSettingsRequested() =>
        await Navigation.PushAsync(AppServices.Get<SettingsHubPage>());
}
