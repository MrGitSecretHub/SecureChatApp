using SecureChat.App.Pages;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Threading;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using SecureChat.App.Services;
using SecureChat.App.Views;
#if WINDOWS
using SecureChat.App.WinUI;
#endif

namespace SecureChat.App.Pages;

/// <summary>
/// Главный экран Windows-клиента (Discord-стиль):
/// сайдбар со списком чатов слева, открытая переписка справа.
/// </summary>
public partial class DesktopMainPage : ContentPage, IDisposable
{
    private readonly AppSession _session = AppServices.Get<AppSession>();
    private readonly AccountService _account = AppServices.Get<AccountService>();
    private readonly ChatManager _chatManager = AppServices.Get<ChatManager>();
    private readonly MediaUploadQueueService _uploadQueue = AppServices.Get<MediaUploadQueueService>();
    private readonly NotificationService _notifications = AppServices.Get<NotificationService>();
    private readonly UpdateService _updates = AppServices.Get<UpdateService>();
    private readonly ObservableCollection<ConversationVm> _conversations = new();
    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    // Вкладки («папки») считают бейджи по полному списку, поэтому держим оба среза:
    // обычные чаты (с «Избранным» во главе) и архив.
    private IReadOnlyList<StoredConversation> _regular = Array.Empty<StoredConversation>();
    private IReadOnlyList<StoredConversation> _archived = Array.Empty<StoredConversation>();
    private IReadOnlyList<StoredChatFolder> _folders = Array.Empty<StoredChatFolder>();
    private CancellationTokenSource? _toastCts;
    private CancellationTokenSource? _statusCts;
    private CancellationTokenSource? _hintCts;
    private CancellationTokenSource? _filterDebounceCts;
    private CancellationTokenSource? _refreshDebounceCts;
    private string _lastFilterSignature = string.Empty;
    private IDisposable? _shortcuts;
    private string? _selectedUsername;
    private string? _toastUsername;
    private bool _suppressSelection;
    private bool _pageVisible;
    private bool _windowActive = true;
    private bool _windowHooked;
    private bool _promptOpen;
    private bool _disposed;
    private bool _linkSubscribed;
    private bool _transfersSubscribed;
    private bool _versionSubscribed;
    private bool _processingLink;
    private bool? _compactMode;
    private double _sidebarWidth = Preferences.Get("ui.sidebarWidth", 300d);
    private double _sidebarStartWidth;

    public DesktopMainPage()
    {
        InitializeComponent();
        AddProcessStatusOverlay();

        _sidebarWidth = Math.Clamp(_sidebarWidth, 260, 460);
        var splitterPan = new PanGestureRecognizer();
        splitterPan.PanUpdated += OnSplitterPanUpdated;
        ChatSplitter.GestureRecognizers.Add(splitterPan);

        MainRoot.SizeChanged += (_, _) => ApplyResponsiveLayout();
        ApplyResponsiveLayout();

        Resources.Add("BoolToSidebarColorConverter", new BoolToSidebarColorConverter());
        Resources.Add("InvertedBoolConverter", new Views.InvertedBoolConverter());
        Resources.Add("DeliveryToDotsConverter", new Views.DeliveryToDotsConverter());

        ConversationsView.ItemsSource = _conversations;

        _chatManager.ConversationsChanged += OnConversationsChanged;
        _chatManager.MessageAdded += OnMessageAdded;
        _chatManager.Error += OnError;
        _chatManager.ConnectionStateChanged += OnConnectionStateChanged;
        _notifications.Activated += OnNotificationActivated;

        ChatHost.SettingsRequested += OnChatSettingsRequested;
        ChatHost.CloseRequested += OnChatCloseRequested;

        Loaded += OnLoaded;

        StatusPicker.Items.Add(Loc.T("vs_online", "Онлайн"));
        StatusPicker.Items.Add(Loc.T("vs_away", "Неактивен"));
        StatusPicker.Items.Add(Loc.T("vs_busy", "Занят"));

        // Индикатор соединения в шапке сайдбара
        ConnectionDot.TextColor = (Color)Application.Current!.Resources["Danger"];
    }

    /// <summary>Локализованная подпись статуса; в сессии хранятся русские значения.</summary>
    private static string StatusDisplay(string status) => status switch
    {
        "Онлайн" => Loc.T("vs_online", "Онлайн"),
        "Неактивен" => Loc.T("vs_away", "Неактивен"),
        "Занят" => Loc.T("vs_busy", "Занят"),
        _ => status
    };

    /// <summary>
    /// Узкое окно: одна колонка со списком чатов. Широкое — сайдбар + переписка.
    /// Отдельный рельс иконок убран: все его кнопки есть в шапке и нижней панели.
    /// </summary>
    private void ApplyResponsiveLayout()
    {
        if (MainRoot.Width <= 0) return;
        var compact = MainRoot.Width < 720;
        if (_compactMode == compact) return;
        _compactMode = compact;

        if (compact)
        {
            MainRoot.ColumnDefinitions = new ColumnDefinitionCollection { new() };
            SidebarPanel.SetValue(Grid.ColumnProperty, 0);
            SidebarPanel.IsVisible = true;
            ChatSplitter.IsVisible = false;
            ChatAreaPanel.IsVisible = false;
            BackToListButton.IsVisible = false;
        }
        else
        {
            MainRoot.ColumnDefinitions = new ColumnDefinitionCollection
            {
                new(_sidebarWidth), new(8), new()
            };
            SidebarPanel.SetValue(Grid.ColumnProperty, 0);
            ChatSplitter.SetValue(Grid.ColumnProperty, 1);
            ChatAreaPanel.SetValue(Grid.ColumnProperty, 2);
            SidebarPanel.IsVisible = true;
            ChatSplitter.IsVisible = true;
            ChatAreaPanel.IsVisible = true;
            BackToListButton.IsVisible = false;
        }
    }

    private void OnSplitterPanUpdated(object? sender, PanUpdatedEventArgs e)
    {
        if (_compactMode != false || MainRoot.Width <= 0 || _disposed)
        {
            return;
        }

        switch (e.StatusType)
        {
            case GestureStatus.Started:
                _sidebarStartWidth = _sidebarWidth;
                break;
            case GestureStatus.Running:
                var maxWidth = Math.Max(260, MainRoot.Width - 420);
                var next = Math.Clamp(_sidebarStartWidth + e.TotalX, 260, maxWidth);
                if (Math.Abs(next - _sidebarWidth) < 1)
                {
                    return;
                }

                _sidebarWidth = next;
                MainRoot.ColumnDefinitions[0] = new ColumnDefinition(new GridLength(next));
                Preferences.Set("ui.sidebarWidth", next);
                break;
        }
    }

