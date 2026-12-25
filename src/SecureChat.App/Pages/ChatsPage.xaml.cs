using SecureChat.App.Pages;
using System;
using System.Collections.ObjectModel;
using System.Text;
using System.Threading;
using Microsoft.Maui.Controls;
using SecureChat.App.Services;
using SecureChat.App.Views;

namespace SecureChat.App.Pages;

public partial class ChatsPage : ContentPage
{
    private readonly ChatManager _chatManager = AppServices.Get<ChatManager>();
    private readonly MediaUploadQueueService _uploadQueue = AppServices.Get<MediaUploadQueueService>();
    private readonly AccountService _account = AppServices.Get<AccountService>();
    private readonly AppSession _session = AppServices.Get<AppSession>();
    private readonly UpdateService _updates = AppServices.Get<UpdateService>();
    private readonly ObservableCollection<ConversationVm> _conversations = new();
    // Полный список нужен для бейджей вкладок даже когда показан архив.
    private IReadOnlyList<StoredConversation> _regular = Array.Empty<StoredConversation>();
    private IReadOnlyList<StoredConversation> _archived = Array.Empty<StoredConversation>();
    private IReadOnlyList<StoredChatFolder> _folders = Array.Empty<StoredChatFolder>();
    private bool _subscribed;
    private bool _linkSubscribed;
    private bool _shareSubscribed;
    private readonly ToolbarItem _transfersToolbarItem;
    private bool _processingLink;
    private bool _processingShare;
    private bool _firstLoad = true;
    private string _lastConversationsSignature = string.Empty;
    private string _lastFoldersSignature = string.Empty;
    private CancellationTokenSource? _hintCts;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private CancellationTokenSource? _refreshDebounceCts;

    public ChatsPage()
    {
        InitializeComponent();
        AddProcessStatusOverlay();
        ConversationsView.ItemsSource = _conversations;

        _transfersToolbarItem = new ToolbarItem
        {
            Text = "⇩",
            Priority = 1,
            Command = new Command(async () =>
                await Navigation.PushAsync(new MediaTransfersPage()))
        };
        ToolbarItems.Add(_transfersToolbarItem);
        _chatManager.TransfersChanged += OnTransfersChanged;
        _uploadQueue.Changed += OnTransfersChanged;
        OnTransfersChanged();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        ScreenshotProtection.Refresh();
        AppServices.Get<VoiceMiniPlayer>().AttachTo(ChatsRoot, 5);
        _ = RefreshStoriesStripAsync();
        _ = RefreshContactAvatarsAsync();

        if (!_subscribed)
        {
            _subscribed = true;
            _chatManager.ConversationsChanged += OnConversationsChanged;
            _chatManager.ConversationDeleted += OnConversationDeleted;
            _chatManager.Error += OnError;
            _chatManager.ConnectionStateChanged += OnConnectionStateChanged;
            _updates.StateChanged += OnVersionStateChanged;
        }

        if (!_linkSubscribed)
        {
            _linkSubscribed = true;
            App.PendingLinkChanged += OnPendingLinkChanged;
        }

        if (!_shareSubscribed)
        {
            _shareSubscribed = true;
            App.PendingShareChanged += OnPendingShareChanged;
        }

        await RefreshAsync();
        UpdateConnectionStatus(!_chatManager.IsOffline);
        RefreshUpdateBanner();

        // Android 13+: разрешение на уведомления запрашиваем и при автовходе,
        // когда экран логина не показывался.
        AppServices.Get<NotificationService>().EnsurePermission();

        // Уведомление могло быть нажато до того, как экран чатов появился.
        var pending = AppServices.Get<NotificationService>().ConsumePendingUsername();
        if (!string.IsNullOrWhiteSpace(pending))
        {
            await Navigation.PushAsync(new ChatPage(pending));
        }

        await ProcessPendingLinkAsync();
        await ProcessPendingShareAsync();

        // Автопроверка обновлений не чаще раза в сутки.
        _ = AppServices.Get<UpdateService>().CheckOnStartupAsync(this);
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        AppServices.Get<VoiceMiniPlayer>().DetachFrom(ChatsRoot);
        _refreshDebounceCts?.Cancel();

        if (_subscribed)
        {
            _subscribed = false;
            _chatManager.ConversationsChanged -= OnConversationsChanged;
            _chatManager.ConversationDeleted -= OnConversationDeleted;
            _chatManager.Error -= OnError;
            _chatManager.ConnectionStateChanged -= OnConnectionStateChanged;
            _updates.StateChanged -= OnVersionStateChanged;
        }

        if (_linkSubscribed)
        {
            _linkSubscribed = false;
            App.PendingLinkChanged -= OnPendingLinkChanged;
        }

        if (_shareSubscribed)
        {
            _shareSubscribed = false;
            App.PendingShareChanged -= OnPendingShareChanged;
        }
    }