    private void ShowCompactChat()
    {
        if (_compactMode != true) return;
        SidebarPanel.IsVisible = false;
        ChatAreaPanel.SetValue(Grid.ColumnProperty, 0);
        ChatAreaPanel.IsVisible = true;
        BackToListButton.IsVisible = true;
    }

    private void ShowCompactList()
    {
        if (_compactMode != true) return;
        SidebarPanel.IsVisible = true;
        ChatAreaPanel.IsVisible = false;
        BackToListButton.IsVisible = false;
    }

    private void OnBackToListClicked(object? sender, EventArgs e) => CloseChat();

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        ScreenshotProtection.Refresh();

        _pageVisible = true;
        AppServices.Get<VoiceMiniPlayer>().AttachTo(MainRoot, 0);
        UpdateHeader();
        EnsureWindowHooks();
        await RefreshAsync();
        _ = RefreshStoriesStripAsync();
        UpdateConnectionState(!_chatManager.IsOffline);

        if (_selectedUsername is not null && _session.IsAuthenticated)
        {
            await _chatManager.OpenChatAsync(_selectedUsername);
            await RefreshAsync();
        }

        if (!_linkSubscribed)
        {
            _linkSubscribed = true;
            App.PendingLinkChanged += OnPendingLinkChanged;
        }
        if (!_transfersSubscribed)
        {
            _transfersSubscribed = true;
            _chatManager.TransfersChanged += OnTransfersChanged;
            _uploadQueue.Changed += OnTransfersChanged;
            OnTransfersChanged();
        }
        await ProcessPendingLinkAsync();
        _ = MessageNotificationActionService.TryFlushPendingAsync();
        var pendingNotification = AppServices.Get<NotificationService>().ConsumePendingUsername();
        if (!string.IsNullOrWhiteSpace(pendingNotification))
        {
            await OpenChatAsync(pendingNotification);
        }

        if (!_versionSubscribed)
        {
            _versionSubscribed = true;
            _updates.StateChanged += OnVersionStateChanged;
        }
        RefreshUpdateBanner();