    private void OnPendingLinkChanged() =>
        MainThread.BeginInvokeOnMainThread(() => _ = ProcessPendingLinkAsync());

    private void OnPendingShareChanged() =>
        MainThread.BeginInvokeOnMainThread(() => _ = ProcessPendingShareAsync());

    private async Task ProcessPendingShareAsync()
    {
        if (_processingShare || !App.HasPendingShare)
        {
            return;
        }

        _processingShare = true;
        try
        {
            var files = App.TakePendingShare();
            if (files is null || files.Count == 0)
            {
                return;
            }

            var conversations = await _chatManager.GetConversationsAsync();
            if (conversations.Count == 0)
            {
                await DisplayAlert(
                    Loc.T("share_pick_chat", "Выберите чат"),
                    Loc.T("share_no_contacts", "Сначала добавьте контакт, затем поделитесь файлом."),
                    Loc.T("common_ok", "OK"));
                return;
            }

            var targets = await ForwardPickerPage.ShowAsync(
                Navigation,
                title: Loc.T("share_pick_chats", "Куда отправить"),
                hint: Loc.T("share_pick_chats_hint", "Можно выбрать несколько чатов"),
                sendActionFormat: Loc.T("share_send_fmt", "Отправить ({0})"));
            if (targets.Count == 0)
            {
                return;
            }

            var progressPage = new ShareSendingPage(targets.Count, files.Count);
            using var cts = new CancellationTokenSource();
            progressPage.CancelRequested += () =>
            {
                try { cts.Cancel(); } catch { }
            };
            await Navigation.PushModalAsync(progressPage, false);

            ShareSendResult? result = null;
            var cancelled = false;
            try
            {
                var progress = new Progress<ShareSendProgress>(p =>
                    MainThread.BeginInvokeOnMainThread(() => progressPage.Update(p)));
                result = await _chatManager.SendSharedContentAsync(
                    targets,
                    files,
                    MediaQualitySettings.Current,
                    progress,
                    cts.Token);
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }
            catch (Exception ex)
            {
                result = new ShareSendResult(0, targets.Count, 0, files.Count, ex.Message);
            }
            finally
            {
                try { await Navigation.PopModalAsync(false); } catch { }
            }

            if (cancelled)
            {
                await DisplayAlert(
                    Loc.T("share_cancelled_title", "Отправка отменена"),
                    Loc.T("share_cancelled_body", "Отправка была отменена."),
                    Loc.T("common_ok", "OK"));
                return;
            }

            if (result is null)
            {
                return;
            }

            if (result.FailedChats == 0)
            {
                await DisplayAlert(
                    Loc.T("share_sent_title", "Отправлено"),
                    string.Format(Loc.T("share_sent_body_fmt", "Отправлено в чатов: {0}."), result.SentChats),
                    Loc.T("common_ok", "OK"));
            }
            else
            {
                await DisplayAlert(
                    Loc.T("share_sent_partial_title", "Отправлено частично"),
                    string.Format(
                        Loc.T("share_sent_partial_body_fmt", "Отправлено в чатов: {0}, с ошибкой: {1}.\n{2}"),
                        result.SentChats,
                        result.FailedChats,
                        result.LastError ?? string.Empty),
                    Loc.T("common_ok", "OK"));
            }

            await RefreshAsync();
        }
        finally
        {
            _processingShare = false;
            if (App.HasPendingShare)
            {
                OnPendingShareChanged();
            }
        }
    }

    private async Task ProcessPendingLinkAsync()
    {
        if (_processingLink || !App.HasPendingLink)
        {
            return;
        }

        _processingLink = true;
        try
        {
            await InviteLinkHandler.TryProcessPendingAsync(this, AppServices.Get<SpaceService>());
        }
        finally
        {
            _processingLink = false;
        }
    }

    private void OnTransfersChanged() =>
        MainThread.BeginInvokeOnMainThread(() =>
        {
            var count = _chatManager.ActiveTransfers.Count + _uploadQueue.Items.Count;
            _transfersToolbarItem.Text = count > 0 ? $"⇩{count}" : "⇩";
        });

    private void OnConversationsChanged() => ScheduleRefresh();

    private void OnError(string message) =>
        MainThread.BeginInvokeOnMainThread(() => ShowStatus(message));

    private void OnConnectionStateChanged(bool connected) =>
        MainThread.BeginInvokeOnMainThread(() => UpdateConnectionStatus(connected));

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

    private void OnConversationDeleted(string username) => ScheduleRefresh();

    /// <summary>
    /// Пачка событий (например, синхронизация после офлайна) не должна
    /// перестраивать список на каждое сообщение.
    /// </summary>
    private void ScheduleRefresh()
    {
        _refreshDebounceCts?.Cancel();
        _refreshDebounceCts = new CancellationTokenSource();
        _ = DebounceRefreshAsync(_refreshDebounceCts.Token);
    }

    private async Task DebounceRefreshAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(120, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (token.IsCancellationRequested)
        {
            return;
        }

        await MainThread.InvokeOnMainThreadAsync(RefreshAsync);
    }

    /// <summary>Переключение вкладки списка чатов («Все», «Непрочитанные», …).</summary>
    private void OnMenuClicked(object? sender, EventArgs e)
    {
        if (Shell.Current is not null)
        {
            Shell.Current.FlyoutIsPresented = true;
        }
    }