        // Автопроверка обновлений Windows (не чаще раза в сутки).
        _ = _updates.CheckOnStartupAsync(this);
    }

    private void OnPendingLinkChanged() =>
        MainThread.BeginInvokeOnMainThread(() => _ = ProcessPendingLinkAsync());

    private async Task ProcessPendingLinkAsync()
    {
        if (_processingLink || !App.HasPendingLink)
        {
            return;
        }

        _processingLink = true;
        try
        {
            await InviteLinkHandler.TryProcessPendingAsync(
                this,
                AppServices.Get<SpaceService>(),
                username => OpenChatAsync(username));
        }
        finally
        {
            _processingLink = false;
        }
    }


    private async Task RefreshStoriesStripAsync()
    {
        if (DesktopStoriesStrip is null) return;
        DesktopStoriesStrip.Clear();
        try
        {
            var items = (await AppServices.Get<StoryService>().GetAsync())
                .Where(s => string.IsNullOrWhiteSpace(s.SpaceId)).ToList();
            var groups = items.GroupBy(x => x.OwnerUsername, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Max(x => x.CreatedAtUnixMs));
            var any = groups.Any();
            DesktopStoriesRow.IsVisible = any;
            if (!any)
            {
                return;
            }

            foreach (var group in groups)
            {
                var list = group.OrderByDescending(x => x.CreatedAtUnixMs).ToList();
                var first = list[0];
                var unseen = list.Any(x => !x.ViewedByMe);
                var btn = new Button
                {
                    WidthRequest = 38,
                    HeightRequest = 38,
                    CornerRadius = 19,
                    Padding = 2,
                    Text = string.IsNullOrEmpty(first.Text) ? "◉" : first.Text[..1].ToUpperInvariant(),
                    TextColor = Colors.White,
                    FontSize = 12,
                    BackgroundColor = unseen
                        ? (Color?)Application.Current?.Resources["Accent"] ?? Colors.CornflowerBlue
                        : (Color?)Application.Current?.Resources["SurfaceAlt"] ?? Colors.Gray
                };
                if (!string.IsNullOrEmpty(first.AvatarBase64))
                {
                    try
                    {
                        btn.ImageSource = SafeImageSource.FromStream(() => new MemoryStream(Convert.FromBase64String(first.AvatarBase64!)));
                        btn.Text = string.Empty;
                    }
                    catch (FormatException) { }
                }
                btn.Clicked += async (_, _) => await Navigation.PushAsync(new StoryViewerPage(list, 0));
                DesktopStoriesStrip.Add(btn);
            }
        }
        catch
        {
            DesktopStoriesRow.IsVisible = false;
        }
    }

    private async void OnStoriesAddClicked(object sender, EventArgs e) =>
        await Navigation.PushAsync(new StoryCreatePage());

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _pageVisible = false;
        AppServices.Get<VoiceMiniPlayer>().DetachFrom(MainRoot);

        if (_linkSubscribed)
        {
            _linkSubscribed = false;
            App.PendingLinkChanged -= OnPendingLinkChanged;
        }

        if (_transfersSubscribed)
        {
            _transfersSubscribed = false;
            _chatManager.TransfersChanged -= OnTransfersChanged;
            _uploadQueue.Changed -= OnTransfersChanged;
        }

        if (_versionSubscribed)
        {
            _versionSubscribed = false;
            _updates.StateChanged -= OnVersionStateChanged;
        }

        if (_selectedUsername is not null)
        {
            _chatManager.CloseChat(_selectedUsername);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        _chatManager.ConversationsChanged -= OnConversationsChanged;
        _chatManager.MessageAdded -= OnMessageAdded;
        _chatManager.Error -= OnError;
        _chatManager.ConnectionStateChanged -= OnConnectionStateChanged;
        _notifications.Activated -= OnNotificationActivated;

        ChatHost.SettingsRequested -= OnChatSettingsRequested;
        ChatHost.CloseRequested -= OnChatCloseRequested;

        if (_windowHooked && Window is not null)
        {
            Window.Activated -= OnWindowActivated;
            Window.Deactivated -= OnWindowDeactivated;
        }

        _shortcuts?.Dispose();
        _toastCts?.Cancel();
        _toastCts?.Dispose();
        _statusCts?.Cancel();
        _statusCts?.Dispose();
        _hintCts?.Cancel();
        _hintCts?.Dispose();
        _filterDebounceCts?.Cancel();
        _filterDebounceCts?.Dispose();
        _refreshDebounceCts?.Cancel();
        _refreshDebounceCts?.Dispose();

        ChatHost.Close();
    }

    private void OnLoaded(object? sender, EventArgs e) => EnsureWindowHooks();

    private void EnsureWindowHooks()
    {
        if (_windowHooked || Window is null)
        {
            return;
        }

        _windowHooked = true;
        Window.Activated += OnWindowActivated;
        Window.Deactivated += OnWindowDeactivated;

#if WINDOWS
        _shortcuts = WindowShortcuts.Attach(
            Window,
            () => MainThread.BeginInvokeOnMainThread(async () => await StartNewChatAsync()),
            () => MainThread.BeginInvokeOnMainThread(CloseChat),
            () => MainThread.BeginInvokeOnMainThread(FocusSearch),
            () => MainThread.BeginInvokeOnMainThread(async () =>
                await Navigation.PushAsync(new SettingsPage())),
            () => MainThread.BeginInvokeOnMainThread(async () =>
                await Navigation.PushAsync(new SecureChat.App.Views.UserProfilePage(_session.Username))),
            () => MainThread.BeginInvokeOnMainThread(() =>
            {
                _session.ChatFolder = ChatFolders.Archive;
                ApplyFilter();
            }),
            () => MainThread.BeginInvokeOnMainThread(async () =>
                await Navigation.PushAsync(new GlobalSearchPage())));
#endif
    }

    // ================================================================
    // ШАПКА
    // ================================================================

    private void UpdateHeader()
    {
        var displayName = !string.IsNullOrWhiteSpace(_session.Nickname)
            ? _session.Nickname
            : string.IsNullOrWhiteSpace(_session.Tag) ? _session.Username : "@" + _session.Tag;
        UserLabel.Text = displayName;

        var status = _session.StatusMessage;
        UserStatusLabel.Text = StatusDisplay(status);

        StatusDot.BackgroundColor = status switch
        {
            "Неактивен" => (Color)Application.Current!.Resources["OfflineDot"],
            "Занят" => (Color)Application.Current!.Resources["Warning"],
            _ => (Color)Application.Current!.Resources["OnlineDot"]
        };

        if (!string.IsNullOrEmpty(_session.AvatarBase64))
        {
            HeaderAvatar.Source = SafeImageSource.FromStream(() =>
                new MemoryStream(Convert.FromBase64String(_session.AvatarBase64)));
        }
        else
        {
            HeaderAvatar.Source = null;
        }

        StatusPicker.SelectedIndex = status switch
        {
            "Неактивен" => 1,
            "Занят" => 2,
            _ => 0
        };
    }

    private async Task RefreshAsync()
    {
        if (_disposed || !_session.IsAuthenticated)
        {
            return;
        }

        await _refreshLock.WaitAsync();
        try
        {
            var regular = await _chatManager.GetConversationsAsync();
            if (_disposed)
            {
                return;
            }

            // «Избранное» всегда во главе списка обычных чатов.
            var selfConversation = await _chatManager.GetOrCreateSelfConversationAsync();
            var regularAll = new List<StoredConversation> { selfConversation };
            regularAll.AddRange(regular.Where(c => c.Username != ChatManager.SelfChatUsername));
            var archivedAll = await _chatManager.GetArchivedConversationsAsync();
            var hiddenAll = await _chatManager.GetHiddenConversationsAsync();
            var foldersAll = await _chatManager.GetChatFoldersAsync();

            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                _regular = regularAll;
                _archived = archivedAll;
                _folders = foldersAll;
                HiddenChatsButton.IsVisible = hiddenAll.Count > 0;
                HiddenChatsButton.Text = hiddenAll.Count > 0
                    ? $"{Loc.T("hidden_chats_title", "Скрытые чаты")} ({hiddenAll.Count})"
                    : Loc.T("hidden_chats_title", "Скрытые чаты");
                RebuildFolderChips();
                ApplyFilter();
                UpdateWindowTitle();
            });
        }
        catch (Exception ex)
        {
            await MainThread.InvokeOnMainThreadAsync(() => ShowStatus(ex.Message));
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private void ApplyFilter()
    {
        if (_disposed)
        {
            return;
        }

        var query = SearchEntry.Text?.Trim();
        var folder = _session.ChatFolder;
        var custom = ChatFolders.Find(_folders, folder);
        if (custom is null && !ChatFolders.IsFixed(folder))
        {
            // Папку удалили или переименовали — возвращаемся к «Все».
            folder = _session.ChatFolder = ChatFolders.All;
        }

        var source = folder == ChatFolders.Archive ? _archived : _regular;
        var visible = new List<StoredConversation>(source.Count);
        foreach (var conversation in source)
        {
            if (custom is not null)
            {
                if (!ChatFolders.Contains(custom, conversation))
                {
                    continue;
                }
            }
            else if (!ChatFolders.Matches(folder, conversation))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(query) &&
                !conversation.Username.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !conversation.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !(conversation.Tag?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) &&
                !conversation.LastMessage.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            visible.Add(conversation);
        }

        var signature = BuildFilterSignature(visible);
        if (signature == _lastFilterSignature)
        {
            // Список не изменился: не сбрасываем CollectionView,
            // только переносим подсветку выбранного чата.
            foreach (var vm in _conversations)
            {
                vm.IsSelected = string.Equals(
                    vm.Username, _selectedUsername, StringComparison.OrdinalIgnoreCase);
            }
            ConversationsView.SelectedItem = _selectedUsername is null
                ? null
                : _conversations.FirstOrDefault(item =>
                    string.Equals(item.Username, _selectedUsername, StringComparison.OrdinalIgnoreCase));
            return;
        }

        _lastFilterSignature = signature;
        _suppressSelection = true;
        ApplyConversations(visible);

        ConversationsView.SelectedItem = _selectedUsername is null
            ? null
            : _conversations.FirstOrDefault(item =>
                string.Equals(item.Username, _selectedUsername, StringComparison.OrdinalIgnoreCase));

        _suppressSelection = false;
        UpdateFolderTabs();
    }

    private void ApplyConversations(IReadOnlyList<StoredConversation> visible)
    {
        var desired = new HashSet<string>(
            visible.Select(item => item.Username),
            StringComparer.OrdinalIgnoreCase);

        for (var i = _conversations.Count - 1; i >= 0; i--)
        {
            if (!desired.Contains(_conversations[i].Username))
            {
                _conversations.RemoveAt(i);
            }
        }

        for (var i = 0; i < visible.Count; i++)
        {
            var source = visible[i];
            var current = -1;
            for (var j = i; j < _conversations.Count; j++)
            {
                if (string.Equals(
                        _conversations[j].Username,
                        source.Username,
                        StringComparison.OrdinalIgnoreCase))
                {
                    current = j;
                    break;
                }
            }

            if (current < 0)
            {
                _conversations.Insert(i, ConversationVm.From(source));
            }
            else if (current != i)
            {
                _conversations.Move(current, i);
            }

            _conversations[i].UpdateFrom(source);
            _conversations[i].IsSelected = string.Equals(
                source.Username, _selectedUsername, StringComparison.OrdinalIgnoreCase);
        }

        while (_conversations.Count > visible.Count)
        {
            _conversations.RemoveAt(_conversations.Count - 1);
        }
    }

    private string BuildFilterSignature(IReadOnlyList<StoredConversation> items)
    {
        var sb = new System.Text.StringBuilder(items.Count * 32);
        sb.Append(_session.ChatFolder).Append('|');
        foreach (var item in items)
        {
            sb.Append(item.Username).Append(':')
              .Append(item.LastMessageAtUnixMs).Append(':')
              .Append(item.UnreadCount).Append(':')
              .Append(item.KeysChanged ? '1' : '0').Append(':')
              .Append(item.IsMuted ? '1' : '0').Append(':')
              .Append(item.IsArchived ? '1' : '0').Append(':')
              .Append(item.LastMessage?.Length ?? 0).Append(':')
              .Append(item.Nickname).Append(':')
              .Append(item.LocalAlias).Append(':')
              .Append(item.LocalNote?.Length ?? 0).Append(':')
              .Append(item.IsFavorite ? '1' : '0').Append(':')
              .Append(item.IsPinned ? '1' : '0').Append(':')
              .Append(item.Tag).Append(':')
              .Append(item.AvatarBase64?.Length ?? 0).Append('|');
        }
        return sb.ToString();
    }

    /// <summary>Чипы пользовательских папок после фиксированных вкладок.</summary>
    private void RebuildFolderChips()
    {
        UserFolderChips.Children.Clear();
        foreach (var folder in _folders)
        {
            var chip = new Button
            {
                Text = folder.Name,
                CommandParameter = folder.Name,
                FontSize = 11,
                HeightRequest = 30,
                Padding = new Thickness(8, 2),
                CornerRadius = 14,
            };
            chip.Clicked += OnFolderClicked;
            UserFolderChips.Children.Add(chip);
        }
    }

    /// <summary>Меню управления папками: создать или открыть любую на настройку.</summary>
    private async void OnFoldersManageClicked(object sender, EventArgs e)
    {
        string create = Loc.T("rs_196", "＋ Создать папку");
        if (_folders.Count == 0)
        {
            await Navigation.PushAsync(new FolderEditPage(null));
            await RefreshAsync();
            return;
        }

        var names = _folders.Select(f => f.Name).ToArray();
        var choice = await DisplayActionSheet(
            Loc.T("dg_045", "Папки чатов"), "Отмена", null,
            names.Prepend(create).ToArray());

        if (string.IsNullOrEmpty(choice) || choice == "Отмена")
        {
            return;
        }

        var existing = string.Equals(choice, create, StringComparison.Ordinal)
            ? null
            : ChatFolders.Find(_folders, choice);
        await Navigation.PushAsync(new FolderEditPage(existing));
        await RefreshAsync();
    }

    private void UpdateWindowTitle()
    {
        if (Window is null)
        {
            return;
        }

        var unread = _regular.Sum(item => item.UnreadCount) +
                     _archived.Sum(item => item.UnreadCount);
        Window.Title = unread > 0 ? $"SecureChat ({unread})" : "SecureChat";
#if WINDOWS
        TrayService.Update(unread);
#endif
    }

    // ================================================================
    // ОТКРЫТИЕ / ЗАКРЫТИЕ ЧАТА
    // ================================================================

    public async Task OpenChatAsync(string username, string? scrollToMessageId = null)
    {
        if (_disposed || !_session.IsAuthenticated)
        {
            return;
        }

        try
        {
            _selectedUsername = username;

            await ChatHost.OpenAsync(username, scrollToMessageId);

            EmptyState.IsVisible = false;
            ChatHost.Opacity = 0;
            ChatHost.IsVisible = true;
            _ = UiMotion.ShowAsync(ChatHost, UiMotion.Normal);
            ShowCompactChat();

            await RefreshAsync();
        }
        catch (Exception ex)
        {
            CloseChat();
            ShowStatus(ex.Message);
        }
    }

    private void CloseChat()
    {
        if (_disposed)
        {
            return;
        }

        HideToast();
        ChatHost.Close();
        _ = HideChatHostAsync();
        ShowCompactList();
        _selectedUsername = null;

        _suppressSelection = true;
        ConversationsView.SelectedItem = null;
        _suppressSelection = false;
    }

    private async Task HideChatHostAsync()
    {
        await UiMotion.HideAsync(ChatHost, UiMotion.Fast);
        if (ChatHost.IsVisible)
        {
            // Пользователь успел открыть другой чат, пока шла анимация.
            return;
        }

        EmptyState.Opacity = 0;
        EmptyState.IsVisible = true;
        await UiMotion.ShowAsync(EmptyState, UiMotion.Normal);
    }

    /// <summary>Собеседник удалил чат — закрываем открытую переписку.</summary>
    public void CloseChatFromPeer()
    {
        if (_disposed)
        {
            return;
        }

        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (!_disposed)
            {
                CloseChat();
            }
        });
    }

    /// <summary>Кнопка ✕ в шапке переписки (Windows-клиент).</summary>
    private void OnChatCloseRequested() => CloseChat();

    private async Task StartNewChatAsync()
    {
        if (_promptOpen || _disposed)
        {
            return;
        }

        _promptOpen = true;
        try
        {
            var username = await DisplayPromptAsync(
                Loc.T("vs_newchat", "Новый чат"),
                Loc.T("rs_015", "Введите имя пользователя:"),
                Loc.T("vs_open", "Открыть"),
                "Отмена",
                Loc.T("rs_180", "например, bob"),
                maxLength: 32,
                keyboard: Keyboard.Text);

            if (string.IsNullOrWhiteSpace(username))
            {
                return;
            }

            var conversation = await _chatManager.AddContactAsync(username.Trim());
            await RefreshAsync();
            await OpenChatAsync(conversation.Username);
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("uc_026", "Не удалось добавить контакт"), ex.Message, "OK");
        }
        finally
        {
            _promptOpen = false;
        }
    }

    // ================================================================
    // ОБРАБОТЧИКИ
    // ================================================================

    private async void OnNewChatClicked(object sender, EventArgs e) =>
        await StartNewChatAsync();

    private async void OnSearchUsersClicked(object sender, EventArgs e) =>
        await Navigation.PushAsync(new SearchUsersPage());

    private async void OnTransfersClicked(object sender, EventArgs e) =>
        await Navigation.PushAsync(new MediaTransfersPage());

    private void OnTransfersChanged() =>
        MainThread.BeginInvokeOnMainThread(() =>
        {
            var count = _chatManager.ActiveTransfers.Count + _uploadQueue.Items.Count;
            TransfersButton.Text = count > 0 ? $"⇩{count}" : "⇩";
        });

    private async void OnInviteClicked(object sender, EventArgs e)
    {
        var options = new List<string>
        {
            Loc.T("invite_my_chat", "Моя ссылка на чат"),
            Loc.T("invite_app", "Пригласить в SecureChat"),
            Loc.T("invite_copy_app_link", "Копировать ссылку на приложение"),
            Loc.T("rs_202", "📋 Копировать ссылку"),
            Loc.T("invite_open_link", "Открыть ссылку")
        };
        if (InviteSms.IsSupported)
        {
            options.Insert(2, Loc.T("invite_sms", "Пригласить по SMS"));
        }

        var action = await DisplayActionSheet(
            Loc.T("rs_135", "Пригласить"),
            Loc.T("common_cancel", "Отмена"),
            null,
            options.ToArray());

        if (action == Loc.T("invite_my_chat", "Моя ссылка на чат"))
        {
            if (string.IsNullOrWhiteSpace(_session.Username))
            {
                return;
            }

            var link = DeepLink.BuildUserLink(_session.ServerUrl, _session.Username);
            await ShareOrCopyAsync(
                Loc.T("invite_my_chat", "Моя ссылка на чат"),
                string.Format(Loc.T("invite_chat_text", "Напиши мне в SecureChat: {0}"), link));
            return;
        }

        if (action == Loc.T("invite_app", "Пригласить в SecureChat"))
        {
            await ShareOrCopyAsync(
                Loc.T("invite_app", "Пригласить в SecureChat"),
                string.Format(Loc.T("invite_app_text", "Присоединяйся ко мне в SecureChat: {0}"),
                    DeepLink.AppInviteLink));
            return;
        }

        if (action == Loc.T("invite_sms", "Пригласить по SMS"))
        {
            var text = string.Format(
                Loc.T("invite_app_text", "Присоединяйся ко мне в SecureChat: {0}"),
                DeepLink.AppInviteLink);
            if (!await InviteSms.TrySendAsync(text))
            {
                await Clipboard.Default.SetTextAsync(text);
                await DisplayAlert(
                    Loc.T("rs_135", "Пригласить"),
                    Loc.T("fx_007", "Ссылка скопирована."),
                    "OK");
            }
            return;
        }

        if (action == Loc.T("invite_copy_app_link", "Копировать ссылку на приложение"))
        {
            await Clipboard.Default.SetTextAsync(DeepLink.AppInviteLink);
            await DisplayAlert(
                Loc.T("rs_135", "Пригласить"),
                Loc.T("fx_007", "Ссылка скопирована."),
                "OK");
            return;
        }

        if (action == Loc.T("rs_202", "📋 Копировать ссылку"))
        {
            if (string.IsNullOrWhiteSpace(_session.Username))
            {
                return;
            }

            var link = DeepLink.BuildUserLink(_session.ServerUrl, _session.Username);
            await Clipboard.Default.SetTextAsync(link);
            await DisplayAlert(
                Loc.T("rs_135", "Пригласить"),
                Loc.T("fx_007", "Ссылка скопирована."),
                "OK");
            return;
        }

        if (action == Loc.T("invite_open_link", "Открыть ссылку"))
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

            await ProcessPendingLinkAsync();
        }
    }

    private async Task ShareOrCopyAsync(string title, string text)
    {
        try
        {
            await Share.Default.RequestAsync(new ShareTextRequest
            {
                Title = title,
                Text = text
            });
        }
        catch
        {
            await Clipboard.Default.SetTextAsync(text);
            await DisplayAlert(title, Loc.T("fx_007", "Ссылка скопирована."), "OK");
        }
    }

    /// <summary>Переключение вкладки списка чатов («Все», «Непрочитанные», …).</summary>
    private void OnFolderClicked(object sender, EventArgs e)
    {
        if (sender is not Button { CommandParameter: string folder })
        {
            return;
        }

        _session.ChatFolder = folder;
        ApplyFilter();
    }

    /// <summary>Вкладки (фиксированные и папки): бейджи-счётчики и подсветка активной.</summary>
    private void UpdateFolderTabs()
    {
        Color Res(string key) => (Color)Application.Current!.Resources[key];
        var active = _session.ChatFolder;

        foreach (var button in new[]
                 {
                     FolderAllButton, FolderUnreadButton, FolderMutedButton, FolderArchiveButton,
                 }.Concat(UserFolderChips.Children.OfType<Button>()))
        {
            var folder = (string)button.CommandParameter;
            var custom = ChatFolders.Find(_folders, folder);
            button.Text = custom is not null
                ? ChatFolders.FolderTabText(custom, _regular)
                : ChatFolders.TabText(folder, _regular, _archived.Count);
            var selected = string.Equals(folder, active, StringComparison.Ordinal);
            button.BackgroundColor = selected ? Res("Accent") : Res("SurfaceAlt");
            button.TextColor = selected ? Res("AccentText") : Res("TextMuted");
        }
    }

    private async void OnConversationMenuClicked(object sender, EventArgs e)
    {
        if (sender is not Button { BindingContext: ConversationVm vm } ||
            string.IsNullOrWhiteSpace(vm.Username))
        {
            return;
        }

        // «Избранное» — служебный чат, его нельзя удалять и архивировать.
        if (string.Equals(vm.Username, ChatManager.SelfChatUsername, StringComparison.OrdinalIgnoreCase))
        {
            await DisplayAlert(Loc.T("vs_favorites", "Избранное"),
                Loc.T("dg_090", "Это служебный чат для сохранения сообщений. Его нельзя удалить или заархивировать."),
                "OK");
            return;
        }

        var pinAction = vm.IsPinned ? Loc.T("chat_unpin", "📌 Открепить чат") : Loc.T("chat_pin", "📌 Закрепить чат");
        var archiveAction = vm.IsArchived ? Loc.T("rs_205", "📤 Разархивировать") : Loc.T("rs_207", "📦 Архивировать");
        var muteAction = vm.IsMuted ? Loc.T("rs_217", "🔔 Включить звук") : Loc.T("rs_211", "🔇 Без звука");
        var protectAction = vm.IsProtected
            ? Loc.T("chat_protect_off", "🔓 Снять защиту")
            : Loc.T("chat_protect_on", "🛡 Сделать защищённым");
        var hideAction = Loc.T("chat_hide", "🙈 Скрыть чат");
        var choice = await DisplayActionSheet(vm.DisplayName, "Отмена", null,
            pinAction, archiveAction, muteAction, protectAction, hideAction,
            Loc.T("dg_097", "🧹 Удалить чат"), Loc.T("dg_098", "🧽 Очистить историю"));

        if (choice == pinAction)
        {
            await _chatManager.SetConversationPinnedAsync(vm.Username, !vm.IsPinned);
            await RefreshAsync();
        }
        else if (choice == archiveAction)
        {
            await _chatManager.ArchiveConversationAsync(vm.Username, !vm.IsArchived);
            await RefreshAsync();
        }
        else if (choice == muteAction)
        {
            await _chatManager.SetConversationMutedAsync(vm.Username, !vm.IsMuted);
            await RefreshAsync();
        }
        else if (choice == protectAction)
        {
            await _chatManager.SetConversationProtectedAsync(vm.Username, !vm.IsProtected);
            if (string.Equals(_selectedUsername, vm.Username, StringComparison.OrdinalIgnoreCase))
            {
                await OpenChatAsync(vm.Username);
            }

            await RefreshAsync();
        }
        else if (choice == hideAction)
        {
            await HideConversationAsync(vm.Username);
        }
        else if (choice == Loc.T("dg_097", "🧹 Удалить чат") || choice == Loc.T("dg_098", "🧽 Очистить историю"))
        {
            await DeleteOrClearConversationAsync(vm.Username, clearHistory: choice == Loc.T("dg_098", "🧽 Очистить историю"));
        }
    }

    private async Task HideConversationAsync(string username)
    {
        if (!await PrivacyStore.HasPasscodeAsync(AppServices.Get<SecretStore>()))
        {
            await DisplayAlert(
                Loc.T("pin_required_title", "Нужен PIN-код"),
                Loc.T("pin_required_hidden", "Установите PIN-код в настройках, чтобы скрывать чаты."),
                "OK");
            return;
        }

        await _chatManager.SetConversationHiddenAsync(username, true);
        if (string.Equals(_selectedUsername, username, StringComparison.OrdinalIgnoreCase))
        {
            CloseChat();
        }

        await RefreshAsync();
    }

    private async void OnHiddenChatsClicked(object? sender, EventArgs e)
    {
        await Navigation.PushAsync(new HiddenChatsPage(async username =>
        {
            if (Navigation.NavigationStack.Count > 1)
            {
                await Navigation.PopAsync();
            }

            await OpenChatAsync(username);
        }));
    }

    /// <summary>
    /// Удаление чата или очистка истории: сначала выбор области («для всех» /
    /// «только у себя»), затем подтверждение.
    /// </summary>
    private async Task DeleteOrClearConversationAsync(string username, bool clearHistory)
    {
        var scopeChoice = await DisplayActionSheet(
            clearHistory ? Loc.T("dg_042", "Очистить историю?") : Loc.T("dg_081", "Удалить чат?"),
            "Отмена",
            null,
            Loc.T("dg_074", "Удалить для всех"),
            clearHistory ? Loc.T("dg_073", "Только у себя") : Loc.T("dg_075", "Удалить для себя"));

        if (scopeChoice is null || scopeChoice == "Отмена")
        {
            return;
        }

        var forEveryone = string.Equals(scopeChoice, Loc.T("dg_074", "Удалить для всех"), StringComparison.OrdinalIgnoreCase);

        var confirmed = await DisplayAlert(
            clearHistory ? Loc.T("dg_041", "Очистить историю") : Loc.T("dg_080", "Удалить чат"),
            clearHistory
                ? forEveryone
                    ? string.Format(Loc.T("dg_031"), username)
                    : string.Format(Loc.T("dg_030"), username)
                : forEveryone
                    ? string.Format(Loc.T("dg_046"), username)
                    : string.Format(Loc.T("dg_086"), username),
            "Удалить", "Отмена") == true;
        if (!confirmed)
        {
            return;
        }

        bool ok;
        if (clearHistory)
        {
            ok = await _chatManager.ClearConversationAsync(username, forEveryone);
            ShowHint(ok
                ? forEveryone ? Loc.T("rs_058", "История удалена у всех") : Loc.T("rs_057", "История удалена только у вас")
                : Loc.T("rs_089", "Не удалось очистить историю"), isError: !ok);
        }
        else
        {
            ok = await _chatManager.DeleteConversationAsync(username, forEveryone);
            ShowHint(ok
                ? forEveryone ? Loc.T("rs_172", "Чат удалён у всех") : Loc.T("rs_171", "Чат удалён только у вас")
                : Loc.T("rs_098", "Не удалось удалить чат"), isError: !ok);

            if (ok && string.Equals(_selectedUsername, username, StringComparison.OrdinalIgnoreCase))
            {
                CloseChat();
            }
        }

        await RefreshAsync();
    }

    private async void OnContactsClicked(object sender, EventArgs e)
    {
        try
        {
            var username = await DisplayPromptAsync(
                Loc.T("vs_addcontact", "Добавить контакт"),
                Loc.T("rs_015", "Введите имя пользователя:"),
                Loc.T("vs_add", "Добавить"),
                "Отмена",
                Loc.T("rs_180", "например, bob"),
                maxLength: 32,
                keyboard: Keyboard.Text);

            if (string.IsNullOrWhiteSpace(username))
            {
                return;
            }

            var conversation = await _chatManager.AddContactAsync(username.Trim());
            await RefreshAsync();
            await OpenChatAsync(conversation.Username);
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("uc_026", "Не удалось добавить контакт"), ex.Message, "OK");
        }
    }

    /// <summary>Фокус на поле поиска (горячая клавиша Ctrl+F).</summary>
    private void FocusSearch()
    {
        SearchEntry.Focus();
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        _filterDebounceCts?.Cancel();
        _filterDebounceCts = new CancellationTokenSource();
        var token = _filterDebounceCts.Token;
        _ = Task.Delay(140, token).ContinueWith(task =>
        {
            if (!task.IsCanceled)
            {
                MainThread.BeginInvokeOnMainThread(ApplyFilter);
            }
        }, TaskScheduler.Default);
    }

    private async void OnGlobalSearchPressed(object sender, EventArgs e)
    {
        var query = SearchEntry.Text?.Trim() ?? string.Empty;
        await Navigation.PushAsync(new GlobalSearchPage(query));
    }

    private async void OnSpacesClicked(object sender, EventArgs e)
    {
        try
        {
            await Navigation.PushAsync(new DesktopSpacesPage());
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("uc_033", "Не удалось открыть"), ex.Message, "OK");
        }
    }

    private async void OnBrowserClicked(object sender, EventArgs e)
    {
        try
        {
            await Navigation.PushAsync(new BrowserPage());
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("uc_034", "Не удалось открыть браузер"), ex.Message, "OK");
        }
    }

    private async void OnConversationSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection ||
            e.CurrentSelection.FirstOrDefault() is not ConversationVm conversation)
        {
            return;
        }

        if (string.Equals(conversation.Username, _selectedUsername, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        await OpenChatAsync(conversation.Username);
    }

    private void OnCloseChatClicked(object sender, EventArgs e) => CloseChat();

    private async void OnAiChatClicked(object sender, EventArgs e) =>
        await Navigation.PushAsync(new AiChatPage());

    private async void OnSettingsClicked(object sender, EventArgs e) =>
        await Navigation.PushAsync(AppServices.Get<SettingsPage>());

    private async void OnMyProfileClicked(object sender, EventArgs e) =>
        await Navigation.PushAsync(AppServices.Get<SettingsPage>());

    /// <summary>Клик по карточке профиля в сайдбаре — открывает профиль и настройки.</summary>
    private async void OnLockClicked(object? sender, EventArgs e)
    {
        if (await PrivacyStore.HasPasscodeAsync(AppServices.Get<SecretStore>()))
        {
            AppLockService.LockNow();
            return;
        }

        await Navigation.PushAsync(new PinPage(PinPageMode.Setup));
    }

    private async void OnVaultClicked(object? sender, EventArgs e) =>
        await Navigation.PushAsync(new VaultPage());

    private async void OnProfileTapped(object sender, EventArgs e) =>
        await Navigation.PushAsync(AppServices.Get<SettingsPage>());

    /// <summary>Кнопка «⚙» в шапке чата — открывает профиль и настройки.</summary>
    private async void OnChatSettingsRequested() =>
        await Navigation.PushAsync(AppServices.Get<SettingsPage>());

    private async void OnLogoutClicked(object sender, EventArgs e)
    {
        var confirmed = await DisplayAlert(
            Loc.T("dg_022", "Выход"),
            Loc.T("dg_024", "Завершить сеанс? Локальная история и ключи останутся на устройстве."),
            Loc.T("dg_019", "Выйти"),
            "Отмена");

        if (!confirmed)
        {
            return;
        }

        await _chatManager.ShutdownAsync();
        await _account.LogoutAsync();
        App.SetRoot(new NavigationPage(AppServices.Get<LoginPage>()));
    }

    private void OnStatusChanged(object sender, EventArgs e)
    {
        var status = StatusPicker.SelectedIndex switch
        {
            1 => "Неактивен",
            2 => "Занят",
            _ => "Онлайн"
        };

        _session.StatusMessage = status;
        UserStatusLabel.Text = StatusDisplay(status);

        StatusDot.BackgroundColor = status switch
        {
            "Неактивен" => (Color)Application.Current!.Resources["OfflineDot"],
            "Занят" => (Color)Application.Current!.Resources["Warning"],
            _ => (Color)Application.Current!.Resources["OnlineDot"]
        };
    }

    // ================================================================
    // СОБЫТИЯ
    // ================================================================

    private void OnConversationsChanged()
    {
        _refreshDebounceCts?.Cancel();
        _refreshDebounceCts = new CancellationTokenSource();
        var token = _refreshDebounceCts.Token;
        _ = Task.Delay(120, token).ContinueWith(task =>
        {
            if (!task.IsCanceled)
            {
                MainThread.BeginInvokeOnMainThread(async () => await RefreshAsync());
            }
        }, TaskScheduler.Default);
    }

    private void OnMessageAdded(StoredMessage message, string username)
    {
        if (_disposed || message.IsMine ||
            _chatManager.IsConversationHidden(username) ||
            _chatManager.IsConversationMuted(username) ||
            DndScheduleService.IsSuppressedFor(username))
        {
            return;
        }

        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (_disposed)
            {
                return;
            }

            var isOpenAndVisible =
                _pageVisible &&
                _windowActive &&
                string.Equals(_selectedUsername, username, StringComparison.OrdinalIgnoreCase);

            if (isOpenAndVisible)
            {
                return;
            }

            var previewSource = message.IsOnce
                ? Loc.T("view_once_preview", "👁 Одноразовое сообщение")
                : _chatManager.IsConversationProtected(username)
                    ? Loc.T("protected_chat_preview", "🔒 Защищённый чат")
                    : message.Text;
            var preview = _session.ShowNotificationPreview
                ? MessagePreview.Build(previewSource)
                : Loc.T("rs_110", "Новое сообщение");
            if (_session.NotificationsEnabled)
            {
                _notifications.ShowNotification(
                    username, preview, username, 0, silent: false, NotificationKind.PrivateChat);
                ShowInAppToast(username, preview);
            }
        });
    }

    private void OnError(string message) =>
        MainThread.BeginInvokeOnMainThread(() => ShowStatus(message));

    private void OnConnectionStateChanged(bool connected) =>
        MainThread.BeginInvokeOnMainThread(() => UpdateConnectionState(connected));

    private void OnVersionStateChanged() =>
        MainThread.BeginInvokeOnMainThread(RefreshUpdateBanner);

    private async void OnUpdateBannerTapped(object? sender, TappedEventArgs e) =>
        await _updates.CheckManuallyAsync(this);

    private void RefreshUpdateBanner()
    {
        if (_updates.ServerRequiresNewerClient)
        {
            UpdateBannerLabel.Text = string.Format(
                Loc.T("version_server_requires_newer",
                    "Сервер требует версию клиента {0} или новее. Обновите приложение."),
                _updates.MinClientVersion);
            UpdateBanner.SetDynamicResource(Border.BackgroundColorProperty, "DangerSoft");
            UpdateBanner.SetDynamicResource(Border.StrokeProperty, "Danger");
            UpdateBannerLabel.SetDynamicResource(Label.TextColorProperty, "Danger");
            UpdateBanner.IsVisible = true;
            return;
        }

        if (_updates.IsUpdateAvailable)
        {
            UpdateBannerLabel.Text = string.Format(
                Loc.T("version_status_update_available", "Доступно обновление {0}"),
                _updates.LatestVersion);
            UpdateBanner.SetDynamicResource(Border.BackgroundColorProperty, "AccentSoft");
            UpdateBanner.SetDynamicResource(Border.StrokeProperty, "Accent");
            UpdateBannerLabel.SetDynamicResource(Label.TextColorProperty, "Accent");
            UpdateBanner.IsVisible = true;
            return;
        }

        UpdateBanner.IsVisible = false;
    }

    private void UpdateConnectionState(bool connected)
    {
        // Индикатор соединения в шапке сайдбара
        ConnectionDot.TextColor = connected
            ? (Color)Application.Current!.Resources["OnlineDot"]
            : (Color)Application.Current!.Resources["Danger"];

        if (connected)
        {
            HideStatus();
        }
        else
        {
            ShowOfflineStatus(
                Loc.T("rs_188", "⚡ Офлайн-режим: сообщения сохраняются и отправятся после подключения."));
        }
    }

    private void ShowOfflineStatus(string message)
    {
        _statusCts?.Cancel();
        _statusCts?.Dispose();
        _statusCts = null;

        StatusLabel.Text = message;
        StatusLabel.TextColor = (Color)Application.Current!.Resources["Warning"];
        StatusLabel.IsVisible = true;
    }

    private void ShowStatus(string message)
    {
        StatusLabel.Text = message;
        StatusLabel.TextColor = (Color)Application.Current!.Resources["Danger"];
        StatusLabel.IsVisible = true;

        _statusCts?.Cancel();
        _statusCts?.Dispose();
        _statusCts = new CancellationTokenSource();
        var token = _statusCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(7000, token);
                MainThread.BeginInvokeOnMainThread(HideStatus);
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    private void HideStatus()
    {
        _statusCts?.Cancel();
        if (!_disposed)
        {
            StatusLabel.IsVisible = false;
        }
    }

    /// <summary>Короткая подсказка о результате действия (удаление/очистка чата).</summary>
    private void ShowHint(string text, bool isError = false)
    {
        if (_disposed)
        {
            return;
        }

        HintLabel.Text = text;
        HintLabel.TextColor = isError
            ? (Color)Application.Current!.Resources["Danger"]
            : (Color)Application.Current!.Resources["TextMuted"];
        HintLabel.IsVisible = true;

        _hintCts?.Cancel();
        _hintCts = new CancellationTokenSource();
        _ = HideHintLaterAsync(isError ? 6000 : 4000, _hintCts.Token);
    }

    private async Task HideHintLaterAsync(int delayMs, CancellationToken token)
    {
        try
        {
            await Task.Delay(delayMs, token);
            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (!_disposed)
                {
                    HintLabel.IsVisible = false;
                }
            });
        }
        catch (OperationCanceledException)
        {
            // Новая подсказка заменила предыдущую.
        }
    }

    private void ShowInAppToast(string username, string text)
    {
        _toastUsername = username;
        ToastTitle.Text = username;
        ToastBody.Text = text;
        ToastInitial.Text = username.Length == 0 ? "?" : username[..1].ToUpperInvariant();
        ToastAvatar.Source = null;
        InAppToast.IsVisible = true;
        _ = UiMotion.ShowAsync(InAppToast, UiMotion.Normal);
        _ = LoadToastAvatarAsync(username);

        _toastCts?.Cancel();
        _toastCts?.Dispose();
        _toastCts = new CancellationTokenSource();
        var token = _toastCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(6000, token);
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    if (!_disposed)
                    {
                        InAppToast.IsVisible = false;
                    }
                });
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    private async Task LoadToastAvatarAsync(string username)
    {
        try
        {
            var conversation = await _chatManager.GetConversationAsync(username);
            var base64 = conversation?.AvatarBase64;
            if (string.IsNullOrWhiteSpace(base64)) return;
            var bytes = Convert.FromBase64String(base64!);
            MainThread.BeginInvokeOnMainThread(() =>
                ToastAvatar.Source = SafeImageSource.FromStream(() => new MemoryStream(bytes)));
        }
        catch { }
    }

    private void OnToastCloseClicked(object? sender, EventArgs e) => HideToast();

    private void HideToast()
    {
        _toastCts?.Cancel();
        if (!_disposed && InAppToast.IsVisible)
        {
            _ = UiMotion.HideAsync(InAppToast, UiMotion.Fast);
        }

        _toastUsername = null;
    }

    private async void OnToastTapped(object sender, TappedEventArgs e)
    {
        var username = _toastUsername;
        HideToast();

        if (username is null)
        {
            return;
        }

        if (!_pageVisible)
        {
            await Navigation.PopToRootAsync();
        }

        await OpenChatAsync(username);
    }

    private void OnNotificationActivated(string username) =>
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            if (_disposed)
            {
                return;
            }

            // Чат уже открывается по параметру; не оставляем его в очереди
            // холодного запуска, иначе он откроется повторно при следующем OnAppearing.
            AppServices.Get<NotificationService>().ConsumePendingUsername();

            if (!_pageVisible)
            {
                await Navigation.PopToRootAsync();
            }

            await OpenChatAsync(username);
        });

    private void OnWindowActivated(object? sender, EventArgs e)
    {
        _windowActive = true;

        if (!_pageVisible || _selectedUsername is null || _disposed)
        {
            return;
        }

        _ = _chatManager.OpenChatAsync(_selectedUsername);
        _ = RefreshAsync();
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        _windowActive = false;

        if (_selectedUsername is not null)
        {
            _chatManager.CloseChat(_selectedUsername);
        }
    }

    // ================================================================
    // КОНВЕРТЕРЫ
    // ================================================================

    /// <summary>true → AccentSoft (выбранный чат), false → прозрачный.</summary>
    public sealed class BoolToSidebarColorConverter : IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is bool b && b)
            {
                return (Color)Application.Current!.Resources["AccentSoft"];
            }
            return Colors.Transparent;
        }

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }


    private void AddProcessStatusOverlay()
    {
        if (MainRoot.Children.OfType<ProcessStatusView>().Any())
        {
            return;
        }
        var overlay = new ProcessStatusView();
        Grid.SetRowSpan(overlay, Math.Max(1, MainRoot.RowDefinitions.Count));
        Grid.SetColumnSpan(overlay, Math.Max(1, MainRoot.ColumnDefinitions.Count));
        MainRoot.Children.Add(overlay);
    }
}