    private void OnFolderClicked(object sender, EventArgs e)
    {
        if (sender is not Button { CommandParameter: string folder })
        {
            return;
        }

        _session.ChatFolder = folder;
        _ = RefreshAsync();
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
            button.TextColor = selected ? Res("AccentText") : Res("TextSecondary");
            button.BorderWidth = 0;
        }
    }

    private async Task ArchiveConversationAsync(string username, bool archived)
    {
        await _chatManager.ArchiveConversationAsync(username, archived);
        await RefreshAsync();
    }

    private async void OnConversationMenuClicked(object sender, EventArgs e)
    {
        if (sender is not Button { BindingContext: ConversationVm vm } ||
            string.IsNullOrWhiteSpace(vm.Username))
        {
            return;
        }

        if (string.Equals(vm.Username, ChatManager.SelfChatUsername, StringComparison.OrdinalIgnoreCase))
        {
            await DisplayAlert(Loc.T("vs_favorites", "Избранное"),
                Loc.T("dg_090", "Это служебный чат для сохранения сообщений. Его нельзя удалить или заархивировать."),
                "OK");
            return;
        }

        var rules = AppServices.Get<NotificationRulesService>();
        var pinAction = vm.IsPinned ? Loc.T("chat_unpin", "📌 Открепить чат") : Loc.T("chat_pin", "📌 Закрепить чат");
        var archiveAction = vm.IsArchived ? Loc.T("rs_205", "📤 Разархивировать") : Loc.T("rs_207", "📦 Архивировать");
        var muteAction = vm.IsMuted ? Loc.T("rs_217", "🔔 Включить звук") : Loc.T("rs_211", "🔇 Без звука");
        var keywordsAction = Loc.T("notif_keywords", "🔑 Ключевые слова");
        var priorityAction = rules.IsPriority(vm.Username)
            ? Loc.T("notif_priority_on", "⭐ Приоритетный: вкл")
            : Loc.T("notif_priority_off", "⭐ Приоритетный: выкл");
        var protectAction = vm.IsProtected
            ? Loc.T("chat_protect_off", "🔓 Снять защиту")
            : Loc.T("chat_protect_on", "🛡 Сделать защищённым");
        var hideAction = Loc.T("chat_hide", "🙈 Скрыть чат");
        var choice = await DisplayActionSheet(vm.DisplayName, "Отмена", null,
            pinAction, archiveAction, muteAction, protectAction, hideAction, keywordsAction, priorityAction,
            Loc.T("dg_097", "🧹 Удалить чат"), Loc.T("dg_098", "🧽 Очистить историю"));

        if (choice == pinAction)
        {
            await _chatManager.SetConversationPinnedAsync(vm.Username, !vm.IsPinned);
            await RefreshAsync();
        }
        else if (choice == archiveAction)
        {
            await ArchiveConversationAsync(vm.Username, !vm.IsArchived);
        }
        else if (choice == muteAction)
        {
            await _chatManager.SetConversationMutedAsync(vm.Username, !vm.IsMuted);
            await RefreshAsync();
        }
        else if (choice == protectAction)
        {
            await _chatManager.SetConversationProtectedAsync(vm.Username, !vm.IsProtected);
            await RefreshAsync();
        }
        else if (choice == hideAction)
        {
            await HideConversationAsync(vm.Username);
        }
        else if (choice == keywordsAction)
        {
            var keywords = await DisplayPromptAsync(
                Loc.T("notif_keywords", "🔑 Ключевые слова"),
                Loc.T("notif_keywords_hint", "Через запятую. Пусто — уведомлять обо всех сообщениях."),
                initialValue: rules.GetKeywords(vm.Username));
            if (keywords is not null)
            {
                rules.SetKeywords(vm.Username, keywords);
            }
        }
        else if (choice == priorityAction)
        {
            rules.SetPriority(vm.Username, !rules.IsPriority(vm.Username));
        }
        else if (choice == Loc.T("dg_097", "🧹 Удалить чат") || choice == Loc.T("dg_098", "🧽 Очистить историю"))
        {
            await DeleteOrClearConversationAsync(
                vm.Username,
                clearHistory: choice == Loc.T("dg_098", "🧽 Очистить историю"));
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
        await RefreshAsync();
    }

    private async void OnHiddenChatsClicked(object? sender, EventArgs e)
    {
        await Navigation.PushAsync(new HiddenChatsPage());
    }

    private async void OnVaultClicked(object? sender, EventArgs e)
    {
        await Navigation.PushAsync(new VaultPage());
    }

    /// <summary>
    /// Удаление чата или очистка истории: сначала выбор области («для всех» / «только у себя»), затем подтверждение.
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
                    : string.Format(Loc.T("dg_085"), username),
            "Удалить", "Отмена") == true;
        if (!confirmed)
        {
            return;
        }

        bool ok;
        if (clearHistory)
        {
            ok = await _chatManager.ClearConversationAsync(username, forEveryone);
            if (ok)
            {
                await RefreshAsync();
                ShowHint(forEveryone ? Loc.T("rs_058", "История удалена у всех") : Loc.T("rs_057", "История удалена только у вас"));
            }
            else
            {
                ShowHint(Loc.T("rs_089", "Не удалось очистить историю"), isError: true);
            }
        }
        else
        {
            ok = await _chatManager.DeleteConversationAsync(username, forEveryone);
            if (ok)
            {
                await RefreshAsync();
                ShowHint(forEveryone ? Loc.T("rs_170", "Чат удален у всех") : Loc.T("rs_169", "Чат удален только у вас"));
            }
            else
            {
                ShowHint(Loc.T("rs_098", "Не удалось удалить чат"), isError: true);
            }
        }
    }

    private void UpdateConnectionStatus(bool connected)
    {
        if (connected)
        {
            StatusLabel.IsVisible = false;
            return;
        }

        StatusLabel.Text =
            Loc.T("uc_074", "⚡ Офлайн-режим: история доступна, новые сообщения отправятся после подключения.");
        StatusLabel.TextColor = (Color)Application.Current!.Resources["Warning"];
        StatusLabel.IsVisible = true;
    }

    private async Task RefreshAsync()
    {
        await _refreshLock.WaitAsync();
        var showLoading = _firstLoad && _session.IsAuthenticated;
        if (showLoading)
        {
            ChatsLoadingOverlay.IsVisible = true;
            ChatsLoadingSpinner.IsRunning = true;
        }

        try
        {
            if (_session.IsAuthenticated)
            {
                // Независимые запросы к локальной БД выполняем параллельно —
                // это заметно ускоряет возврат в список чатов.
                var regularTask = _chatManager.GetConversationsAsync();
                var selfTask = _chatManager.GetOrCreateSelfConversationAsync();
                var archivedTask = _chatManager.GetArchivedConversationsAsync();
                var hiddenTask = _chatManager.GetHiddenConversationsAsync();
                var foldersTask = _chatManager.GetChatFoldersAsync();
                await Task.WhenAll(regularTask, selfTask, archivedTask, hiddenTask, foldersTask);

                var regular = await regularTask;
                var self = await selfTask;
                // «Избранное» (чат с самим собой) всегда показывается в начале списка.
                _regular = new[] { self }.Concat(regular
                    .Where(c => c.Username != ChatManager.SelfChatUsername))
                    .ToList();
                _archived = await archivedTask;
                var hiddenAll = await hiddenTask;
                _folders = await foldersTask;
                HiddenChatsButton.IsVisible = hiddenAll.Count > 0;
                HiddenChatsButton.Text = hiddenAll.Count > 0
                    ? $"{Loc.T("hidden_chats_title", "Скрытые чаты")} ({hiddenAll.Count})"
                    : Loc.T("hidden_chats_title", "Скрытые чаты");
                RebuildFolderChips();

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
                        if (!ChatFolders.Contains(custom, conversation)) continue;
                    }
                    else if (!ChatFolders.Matches(folder, conversation))
                    {
                        continue;
                    }

                    visible.Add(conversation);
                }

                // Если данные не изменились — не пересоздаём весь список
                // (иначе каждое входящее сообщение перерисовывало CollectionView).
                var signature = BuildConversationsSignature(visible);
                if (signature != _lastConversationsSignature)
                {
                    _lastConversationsSignature = signature;
                    ApplyConversations(visible);
                }

                UpdateFolderTabs();
            }
        }
        finally
        {
            if (showLoading)
            {
                _firstLoad = false;
                ChatsLoadingOverlay.IsVisible = false;
                ChatsLoadingSpinner.IsRunning = false;
            }

            _refreshLock.Release();
        }
    }

    /// <summary>
    /// Обновляет строки списка на месте: существующие VM получают новые
    /// данные, добавляются/удаляются только изменившиеся строки.
    /// </summary>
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
                continue;
            }

            if (current != i)
            {
                _conversations.Move(current, i);
            }

            _conversations[i].UpdateFrom(source);
        }

        while (_conversations.Count > visible.Count)
        {
            _conversations.RemoveAt(_conversations.Count - 1);
        }
    }

    private static string BuildConversationsSignature(IReadOnlyList<StoredConversation> items)
    {
        var sb = new StringBuilder(items.Count * 32);
        foreach (var item in items)
        {
            sb.Append(item.Username).Append(':')
              .Append(item.LastMessageAtUnixMs).Append(':')
              .Append(item.UnreadCount).Append(':')
              .Append(item.KeysChanged ? '1' : '0').Append(':')
              .Append(item.IsMuted ? '1' : '0').Append(':')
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
        var signature = string.Join("|", _folders.Select(folder =>
            $"{folder.Name}:{folder.Icon}:{folder.Color}:{folder.Usernames.Count}"));
        if (string.Equals(signature, _lastFoldersSignature, StringComparison.Ordinal)) return;
        _lastFoldersSignature = signature;

        UserFolderChips.Children.Clear();
        var chipStyle = Application.Current?.Resources.TryGetValue("ChipButton", out var styleValue) == true
            ? styleValue as Style
            : null;
        foreach (var folder in _folders)
        {
            var chip = new Button
            {
                Text = folder.Name,
                CommandParameter = folder.Name,
                FontSize = 13,
                HeightRequest = 34,
                Padding = new Thickness(14, 4),
                CornerRadius = 17,
                BorderWidth = 0,
            };
            if (chipStyle is not null)
            {
                chip.Style = chipStyle;
                chip.HeightRequest = 34;
                chip.Padding = new Thickness(14, 4);
                chip.CornerRadius = 17;
            }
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

    private async void OnConversationSelected(object sender, SelectionChangedEventArgs e)
    {
        if (e.CurrentSelection.FirstOrDefault() is not ConversationVm conversation)
        {
            return;
        }

        ConversationsView.SelectedItem = null;
        await Navigation.PushAsync(new ChatPage(conversation.Username));
    }

    private void OnNavPressed(object? sender, EventArgs e)
    {
        if (sender is VisualElement element)
        {
            _ = UiMotion.PressAsync(element, 0.92);
        }
    }

    private void OnNavReleased(object? sender, EventArgs e)
    {
        if (sender is VisualElement element)
        {
            _ = UiMotion.ReleaseAsync(element);
        }
    }

    /// <summary>Активная вкладка «Чаты»: возвращает список к началу.</summary>
    private void OnChatsTabClicked(object sender, EventArgs e)
    {
        if (_conversations.Count > 0)
        {
            ConversationsView.ScrollTo(0, position: ScrollToPosition.Start, animate: true);
        }
    }

    private async void OnLockClicked(object? sender, EventArgs e)
    {
        if (await PrivacyStore.HasPasscodeAsync(AppServices.Get<SecretStore>()))
        {
            AppLockService.LockNow();
            return;
        }

        await Navigation.PushAsync(new PinPage(PinPageMode.Setup));
    }

    private async void OnAddContactClicked(object sender, EventArgs e)
    {
        await Shell.Current.GoToAsync("//contacts");
    }

    private async void OnSearchMessagesPressed(object sender, EventArgs e)
    {
        var query = (sender as SearchBar)?.Text?.Trim() ?? string.Empty;
        await Navigation.PushAsync(new GlobalSearchPage(query));
    }

    private async void OnGroupsClicked(object sender, EventArgs e)
    {
        await Navigation.PushAsync(new GroupsPage());
    }

    private async void OnDiscoverClicked(object sender, EventArgs e)
    {
        await Navigation.PushAsync(new DiscoverPage());
    }

    private async void OnAiChatClicked(object sender, EventArgs e)
    {
        await Navigation.PushAsync(new AiChatPage());
    }

    private async void OnMyProfileClicked(object sender, EventArgs e)
    {
        await Navigation.PushAsync(AppServices.Get<SettingsHubPage>());
    }

    private async void OnSpacesClicked(object sender, EventArgs e)
    {
        await Navigation.PushAsync(new SpacesPage());
    }

    private async void OnBrowserClicked(object sender, EventArgs e)
    {
        await Navigation.PushAsync(new BrowserPage());
    }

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

    private void ShowStatus(string message)
    {
        StatusLabel.Text = message;
        StatusLabel.IsVisible = true;
    }

    private void ShowHint(string text, bool isError = false)
    {
        HintLabel.Text = text;
        HintLabel.TextColor = isError ? (Color)Application.Current!.Resources["Warning"] : (Color)Application.Current!.Resources["TextMuted"];
        HintLabel.IsVisible = true;

        _hintCts?.Cancel();
        _hintCts = new CancellationTokenSource();
        _ = HideHintLaterAsync(isError ? 6000 : 4000, _hintCts.Token);
    }

    private void HideHint()
    {
        _hintCts?.Cancel();
        HintLabel.IsVisible = false;
    }

    private async Task HideHintLaterAsync(int delayMs, CancellationToken token)
    {
        try
        {
            await Task.Delay(delayMs, token);
            MainThread.BeginInvokeOnMainThread(() => HintLabel.IsVisible = false);
        }
        catch (OperationCanceledException)
        {
            // Новая подсказка заменила предыдущую.
        }
    }


    private DateTimeOffset _lastProfileRefreshAt;
    private string _profileRefreshUsername = string.Empty;

    private async Task RefreshContactAvatarsAsync()
    {
        var session = AppServices.Get<AppSession>();
        if (!session.IsAuthenticated || !_chatManager.IsOnline)
        {
            return;
        }

        // Частые возвраты в список чатов не должны запускать до 30 сетевых
        // запросов профилей каждый раз — обновляем не чаще раза в 5 минут
        // (свежие изменения всё равно приходят push-событием ProfileUpdated).
        var now = DateTimeOffset.UtcNow;
        if (string.Equals(_profileRefreshUsername, session.Username, StringComparison.OrdinalIgnoreCase) &&
            now - _lastProfileRefreshAt < TimeSpan.FromMinutes(5))
        {
            return;
        }

        _profileRefreshUsername = session.Username;
        _lastProfileRefreshAt = now;
        var items = await _chatManager.GetConversationsAsync();
        foreach (var item in items
                     .Where(entry => !string.Equals(
                         entry.Username, ChatManager.SelfChatUsername, StringComparison.OrdinalIgnoreCase))
                     .OrderByDescending(entry => entry.LastMessageAtUnixMs)
                     .Take(20))
        {
            if (!_chatManager.IsOnline)
            {
                break;
            }
            await _chatManager.RefreshContactProfileAsync(item.Username);
        }
    }

    private async Task RefreshStoriesStripAsync()
    {
        if (ChatsStoriesStrip is null) return;
        ChatsStoriesStrip.Clear();
        try
        {
            var items = (await AppServices.Get<StoryService>().GetAsync())
                .Where(s => string.IsNullOrWhiteSpace(s.SpaceId)).ToList();
            var groups = items.GroupBy(s => s.OwnerUsername, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Max(s => s.CreatedAtUnixMs));

            var any = groups.Any();
            StoriesRow.IsVisible = any;
            if (!any)
            {
                return;
            }

            foreach (var group in groups)
            {
                var list = group.OrderByDescending(s => s.CreatedAtUnixMs).ToList();
                var first = list[0];
                var unseen = list.Any(s => !s.ViewedByMe);
                var btn = new Button
                {
                    WidthRequest = 48,
                    HeightRequest = 48,
                    MinimumWidthRequest = 48,
                    MinimumHeightRequest = 48,
                    CornerRadius = 24,
                    Padding = 0,
                    Text = string.IsNullOrEmpty(first.Text) ? "◉" : first.Text[..1].ToUpperInvariant(),
                    TextColor = Colors.White,
                    FontSize = 13,
                    BackgroundColor = ContactAvatar.ColorFor(first.OwnerUsername)
                };
                if (!string.IsNullOrEmpty(first.AvatarBase64))
                {
                    try
                    {
                        btn.ImageSource = SafeImageSource.FromStream(() =>
                            new MemoryStream(Convert.FromBase64String(first.AvatarBase64!)));
                        btn.Text = string.Empty;
                    }
                    catch (FormatException) { }
                }
                btn.Clicked += async (_, _) =>
                    await Navigation.PushAsync(new StoryViewerPage(list, 0));

                Brush ringBrush;
                if (unseen)
                {
                    var gradient = new LinearGradientBrush
                    {
                        StartPoint = new Point(0, 0),
                        EndPoint = new Point(1, 1),
                        GradientStops = new GradientStopCollection
                        {
                            new GradientStop((Color)Application.Current!.Resources["Accent"], 0f),
                            new GradientStop(Color.FromArgb("#A855F7"), 1f)
                        }
                    };
                    ringBrush = gradient;
                }
                else
                {
                    ringBrush = new SolidColorBrush((Color)Application.Current!.Resources["BorderColor"]);
                }

                var ring = new Border
                {
                    WidthRequest = 56,
                    HeightRequest = 56,
                    Padding = 3,
                    StrokeThickness = unseen ? 2.5 : 1,
                    Stroke = ringBrush,
                    StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 28 },
                    Content = btn
                };
                ChatsStoriesStrip.Add(ring);
            }
        }
        catch
        {
            StoriesRow.IsVisible = false;
        }
    }

    private async void OnStoriesAddClicked(object? sender, EventArgs e)
    {
        await Navigation.PushAsync(new StoryCreatePage());
    }

    private void AddProcessStatusOverlay()
    {
        if (ChatsRoot.Children.OfType<ProcessStatusView>().Any())
        {
            return;
        }
        var overlay = new ProcessStatusView();
        Grid.SetRowSpan(overlay, Math.Max(1, ChatsRoot.RowDefinitions.Count));
        Grid.SetColumnSpan(overlay, Math.Max(1, ChatsRoot.ColumnDefinitions.Count));
        ChatsRoot.Children.Add(overlay);
    }
}
