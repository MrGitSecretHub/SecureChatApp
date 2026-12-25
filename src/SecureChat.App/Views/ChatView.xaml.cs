using System.Text.Json;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Dispatching;
using SecureChat.App.Pages;
using SecureChat.App.Services;
using SecureChat.Core.Contracts;

#if ANDROID
using Android.Media;
using Android.Content;
#endif

namespace SecureChat.App.Views;

/// <summary>
/// Переписка с одним контактом. Используется и на телефоне (внутри ChatPage),
/// и в двухпанельном Windows-клиенте.
/// </summary>
public partial class ChatView : ContentView
{
    private const string ProfileTab = "profile";
    private const string MediaTab = "media";
    private const string PinnedTab = "pinned";
    private string _mediaFilter = "all";
    private string _mediaQuery = string.Empty;
    private bool _mediaGridMode;

    private static readonly string[] ReactionEmojis = { "👍", "❤️", "😂", "😮", "😢", "🔥", "👏", "🙏" };

    // Общий bounded LRU-кэш аватаров (см. AvatarImageCache).

    // Ограничение параллельной догрузки медиа, чтобы не перегрузить диск и сеть.
    private static readonly SemaphoreSlim MediaLoadLimiter = new(2);

    // Сколько последних изображений догружать при открытии чата.
    // Видео грузим только по нажатию: даже несколько роликов в памяти
    // могут привести к OOM на телефоне.
    private const int MediaLoadWindow = 8;

    private StoredConversation? _conversation;

    private readonly ChatManager _chatManager = AppServices.Get<ChatManager>();
    private readonly AppSession _session = AppServices.Get<AppSession>();
    private readonly LinkPreviewService _previewService = AppServices.Get<LinkPreviewService>();
    private readonly IAudioRecorder _audioRecorder = AppServices.Get<IAudioRecorder>();
    private readonly ObservableCollection<MessageVm> _messages = new();
    private readonly List<string> _profileAvatars = new();
    private int _profileAvatarIndex;
    private readonly List<MessageVm> _allPollVotes = new();
    private readonly ObservableCollection<MediaListItemVm> _mediaItems = new();
    private readonly ObservableCollection<MessageVm> _pinnedItems = new();
    private readonly HashSet<string> _mediaActionInProgress = new();

    private string? _username;
    private bool _subscribed;
    private bool _sending;
    private long? _ttlNext;
    private bool _sendingAttachment;

    /// <summary>Следующее сообщение (или вложение) будет одноразовым.</summary>
    private bool _viewOnceNext;
    private bool _screenshotProtection;
    private bool _suppressDraft;
    private MessageVm? _selected;
    private int _pinnedIndex;
    private bool _pinnedNavigated;
    private string _pinnedSignature = string.Empty;
    private string _pinnedSegmentsSignature = string.Empty;
    private string _messageQuery = string.Empty;
    private DateTime _lastTypingSentUtc = DateTime.MinValue;
    private CancellationTokenSource? _sendLongPressCts;
    private bool _sendLongPressTriggered;
    private CancellationTokenSource? _hintCts;
    private CancellationTokenSource? _draftCts;
    private MessageVm? _replyingTo;
    private string? _editingMessageId;
    private Point _menuPosition;
    private CancellationTokenSource? _longPressCts;

    /// <summary>Очередь отправки медиа (фото, видео, голосовые, кружки, файлы).</summary>
    private readonly ObservableCollection<PendingMediaItem> _pendingMedia = new();
    public IEnumerable<PendingMediaItem> PendingMedia => _pendingMedia;
    private readonly ObservableCollection<StagedAttachmentVm> _stagedMedia = new();
    public IEnumerable<StagedAttachmentVm> StagedMedia => _stagedMedia;
    private bool _captionAllItems;
    public bool CaptionAllItems
    {
        get => _captionAllItems;
        set => _captionAllItems = value;
    }
    private bool _processingMediaQueue;
    private MediaUploadQuality _mediaQuality = MediaQualitySettings.Current;
    private bool _queuePausedAll;

    /// <summary>Один элемент очереди отправки с прогрессом и возможностью отмены.</summary>
    public sealed class PendingMediaItem : INotifyPropertyChanged
    {
        private static readonly ImageSource PauseIcon = ImageSource.FromFile("icon_pause_light.png");
        private static readonly ImageSource ResumeIcon = ImageSource.FromFile("icon_play_light.png");

        public string Id { get; } = Guid.NewGuid().ToString("N");

        /// <summary>Получатель, для которого отправляется вложение.</summary>
        public string Username { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public string ContentType { get; set; } = string.Empty;
        public byte[] Data { get; set; } = Array.Empty<byte>();
        public string? MessageKind { get; set; }
        public long DurationMs { get; set; }

        /// <summary>Исходный файл не сжимать (документы, аудио, отредактированные изображения).</summary>
        public bool SkipCompression { get; set; }

        /// <summary>Качество сжатия, выбранное при отправке.</summary>
        public MediaUploadQuality Quality { get; set; } = MediaUploadQuality.High;

        /// <summary>Отправить как одноразовое вложение.</summary>
        public bool IsOnce { get; set; }

        /// <summary>Подпись к элементу; для альбома может быть только у первого.</summary>
        public string? Caption { get; set; }

        public string? AlbumId { get; set; }
        public int AlbumIndex { get; set; }
        public int AlbumCount { get; set; }
        public string? ReplyToMessageId { get; set; }
        public string? ReplyToText { get; set; }
        public string? ReplyToFileName { get; set; }
        public string? ReplyToSender { get; set; }

        public CancellationTokenSource Cts { get; } = new();

        private readonly object _pauseSync = new();
        private TaskCompletionSource<bool> _resumeTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _paused;
        private bool _isFailed;
        private bool _isWaitingNetwork;
        private bool _isUploading;
        private int _progress;
        private string _status = Loc.T("upload_status_preparing", "Подготовка…");

        public bool IsPaused
        {
            get
            {
                lock (_pauseSync)
                {
                    return _paused;
                }
            }
        }

        public bool IsFailed
        {
            get => _isFailed;
            private set
            {
                if (_isFailed == value) return;
                _isFailed = value;
                Notify();
                Notify(nameof(ShowPauseButton));
                Notify(nameof(CanRetry));
            }
        }

        public bool IsWaitingNetwork
        {
            get => _isWaitingNetwork;
            private set
            {
                if (_isWaitingNetwork == value) return;
                _isWaitingNetwork = value;
                Notify();
            }
        }

        public bool IsUploading
        {
            get => _isUploading;
            private set
            {
                if (_isUploading == value) return;
                _isUploading = value;
                Notify();
            }
        }

        public bool ShowPauseButton => !IsFailed;

        public bool CanRetry => IsFailed;

        public ImageSource PauseButtonIcon => IsPaused ? ResumeIcon : PauseIcon;

        public string QualityText => string.Format(
            Loc.T("upload_item_quality_fmt", "Качество: {0}"),
            MediaQualitySettings.Label(Quality));

        public string ProgressPercentText => $"{Math.Clamp(_progress, 0, 100)}%";

        public int Progress
        {
            get => _progress;
            set
            {
                var clamped = Math.Clamp(value, 0, 100);
                if (_progress == clamped) return;
                _progress = clamped;
                Notify();
                Notify(nameof(ProgressPercentText));
            }
        }

        public string Status
        {
            get => _status;
            set
            {
                if (_status == value) return;
                _status = value;
                Notify();
            }
        }

        public bool IsImage => ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase);

        public string KindIconSource => ContentType switch
        {
            var c when c.StartsWith("image/", StringComparison.OrdinalIgnoreCase) => "icon_image_light.png",
            var c when c.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) => "icon_music_light.png",
            var c when c.StartsWith("video/", StringComparison.OrdinalIgnoreCase) => "icon_video_light.png",
            _ => "icon_file_light.png"
        };

        public void SetPaused(bool paused)
        {
            TaskCompletionSource<bool>? release = null;
            lock (_pauseSync)
            {
                if (_paused == paused) return;
                _paused = paused;
                if (!paused)
                {
                    release = _resumeTcs;
                    _resumeTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                }
                else if (_resumeTcs.Task.IsCompleted)
                {
                    _resumeTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                }
            }

            release?.TrySetResult(true);
            Notify(nameof(IsPaused));
            Notify(nameof(PauseButtonIcon));
        }

        public async Task PauseGateAsync()
        {
            while (true)
            {
                Task wait;
                lock (_pauseSync)
                {
                    if (!_paused) return;
                    wait = _resumeTcs.Task;
                }

                await wait.WaitAsync(Cts.Token).ConfigureAwait(false);
            }
        }

        public void SetUploading(bool uploading) => IsUploading = uploading;

        public void MarkFailed(bool waitingNetwork, string status)
        {
            IsWaitingNetwork = waitingNetwork;
            IsFailed = true;
            IsUploading = false;
            Status = status;
        }

        public void ClearFailure()
        {
            IsFailed = false;
            IsWaitingNetwork = false;
        }

        public void PrepareRetry()
        {
            ClearFailure();
            IsUploading = true;
            Progress = 0;
            Status = Loc.T("upload_status_preparing", "Подготовка…");
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void Notify([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    private string? _scrollToMessageId;
    // Постраничная загрузка переписки: не держим в памяти сразу все сообщения.
    private const int InitialMessagePageSize = 150;
    private const int OlderMessagePageSize = 100;
    private List<StoredMessage> _sortedStored = new();
    private int _loadedStartIndex;
    private bool _loadingOlder;
    private bool _olderLoadScheduled;
    private bool _isOpening;
    // Последний видимый индекс ленты: нужен, чтобы не дёргать скролл,
    // когда пользователь читает историю выше.
    private int _lastVisibleIndex = -1;
    private int _mediaKeepFrom = -1;
    private int _mediaKeepTo = -1;
    private CancellationTokenSource? _loadingShowCts;

    private void ShowChatLoading()
    {
        CrashLog.Step("ShowChatLoading begin");
        // Не мигаем оверлеем, если чат открылся из локального кэша
        // быстрее, чем за 140 мс.
        _loadingShowCts?.Cancel();
        _loadingShowCts = new CancellationTokenSource();
        var token = _loadingShowCts.Token;
        _ = Task.Delay(140, token).ContinueWith(task =>
        {
            if (task.IsCanceled) return;
            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (token.IsCancellationRequested) return;
                ChatLoadingOverlay.Opacity = 0;
                ChatLoadingOverlay.IsVisible = true;
                ChatLoadingSpinner.IsRunning = true;
                _ = UiMotion.FadeInAsync(ChatLoadingOverlay);
            });
        }, TaskScheduler.Default);
        SetConnectionStatus(
            _chatManager.IsOnline
                ? Loc.T("chat_status_updating", "Обновление…")
                : Loc.T("chat_status_connecting", "Соединение…"));
    }

    private int MediaPrefetchCount => _session.LowResourceMode ? 2 : MediaLoadWindow;

    private void HideChatLoading()
    {
        _loadingShowCts?.Cancel();
        if (ChatLoadingOverlay.IsVisible)
        {
            _ = HideChatLoadingAsync();
        }
        else
        {
            ChatLoadingSpinner.IsRunning = false;
        }

        CrashLog.Step("HideChatLoading done");
        ApplyConnectionState(_chatManager.IsOnline, offline: _chatManager.IsOffline);
    }

    private async Task HideChatLoadingAsync()
    {
        await UiMotion.HideAsync(ChatLoadingOverlay, UiMotion.Fast);
        ChatLoadingSpinner.IsRunning = false;
    }

#if ANDROID || WINDOWS
    private readonly VoicePlaybackService _voicePlayback = AppServices.Get<VoicePlaybackService>();
#endif

    public ChatView()
    {
        InitializeComponent();
        ConfigureMediaQualityUi();
        BindingContext = this;
        SetupSendLongPress();
        MessagesView.ItemsSource = _messages;
        MediaItemsView.ItemsSource = _mediaItems;
        PinnedItemsView.ItemsSource = _pinnedItems;
        if (DeviceInfo.Platform == DevicePlatform.Android)
        {
            CloseChatButton.Text = "←";
        }
        Loaded += OnViewLoaded;
        Unloaded += OnViewUnloaded;
    }

    private void OnViewLoaded(object? sender, EventArgs e)
    {
        _session.AppearanceChanged += OnAppearanceChanged;
        _voicePlayback.StateChanged += OnGlobalVoiceStateChanged;
        OnGlobalVoiceStateChanged(this, _voicePlayback.State);
        AppServices.Get<VoiceMiniPlayer>().AttachTo(RootLayout, 0);
        ApplyWallpaper();
        UpdateScreenshotProtection();
#if WINDOWS
        EnsureWindowHooks();
#endif
    }

    private void OnViewUnloaded(object? sender, EventArgs e)
    {
        SetScreenshotProtection(false);
        _session.AppearanceChanged -= OnAppearanceChanged;
        _voicePlayback.StateChanged -= OnGlobalVoiceStateChanged;
        AppServices.Get<VoiceMiniPlayer>().DetachFrom(RootLayout);
#if WINDOWS
        // Чат закрыт — файлы, брошенные в окно, больше не должны уходить сюда.
        // Если чат ещё открыт, приём остаётся включённым.
        if (ReferenceEquals(_activeDropTarget, this) && string.IsNullOrWhiteSpace(_username))
        {
            _activeDropTarget = null;
        }
#endif
    }

    /// <summary>Обои переписки: картинка из настроек «Обои чата» + затемнение.</summary>
    private void ApplyWallpaper()
    {
        var path = _session.WallpaperPath;
        var hasWallpaper = !string.IsNullOrWhiteSpace(path) && File.Exists(path);
        WallpaperImage.IsVisible = hasWallpaper;
        WallpaperShade.IsVisible = hasWallpaper && _session.WallpaperDim;
        WallpaperImage.Source = hasWallpaper ? ImageSource.FromFile(path) : null;
    }

    private void OnAppearanceChanged() =>
        MainThread.BeginInvokeOnMainThread(() =>
        {
            ApplyWallpaper();
            foreach (var item in _messages) item.RefreshAvatarShape();
        });

    /// <summary>Кнопка 😊 — показать или скрыть панель Эмодзи/Стикеры/GIF.</summary>
    private void OnEmojiButtonClicked(object sender, EventArgs e)
    {
        AttachMenuPanel.IsVisible = false;

        if (MediaPanel.IsVisible)
        {
            MediaPanel.IsVisible = false;
            return;
        }

        // По умолчанию открываем вкладку эмодзи, как в Telegram.
        MediaPanel.IsVisible = true;
        ActivatePanelTab("Emoji");
    }

    /// <summary>Переключение вкладок панели: Эмодзи | Стикеры | GIF.</summary>
    private void OnPanelTabClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { CommandParameter: string tab })
        {
            return;
        }

        ActivatePanelTab(tab);
    }

    private void ActivatePanelTab(string tab)
    {
        EmojiTabContent.IsVisible = tab == "Emoji";
        StickerTabContent.IsVisible = tab == "Stickers";
        GifTabContent.IsVisible = tab == "Gifs";
        PacksTabContent.IsVisible = tab == "Packs";

        StyleTabButton(EmojiTabButton, tab == "Emoji");
        StyleTabButton(StickerTabButton, tab == "Stickers");
        StyleTabButton(GifTabButton, tab == "Gifs");
        StyleTabButton(PacksTabButton, tab == "Packs");

        if (tab == "Gifs")
        {
            // GIF собираются из уже загруженной истории — быстрее успеть показать.
            _ = RefreshGifPanelAsync();
        }
        else if (tab == "Packs")
        {
            _ = PacksTabContent.ReloadAsync();
        }
    }

    /// <summary>Импорт своих GIF или картинок-стикеров в локальный пак.</summary>
    private async void OnCustomPackImportRequested(string packKind)
    {
        try
        {
            var files = (await FilePicker.Default.PickMultipleAsync(
                new PickOptions
                {
                    PickerTitle = packKind == CustomPackService.GifPackKind
                        ? Loc.T("rs_031", "Выберите свои GIF")
                        : Loc.T("rs_032", "Выберите свои стикеры (PNG, WebP, JPG)"),
                    FileTypes = FilePickerFileType.Images
                })).ToList();

            if (files.Count == 0)
            {
                return;
            }

            var service = AppServices.Get<CustomPackService>();
            var imported = 0;
            foreach (var file in files)
            {
                try
                {
                    await using var stream = await file.OpenReadAsync();
                    using var buffer = new MemoryStream();
                    await stream.CopyToAsync(buffer);
                    var data = buffer.ToArray();
                    if (data.Length == 0 || data.Length > CustomPackService.MaxItemBytes)
                    {
                        continue;
                    }

                    var contentType = string.IsNullOrWhiteSpace(file.ContentType)
                        ? "application/octet-stream"
                        : file.ContentType;
                    await service.ImportAsync(
                        packKind,
                        CustomPackService.DefaultPackName(packKind),
                        [(file.FileName ?? "file", contentType, data)]);
                    imported++;
                }
                catch (Exception ex)
                {
                    ShowHint(string.Format(Loc.T("uc_032"), file.FileName, ex.Message), isError: true);
                }
            }

            if (imported > 0)
            {
                await PacksTabContent.ReloadAsync();
                ShowHint(string.Format(Loc.T("uc_013"), imported), isError: false);
            }
        }
        catch
        {
            // Отмена выбора — не ошибка.
        }
    }

    /// <summary>GIF-стикер GIPHY: отправляем как шифрованное вложение.</summary>
    private async void OnStickerMediaPicked(StickerPickerView.StickerMedia media)
    {
        var user = _username;
        if (user is null || _sendingAttachment || media.Bytes is not { Length: > 0 })
        {
            return;
        }

        _sendingAttachment = true;
        try
        {
            MediaPanel.IsVisible = false;

            var reply = _replyingTo;
            _replyingTo = null;
            ReplyBar.IsVisible = false;

            await _chatManager.SendMediaAsync(
                user,
                media.FileName,
                media.ContentType,
                media.Bytes,
                replyToMessageId: reply?.Id,
                replyToText: reply?.Text,
                replyToFileName: reply?.FileName,
                replyToSender: reply?.ReplyAuthorName,
                isOnce: _viewOnceNext);
            ResetViewOnce();
            ScrollToBottom();
        }
        catch (Exception ex)
        {
            ShowHint(string.Format(Loc.T("uc_038"), ex.Message), isError: true);
        }
        finally
        {
            _sendingAttachment = false;
        }
    }

    /// <summary>Файл из своего пака: отправляем как шифрованное вложение.</summary>
    private async void OnCustomPackItemPicked(CustomPackPickerView.PackItem item)
    {
        var user = _username;
        if (user is null || _sendingAttachment || item.Bytes is not { Length: > 0 })
        {
            return;
        }

        _sendingAttachment = true;
        try
        {
            MediaPanel.IsVisible = false;

            var reply = _replyingTo;
            _replyingTo = null;
            ReplyBar.IsVisible = false;

            await _chatManager.SendMediaAsync(
                user,
                item.FileName,
                item.ContentType,
                item.Bytes,
                replyToMessageId: reply?.Id,
                replyToText: reply?.Text,
                replyToFileName: reply?.FileName,
                replyToSender: reply?.ReplyAuthorName,
                isOnce: _viewOnceNext);
            ResetViewOnce();
            ScrollToBottom();
        }
        catch (Exception ex)
        {
            ShowHint(string.Format(Loc.T("uc_038"), ex.Message), isError: true);
        }
        finally
        {
            _sendingAttachment = false;
        }
    }

    /// <summary>Активная вкладка панели выделяется как в Telegram: акцентный цвет и шрифт.</summary>
    private void StyleTabButton(Button button, bool active)
    {
        button.TextColor = active
            ? (Color)Application.Current!.Resources["Accent"]
            : (Color)Application.Current!.Resources["TextMuted"];
        button.FontAttributes = active ? FontAttributes.Bold : FontAttributes.None;
    }

    /// <summary>Стикер — крупный глиф; отправляем Kind=Sticker, поддержка ответа как у текста.</summary>
    private async void OnStickerPicked(string glyph)
    {
        var user = _username;
        if (user is null || _sending || string.IsNullOrWhiteSpace(glyph))
        {
            return;
        }

        var replyTarget = _replyingTo;
        _sending = true;
        try
        {
            MediaPanel.IsVisible = false;
            _replyingTo = null;
            ReplyBar.IsVisible = false;

            await _chatManager.SendMessageAsync(
                user,
                glyph,
                replyToMessageId: replyTarget?.Id,
                replyToText: replyTarget?.Text,
                replyToFileName: replyTarget?.FileName,
                replyToSender: replyTarget?.ReplyAuthorName,
                kind: MessageKinds.Sticker);
            ResetViewOnce();

            ScrollToBottom();
        }
        catch (Exception ex)
        {
            ShowHint(string.Format(Loc.T("uc_037"), ex.Message), isError: true);
        }
        finally
        {
            _sending = false;
        }
    }

    /// <summary>Тап по GIF на вкладке — отправляем тот же файл в текущий чат.</summary>
    private async void OnGifPicked(GifPickerView.GifItem item)
    {
        var user = _username;
        if (user is null || _sendingAttachment || item.Bytes.Length == 0)
        {
            return;
        }

        _sendingAttachment = true;
        try
        {
            MediaPanel.IsVisible = false;

            // Ответ на сообщение уходит вместе с GIF, панель ответа закрывается.
            var reply = _replyingTo;
            _replyingTo = null;
            ReplyBar.IsVisible = false;

            await _chatManager.SendMediaAsync(
                user,
                item.FileName,
                item.ContentType,
                item.Bytes,
                replyToMessageId: reply?.Id,
                replyToText: reply?.Text,
                replyToFileName: reply?.FileName,
                replyToSender: reply?.ReplyAuthorName,
                isOnce: _viewOnceNext);
            ResetViewOnce();
            ScrollToBottom();
        }
        catch (Exception ex)
        {
            ShowHint(string.Format(Loc.T("rs_087"), ex.Message), isError: true);
        }
        finally
        {
            _sendingAttachment = false;
        }
    }

    /// <summary>Недавние GIF из переписки: уникальные вложения, свежими вперёд, только локально загруженные.</summary>
    private async Task RefreshGifPanelAsync()
    {
        var conversation = _conversation;
        if (conversation is null)
        {
            return;
        }

        try
        {
            var messages = conversation.Messages
                .Where(m => m.Kind == MessageKinds.Image &&
                            m.ContentType.StartsWith("image/gif", StringComparison.OrdinalIgnoreCase))
                .Select(m => string.IsNullOrEmpty(m.MediaId) ? (Key: m.Id, Message: m) : (Key: m.MediaId, Message: m))
                .GroupBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.OrderByDescending(x => x.Message.SentAtUnixMs).First().Message)
                .OrderByDescending(m => m.SentAtUnixMs)
                .Take(24)
                .ToList();

            var items = new List<GifPickerView.GifItem>();
            foreach (var message in messages)
            {
                var bytes = await _chatManager.GetLocalMediaAsync(message.Id);
                if (bytes is { Length: > 0 })
                {
                    items.Add(new GifPickerView.GifItem
                    {
                        MessageId = message.Id,
                        FileName = message.FileName,
                        ContentType = message.ContentType,
                        Bytes = bytes
                    });
                }
            }

            MainThread.BeginInvokeOnMainThread(() => GifTabContent.SetItems(items));
        }
        catch
        {
            // Панель GIF не критична: ошибка загрузки превью не должна ронять чат.
        }
    }

    /// <summary>Эмодзи из панели — вставить в позицию курсора поля ввода.</summary>
    private void OnEmojiPicked(string emoji)
    {
        var text = MessageEntry.Text ?? string.Empty;
        var position = Math.Clamp(MessageEntry.CursorPosition, 0, text.Length);
        MessageEntry.Text = text.Insert(position, emoji);
        MessageEntry.CursorPosition = Math.Min(position + emoji.Length, MessageEntry.Text.Length);
        MessageEntry.FocusInput();
    }

    /// <summary>Нажата ⚙ — открыть профиль и настройки.</summary>
    public event Action? SettingsRequested;

    /// <summary>Нажата ✕ — закрыть чат.</summary>
    public event Action? CloseRequested;

    public string? Username => _username;

    private Page? HostPage => Application.Current?.Windows.FirstOrDefault()?.Page;

    public async Task OpenAsync(string username, string? scrollToMessageId = null)
    {
        _isOpening = true;
        CrashLog.Step($"OpenAsync start user={username}");
        ResetChat();
        ShowChatLoading();
        try
        {
#if WINDOWS
            // Перетаскивание работает только с открытым чатом: подключаем
            // обработчики окна и помечаем этот чат активным получателем файлов.
            EnsureWindowHooks();

            // Приложение от имени администратора Windows не получает перетаскивание из Проводника.
            // Сообщаем об этом один раз за сеанс, а не молча.
            if (!_elevatedWarningShown && IsRunningElevated())
            {
                _elevatedWarningShown = true;
                ShowHint(
                    Loc.T("rs_047", "Запущено от администратора: Windows не передаёт перетаскивание файлов из Проводника. Запустите приложение без прав администратора."),
                    isError: true);
            }
#endif

            var stored = await _chatManager.GetConversationAsync(username)
                ?? throw new InvalidOperationException(Loc.T("rs_068", "Контакт не найден."));

            CrashLog.Step("OpenAsync conversation loaded");
            _username = stored.Username;
            Subscribe();

            // Историю показываем сразу из локального состояния, профиль
            // обновляем в фоне: открытие чата не должно ждать сеть.
            _conversation = stored;
            UpdateScreenshotProtection();
            var canCall = !string.Equals(stored.Username, ChatManager.SelfChatUsername, StringComparison.OrdinalIgnoreCase) &&
                          !string.IsNullOrWhiteSpace(stored.UserId);
            AudioCallButton.IsVisible = canCall;
            VideoCallButton.IsVisible = canCall;
            ContactLabel.Text = _conversation.DisplayName;
            ContactAvatar.Source = AvatarSource(_conversation.AvatarBase64);
            RefreshMessageAvatars();
            KeyWarningLabel.IsVisible = _conversation.KeysChanged;
            _ = RefreshVerifyBadgeAsync();
            ApplyConnectionState(_chatManager.IsOnline, offline: _chatManager.IsOffline);
            FillProfile();
            LoadMessages();
            CrashLog.Step("OpenAsync LoadMessages queued");

            _ = _chatManager.OpenChatAsync(_username);
            _ = RefreshProfileAsync(_username);

            _scrollToMessageId = scrollToMessageId;
            if (_scrollToMessageId is not null)
            {
                var target = await FindOrLoadMessageAsync(_scrollToMessageId);
                if (target is not null)
                {
                    ScrollToMessage(target);
                    _scrollToMessageId = null;
                }
            }

            _ = FillMentionMembersAsync();

            _suppressDraft = true;
            MessageEntry.Text = await _chatManager.GetDraftAsync(_username) ?? string.Empty;
            _suppressDraft = false;
            DraftLabel.IsVisible = MessageEntry.Text.Length > 0;
            ScrollToBottom();
            CrashLog.Step("OpenAsync ScrollToBottom done");
        }
        finally
        {
            _isOpening = false;
            HideChatLoading();
            CrashLog.Step("OpenAsync done");
        }
    }

    public void Close() => ResetChat();

    private async Task RefreshProfileAsync(string username)
    {
        try
        {
            await _chatManager.RefreshContactProfileAsync(username);
            var updated = await _chatManager.GetConversationAsync(username);
            if (updated is null)
            {
                return;
            }

            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (!string.Equals(_username, username, StringComparison.Ordinal))
                {
                    return;
                }

                _conversation = updated;
                UpdateScreenshotProtection();
                ContactLabel.Text = updated.DisplayName;
                ContactAvatar.Source = AvatarSource(updated.AvatarBase64);
                RefreshMessageAvatars();
                KeyWarningLabel.IsVisible = updated.KeysChanged;
                _ = RefreshVerifyBadgeAsync();
                FillProfile();
            });
        }
        catch
        {
            // Профиль не критичен для чтения истории.
        }
    }

    /// <summary>Профиль собеседника изменился на другом устройстве — обновляем шапку и профиль.</summary>
    private void OnProfileUpdated(UserProfileDto profile)
    {
        if (profile is null)
        {
            return;
        }

        MainThread.BeginInvokeOnMainThread(async () =>
        {
            try
            {
                var current = _conversation;
                if (current is null ||
                    (!string.Equals(current.UserId, profile.Id, StringComparison.Ordinal) &&
                     !string.Equals(current.Username, profile.Username, StringComparison.OrdinalIgnoreCase)))
                {
                    return;
                }

                var updated = await _chatManager.GetConversationAsync(current.Username);
                if (updated is null)
                {
                    return;
                }

                _conversation = updated;
                ContactLabel.Text = updated.DisplayName;
                ContactAvatar.Source = AvatarSource(updated.AvatarBase64);
                RefreshMessageAvatars();
                FillProfile();
                _ = RefreshVerifyBadgeAsync();
            }
            catch
            {
                // Живое обновление шапки не критично для переписки.
            }
        });
    }

    private bool IsProtectedChat => _conversation?.IsProtected == true;

    private void SetScreenshotProtection(bool enabled)
    {
        if (_screenshotProtection == enabled)
        {
            return;
        }

        _screenshotProtection = enabled;
        if (enabled)
        {
            ScreenshotProtection.Enable();
        }
        else
        {
            ScreenshotProtection.Disable();
        }
    }

    private void UpdateScreenshotProtection() => SetScreenshotProtection(IsProtectedChat);

    /// <summary>Проверяет запрет сохранения/пересылки для view-once и защищённых чатов.</summary>
    private bool EnsureAttachmentSharingAllowed(MessageVm message)
    {
        if (AttachmentSafety.CanSaveOrForward(IsProtectedChat, message.IsOnce, out var reasonKey))
        {
            return true;
        }

        ShowHint(Loc.T(reasonKey, "Действие запрещено"), isError: true);
        return false;
    }

    private bool EnsureSharingAllowed()
    {
        if (!IsProtectedChat)
        {
            return true;
        }

        ShowHint(
            Loc.T("protected_chat_action_blocked", "В защищённом чате копирование и пересылка запрещены."),
            isError: true);
        return false;
    }

    private void ResetChat()
    {
        SetScreenshotProtection(false);
        HideChatLoading();

        if (_username is not null)
        {
            _draftCts?.Cancel();
            _ = _chatManager.SaveDraftAsync(_username, MessageEntry.Text ?? string.Empty);
            _chatManager.CloseChat(_username);
        }

        Unsubscribe();
        _username = null;
        _conversation = null;
        _selected = null;
        _pinnedIndex = 0;
        _pinnedNavigated = false;
        _pinnedSignature = string.Empty;
        _pinnedSegmentsSignature = string.Empty;
        _messageQuery = string.Empty;
        _messages.Clear();
        HideScrollToBottom();
        _mediaItems.Clear();
        _pinnedItems.Clear();
        ClearStagedMedia();

        // Ответ и редактирование относятся к конкретному чату: при смене чата они сбрасываются,
        // иначе цитата из одного чата ушла бы в другой.
        _replyingTo = null;
        _editingMessageId = null;
        ReplyBar.IsVisible = false;
        EditBar.IsVisible = false;

        _suppressDraft = true;
        MessageEntry.Text = string.Empty;
        _suppressDraft = false;

        MessageSearchBar.Text = string.Empty;
        MessageSearchBar.IsVisible = false;
        UiMotion.Cancel(InfoPanel);
        InfoPanel.IsVisible = false;
        InfoPanel.TranslationX = 0;
        InfoPanelScrim.IsVisible = false;
        InfoPanelScrim.Opacity = 0;
        ContextMenuOverlay.IsVisible = false;
        OfflineBanner.IsVisible = false;
        DraftLabel.IsVisible = false;
        HideHint();
    }

    private void Subscribe()
    {
        if (_subscribed)
        {
            return;
        }

        _subscribed = true;
        _chatManager.MessageAdded += OnMessageAdded;
        _chatManager.MessageStatusChanged += OnMessageStatusChanged;
        _chatManager.MessageMediaChanged += OnMessageMediaChanged;
        _chatManager.MessageMediaProgress += OnMessageMediaProgress;
        _chatManager.MessageDeleted += OnMessageDeleted;
        _chatManager.ConversationDeleted += OnConversationDeleted;
        _chatManager.ConversationCleared += OnConversationCleared;
        _chatManager.TypingReceived += OnTypingReceived;
        _chatManager.Error += OnError;
        _chatManager.ConnectionStateChanged += OnConnectionStateChanged;
        _chatManager.ReconnectStarted += OnReconnectStarted;
        _chatManager.ProfileUpdated += OnProfileUpdated;
    }

    private void Unsubscribe()
    {
        if (!_subscribed)
        {
            return;
        }

        _subscribed = false;
        _chatManager.MessageAdded -= OnMessageAdded;
        _chatManager.MessageStatusChanged -= OnMessageStatusChanged;
        _chatManager.MessageMediaChanged -= OnMessageMediaChanged;
        _chatManager.MessageMediaProgress -= OnMessageMediaProgress;
        _chatManager.MessageDeleted -= OnMessageDeleted;
        _chatManager.ConversationDeleted -= OnConversationDeleted;
        _chatManager.ConversationCleared -= OnConversationCleared;
        _chatManager.TypingReceived -= OnTypingReceived;
        _chatManager.Error -= OnError;
        _chatManager.ConnectionStateChanged -= OnConnectionStateChanged;
        _chatManager.ReconnectStarted -= OnReconnectStarted;
        _chatManager.ProfileUpdated -= OnProfileUpdated;
    }

    private bool IsCurrent(string username) =>
        _username is not null && string.Equals(username, _username, StringComparison.OrdinalIgnoreCase);

    private void LoadMessages()
    {
        _messages.Clear();
        _lastVisibleIndex = -1;
        _mediaKeepFrom = -1;
        _mediaKeepTo = -1;
        HideScrollToBottom();
        if (_username is null || _conversation is null)
        {
            return;
        }

        _allPollVotes.Clear();
        var nowUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _sortedStored = _conversation.Messages
            .Where(m => m.ExpireAtUnixMs == 0 || m.ExpireAtUnixMs > nowUnixMs)
            .OrderBy(item => item.SentAtUnixMs)
            .ToList();
        _loadedStartIndex = Math.Max(0, _sortedStored.Count - InitialMessagePageSize);
        _loadingOlder = false;
        _olderLoadScheduled = false;
        CrashLog.Step($"LoadMessages total={_sortedStored.Count} start={_loadedStartIndex}");

        // Создаём вью-модели только последней страницы сообщений вне UI-потока:
        // длинные чаты открываются быстрее и не держат всё в памяти.
        var vms = new List<MessageVm>(InitialMessagePageSize);
        foreach (var stored in _sortedStored.Skip(_loadedStartIndex))
        {
            var vm = CreateMessageVm(stored, _username);
            if (stored.Kind == MessageKinds.PollVote)
            {
                _allPollVotes.Add(vm);
                continue;
            }
            vms.Add(vm);
        }

        MainThread.BeginInvokeOnMainThread(() =>
        {
            CrashLog.Step($"LoadMessages ui add count={vms.Count}");
            foreach (var vm in vms) _messages.Add(vm);
            ApplyPollVotes();
            RefreshDerived();
            RefreshMessageAvatars();
            CrashLog.Step("LoadMessages derived done");
            _ = LoadImagesAsync(_messages.ToList(), _username);
        });
        if (_session.LinkPreviewEnabled)
        {
            _ = EnsurePreviewsForLoadedAsync();
        }
    }

    /// <summary>Подгружает предыдущую страницу сообщений при прокрутке вверх.</summary>
    private async Task LoadOlderMessagesAsync()
    {
        if (_loadingOlder || _loadedStartIndex <= 0 || _username is null) return;

        _loadingOlder = true;
        var username = _username;
        CrashLog.Step($"LoadOlder start loadedStart={_loadedStartIndex}");
        try
        {
            var newStart = Math.Max(0, _loadedStartIndex - OlderMessagePageSize);
            var slice = _sortedStored
                .Skip(newStart)
                .Take(_loadedStartIndex - newStart)
                .ToList();

            var vms = new List<MessageVm>(slice.Count);
            var votes = new List<MessageVm>();
            await Task.Run(() =>
            {
                foreach (var stored in slice)
                {
                    var vm = CreateMessageVm(stored, username);
                    if (stored.Kind == MessageKinds.PollVote)
                        votes.Add(vm);
                    else
                        vms.Add(vm);
                }
            });

            if (!IsCurrent(username)) return;

            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                var anchor = _messages.FirstOrDefault();
                for (var i = vms.Count - 1; i >= 0; i--)
                    _messages.Insert(0, vms[i]);
                _allPollVotes.InsertRange(0, votes);
                _loadedStartIndex = newStart;

                RefreshDerived();
                ApplyPollVotes();
                if (anchor is not null && !_isOpening)
                {
                    MessagesView.ScrollTo(anchor, position: ScrollToPosition.Start, animate: false);
                }
                _ = LoadImagesAsync(vms, username);
                CrashLog.Step($"LoadOlder done newStart={newStart}");
            });
        }
        catch { }
        finally
        {
            _loadingOlder = false;
        }
    }

    /// <summary>Ищет сообщение среди загруженных, при необходимости подгружая старые страницы.</summary>
    private async Task<MessageVm?> FindOrLoadMessageAsync(string messageId)
    {
        var target = _messages.FirstOrDefault(item => item.Id == messageId);
        var guard = 0;
        while (target is null && _loadedStartIndex > 0 && guard++ < 30)
        {
            await LoadOlderMessagesAsync();
            target = _messages.FirstOrDefault(item => item.Id == messageId);
        }
        return target;
    }

    private readonly HashSet<string> _viewOnceTextOpening = new(StringComparer.Ordinal);

    private MessageVm CreateMessageVm(StoredMessage stored, string peer)
    {
        var vm = new MessageVm(stored, _session.Username, peer, _conversation?.AvatarBase64);
        vm.CanShare = !IsProtectedChat && stored.Kind != MessageKinds.Call;
        vm.MentionTapped += OnMessageMentionTapped;
        vm.HashtagTapped += OnMessageHashtagTapped;
        vm.LinkTapped += OnMessageLinkTapped;
        vm.PollVoteRequested += OnPollVoteRequested;
        return vm;
    }

    /// <summary>Тап по ссылке в тексте сообщения ЛС.</summary>
    private void OnMessageLinkTapped(MessageVm message, string url) => _ = OpenUrlAsync(url);

    /// <summary>Тап по @упоминанию в сообщении ЛС — открыть профиль участника, как в Telegram.</summary>
    private async void OnMessageMentionTapped(MessageVm message, string username)
    {
        var page = HostPage;
        if (page is null || string.IsNullOrWhiteSpace(username))
        {
            return;
        }

        var self = _session;
        if (string.Equals(username, self.Username, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(username, self.Tag, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            await page.Navigation.PushAsync(new UserProfilePage(username));
        }
        catch (Exception ex)
        {
            ShowHint(string.Format(Loc.T("rs_085"), ex.Message), isError: true);
        }
    }

    private int InsertSorted(MessageVm message)
    {
        var index = _messages.Count;
        while (index > 0 && _messages[index - 1].SentAtUnixMs > message.SentAtUnixMs)
        {
            index--;
        }

        _messages.Insert(index, message);
        return index;
    }

    private MessageVm? FindMessage(string messageId) =>
        _messages.FirstOrDefault(item => item.Id == messageId);

    private void RefreshDerived()
    {
        var today = DateTime.Today;
        var hasAlbums = false;
        var hasReplies = false;
        for (var i = 0; i < _messages.Count; i++)
        {
            RefreshDerivedAt(i, today);
            var current = _messages[i];
            if (current.IsAlbum) hasAlbums = true;
            if (current.HasReplyQuote && current.ReplyToMessageId is not null) hasReplies = true;
        }

        // Старые ответы сохранены без автора: берём его у цитируемого сообщения.
        if (hasReplies)
        {
            var byId = new Dictionary<string, MessageVm>(_messages.Count, StringComparer.Ordinal);
            foreach (var item in _messages)
            {
                byId[item.Id] = item;
            }

            foreach (var reply in _messages)
            {
                if (reply.HasReplyQuote &&
                    reply.ReplyToMessageId is not null &&
                    byId.TryGetValue(reply.ReplyToMessageId, out var original))
                {
                    reply.SetReplyAuthorFallback(original.ReplyAuthorName, _session.Username);
                }
            }
        }

        if (hasAlbums)
        {
            UpdateAlbumPreviews();
        }
        RefreshSidePanels();
    }

    /// <summary>Производные поля одного сообщения: метка даты, аватар и видимость поиском.</summary>
    private void RefreshDerivedAt(int index, DateTime today)
    {
        var current = _messages[index];
        var previous = index > 0 ? _messages[index - 1] : null;
        var next = index + 1 < _messages.Count ? _messages[index + 1] : null;

        var newDay = previous is null || previous.LocalDate != current.LocalDate;
        current.HasDateLabel = newDay;
        if (newDay)
        {
            current.DateLabel = FormatDateLabel(current.LocalDate, today);
        }
        current.ShowAvatar = !current.IsMine &&
            (next is null || next.IsMine || next.LocalDate != current.LocalDate ||
             next.SenderDisplay != current.SenderDisplay);
        current.MatchesSearch = _messageQuery.Length == 0 ||
            current.DisplayText.Contains(_messageQuery, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Инкрементальное обновление производных полей при одном изменении ленты:
    /// группировка по дате и аватару зависит от предыдущего и следующего сообщения.
    /// </summary>
    private void RefreshDerivedRange(int from, int to)
    {
        var count = _messages.Count;
        if (count == 0) return;
        from = Math.Clamp(from, 0, count - 1);
        to = Math.Clamp(to, from, count - 1);
        var today = DateTime.Today;
        for (var i = from; i <= to; i++)
        {
            RefreshDerivedAt(i, today);
        }
    }

    private void RefreshDerivedAround(int index) => RefreshDerivedRange(index - 1, index + 1);

    /// <summary>Для одного сообщения не строим словарь авторов по всей ленте.</summary>
    private void ResolveReplyAuthorFallback(MessageVm message)
    {
        if (!message.HasReplyQuote || message.ReplyToMessageId is null)
        {
            return;
        }

        var original = FindMessage(message.ReplyToMessageId);
        if (original is not null)
        {
            message.SetReplyAuthorFallback(original.ReplyAuthorName, _session.Username);
        }
    }

    private void ApplySearchMatches()
    {
        var query = _messageQuery;
        for (var i = 0; i < _messages.Count; i++)
        {
            var item = _messages[i];
            item.MatchesSearch = query.Length == 0 ||
                item.DisplayText.Contains(query, StringComparison.OrdinalIgnoreCase);
        }
    }

    private List<MessageVm> GetPinned()
    {
        var pinned = new List<MessageVm>();
        for (var i = 0; i < _messages.Count; i++)
        {
            if (_messages[i].IsPinned) pinned.Add(_messages[i]);
        }
        if (pinned.Count > 1)
        {
            pinned.Sort((left, right) => right.SentAtUnixMs.CompareTo(left.SentAtUnixMs));
        }
        return pinned;
    }

    private void RefreshSidePanels()
    {
        var pinned = GetPinned();
        var signature = string.Join("|", pinned.Select(item => item.Id));
        var pinnedChanged = !string.Equals(signature, _pinnedSignature, StringComparison.Ordinal);
        if (pinnedChanged)
        {
            _pinnedSignature = signature;
            _pinnedIndex = 0;
            _pinnedNavigated = false;
        }
        _pinnedIndex = Math.Clamp(_pinnedIndex, 0, Math.Max(0, pinned.Count - 1));

        if (pinnedChanged || _pinnedItems.Count != pinned.Count)
        {
            _pinnedItems.Clear();
            foreach (var item in pinned)
            {
                _pinnedItems.Add(item);
            }
        }

        var hasPinned = pinned.Count > 0;
        var selected = hasPinned ? pinned[_pinnedIndex] : null;
        var counter = hasPinned ? $"{_pinnedIndex + 1} / {pinned.Count}" : string.Empty;
        PinnedSectionInline.IsVisible = hasPinned;
        PinnedCountLabelInline.Text = counter;
        PinnedAuthorInline.Text = selected?.PinnedAuthorText ?? string.Empty;
        PinnedLabelInline.Text = selected is null
            ? string.Empty
            : Shorten(selected.PinnedPreviewText, 80);
        PinnedPreviewImage.Source = selected?.PinnedPreviewSource;
        PinnedPreviewImage.IsVisible = selected?.HasPinnedPreview ?? false;
        PinnedPreviewIcon.Source = selected?.PinnedIconSource ?? "icon_pin_light.png";
        PinnedPreviewIcon.IsVisible = !(selected?.HasPinnedPreview ?? false);
        PinnedShowAllButton.IsVisible = pinned.Count > 1;
        PinnedEmptyLabel.IsVisible = !hasPinned;
        RebuildPinnedSegments(pinned);

        // Медиа-коллекция нужна только при открытой боковой панели:
        // не пересобираем её на каждое сообщение в скрытом состоянии.
        if (InfoPanel.IsVisible)
        {
            RefreshMediaPanel();
        }
    }

    private void RefreshMediaPanel()
    {
        var all = _messages.Reverse()
            .Where(IsMediaPanelItem)
            .ToList();

        var photos = 0;
        var videos = 0;
        var files = 0;
        var audio = 0;
        foreach (var item in all)
        {
            switch (MediaPanelCategory(item))
            {
                case "photo": photos++; break;
                case "video": videos++; break;
                case "audio": audio++; break;
                default: files++; break;
            }
        }

        MediaFilterAllButton.Text = $"{Loc.T("chats_all", "Все")} · {all.Count}";
        MediaFilterPhotoButton.Text = $"{Loc.T("media_type_photos", "Фото")} · {photos}";
        MediaFilterVideoButton.Text = $"{Loc.T("media_type_videos", "Видео")} · {videos}";
        MediaFilterFileButton.Text = $"{Loc.T("media_type_files", "Файлы")} · {files}";
        MediaFilterAudioButton.Text = $"{Loc.T("media_type_voice", "Голосовые")} · {audio}";
        UpdateMediaFilterButtons();

        InfoPanelSubtitle.Text = string.Format(
            Loc.T("media_summary", "{0} фото · {1} видео · {2} файлов · {3} аудио"),
            photos,
            videos,
            files,
            audio);

        _mediaItems.Clear();
        var shown = all.Where(item =>
            (_mediaFilter == "all" || MediaPanelCategory(item) == _mediaFilter) &&
            (string.IsNullOrWhiteSpace(_mediaQuery) ||
             item.FileName.Contains(_mediaQuery, StringComparison.OrdinalIgnoreCase) ||
             item.DisplayText.Contains(_mediaQuery, StringComparison.OrdinalIgnoreCase) ||
             item.MediaTypeText.Contains(_mediaQuery, StringComparison.OrdinalIgnoreCase)));
        DateTime? currentDate = null;
        var count = 0;
        foreach (var item in shown)
        {
            var date = item.LocalDate;
            if (currentDate != date)
            {
                currentDate = date;
                _mediaItems.Add(MediaListItemVm.Header(MediaDateHeader(date)));
            }

            _mediaItems.Add(MediaListItemVm.Item(item));
            count++;
        }

        MediaEmptyLabel.IsVisible = count == 0;
        UpdateProfileStats();
    }

    private static bool IsMediaPanelItem(MessageVm item) =>
        item.IsImage || item.IsFile || item.IsVoice ||
        item.ContentType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase);

    private static string MediaPanelCategory(MessageVm item)
    {
        if (item.IsVoice || item.ContentType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
            return "audio";
        if (item.IsVideoMedia || item.ContentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
            return "video";
        if (item.IsImage || item.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            return "photo";
        return "file";
    }

    private void OnMediaFilterClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { ClassId: { Length: > 0 } filter })
        {
            return;
        }

        _mediaFilter = filter;
        RefreshMediaPanel();
    }

    private void OnMediaSearchChanged(object? sender, TextChangedEventArgs e)
    {
        _mediaQuery = (e.NewTextValue ?? string.Empty).Trim();
        RefreshMediaPanel();
    }

    private void OnMediaLayoutToggleClicked(object? sender, EventArgs e)
    {
        _mediaGridMode = !_mediaGridMode;
        MediaItemsView.ItemsLayout = _mediaGridMode
            ? new GridItemsLayout(2, ItemsLayoutOrientation.Vertical)
            {
                HorizontalItemSpacing = 4,
                VerticalItemSpacing = 2
            }
            : new LinearItemsLayout(ItemsLayoutOrientation.Vertical);
        MediaLayoutButton.Text = _mediaGridMode ? "☰" : "▦";
        RefreshMediaPanel();
    }

    private void UpdateMediaFilterButtons()
    {
        var buttons = new[]
        {
            MediaFilterAllButton,
            MediaFilterPhotoButton,
            MediaFilterVideoButton,
            MediaFilterFileButton,
            MediaFilterAudioButton
        };
        foreach (var button in buttons)
        {
            var active = string.Equals(button.ClassId, _mediaFilter, StringComparison.Ordinal);
            if (active)
            {
                button.SetDynamicResource(Button.BackgroundColorProperty, "AccentSoft");
                button.SetDynamicResource(Button.TextColorProperty, "Accent");
                button.FontAttributes = FontAttributes.Bold;
            }
            else
            {
                button.BackgroundColor = Colors.Transparent;
                button.SetDynamicResource(Button.TextColorProperty, "TextMuted");
                button.FontAttributes = FontAttributes.None;
            }
        }
    }

    /// <summary>Заголовок группы медиа: «Сегодня», «Вчера» или дата.</summary>
    private static string MediaDateHeader(DateTime date)
    {
        var today = DateTime.Today;
        if (date == today)
        {
            return Loc.T("rs_142", "Сегодня");
        }

        if (date == today.AddDays(-1))
        {
            return Loc.T("rs_027", "Вчера");
        }

        return date.Year == today.Year
            ? date.ToString("d MMMM")
            : date.ToString("d MMMM yyyy");
    }

    private static string PinnedCounterText(int index, int count) =>
        count > 0 ? $"{index + 1} / {count}" : string.Empty;

    private void RebuildPinnedSegments(IReadOnlyList<MessageVm> pinned)
    {
        if (pinned.Count == 0)
        {
            if (PinnedBarSegments.Children.Count > 0)
            {
                PinnedBarSegments.Children.Clear();
            }
            _pinnedSegmentsSignature = string.Empty;
            return;
        }

        var shown = Math.Min(pinned.Count, 5);
        var segmentSignature = $"{pinned.Count}|{shown}|{_pinnedIndex}|{_pinnedSignature}";
        if (string.Equals(segmentSignature, _pinnedSegmentsSignature, StringComparison.Ordinal) &&
            PinnedBarSegments.Children.Count == shown)
        {
            return;
        }
        _pinnedSegmentsSignature = segmentSignature;

        PinnedBarSegments.Children.Clear();
        var accent = Application.Current?.Resources["Accent"] as Color
            ?? Color.FromArgb("#F87171");
        var segmentHeight = pinned.Count <= 4 ? 8d : 5d;
        for (var i = 0; i < shown; i++)
        {
            var active = i == _pinnedIndex;
            var segment = new BoxView
            {
                WidthRequest = 3,
                HeightRequest = segmentHeight,
                CornerRadius = 2,
                Color = active ? accent : accent.WithAlpha(0.35f),
                BindingContext = i
            };
            var tap = new TapGestureRecognizer();
            tap.Tapped += OnPinnedSegmentTapped;
            segment.GestureRecognizers.Add(tap);
            PinnedBarSegments.Children.Add(segment);
        }
    }

    private void OnPinnedSegmentTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as View)?.BindingContext is not int index)
        {
            return;
        }

        var pinned = GetPinned();
        if (index < 0 || index >= pinned.Count)
        {
            return;
        }

        _pinnedIndex = index;
        RefreshSidePanels();
        ScrollToMessage(pinned[index]);
    }

    private void OnPinnedShowAllClicked(object? sender, EventArgs e) => ShowInfoTab(PinnedTab);

    private async void OnUnpinPinnedItemClicked(object? sender, EventArgs e)
    {
        if (GetMessage(sender) is { } message)
        {
            await TogglePinAsync(message);
        }
    }

    private async Task LoadImagesAsync(IReadOnlyList<MessageVm> items, string user)
    {
        var count = items.Count;
        if (count == 0)
        {
            UpdateAlbumPreviews();
            return;
        }

        // При открытии чата виден конец списка — грузим медиа у последних
        // сообщений, плюс небольшой запас в начале, чтобы при прокрутке вверх
        // не было пауз. Остальное подгружается по ходу скролла (OnMessagesScrolled).
        var prefetch = MediaPrefetchCount;
        var targets = new List<MessageVm>(prefetch);
        var tailStart = Math.Max(0, count - prefetch * 2);
        for (var i = tailStart; i < count && targets.Count < prefetch; i++)
            if (ShouldLoadMedia(items[i])) targets.Add(items[i]);

        CrashLog.Step($"LoadImages targets={targets.Count}/{count}");
        await LoadMediaItemsAsync(targets, user);
        if (count > MediaPrefetchCount)
        {
            UpdateAlbumPreviews();
        }
        else
        {
            var albumIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in items)
                if (item.IsAlbum) albumIds.Add(item.AlbumId);
            foreach (var item in targets)
                if (item.IsAlbum) albumIds.Add(item.AlbumId);
            if (albumIds.Count > 0) UpdateAlbumPreviewsFor(albumIds);
        }
    }

    /// <summary>Догрузить медиа для сообщений, попавших в зону просмотра при скролле.</summary>
    private void OnMessagesScrolledLoadMedia(ItemsViewScrolledEventArgs e)
    {
        if (_isOpening) return;
        var count = _messages.Count;
        if (count == 0) return;

        var margin = _session.LowResourceMode ? 1 : 4;
        var first = Math.Max(0, e.FirstVisibleItemIndex - margin);
        var last = Math.Min(count - 1, e.LastVisibleItemIndex + margin);
        var targets = new List<MessageVm>();
        for (var i = first; i <= last; i++)
            if (ShouldLoadMedia(_messages[i])) targets.Add(_messages[i]);

        // Освобождаем картинки, ушедшие далеко от экрана: длинная прокрутка
        // иначе копит в памяти десятки мегабайт.
        var keepFrom = Math.Max(0, e.FirstVisibleItemIndex - 30);
        var keepTo = Math.Min(count - 1, e.LastVisibleItemIndex + 30);
        // Освобождаем только элементы, которые вышли из прошлого окна:
        // полный проход по всей ленте на каждый Scrolled был O(N).
        var releaseFrom = _mediaKeepFrom < 0 ? 0 : _mediaKeepFrom;
        var releaseTo = _mediaKeepFrom < 0 ? count - 1 : Math.Min(_mediaKeepTo, count - 1);
        for (var i = releaseFrom; i <= releaseTo; i++)
        {
            if (i >= keepFrom && i <= keepTo) continue;
            _messages[i].ReleaseImage();
        }
        _mediaKeepFrom = keepFrom;
        _mediaKeepTo = keepTo;

        if (targets.Count > 0)
            _ = LoadMediaItemsAsync(targets, _username ?? string.Empty);
    }

    private static bool ShouldLoadMedia(MessageVm item) =>
        item.IsImage && item.ImageSource is null && !item.IsViewOnceHidden;

    private async Task LoadMediaItemsAsync(List<MessageVm> targets, string user)
    {
        foreach (var item in targets)
        {
            if (item.IsViewOnceHidden)
            {
                continue;
            }

            await MediaLoadLimiter.WaitAsync();
            var copyItem = item;
            _ = Task.Run(async () =>
            {
                try
                {
                    if (copyItem.IsImage)
                    {
                        var bytes = await _chatManager.GetLocalMediaAsync(copyItem.Id);
                        if (bytes is null)
                        {
                            _ = _chatManager.EnsureMediaAsync(user, copyItem.Id);
                            return;
                        }
                        var data = bytes;
                        // В ленте показываем лёгкий кадр: полный GIF/фото
                        // на несколько мегабайт при повторном открытии чата
                        // декодируется заново и роняет приложение на телефоне.
                        data = await Task.Run(() =>
                            MediaCompression.MakeStaticPreview(
                                bytes, copyItem.ContentType, copyItem.IsStaticImage ? 720 : 480)
                            ?? bytes);
                        MainThread.BeginInvokeOnMainThread(() =>
                            copyItem.SetImageBytes(data));
                    }
                }
                catch { }
                finally { MediaLoadLimiter.Release(); }
            });
        }
    }

    /// <summary>
    /// Альбом: первое фото блока показывает сетку 2×2 из фото альбома,
    /// остальные фото альбома в переписке скрыты.
    /// </summary>
    private void UpdateAlbumPreviews()
    {
        var groups = new Dictionary<string, List<MessageVm>>(StringComparer.Ordinal);
        for (var i = 0; i < _messages.Count; i++)
        {
            var item = _messages[i];
            if (!item.IsAlbum) continue;
            AddToAlbumGroup(groups, item);
        }

        foreach (var entry in groups)
        {
            UpdateAlbumGroupPreview(entry.Value);
        }
    }

    /// <summary>
    /// Обновляет сетку только для альбомов, затронутых изменением в диапазоне индексов.
    /// Для обычных сообщений (без альбома рядом) ничего не пересобирается.
    /// </summary>
    private void UpdateAlbumPreviewsAround(int from, int to, string? extraAlbumId = null)
    {
        var count = _messages.Count;
        var albumIds = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrEmpty(extraAlbumId)) albumIds.Add(extraAlbumId);

        if (count > 0)
        {
            from = Math.Clamp(from, 0, count - 1);
            to = Math.Clamp(to, from, count - 1);
            for (var i = from; i <= to; i++)
            {
                if (_messages[i].IsAlbum) albumIds.Add(_messages[i].AlbumId);
                if (i > 0 && _messages[i - 1].IsAlbum) albumIds.Add(_messages[i - 1].AlbumId);
                if (i + 1 < count && _messages[i + 1].IsAlbum) albumIds.Add(_messages[i + 1].AlbumId);
            }
        }

        if (albumIds.Count == 0) return;
        UpdateAlbumPreviewsFor(albumIds);
    }

    private void UpdateAlbumPreviewsFor(HashSet<string> albumIds)
    {
        var groups = new Dictionary<string, List<MessageVm>>(StringComparer.Ordinal);
        for (var i = 0; i < _messages.Count; i++)
        {
            var item = _messages[i];
            if (item.IsAlbum && albumIds.Contains(item.AlbumId))
            {
                AddToAlbumGroup(groups, item);
            }
        }

        foreach (var entry in groups)
        {
            UpdateAlbumGroupPreview(entry.Value);
        }
    }

    private static void AddToAlbumGroup(Dictionary<string, List<MessageVm>> groups, MessageVm item)
    {
        if (!groups.TryGetValue(item.AlbumId, out var list))
        {
            list = new List<MessageVm>();
            groups[item.AlbumId] = list;
        }
        list.Add(item);
    }

    private static void UpdateAlbumGroupPreview(IReadOnlyList<MessageVm> items)
    {
        var ordered = items.OrderBy(item => item.AlbumIndex).ToList();
        var head = ordered[0];

        var images = ordered
            .Where(item => item.ImageSource is not null)
            .Select(item => item.ImageSource!)
            .Take(4)
            .ToList();

        head.SetAlbumImages(images);
    }

    private async Task ReloadMediaAsync(MessageVm message, string user)
    {
        var conversation = await _chatManager.GetConversationAsync(user);
        var fresh = conversation?.Messages.FirstOrDefault(item => item.Id == message.Id);
        var needsBytes = fresh is not null && (message.IsImage || message.IsVideoMedia);
        var oversizeVideo = needsBytes && message.IsVideoMedia && message.IsVideoOversize;
        if (oversizeVideo)
        {
            // Большое видео в память VM не тащим (OOM): файл качается в кэш,
            // открывается нативным плеером по кнопке ▶ в карточке.
            needsBytes = false;
        }

        byte[]? bytes = needsBytes
            ? await _chatManager.GetLocalMediaAsync(message.Id)
            : null;

        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (fresh is not null)
            {
                message.Update(fresh, _session.Username, user, _conversation?.AvatarBase64);
            }

            if (bytes is not null)
            {
                var copy = bytes;
                if (message.IsImage)
                {
                    message.SetImageBytes(copy);
                }
                else if (message.IsVideoMedia)
                {
                    message.SetVideoBytes(copy);
                }
            }

            RefreshSidePanels();
            UpdateAlbumPreviews();
        });
    }

    private void OnMessageAdded(StoredMessage message, string username) =>
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (_username is null || !IsCurrent(username))
            {
                return;
            }

            var peer = _username;
            var existing = FindMessage(message.Id);
            if (existing is not null)
            {
                var previousAlbumId = existing.IsAlbum ? existing.AlbumId : null;
                existing.ClearPreviews();
                existing.Update(message, _session.Username, peer, _conversation?.AvatarBase64);
                var existingIndex = _messages.IndexOf(existing);
                ResolveReplyAuthorFallback(existing);
                RefreshDerivedAround(existingIndex);
                UpdateAlbumPreviewsAround(existingIndex - 1, existingIndex + 1, previousAlbumId);
                RefreshSidePanels();
                if (_session.LinkPreviewEnabled && existing.HasUrls && !existing.IsViewOnceTextHidden && !IsProtectedChat)
                {
                    _ = EnsurePreviewAsync(existing);
                }
                if (_scrollToMessageId is not null && message.Id == _scrollToMessageId)
                {
                    ScrollToMessage(existing);
                    _scrollToMessageId = null;
                }

                // Обновляем аватар собеседника в шапке чата.
                if (!message.IsMine && !string.IsNullOrWhiteSpace(message.SenderAvatarBase64) &&
                    _conversation is not null &&
                    !string.Equals(_conversation.AvatarBase64, message.SenderAvatarBase64, StringComparison.Ordinal))
                {
                    _conversation.AvatarBase64 = message.SenderAvatarBase64;
                    ContactAvatar.Source = AvatarSource(_conversation.AvatarBase64);
        RefreshMessageAvatars();
                }

                return;
            }

            var created = CreateMessageVm(message, peer);
            if (message.Kind == MessageKinds.PollVote)
            {
                _allPollVotes.Add(created);
                ApplyPollVotes();
                return;
            }

            // Если пользователь читает старую переписку, новое сообщение
            // не должно выдёргивать ленту вниз.
            var wasAtBottom = _lastVisibleIndex < 0 ||
                              _lastVisibleIndex >= _messages.Count - 2 ||
                              !ScrollToBottomButton.IsVisible;
            var animateAppear = !_isOpening && (wasAtBottom || created.IsMine);
            created.PlayAppearMotion = animateAppear;

            var insertedIndex = InsertSorted(created);
            if (!created.IsMine && created.Kind == MessageKinds.Text && !created.IsViewOnceTextHidden)
            {
                _ = AutoTranslateAsync(created);
            }
            ResolveReplyAuthorFallback(created);
            RefreshDerivedAround(insertedIndex);
            UpdateAlbumPreviewsAround(insertedIndex - 1, insertedIndex + 1);
            RefreshSidePanels();
            if (wasAtBottom || created.IsMine)
            {
                ScrollToBottom();
                HideScrollToBottom();
            }
            else
            {
                UpdateScrollToBottomButton();
            }
            _ = LoadImagesAsync(new[] { created }, peer);
            if (_session.LinkPreviewEnabled && created.HasUrls && !created.IsViewOnceTextHidden && !IsProtectedChat)
            {
                _ = EnsurePreviewAsync(created);
            }
            if (_scrollToMessageId is not null && created.Id == _scrollToMessageId)
            {
                ScrollToMessage(created);
                _scrollToMessageId = null;
            }

            // Обновляем аватар собеседника в шапке чата для нового сообщения.
            if (!message.IsMine && !string.IsNullOrWhiteSpace(message.SenderAvatarBase64) &&
                _conversation is not null &&
                !string.Equals(_conversation.AvatarBase64, message.SenderAvatarBase64, StringComparison.Ordinal))
            {
                _conversation.AvatarBase64 = message.SenderAvatarBase64;
                ContactAvatar.Source = AvatarSource(_conversation.AvatarBase64);
        RefreshMessageAvatars();
            }
        });

    private void OnMessageStatusChanged(string messageId, string status) =>
        MainThread.BeginInvokeOnMainThread(() =>
        {
            var message = FindMessage(messageId);
            if (message is not null)
            {
                message.DeliveryStatus = status;
            }
        });

    private void OnMessageMediaChanged(string messageId, string username) =>
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (!IsCurrent(username))
            {
                return;
            }

            var message = FindMessage(messageId);
            if (message is not null)
            {
                _ = ReloadMediaAsync(message, username);
            }
        });

    /// <summary>Прогресс загрузки вложения: обновляем полосу в пузыре сообщения.</summary>
    private void OnMessageMediaProgress(string messageId, string username, long downloaded, long total) =>
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (!IsCurrent(username))
            {
                return;
            }

            FindMessage(messageId)?.SetMediaProgress(downloaded, total);
        });

    /// <summary>Кнопка ✕ у загружаемого вложения — отменить загрузку.</summary>
    private void OnCancelMediaDownloadClicked(object sender, EventArgs e)
    {
        if (sender is Button { CommandParameter: string messageId })
        {
            _chatManager.CancelMediaDownload(messageId);
        }
    }

    private void OnTypingReceived(string username, string activity) =>
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (!IsCurrent(username)) return;
            var key = activity switch
            {
                "uploading_photo" => "act_upload_photo",
                "uploading_video" => "act_upload_video",
                "recording_voice" => "act_record_voice",
                "recording_video" => "act_record_video",
                "seen" => "act_seen",
                _ => "rs_006"
            };
            ShowHint(string.Format(Loc.T(key), username), isError: false);
        });

    private void OnError(string message) =>
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (_username is not null)
            {
                ShowHint(message, isError: true);
            }
        });

    private void OnConnectionStateChanged(bool connected) =>
        MainThread.BeginInvokeOnMainThread(() =>
        {
            ApplyConnectionState(connected, offline: !connected);
            if (connected)
            {
                TryResumeWaitingQueue();
            }
        });

    private void OnReconnectStarted() => MainThread.BeginInvokeOnMainThread(() =>
        SetConnectionStatus(Loc.T("chat_status_connecting", "Соединение…")));

    private void SetConnectionStatus(string text)
    {
        if (_username is null) return;
        ContactStatusLabel.Text = text;
        ContactStatusLabel.TextColor = Res("TextMuted");
    }

    private void ApplyConnectionState(bool connected, bool offline)
    {
        if (_username is null)
        {
            return;
        }

        OfflineBanner.IsVisible = offline;

        // Пока открывается чат или идёт переподключение — показываем
        // понятный прогресс, как в Telegram, а не резкую смену статуса.
        if (ChatLoadingOverlay.IsVisible)
        {
            SetConnectionStatus(connected
                ? Loc.T("chat_status_updating", "Обновление…")
                : Loc.T("chat_status_connecting", "Соединение…"));
            return;
        }

        if (!connected && _chatManager.IsReconnecting)
        {
            SetConnectionStatus(Loc.T("chat_status_connecting", "Соединение…"));
            return;
        }

        ContactStatusLabel.Text = connected
            ? _conversation is null
                ? Loc.T("chat_status_online", "Онлайн")
                : PresenceText.Format(_conversation.LastSeenUnixMs)
            : offline
                ? Loc.T("uc_056", "Офлайн")
                : Loc.T("chat_status_connecting", "Соединение…");
        ContactStatusLabel.TextColor = Res(offline && !connected ? "Warning" : "TextMuted");
    }

    private void RefreshMessageAvatars()
    {
        var source = GetCachedAvatarSource(_conversation?.AvatarBase64);
        if (source is null) return;
        foreach (var item in _messages) item.SetSenderAvatarImageSource(source);
    }

    /// <summary>Аватар из кэша: одинаковый base64 конвертируется в ImageSource один раз.</summary>
    private static ImageSource? GetCachedAvatarSource(string? base64) =>
        AvatarImageCache.Get(base64);

    private void FillProfile()
    {
        if (_conversation is null)
        {
            return;
        }

        ProfileAvatar.Source = AvatarSource(_conversation.AvatarBase64);
        ProfileName.Text = _conversation.DisplayName;
        ProfileStatus.Text = _conversation.OnlineStatus;
        ProfileBio.IsVisible = !string.IsNullOrWhiteSpace(_conversation.Bio);
        ProfileBio.Text = _conversation.Bio;
        ProfileAboutLabel.IsVisible = ProfileBio.IsVisible;
        ProfileTagLabel.Text = _conversation.PublicTag;
        ProfileFingerprint.Text = _conversation.Fingerprint;
        ProfileUserId.Text = _conversation.UserId;
        ProfileCreated.Text = "—";
        var isSelf = string.Equals(
            _conversation.Username, ChatManager.SelfChatUsername, StringComparison.OrdinalIgnoreCase);
        ProfileFavoriteButton.IsVisible = !isSelf;
        ProfileEditContactButton.IsVisible = !isSelf;
        var hasNote = !isSelf && !string.IsNullOrWhiteSpace(_conversation.LocalNote);
        ProfileLocalNoteBorder.IsVisible = hasNote;
        ProfileLocalNoteLabel.Text = hasNote ? _conversation.LocalNote : string.Empty;
        UpdateProfileStats();
        UpdateProfileActions();
        _ = LoadProfileAvatarHistoryAsync();
    }

    private void UpdateProfileStats()
    {
        if (_conversation is null)
        {
            return;
        }

        var photos = _messages.Count(item => MediaPanelCategory(item) == "photo");
        var links = _messages.Count(item => item.HasUrls);
        var voice = _messages.Count(item => MediaPanelCategory(item) == "audio");
        ProfilePhotosLabel.Text = string.Format(
            Loc.T("profile_photos_count", "{0} фотографий"), photos);
        ProfileLinksLabel.Text = string.Format(
            Loc.T("profile_links_count", "{0} ссылок"), links);
        ProfileVoiceLabel.Text = string.Format(
            Loc.T("profile_voice_count", "{0} голосовых сообщений"), voice);
    }

    private void UpdateProfileActions()
    {
        if (_conversation is null)
        {
            return;
        }

        var muted = _conversation.IsMuted;
        ProfileSoundIcon.Source = muted ? "icon_mute_light.png" : "icon_bell_light.png";
        ProfileSoundLabel.Text = Loc.T(muted ? "rs_211" : "rs_049", muted ? "Без звука" : "Звук");
        ProfileFavoriteButton.Text =
            (_conversation.IsFavorite ? "★ " : "☆ ") +
            Loc.T("contact_favorite_action", "Избранное");

        var blocked = _session.IsBlocked(_conversation.Username);
        ProfileBlockButton.Text = Loc.T(blocked ? "set_130" : "set_040", blocked ? "Разблокировать" : "Заблокировать");
        ProfileBlockButton.IsVisible = !string.Equals(
            _conversation.Username, ChatManager.SelfChatUsername, StringComparison.OrdinalIgnoreCase);
    }

    private async void OnProfileChatCardTapped(object? sender, TappedEventArgs e)
    {
        CloseInfoPanel();
        MessageEntry.FocusInput();
    }

    private async void OnProfileSoundCardTapped(object? sender, TappedEventArgs e)
    {
        if (_username is null || _conversation is null)
        {
            return;
        }

        var next = !_conversation.IsMuted;
        if (await _chatManager.SetConversationMutedAsync(_username, next))
        {
            _conversation.IsMuted = next;
            UpdateProfileActions();
            ShowHint(Loc.T(next ? "rs_211" : "rs_049", next ? "Без звука" : "Звук"), isError: false);
        }
    }

    private void OnProfileSearchCardTapped(object? sender, TappedEventArgs e)
    {
        CloseInfoPanel();
        MessageSearchBar.IsVisible = true;
        MessageSearchBar.Focus();
    }

    private async void OnProfileFavoriteClicked(object? sender, EventArgs e)
    {
        if (_conversation is null ||
            string.Equals(_conversation.Username, ChatManager.SelfChatUsername, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var next = !_conversation.IsFavorite;
        if (await _chatManager.SetContactFavoriteAsync(_conversation.Username, next))
        {
            _conversation.IsFavorite = next;
            UpdateProfileActions();
            ShowHint(
                Loc.T(next ? "contact_favorite_add" : "contact_favorite_remove",
                    next ? "В избранное" : "Убрать из избранного"),
                isError: false);
        }
        else
        {
            ShowHint(Loc.T("contact_favorite_failed", "Не удалось изменить избранное."), isError: true);
        }
    }

    private async void OnProfileEditContactClicked(object? sender, EventArgs e)
    {
        if (_conversation is null ||
            string.Equals(_conversation.Username, ChatManager.SelfChatUsername, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var navigation = HostPage?.Navigation;
        if (navigation is null)
        {
            return;
        }

        var username = _conversation.Username;
        await navigation.PushAsync(new ContactEditPage(username));
        try
        {
            var updated = await _chatManager.GetConversationAsync(username);
            if (updated is not null && string.Equals(_username, username, StringComparison.Ordinal))
            {
                _conversation = updated;
                ContactLabel.Text = updated.DisplayName;
                FillProfile();
            }
        }
        catch
        {
            // Профиль обновится при следующем открытии/сообщении.
        }
    }

    private async void OnProfileBlockClicked(object? sender, EventArgs e)
    {
        if (_conversation is null)
        {
            return;
        }

        var name = _conversation.Username;
        if (string.Equals(name, ChatManager.SelfChatUsername, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var blocked = _session.IsBlocked(name);
        if (!blocked)
        {
            var host = HostPage;
            if (host is null)
            {
                return;
            }

            var ok = await host.DisplayAlert(
                Loc.T("set_018", "Блокировка"),
                Loc.T("set_157", "Сообщения от заблокированных пользователей не будут приниматься"),
                Loc.T("set_040", "Заблокировать"),
                Loc.T("common_cancel", "Отмена"));
            if (!ok)
            {
                return;
            }
        }

        if (blocked)
        {
            _session.BlockedUsernames.RemoveAll(item =>
                string.Equals(item, name, StringComparison.OrdinalIgnoreCase));
        }
        else if (!_session.IsBlocked(name))
        {
            _session.BlockedUsernames.Add(name);
        }

        await PrivacyStore.SaveAsync(_session, AppServices.Get<SecretStore>());
        UpdateProfileActions();
    }

    private async Task LoadProfileAvatarHistoryAsync()
    {
        _profileAvatars.Clear();
        var session = AppServices.Get<AppSession>();
        if (!string.IsNullOrWhiteSpace(session.Token))
        {
            try
            {
                var history = await AppServices.Get<ApiClient>().GetAvatarHistoryAsync(
                    session.ServerUrl, session.Token, _conversation!.Username);
                _profileAvatars.AddRange(history);
            }
            catch { }
        }
        var current = _conversation?.AvatarBase64;
        if (!string.IsNullOrWhiteSpace(current) &&
            !_profileAvatars.Contains(current!, StringComparer.Ordinal))
        {
            _profileAvatars.Insert(0, current!);
        }
        ShowProfileAvatar(0);
    }

    private void ShowProfileAvatar(int index)
    {
        var many = _profileAvatars.Count > 1;
        ProfileAvatarPrev.IsVisible = many;
        ProfileAvatarNext.IsVisible = many;
        ProfileAvatarCounter.IsVisible = many;
        if (!many)
        {
            ProfileAvatarCounter.Text = string.Empty;
            ProfileAvatar.Source = AvatarSource(_conversation?.AvatarBase64);
            return;
        }
        _profileAvatarIndex = (index + _profileAvatars.Count) % _profileAvatars.Count;
        ProfileAvatarCounter.Text = $"{_profileAvatarIndex + 1} / {_profileAvatars.Count}";
        try
        {
            var bytes = Convert.FromBase64String(_profileAvatars[_profileAvatarIndex]);
            ProfileAvatar.Source = SafeImageSource.FromStream(() => new MemoryStream(bytes));
        }
        catch { }
    }

    private async void OnAvatarTapped(object? sender, EventArgs e)
    {
        await LoadProfileAvatarHistoryAsync();
        if (_profileAvatars.Count == 0) return;
        await Navigation.PushAsync(new AvatarViewerPage(_profileAvatars, _profileAvatarIndex));
    }

    private void OnProfileAvatarPrevClicked(object? sender, EventArgs e) =>
        ShowProfileAvatar(_profileAvatarIndex - 1);

    private void OnProfileAvatarNextClicked(object? sender, EventArgs e) =>
        ShowProfileAvatar(_profileAvatarIndex + 1);

    private void OnMessageTextChanged(object? sender, TextChangedEventArgs e)
    {
        var hasText = !string.IsNullOrWhiteSpace(e.NewTextValue);
        SendButton.IsVisible = hasText;
        MicButton.IsVisible = !hasText;

        AttachMenuPanel.IsVisible = false;

        if (_suppressDraft || _username is null)
        {
            return;
        }

        SendTypingIfNeeded();
        ScheduleDraftSave(_username, e.NewTextValue ?? string.Empty);
    }

    private async void OnMicButtonClicked(object? sender, EventArgs e)
    {
        var user = _username;
        var page = HostPage;
        if (user is null || page is null)
        {
            return;
        }

        var recorded = await RecordVoiceMessageAsync(page);
        if (recorded is null)
        {
            return;
        }

        await SendOneAttachmentAsync(
            user,
            "voice.m4a",
            recorded.Value.ContentType,
            recorded.Value.Data,
            MessageKinds.Voice,
            recorded.Value.DurationMs);
    }

    private async Task FillMentionMembersAsync()
    {
        try
        {
            // В личном чате тоже есть @упоминания: список кандидатов — контакты
            // (все переписки) и сам собеседник, как список контактов в Telegram.
            var rows = await _chatManager.GetConversationsAsync();
            var usernames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(_username))
            {
                var peer = rows.FirstOrDefault(item =>
                    string.Equals(item.Username, _username, StringComparison.OrdinalIgnoreCase));
                usernames.Add(peer is not null
                    ? peer.PublicTag.TrimStart('@')
                    : _username);
            }

            foreach (var row in rows)
            {
                if (!string.IsNullOrWhiteSpace(row.Username))
                {
                    usernames.Add(row.PublicTag.TrimStart('@'));
                }
            }

            MainThread.BeginInvokeOnMainThread(() => MessageEntry.SetMembers(usernames));
        }
        catch
        {
            // Меню @упоминаний — необязательное оформление: без списка
            // участников оно просто не появится.
        }
    }

    private Task NotifyActivityAsync(string activity)
    {
        var conversation = _conversation;
        if (conversation is null) return Task.CompletedTask;
        return _chatManager.NotifyActivityAsync(
            conversation.UserId, activity, conversation.Username);
    }

    private async Task RefreshVerifyBadgeAsync()
    {
        if (_username is null || VerifyBadge is null) return;
        var changed = (await AppServices.Get<LocalStore>().GetConversationAsync(_username))?.KeysChanged ?? false;
        var verified = await _chatManager.IsKeyVerifiedAsync(_username);
        VerifyBadge.IsVisible = true;
        VerifyBadge.ImageSource = changed
            ? "icon_warning_light.png"
            : verified ? "icon_lock.png" : "icon_unlock_light.png";
        VerifyBadge.Opacity = changed ? 1 : verified ? 1 : 0.7;
    }

    private async void OnVerifyBadgeClicked(object sender, EventArgs e)
    {
        if (_username is null) return;
        var page = HostPage;
        if (page is null) return;
        var conversation = await AppServices.Get<LocalStore>().GetConversationAsync(_username);
        if (conversation is null) return;

        var choice = await page.DisplayActionSheet(
            Loc.T("s_verify_title", "Верификация ключа"),
            Loc.T("common_cancel", "Отмена"), null,
            Loc.T("s_verify_show", "Показать QR-код"),
            Loc.T("s_verify_challenge", "Сверить код ключа"));
        if (choice == Loc.T("s_verify_show", "Показать QR-код"))
        {
            await Navigation.PushAsync(new FingerprintQrPage(conversation.Fingerprint));
            return;
        }
        if (choice != Loc.T("s_verify_challenge", "Сверить код ключа")) return;

        // Задача: приложение скрывает случайную группу отпечатка и требует
        // ввести её вручную — с QR/устройства собеседника, а не с этого экрана.
        var groups = conversation.Fingerprint.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (groups.Length < 4)
        {
            await page.DisplayAlert(Loc.T("s_verify_title", "Верификация ключа"),
                Loc.T("s_verify_no_fp", "Отпечаток недоступен."), "OK");
            return;
        }
        var index = Random.Shared.Next(1, groups.Length - 1);
        var shown = string.Join(" ", groups.Select((g, i) => i == index ? "••••" : g));
        await page.DisplayAlert(
            Loc.T("s_verify_title", "Верификация ключа"),
            string.Format(Loc.T("s_verify_fp_hint", "Отпечаток: {0}\n\nВведите группу №{1} (4 символа) с устройства собеседника."), shown, index + 1),
            "OK");
        var answer = await page.DisplayPromptAsync(
            Loc.T("s_verify_title", "Верификация ключа"),
            string.Format(Loc.T("s_verify_enter_group", "Группа №{0}:"), index + 1),
            Loc.T("common_ok", "OK"), Loc.T("common_cancel", "Отмена"),
            maxLength: 8, keyboard: Keyboard.Text);
        if (answer is null) return;
        if (!string.Equals(answer.Trim(), groups[index], StringComparison.OrdinalIgnoreCase))
        {
            await page.DisplayAlert(Loc.T("s_verify_title", "Верификация ключа"),
                Loc.T("s_verify_wrong", "Код не совпал. Ключ не подтверждён."), "OK");
            return;
        }

        await _chatManager.AcceptNewKeysAsync(_username);
        await RefreshVerifyBadgeAsync();
        await page.DisplayAlert(Loc.T("s_verify_title", "Верификация ключа"),
            Loc.T("s_verify_ok", "Ключ подтверждён."), "OK");
    }

    private async void OnCopyFingerprintClicked(object sender, EventArgs e)
    {
        var fp = ProfileFingerprint.Text;
        if (string.IsNullOrWhiteSpace(fp)) return;
        await Clipboard.Default.SetTextAsync(fp);
        ShowHint(Loc.T("s_fp_copied", "Отпечаток скопирован. Отправьте его через другой канал."), isError: false);
    }

    private async void OnShareFingerprintClicked(object sender, EventArgs e)
    {
        var fp = ProfileFingerprint.Text;
        if (string.IsNullOrWhiteSpace(fp)) return;
        var text = string.Format(Loc.T("s_fp_share_text", "Отпечаток ключа SecureChat {0}: {1}"), _username, fp);
        await Share.Default.RequestAsync(new ShareTextRequest
        {
            Text = text,
            Title = Loc.T("s_fp_share_title", "Отпечаток ключа")
        });
    }

    private void SetupSendLongPress()
    {
        SendButton.Pressed += (_, _) => StartSendLongPress();
        SendButton.Released += (_, _) => CancelSendLongPress();
        ToolTipProperties.SetText(SendButton,
            Loc.T("send_long_press_hint", "Долгое нажатие — отложить отправку"));
    }

    private void StartSendLongPress()
    {
        _sendLongPressTriggered = false;
        _ = UiMotion.PressAsync(SendButton, 0.9);
        _sendLongPressCts?.Cancel();
        _sendLongPressCts = new CancellationTokenSource();
        var token = _sendLongPressCts.Token;
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(600, token); }
            catch (TaskCanceledException) { return; }
            if (token.IsCancellationRequested) return;
            MainThread.BeginInvokeOnMainThread(() =>
            {
                _sendLongPressTriggered = true;
                _ = ShowScheduleDialogAsync();
            });
        });
    }

    private void CancelSendLongPress()
    {
        _sendLongPressCts?.Cancel();
        _sendLongPressCts = null;
        _ = UiMotion.ReleaseAsync(SendButton);
    }

    private async Task ShowScheduleDialogAsync()
    {
        var page = HostPage;
        if (page is null) return;
        var user = _username;
        var text = (MessageEntry.Text ?? string.Empty).Trim();
        if (user is null) return;
        if (string.IsNullOrWhiteSpace(text))
        {
            var pending = (await AppServices.Get<LocalStore>().GetScheduledPrivateMessagesAsync())
                .Where(x => x.Username == user).ToList();
            if (pending.Count == 0)
            {
                ShowHint(Loc.T("sched_none", "Нет отложенных сообщений."), isError: false);
                return;
            }
            var choice = await page.DisplayActionSheet(
                Loc.T("sched_title", "Отложенные сообщения"),
                Loc.T("common_cancel", "Отмена"), null,
                pending.Select(x => $"{DateTimeOffset.FromUnixTimeMilliseconds(x.SendAtUnixMs).ToLocalTime():dd.MM HH:mm} — {x.Text}").ToArray());
            if (string.IsNullOrWhiteSpace(choice)) return;
            var idx = pending.FindIndex(x => choice.StartsWith(DateTimeOffset.FromUnixTimeMilliseconds(x.SendAtUnixMs).ToLocalTime().ToString("dd.MM HH:mm")));
            if (idx >= 0)
            {
                await AppServices.Get<LocalStore>().RemoveScheduledPrivateMessageAsync(pending[idx].Id);
                await ScheduledMessageSender.ScheduleNextAsync();
                ShowHint(Loc.T("sched_removed", "Отложенное сообщение отменено."), isError: false);
            }
            return;
        }

        var when = await page.DisplayActionSheet(
            Loc.T("sched_title", "Отложенные сообщения"),
            Loc.T("common_cancel", "Отмена"), null,
            Loc.T("sched_1h", "Через 1 час"),
            Loc.T("sched_today", "Сегодня вечером"),
            Loc.T("sched_tomorrow", "Завтра утром"));
        if (string.IsNullOrWhiteSpace(when) || when == Loc.T("common_cancel", "Отмена")) return;

        var local = DateTimeOffset.Now;
        DateTimeOffset sendAt = when switch
        {
            _ when when == Loc.T("sched_1h", "Через 1 час") => local.AddHours(1),
            _ when when == Loc.T("sched_today", "Сегодня вечером") => new DateTimeOffset(local.Year, local.Month, local.Day, 20, 0, 0, local.Offset),
            _ => new DateTimeOffset(local.Year, local.Month, local.Day, 9, 0, 0, local.Offset).AddDays(1)
        };
        if (sendAt <= local) sendAt = local.AddHours(1);

        await AppServices.Get<LocalStore>().AddScheduledPrivateMessageAsync(new ScheduledPrivateMessage
        {
            Id = Guid.NewGuid().ToString("N"),
            Username = user,
            Text = text,
            SendAtUnixMs = sendAt.ToUnixTimeMilliseconds()
        });
        MessageEntry.Text = string.Empty;
        await ScheduledMessageSender.ScheduleNextAsync();
        ShowHint(string.Format(Loc.T("sched_saved", "Отправка запланирована на {0:dd.MM HH:mm}"), sendAt.LocalDateTime), isError: false);
    }

    private void SendTypingIfNeeded()
    {
        if (_conversation is null || !_session.ShowTypingStatus || string.IsNullOrEmpty(MessageEntry.Text))
        {
            return;
        }

        if (DateTime.UtcNow - _lastTypingSentUtc < TimeSpan.FromSeconds(3))
        {
            return;
        }

        _lastTypingSentUtc = DateTime.UtcNow;
        _ = _chatManager.NotifyActivityAsync(_conversation.UserId, "typing", _conversation.Username);
    }

    private void ScheduleDraftSave(string user, string text)
    {
        _draftCts?.Cancel();
        _draftCts = new CancellationTokenSource();
        _ = SaveDraftLaterAsync(user, text, _draftCts.Token);
    }

    private async Task SaveDraftLaterAsync(string user, string text, CancellationToken token)
    {
        try
        {
            await Task.Delay(700, token);
            await _chatManager.SaveDraftAsync(user, text);
            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (IsCurrent(user))
                {
                    DraftLabel.IsVisible = text.Length > 0;
                }
            });
        }
        catch
        {
            // Отмена или ошибка сохранения черновика не критичны.
        }
    }

    private async void OnSendClicked(object? sender, EventArgs e)
    {
        if (_sendLongPressTriggered)
        {
            _sendLongPressTriggered = false;
            return;
        }

        AttachMenuPanel.IsVisible = false;

        var user = _username;
        if (user is null || _sending || _sendingAttachment)
        {
            return;
        }

        // Выбрано вложение: текст в поле ввода становится подписью к нему.
        if (_stagedMedia.Count > 0 && _editingMessageId is null)
        {
            var caption = (MessageEntry.Text ?? string.Empty).Trim();
            var staged = _stagedMedia.ToList();
            var sendOnceStaged = _viewOnceNext;
            _sending = true;
            MessageEntry.Text = string.Empty;
            ClearStagedMedia();
            try
            {
                var items = staged
                    .Select(entry => (entry.FileName, entry.Data, entry.ContentType, entry.MessageKind, 0L, entry.SkipCompression))
                    .ToList();
                await SendAttachmentsAsync(user, items, caption, sendOnceStaged);
                ResetViewOnce();
                ScrollToBottom();
            }
            catch (Exception ex)
            {
                if (IsCurrent(user))
                {
                    MessageEntry.Text = caption;
                    foreach (var item in staged)
                    {
                        _stagedMedia.Add(item);
                    }
                    UpdateStagedMediaUi();
                }
                ShowHint(string.Format(Loc.T("rs_088"), ex.Message), isError: true);
            }
            finally
            {
                _sending = false;
            }
            return;
        }

        var text = (MessageEntry.Text ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return;
        }

        _sending = true;
        var replyTarget = _replyingTo;
        var isEditing = _editingMessageId is not null;
        var sendOnce = _viewOnceNext;
        MessageEntry.Text = string.Empty;
        try
        {
            if (isEditing)
            {
                await _chatManager.EditMessageAsync(user, _editingMessageId!, text);
                _editingMessageId = null;
                EditBar.IsVisible = false;
                ResetViewOnce();
            }
            else
            {
                await _chatManager.SendMessageAsync(
                    user,
                    text,
                    replyToMessageId: replyTarget?.Id,
                    replyToText: replyTarget?.Text,
                    replyToFileName: replyTarget?.FileName,
                    replyToSender: replyTarget?.ReplyAuthorName,
                    isOnce: sendOnce,
                    expireAtUnixMs: _ttlNext ?? await ChatTtlForNextAsync());
                _ttlNext = null;
                UpdateActionsButton();
                ResetViewOnce();
                _replyingTo = null;
                ReplyBar.IsVisible = false;
            }

            if (!_chatManager.IsOnline)
            {
                ShowHint(Loc.T("rs_118", "Офлайн: сообщение сохранено и будет отправлено после подключения."), isError: false);
            }

            ScrollToBottom();
        }
        catch (Exception ex)
        {
            if (IsCurrent(user))
            {
                MessageEntry.Text = text;
            }

            ShowHint(string.Format(Loc.T("rs_088"), ex.Message), isError: true);
        }
        finally
        {
            _sending = false;
        }
    }

    /// <summary>
    /// На Android до 13 системный выбор файлов возвращает обычный путь на
    /// карте памяти — без разрешения на чтение он падает с Permission denied.
    /// </summary>
#if ANDROID
    private static async Task<bool> EnsureStorageReadPermissionAsync()
    {
        if (Android.OS.Build.VERSION.SdkInt >= Android.OS.BuildVersionCodes.Tiramisu)
        {
            return true;
        }

        var status = await Permissions.CheckStatusAsync<Permissions.StorageRead>();
        if (status != PermissionStatus.Granted)
        {
            status = await Permissions.RequestAsync<Permissions.StorageRead>();
        }

        return status == PermissionStatus.Granted;
    }
#endif

    /// <summary>
    /// Опции выбора файлов. На Windows фильтр расширений не ставим вовсе:
    /// белый список всегда неполный, и файл вне списка просто не виден
    /// в диалоге (выглядит как «пустое окно выбора»). Вид сообщения всё равно
    /// определяется по содержимому в SendPickedFilesAsync. На Android
    /// оставляем MIME-фильтры — там они надёжны.
    /// </summary>
    private static PickOptions PickerOptions(string title, FilePickerFileType? androidFileTypes)
    {
#if WINDOWS
        _ = androidFileTypes;
        return new PickOptions { PickerTitle = title };
#else
        return new PickOptions { PickerTitle = title, FileTypes = androidFileTypes };
#endif
    }

    /// <summary>MIME-фильтр «фото или видео» для Android.</summary>
    private static readonly FilePickerFileType AttachMediaTypes = new(
        new Dictionary<DevicePlatform, IEnumerable<string>>
        {
            { DevicePlatform.Android, new[] { "image/*", "video/*" } }
        });

    /// <summary>MIME-фильтр аудиофайлов для Android.</summary>
    private static readonly FilePickerFileType AttachAudioTypes = new(
        new Dictionary<DevicePlatform, IEnumerable<string>>
        {
            { DevicePlatform.Android, new[] { "audio/*" } }
        });

    /// <summary>Кнопка «👁» — включить или выключить одноразовую отправку.</summary>
    private void OnViewOnceToggled(object? sender, EventArgs e)
    {
        _viewOnceNext = !_viewOnceNext;
        ViewOnceButton.BackgroundColor = _viewOnceNext
            ? (Color)Application.Current!.Resources["Accent"]
            : Colors.Transparent;
        ViewOnceButton.TextColor = _viewOnceNext
            ? (Color)Application.Current.Resources["AccentText"]
            : (Color)Application.Current.Resources["TextMuted"];
    }

    /// <summary>Сбросить режим одноразовой отправки после отправки.</summary>
    private void ResetViewOnce()
    {
        if (!_viewOnceNext)
        {
            return;
        }

        _viewOnceNext = false;
        ViewOnceButton.BackgroundColor = Colors.Transparent;
        ViewOnceButton.TextColor = (Color)Application.Current!.Resources["TextMuted"];
    }

    /// <summary>Кнопка 📎 — показать или скрыть меню вложений (как в Telegram по тапу).</summary>
    private void OnAttachClicked(object? sender, EventArgs e)
    {
        if (_sendingAttachment)
        {
            return;
        }

        if (AttachMenuPanel.IsVisible)
        {
            _ = UiMotion.HideAsync(AttachMenuPanel);
            return;
        }

        AttachMenuPanel.IsVisible = true;
        _ = UiMotion.PopInAsync(AttachMenuPanel);
    }

    /// <summary>Выбор пункта меню скрепки: фото/видео, файл, музыка, голосовое, кружок.</summary>
    private async void OnAttachMenuItemTapped(object? sender, EventArgs e)
    {
        AttachMenuPanel.IsVisible = false;
        var user = _username;
        var page = HostPage;
        if (user is null || page is null || _sendingAttachment)
        {
            return;
        }

        var action = (sender as Element)?.StyleId;
#if ANDROID
        if (action is "photo" or "file" or "music" &&
            !await EnsureStorageReadPermissionAsync())
        {
            ShowHint(Loc.T("perm_storage", "Нужен доступ к файлам устройства."), isError: true);
            return;
        }
#endif
        switch (action)
        {
            case "photo":
                _ = NotifyActivityAsync("uploading_photo");
                // Вид сообщения определяется по расширению в ResolveContentType:
                // картинки сжимаются и уходят как фото, всё остальное — как файл.
                var mediaFiles = await FilePicker.Default.PickMultipleAsync(
                    PickerOptions(Loc.T("rs_036", "Выберите фото или видео"), AttachMediaTypes));
                await StagePickedFilesAsync(user, mediaFiles, messageKind: null);
                break;

            case "file":
                var files = await FilePicker.Default.PickMultipleAsync(
                    new PickOptions { PickerTitle = Loc.T("rs_035", "Выберите файлы") });
                await StagePickedFilesAsync(user, files, MessageKinds.File, skipCompression: true);
                break;

            case "music":
                var audioFiles = await FilePicker.Default.PickMultipleAsync(
                    PickerOptions(Loc.T("rs_029", "Выберите музыку"), AttachAudioTypes));
                await StagePickedFilesAsync(user, audioFiles, MessageKinds.File, skipCompression: true);
                break;

            case "voice":
                _ = NotifyActivityAsync("recording_voice");
                var recorded = await RecordVoiceMessageAsync(page);
                if (recorded is null)
                {
                    return;
                }

                await SendOneAttachmentAsync(
                    user,
                    "voice.m4a",
                    recorded.Value.ContentType,
                    recorded.Value.Data,
                    MessageKinds.Voice,
                    recorded.Value.DurationMs);
                break;

            case "circle":
                _ = NotifyActivityAsync("recording_video");
                var circle = await RecordVideoCircleAsync(page);
                if (circle is null)
                {
                    return;
                }

                await SendOneAttachmentAsync(
                    user, "circle.mp4", circle.Value.ContentType, circle.Value.Data, MessageKinds.VideoCircle);
                break;
        }
    }

    /// <summary>
    /// Выбирает файлы и складывает их в панель вложений, не отправляя сразу:
    /// пользователь может добавить подпись в поле ввода и нажать «Отправить».
    /// </summary>
    private async Task StagePickedFilesAsync(
        string user, IEnumerable<FileResult>? files, string? messageKind, bool skipCompression = false)
    {
        var picked = files?.ToList() ?? new List<FileResult>();
        if (picked.Count == 0 || !IsCurrent(user))
        {
            return;
        }

        var added = 0;
        foreach (var file in picked)
        {
            var data = await ReadAttachmentAsync(file);
            if (data is null)
            {
                ShowHint(
                    string.Format(Loc.T("rs_007"), file.FileName, MediaLimits.MaxBytes / (1024 * 1024)),
                    isError: true);
                continue;
            }

            var contentType = ResolveContentType(file);
            var kind = messageKind
                ?? (contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
                    ? null
                    : MessageKinds.File);
            var entry = new StagedAttachmentVm
            {
                FileName = file.FileName,
                ContentType = contentType,
                Data = data,
                MessageKind = kind,
                SkipCompression = skipCompression
            };
            _stagedMedia.Add(entry);
            _ = entry.PreparePreviewAsync();
            added++;
        }

        if (added > 0)
        {
            UpdateStagedMediaUi();
            MessageEntry.FocusInput();
        }
    }

    /// <summary>Добавляет файлы, полученные из другого приложения, в очередь вложений.</summary>
    public async Task StageSharedFilesAsync(IReadOnlyList<SharedIncomingFile>? files)
    {
        if (files is null || files.Count == 0 || _username is null)
        {
            return;
        }

        var added = 0;
        foreach (var file in files)
        {
            if (file.Bytes is not { Length: > 0 } || file.Bytes.LongLength > MediaLimits.MaxBytes)
            {
                continue;
            }

            var contentType = string.IsNullOrWhiteSpace(file.ContentType)
                ? "application/octet-stream"
                : file.ContentType;
            var kind = contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
                ? null
                : MessageKinds.File;
            var entry = new StagedAttachmentVm
            {
                FileName = file.FileName,
                ContentType = contentType,
                Data = file.Bytes,
                MessageKind = kind
            };
            _stagedMedia.Add(entry);
            _ = entry.PreparePreviewAsync();
            added++;
        }

        var caption = files
            .Select(item => item.Caption?.Trim())
            .FirstOrDefault(text => !string.IsNullOrWhiteSpace(text));
        var sharedText = string.Join(
            "\n",
            files.Where(item => !string.IsNullOrWhiteSpace(item.SharedText))
                .Select(item => item.SharedText!.Trim()));
        var composerText = !string.IsNullOrWhiteSpace(caption) ? caption : sharedText;
        if (string.IsNullOrWhiteSpace(MessageEntry.Text) && !string.IsNullOrWhiteSpace(composerText))
        {
            _suppressDraft = true;
            MessageEntry.Text = composerText;
            _suppressDraft = false;
            DraftLabel.IsVisible = true;
        }

        if (added > 0)
        {
            UpdateStagedMediaUi();
            MessageEntry.FocusInput();
        }
    }

    private void UpdateStagedMediaUi()
    {
        StagedMediaPanel.IsVisible = _stagedMedia.Count > 0;
    }

    private void ClearStagedMedia()
    {
        _stagedMedia.Clear();
        UpdateStagedMediaUi();
    }

    private void OnRemoveStagedMediaClicked(object? sender, EventArgs e)
    {
        if (sender is Button { CommandParameter: string id })
        {
            var item = _stagedMedia.FirstOrDefault(entry => entry.Id == id);
            if (item is not null)
            {
                _stagedMedia.Remove(item);
                UpdateStagedMediaUi();
            }
        }
    }

    private async void OnEditStagedMediaClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { CommandParameter: string id } || _sending || _sendingAttachment)
        {
            return;
        }

        var item = _stagedMedia.FirstOrDefault(entry => entry.Id == id);
        if (item is null || !item.CanEditImage)
        {
            return;
        }

        var user = _username;
        var page = HostPage;
        INavigation? navigation = null;
        try
        {
            navigation = page?.Navigation ?? Shell.Current?.Navigation;
        }
        catch
        {
            navigation = null;
        }

        if (navigation is null)
        {
            ShowHint(Loc.T("image_editor_unavailable", "Редактор фото недоступен на этом устройстве."), isError: true);
            return;
        }

        ImageEditResult? result;
        try
        {
            result = await ImageEditorPage.ShowAsync(navigation, item.Data, item.FileName, item.ContentType);
        }
        catch
        {
            ShowHint(Loc.T("image_editor_unavailable", "Редактор фото недоступен на этом устройстве."), isError: true);
            return;
        }

        if (result is null || result.Data.Length == 0 || user is null || !IsCurrent(user))
        {
            return;
        }

        var index = _stagedMedia.IndexOf(item);
        if (index < 0)
        {
            return;
        }

        var replacement = new StagedAttachmentVm
        {
            Id = item.Id,
            FileName = result.FileName,
            ContentType = result.ContentType,
            Data = result.Data,
            MessageKind = item.MessageKind,
            SkipCompression = true
        };
        _stagedMedia[index] = replacement;
        _ = replacement.PreparePreviewAsync();
        UpdateStagedMediaUi();
        MessageEntry.FocusInput();
    }

    /// <summary>Отправка одного вложения (записанные голосовое/кружок).</summary>
    private Task SendOneAttachmentAsync(
        string user,
        string fileName,
        string contentType,
        byte[] data,
        string? messageKind,
        long durationMs = 0)
    {
        var isOnce = _viewOnceNext;
        ResetViewOnce();
        return SendAttachmentsAsync(
            user,
            new[] { (fileName, data, contentType, messageKind, durationMs, false) },
            isOnce: isOnce);
    }

    /// <summary>
    /// Ставит вложения в очередь отправки: фото пережимаются, слишком большие
    /// пропускаются с подсказкой. Загрузка каждого файла идет в фоне с
    /// индикатором прогресса и кнопкой отмены в панели очереди.
    /// </summary>
    private async Task SendAttachmentsAsync(
        string user,
        IReadOnlyList<(string FileName, byte[] Data, string ContentType, string? Kind, long DurationMs, bool SkipCompression)> items,
        string? caption = null,
        bool isOnce = false)
    {
        if (items.Count == 0 || !IsCurrent(user))
        {
            return;
        }

        _sendingAttachment = true;
        try
        {
            // Несколько фото отправляются альбомом: у них общий идентификатор
            // и номер в альбоме (как в Telegram). Одноразовые вложения не
            // группируем в альбом, чтобы каждое открывалось и удалялось отдельно.
            var isAlbum = !isOnce && items.Count > 1;
            var albumId = isAlbum ? Guid.NewGuid().ToString("N") : null;
            var albumIndex = 0;
            var normalizedCaption = string.IsNullOrWhiteSpace(caption) ? null : caption.Trim();

            // Ответ на сообщение уходит вместе с вложениями, после этого панель ответа закрывается.
            var reply = _replyingTo;
            _replyingTo = null;
            ReplyBar.IsVisible = false;

            foreach (var (fileName, data, contentType, kind, durationMs, skipCompression) in items)
            {
                var queued = new PendingMediaItem
                {
                    Username = user,
                    FileName = fileName,
                    Data = data,
                    ContentType = contentType,
                    MessageKind = kind,
                    DurationMs = durationMs,
                    SkipCompression = skipCompression,
                    Quality = _mediaQuality,
                    IsOnce = isOnce,
                    Caption = albumIndex == 0 || CaptionAllItems ? normalizedCaption : null,
                    AlbumId = isAlbum ? albumId : null,
                    AlbumIndex = isAlbum ? albumIndex : 0,
                    AlbumCount = isAlbum ? items.Count : 1,
                    ReplyToMessageId = reply?.Id,
                    ReplyToText = reply?.Text,
                    ReplyToFileName = reply?.FileName,
                    ReplyToSender = reply?.ReplyAuthorName
                };
                if (_queuePausedAll)
                {
                    queued.SetPaused(true);
                }
                _pendingMedia.Add(queued);

                albumIndex++;
            }

            UpdateQueueVisibility();
            _ = ProcessMediaQueueAsync();
        }
        finally
        {
            // _sendingAttachment сбрасывается в ProcessMediaQueueAsync,
            // когда очередь полностью опустеет.
        }
    }

    /// <summary>
    /// Последовательно загружает файлы из очереди. Каждый файл — отдельный
    /// элемент с прогрессом; отмена любого элемента удаляет его и локальное
    /// сообщение, которое уже было сохранено как ставящееся в очередь.
    /// </summary>
    private IEnumerable<(Button Button, MediaUploadQuality Quality)> GetQualityButtons()
    {
        yield return (QualityOriginalButton, MediaUploadQuality.Original);
        yield return (QualityHighButton, MediaUploadQuality.High);
        yield return (QualityMediumButton, MediaUploadQuality.Medium);
        yield return (QualityLowButton, MediaUploadQuality.Low);
    }

    private void ConfigureMediaQualityUi()
    {
        foreach (var (button, _) in GetQualityButtons())
        {
            button.BorderWidth = 1;
            button.CornerRadius = 10;
            button.Padding = new Thickness(8, 4);
            button.MinimumHeightRequest = 28;
            button.HeightRequest = 28;
            button.FontSize = 11;
        }

        UpdateMediaQualityUi();
    }

    private void UpdateMediaQualityUi()
    {
        foreach (var (button, quality) in GetQualityButtons())
        {
            var selected = quality == _mediaQuality;
            button.SetDynamicResource(Button.BackgroundColorProperty, selected ? "Accent" : "SurfaceAlt");
            button.SetDynamicResource(Button.TextColorProperty, selected ? "AccentText" : "TextPrimary");
            button.SetDynamicResource(Button.BorderColorProperty, selected ? "Accent" : "BorderColor");
        }
    }

    private void OnMediaQualityClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { CommandParameter: string raw } ||
            !Enum.TryParse<MediaUploadQuality>(raw, ignoreCase: true, out var quality))
        {
            return;
        }

        _mediaQuality = quality;
        MediaQualitySettings.Current = quality;
        UpdateMediaQualityUi();
    }

    private static bool CanApplyMediaQuality(PendingMediaItem item)
    {
        if (item.SkipCompression || item.Quality == MediaUploadQuality.Original)
        {
            return false;
        }

        if (item.MessageKind is not null && item.MessageKind != MessageKinds.File)
        {
            return false;
        }

        var contentType = item.ContentType ?? string.Empty;
        if (contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            return item.MessageKind is null;
        }

        return contentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task PrepareQueuedMediaAsync(PendingMediaItem item)
    {
        if (!CanApplyMediaQuality(item))
        {
            return;
        }

        var rawData = item.Data;
        var rawContentType = item.ContentType;
        if (rawContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            var (maxSide, jpegQuality) = MediaQualitySettings.ImageParameters(item.Quality);
            var prepared = await Task.Run(
                () => MediaCompression.CompressImage(rawData, rawContentType, maxSide, jpegQuality));
            if (prepared.Data.Length > 0)
            {
                item.Data = prepared.Data;
                item.ContentType = prepared.ContentType;
            }
        }
        else if (rawContentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
        {
            var maxHeight = MediaQualitySettings.VideoMaxHeight(item.Quality);
            var prepared = await MediaCompression.CompressVideoAsync(rawData, rawContentType, maxHeight);
            if (prepared.Data.Length > 0)
            {
                item.Data = prepared.Data;
                item.ContentType = prepared.ContentType;
            }
        }
    }

    private static string QueueProgressText(int percent) =>
        string.Format(
            Loc.T("upload_status_progress_fmt", "Загрузка… {0}%"),
            Math.Clamp(percent, 0, 100));

    private static bool IsPermanentQueueError(Exception ex) =>
        (ex is ApiException api &&
            (int)api.StatusCode < 500 &&
            api.StatusCode != System.Net.HttpStatusCode.RequestTimeout) ||
        ex is InvalidOperationException or ArgumentException
            or System.Security.Cryptography.CryptographicException;

    private void UpdateQueueVisibility()
    {
        SendQueuePanel.IsVisible = _pendingMedia.Count > 0;
        if (_pendingMedia.Count == 0)
        {
            _queuePausedAll = false;
        }

        UpdateQueuePauseAllUi();
    }

    private void UpdateQueuePauseAllUi()
    {
        if (QueuePauseAllButton is null)
        {
            return;
        }

        QueuePauseAllButton.ImageSource = ImageSource.FromFile(
            _queuePausedAll ? "icon_play_light.png" : "icon_pause_light.png");
    }

    private void SetQueueStatus(PendingMediaItem item, string status)
    {
        if (MainThread.IsMainThread)
        {
            item.Status = status;
        }
        else
        {
            MainThread.BeginInvokeOnMainThread(() => item.Status = status);
        }
    }

    private void UpdateQueueItemPauseStatus(PendingMediaItem item)
    {
        if (item.IsFailed)
        {
            return;
        }

        SetQueueStatus(
            item,
            item.IsPaused
                ? Loc.T("upload_status_paused", "Пауза")
                : item.IsUploading
                    ? QueueProgressText(item.Progress)
                    : Loc.T("upload_status_preparing", "Подготовка…"));
    }

    private void OnToggleQueueItemPauseClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { CommandParameter: string id })
        {
            return;
        }

        var item = _pendingMedia.FirstOrDefault(entry => entry.Id == id);
        if (item is null || item.IsFailed)
        {
            return;
        }

        item.SetPaused(!item.IsPaused);
        UpdateQueueItemPauseStatus(item);
    }

    private void OnToggleQueuePauseAllClicked(object? sender, EventArgs e)
    {
        _queuePausedAll = !_queuePausedAll;
        foreach (var item in _pendingMedia.Where(entry => !entry.IsFailed))
        {
            item.SetPaused(_queuePausedAll);
            UpdateQueueItemPauseStatus(item);
        }

        UpdateQueuePauseAllUi();
    }

    private void OnRetryQueuedMediaClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { CommandParameter: string id } || _processingMediaQueue)
        {
            return;
        }

        var item = _pendingMedia.FirstOrDefault(entry => entry.Id == id);
        if (item is null || !item.IsFailed)
        {
            return;
        }

        _ = RetryQueuedItemAsync(item);
    }

    private async Task ProcessMediaQueueAsync()
    {
        if (_processingMediaQueue || _pendingMedia.Count == 0)
        {
            return;
        }

        _processingMediaQueue = true;
        _sendingAttachment = true;
        try
        {
            UpdateQueueVisibility();
            while (_pendingMedia.Count > 0)
            {
                var item = _pendingMedia[0];
                if (item.Cts.Token.IsCancellationRequested)
                {
                    await RemoveQueuedItemAsync(item);
                    continue;
                }

                if (item.IsFailed)
                {
                    break;
                }

                item.ClearFailure();
                item.SetUploading(true);
                item.Progress = 0;
                if (_queuePausedAll)
                {
                    item.SetPaused(true);
                }

                try
                {
                    if (string.IsNullOrWhiteSpace(item.Username))
                    {
                        await RemoveQueuedItemAsync(item);
                        continue;
                    }

                    if (CanApplyMediaQuality(item))
                    {
                        SetQueueStatus(item, Loc.T("upload_status_compressing", "Сжатие…"));
                        await PrepareQueuedMediaAsync(item);
                        if (item.Cts.Token.IsCancellationRequested)
                        {
                            await RemoveQueuedItemAsync(item);
                            continue;
                        }
                    }

                    item.Status = item.IsPaused
                        ? Loc.T("upload_status_paused", "Пауза")
                        : QueueProgressText(0);
                    var progress = new Progress<int>(percent =>
                    {
                        if (item.Cts.Token.IsCancellationRequested)
                        {
                            return;
                        }

                        var value = Math.Clamp(percent, 0, 100);
                        MainThread.BeginInvokeOnMainThread(() =>
                        {
                            item.Progress = value;
                            if (!item.IsPaused)
                            {
                                item.Status = QueueProgressText(value);
                            }
                        });
                    });

                    var onlineBeforeSend = _chatManager.IsOnline;
                    await _chatManager.SendMediaAsync(
                        item.Username,
                        item.FileName,
                        item.ContentType,
                        item.Data,
                        messageKind: item.MessageKind,
                        clientMessageId: item.Id,
                        progress: progress,
                        cancellationToken: item.Cts.Token,
                        albumId: item.AlbumId,
                        albumIndex: item.AlbumIndex,
                        albumCount: item.AlbumCount,
                        replyToMessageId: item.ReplyToMessageId,
                        replyToText: item.ReplyToText,
                        replyToFileName: item.ReplyToFileName,
                        replyToSender: item.ReplyToSender,
                        caption: item.Caption,
                        isOnce: item.IsOnce,
                        durationMs: item.DurationMs,
                        uploadPauseGate: item.PauseGateAsync);

                    if (!onlineBeforeSend)
                    {
                        item.SetUploading(false);
                        item.MarkFailed(
                            waitingNetwork: true,
                            Loc.T("upload_status_waiting_network", "Ожидание сети"));
                        break;
                    }

                    item.SetUploading(false);
                    item.Progress = 100;
                    item.Status = Loc.T("upload_status_sent", "Отправлено");
                    await Task.Delay(350, item.Cts.Token);
                    await RemoveFromQueueAsync(item);
                }
                catch (OperationCanceledException)
                {
                    await RemoveQueuedItemAsync(item);
                }
                catch (Exception ex)
                {
                    item.SetUploading(false);
                    if (IsPermanentQueueError(ex))
                    {
                        ShowHint(
                            string.Format(Loc.T("uc_036"), item.FileName, ex.Message),
                            isError: true);
                        await RemoveQueuedItemAsync(item);
                    }
                    else
                    {
                        var waiting = !_chatManager.IsOnline;
                        item.MarkFailed(
                            waiting,
                            waiting
                                ? Loc.T("upload_status_waiting_network", "Ожидание сети")
                                : Loc.T("upload_status_error", "Ошибка отправки"));
                        ShowHint(
                            string.Format(Loc.T("uc_036"), item.FileName, ex.Message),
                            isError: true);
                        break;
                    }
                }
            }
        }
        finally
        {
            _processingMediaQueue = false;
            _sendingAttachment = _pendingMedia.Count > 0;
            UpdateQueueVisibility();
        }
    }

    private async Task RetryQueuedItemAsync(PendingMediaItem item)
    {
        if (_processingMediaQueue || item.Cts.Token.IsCancellationRequested)
        {
            return;
        }

        _processingMediaQueue = true;
        _sendingAttachment = true;
        item.PrepareRetry();
        if (_queuePausedAll)
        {
            item.SetPaused(true);
        }

        try
        {
            item.Status = item.IsPaused
                ? Loc.T("upload_status_paused", "Пауза")
                : QueueProgressText(0);
            var progress = new Progress<int>(percent =>
            {
                if (item.Cts.Token.IsCancellationRequested)
                {
                    return;
                }

                var value = Math.Clamp(percent, 0, 100);
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    item.Progress = value;
                    if (!item.IsPaused)
                    {
                        item.Status = QueueProgressText(value);
                    }
                });
            });

            var resumed = await _chatManager.RetryPendingMediaUploadAsync(
                item.Username,
                item.Id,
                progress,
                item.Cts.Token,
                item.PauseGateAsync);
            if (!resumed)
            {
                item.SetUploading(false);
                ShowHint(
                    Loc.T("upload_retry_missing", "Не удалось продолжить загрузку. Повторите отправку сообщения."),
                    isError: true);
                await RemoveFromQueueAsync(item);
            }
            else
            {
                item.SetUploading(false);
                item.Progress = 100;
                item.Status = Loc.T("upload_status_sent", "Отправлено");
                await Task.Delay(350, item.Cts.Token);
                await RemoveFromQueueAsync(item);
            }
        }
        catch (OperationCanceledException)
        {
            await RemoveQueuedItemAsync(item);
        }
        catch (Exception ex)
        {
            item.SetUploading(false);
            if (IsPermanentQueueError(ex))
            {
                ShowHint(
                    string.Format(Loc.T("uc_036"), item.FileName, ex.Message),
                    isError: true);
                await RemoveQueuedItemAsync(item);
            }
            else
            {
                var waiting = !_chatManager.IsOnline;
                item.MarkFailed(
                    waiting,
                    waiting
                        ? Loc.T("upload_status_waiting_network", "Ожидание сети")
                        : Loc.T("upload_status_error", "Ошибка отправки"));
                ShowHint(
                    string.Format(Loc.T("uc_036"), item.FileName, ex.Message),
                    isError: true);
            }
        }
        finally
        {
            _processingMediaQueue = false;
            _sendingAttachment = _pendingMedia.Count > 0;
            UpdateQueueVisibility();
            if (_pendingMedia.Count > 0 && !_pendingMedia[0].IsFailed)
            {
                _ = ProcessMediaQueueAsync();
            }
        }
    }

    private async Task RemoveQueuedItemAsync(PendingMediaItem item)
    {
        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            _pendingMedia.Remove(item);
            var message = _messages.FirstOrDefault(m => m.Id == item.Id);
            if (message is not null)
            {
                _messages.Remove(message);
            }
        });

        try
        {
            await _chatManager.DeleteMessageAsync(item.Id, item.Username);
        }
        catch
        {
            // Локальное сообщение могло ещё не успеть сохраниться.
        }

        UpdateQueueVisibility();
    }

    private async Task RemoveFromQueueAsync(PendingMediaItem item)
    {
        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            _pendingMedia.Remove(item);
            UpdateQueueVisibility();
        });
    }

    private async Task CancelFailedQueuedItemAsync(PendingMediaItem item)
    {
        await RemoveQueuedItemAsync(item);
        _sendingAttachment = _pendingMedia.Count > 0;
        if (_pendingMedia.Count > 0)
        {
            _ = ProcessMediaQueueAsync();
        }
    }

    private void OnCancelMediaClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { CommandParameter: string id })
        {
            return;
        }

        var item = _pendingMedia.FirstOrDefault(i => i.Id == id);
        if (item is null)
        {
            return;
        }

        item.Cts.Cancel();
        if (!_processingMediaQueue)
        {
            _ = CancelFailedQueuedItemAsync(item);
        }
    }

    private void TryResumeWaitingQueue()
    {
        if (_processingMediaQueue || _pendingMedia.Count == 0)
        {
            return;
        }

        var first = _pendingMedia[0];
        if (first.IsFailed && first.IsWaitingNetwork)
        {
            _ = RetryQueuedItemAsync(first);
        }
    }

    /// <summary>📄 — экспортировать переписку в самостоятельный HTML-файл.</summary>
    private async void OnExportChatClicked(object sender, EventArgs e)
    {
        var user = _username;
        if (user is null)
        {
            return;
        }

        if (_messages.Count == 0)
        {
            ShowHint(Loc.T("rs_106", "Нет сообщений для экспорта."), isError: true);
            return;
        }

        try
        {
            var html = BuildExportHtml(user, _messages.ToList());
            var fileName = $"SecureChat_{user}_{DateTime.Now:yyyyMMdd_HHmm}.html";
            var path = Path.Combine(FileSystem.CacheDirectory, fileName);
            await File.WriteAllTextAsync(path, html, System.Text.Encoding.UTF8);

            await Launcher.Default.OpenAsync(new OpenFileRequest(fileName, new ReadOnlyFile(path)));
            ShowHint(Loc.T("rs_173", "Экспорт сохранён и открыт в браузере."), isError: false);
        }
        catch (Exception ex)
        {
            ShowHint(string.Format(Loc.T("rs_100"), ex.Message), isError: true);
        }
    }

    /// <summary>
    /// Собирает автономную HTML-страницу переписки: даты, пузыри слева/справа,
    /// цитаты ответов, отметки «переслано/отредактировано» и реакции.
    /// </summary>
    private static string BuildExportHtml(string username, IReadOnlyList<MessageVm> messages)
    {
        static string Escape(string value) => System.Net.WebUtility.HtmlEncode(value);

        const string css = """
            * { box-sizing: border-box; }
            body {
                margin: 0; padding: 24px;
                background: #0e1621; color: #e9edf5;
                font: 15px/1.45 -apple-system, "Segoe UI", Roboto, Arial, sans-serif;
            }
            h1 { font-size: 20px; margin: 0 0 4px; }
            .meta { color: #7d8b9e; font-size: 13px; margin-bottom: 20px; }
            .day { text-align: center; margin: 22px 0 12px; }
            .day span {
                background: #182533; color: #7d8b9e;
                padding: 4px 12px; border-radius: 14px; font-size: 12px;
            }
            .msg {
                max-width: 640px; padding: 8px 12px; border-radius: 12px;
                margin: 6px 0;
            }
            .msg.them { background: #182533; }
            .msg.me { background: #2b5278; margin-left: auto; }
            .sender { font-size: 12px; color: #6ab2f2; font-weight: 600; margin-bottom: 2px; }
            .quote {
                border-left: 3px solid #6ab2f2; padding: 2px 8px; margin-bottom: 4px;
                color: #9db2c9; font-size: 13px;
                background: rgba(255,255,255,0.05); border-radius: 4px;
            }
            .text { white-space: pre-wrap; word-break: break-word; }
            .tag { color: #9db2c9; font-size: 12px; }
            .time { text-align: right; font-size: 11px; color: #7d8b9e; margin-top: 4px; }
            .reactions { margin-top: 6px; display: flex; gap: 6px; flex-wrap: wrap; }
            .reactions span {
                background: rgba(255,255,255,0.08); border-radius: 10px;
                padding: 1px 8px; font-size: 12px;
            }
            """;

        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"ru\"><head><meta charset=\"utf-8\">");
        sb.AppendLine(string.Format(Loc.T("fx_002"), Escape(username)));
        sb.AppendLine($"<style>{css}</style></head><body>");
        sb.AppendLine(string.Format(Loc.T("fx_003"), Escape(username)));
        sb.AppendLine(
            string.Format("<div class=\"meta\">{0}</div>", string.Format(Loc.T("fx_004"), DateTime.Now, messages.Count)));

        foreach (var message in messages)
        {
            if (message.HasDateLabel)
            {
                sb.AppendLine($"<div class=\"day\"><span>{Escape(message.DateLabel)}</span></div>");
            }

            var body = message.Kind switch
            {
                MessageKinds.Voice => Loc.T("rs_197", "Голосовое сообщение"),
                MessageKinds.VideoCircle => Loc.T("rs_209", "Видеокружок"),
                MessageKinds.Image => Loc.T("rs_208", "Фото"),
                MessageKinds.File => $"{Loc.T("ui_169", "Файл")}: {message.FileName} ({message.FileSizeText})",
                _ => message.DisplayText
            };

            var quote = message.HasReplyQuote
                ? $"<div class=\"quote\"><b>{Escape(message.ReplyQuoteAuthorText)}</b><br>{Escape(message.ReplyQuoteText)}</div>"
                : string.Empty;

            var flags = string.Empty;
            if (message.IsForwarded)
            {
                flags += $" <span class=\"tag\">{Escape(message.ForwardedText)}</span>";
            }

            if (message.IsEdited)
            {
                flags += " <span class=\"tag\">" + Loc.T("fx_005") + "</span>";
            }

            var reactions = string.Empty;
            if (message.HasReactions)
            {
                var chips = string.Join(
                    " ",
                    message.ReactionChips.Select(c => $"{c.Emoji} {c.CountText}"));
                reactions = $"<div class=\"reactions\"><span>{chips}</span></div>";
            }

            var sender = message.IsMine ? Loc.T("rs_028", "Вы") : message.SenderDisplay;
            sb.AppendLine(
                $"<div class=\"msg {(message.IsMine ? "me" : "them")}\">" +
                $"<div class=\"sender\">{Escape(sender)}</div>" +
                $"<div class=\"text\">{quote}{Escape(body)}{flags}</div>" +
                $"{reactions}" +
                $"<div class=\"time\">{message.TimeText}</div>" +
                "</div>");
        }

        sb.AppendLine("</body></html>");
        return sb.ToString();
    }

#if WINDOWS
    private static ChatView? _activeDropTarget;
    private static Microsoft.UI.Xaml.UIElement? _hookedContent;
    private static System.Threading.Timer? _dropSweepTimer;
    private static int _dragOverSeen;
    private static bool _elevatedWarningShown;

    /// <summary>Диагностический лог перетаскивания (временный файл в %TEMP%).</summary>
    private static readonly string DropLogPath = Path.Combine(
        Path.GetTempPath(),
        "securechat-drop.log");

    private static void LogDrop(string message)
    {
        try
        {
            File.AppendAllText(
                DropLogPath,
                $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}");
        }
        catch
        {
            // Лог — не критично.
        }
    }

    /// <summary>Процесс запущен с правами администратора (важно для перетаскивания, UIPI).</summary>
    private static bool IsRunningElevated()
    {
        try
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            return new System.Security.Principal.WindowsPrincipal(identity)
                .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Включает приём перетаскивания на всех элементах окна: WinUI проверяет
    /// AllowDrop у элемента под курсором, а не только у корня.
    /// </summary>
    private static int EnableDropInTree(Microsoft.UI.Xaml.DependencyObject? root)
    {
        if (root is null)
        {
            return 0;
        }

        var count = 0;
        try
        {
            var children = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
            for (var i = 0; i < children; i++)
            {
                Microsoft.UI.Xaml.DependencyObject child;
                try
                {
                    child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
                }
                catch
                {
                    continue;
                }

                if (child is Microsoft.UI.Xaml.UIElement element)
                {
                    element.AllowDrop = true;
                    count++;
                }

                count += EnableDropInTree(child);
            }
        }
        catch
        {
            // Дерево меняется на лету — частичный обход не страшен.
        }

        return count;
    }
    private bool _pasteHooked;

    /// <summary>
    /// Однократно подключает перетаскивание файлов в окно приложения
    /// и вставку из буфера (Ctrl+V). Файлы уходят в активный чат.
    /// </summary>
    private void EnsureWindowHooks()
    {
        _activeDropTarget = this;

        // WinUI отдаёт события перетаскивания только элементам с AllowDrop=true.
        // Включаем и на корневом элементе окна, и на самом чате: иначе
        // перетаскивание в область переписки не срабатывает.
        if (Handler?.PlatformView is Microsoft.UI.Xaml.UIElement ownView)
        {
            ownView.AllowDrop = true;
        }

        if (TryGetPlatformWindow() is { } platformWindow &&
            platformWindow.Content is Microsoft.UI.Xaml.UIElement content)
        {
            content.AllowDrop = true;

            // Обработчики вешаем на текущее содержимое окна: при навигации
            // корневой элемент может смениться.
            if (!ReferenceEquals(_hookedContent, content))
            {
                _hookedContent = content;

                content.AddHandler(
                    Microsoft.UI.Xaml.UIElement.DragOverEvent,
                    new Microsoft.UI.Xaml.DragEventHandler(OnWindowDragOver),
                    true);
                content.AddHandler(
                    Microsoft.UI.Xaml.UIElement.DropEvent,
                    new Microsoft.UI.Xaml.DragEventHandler(OnWindowDrop),
                    true);
            }

            LogDrop($"hooks: content={content.GetType().Name} elevated={IsRunningElevated()}");
        }

        EnableDropInTree(Handler?.PlatformView as Microsoft.UI.Xaml.DependencyObject);
        StartDropSweep();
        HookPasteAccelerator();
    }

    /// <summary>
    /// Периодически включает AllowDrop на свежих элементах окна: список
    /// сообщений и меню создают новые элементы уже после подключения.
    /// </summary>
    private static void StartDropSweep()
    {
        if (_dropSweepTimer is not null)
        {
            return;
        }

        _dropSweepTimer = new System.Threading.Timer(_ =>
        {
            try
            {
                if (TryGetPlatformWindow()?.Content is Microsoft.UI.Xaml.DependencyObject root)
                {
                    MainThread.BeginInvokeOnMainThread(() => EnableDropInTree(root));
                }
            }
            catch
            {
                // Фоновый обход — ошибки не важны.
            }
        }, null, 1000, 1500);
    }

    /// <summary>Окно WinUI, в котором живёт чат.</summary>
    private static Microsoft.UI.Xaml.Window? TryGetPlatformWindow()
    {
        var window = Application.Current?.Windows.FirstOrDefault();
        if (window?.Handler?.PlatformView is Microsoft.UI.Xaml.Window platformWindow)
        {
            return platformWindow;
        }

        return HostPageForWindow()?.Window?.Handler?.PlatformView as Microsoft.UI.Xaml.Window;
    }

    private static Page? HostPageForWindow() =>
        Application.Current?.Windows.FirstOrDefault()?.Page;

    private static void OnWindowDragOver(object sender, Microsoft.UI.Xaml.DragEventArgs e)
    {
        try
        {
            var target = _activeDropTarget;
            var hasFiles = HasFiles(e) &&
                target is not null &&
                !string.IsNullOrWhiteSpace(target._username);

            if (_dragOverSeen++ < 5)
            {
                LogDrop($"dragover: sender={sender?.GetType().Name} files={hasFiles}");
            }

            e.AcceptedOperation = hasFiles
                ? Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy
                : Windows.ApplicationModel.DataTransfer.DataPackageOperation.None;

            if (hasFiles)
            {
                e.DragUIOverride.Caption = Loc.T("rs_115", "Отправить как вложение");
            }

            e.Handled = true;
        }
        catch (Exception ex)
        {
            LogDrop($"dragover error: {ex.Message}");
            e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.None;
        }
    }

    /// <summary>В перетаскивании есть файлы (формат оболочки Windows).</summary>
    private static bool HasFiles(Microsoft.UI.Xaml.DragEventArgs e)
    {
        var view = e.DataView;
        if (view.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems))
        {
            return true;
        }

        // WinUI 3 на рабочем столе часто отдаёт приватный формат FileDrop.
        try
        {
            if (view.Contains("FileDrop"))
            {
                return true;
            }
        }
        catch
        {
            // Форматы недоступны — считаем, что файлов нет.
        }

        return false;
    }

    private static async void OnWindowDrop(object sender, Microsoft.UI.Xaml.DragEventArgs e)
    {
        var target = _activeDropTarget;
        LogDrop($"drop: sender={sender?.GetType().Name} target={target is not null} loaded={target?.IsLoaded}");
        if (target is null || !target.IsLoaded)
        {
            return;
        }

        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            var files = new List<(string Name, string Path)>();
            foreach (var item in items)
            {
                if (item is Windows.Storage.StorageFile file && !string.IsNullOrEmpty(file.Path))
                {
                    files.Add((file.Name, file.Path));
                }
            }

            if (files.Count > 0)
            {
                await target.SendDroppedFilesAsync(files);
            }
        }
        catch (Exception ex)
        {
            target.ShowHint(string.Format(Loc.T("rs_092"), ex.Message), isError: true);
        }

        e.Handled = true;
    }

    /// <summary>Файлы из drag & drop или буфера уходят как вложения чата.</summary>
    private async Task SendDroppedFilesAsync(IReadOnlyList<(string Name, string Path)> files)
    {
        var user = _username;
        if (user is null || _sendingAttachment || !IsCurrent(user))
        {
            // Чат не открыт — подсказываем, куда бросить файлы.
            ShowHint(Loc.T("rs_112", "Откройте чат, чтобы отправить вложения."), isError: true);
            return;
        }

        var added = 0;
        foreach (var (name, path) in files)
        {
            byte[] data;
            try
            {
                data = await File.ReadAllBytesAsync(path);
            }
            catch
            {
                ShowHint(string.Format(Loc.T("rs_093"), name), isError: true);
                continue;
            }

            if (data.Length == 0)
            {
                continue;
            }

            if (data.Length > MediaLimits.MaxBytes)
            {
                ShowHint(
                    string.Format(Loc.T("rs_008"), name, MediaLimits.MaxBytes / (1024 * 1024)),
                    isError: true);
                continue;
            }

            var contentType = ResolveContentType(name);
            var kind = contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
                ? null
                : MessageKinds.File;
            var entry = new StagedAttachmentVm
            {
                FileName = name,
                ContentType = contentType,
                Data = data,
                MessageKind = kind
            };
            _stagedMedia.Add(entry);
            _ = entry.PreparePreviewAsync();
            added++;
        }

        if (added > 0)
        {
            UpdateStagedMediaUi();
            MessageEntry.FocusInput();
        }
    }

    /// <summary>Ctrl+V в поле ввода: файлы из буфера вставляются вложениями.</summary>
    private void HookPasteAccelerator()
    {
        if (_pasteHooked ||
            MessageEntry.Editable.Handler?.PlatformView is not Microsoft.UI.Xaml.UIElement input)
        {
            return;
        }

        _pasteHooked = true;

        var accelerator = new Microsoft.UI.Xaml.Input.KeyboardAccelerator
        {
            Key = Windows.System.VirtualKey.V,
            Modifiers = Windows.System.VirtualKeyModifiers.Control
        };
        accelerator.Invoked += OnPasteAcceleratorInvoked;
        input.KeyboardAccelerators.Add(accelerator);
    }

    private async void OnPasteAcceleratorInvoked(
        Microsoft.UI.Xaml.Input.KeyboardAccelerator sender,
        Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        try
        {
            var content = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
            if (!content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems))
            {
                // В буфере текст или картинка-изображение — обычная вставка.
                return;
            }

            // Файлы в буфере — подавляем текстовую вставку, уходим вложениями.
            args.Handled = true;

            var items = await content.GetStorageItemsAsync();
            var files = new List<(string Name, string Path)>();
            foreach (var item in items)
            {
                if (item is Windows.Storage.StorageFile file && !string.IsNullOrEmpty(file.Path))
                {
                    files.Add((file.Name, file.Path));
                }
            }

            if (files.Count > 0)
            {
                await SendDroppedFilesAsync(files);
            }
        }
        catch (Exception ex)
        {
            ShowHint(string.Format(Loc.T("rs_080"), ex.Message), isError: true);
        }
    }
#endif

    private static async Task<byte[]?> ReadAttachmentAsync(FileResult file)
    {
        await using var stream = await file.OpenReadAsync();
        if (stream.CanSeek && stream.Length > MediaLimits.MaxBytes)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        while (true)
        {
            var read = await stream.ReadAsync(chunk);
            if (read == 0)
            {
                break;
            }

            if (buffer.Length + read > MediaLimits.MaxBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static string ResolveContentType(FileResult file)
    {
        if (!string.IsNullOrWhiteSpace(file.ContentType) &&
            !string.Equals(file.ContentType, "application/octet-stream", StringComparison.OrdinalIgnoreCase))
        {
            return file.ContentType;
        }

        return ResolveContentType(file.FileName);
    }

    private static string ResolveContentType(string fileName) =>
        Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".bmp" => "image/bmp",
            ".heic" => "image/heic",
            ".mp4" => "video/mp4",
            ".mp3" => "audio/mpeg",
            ".pdf" => "application/pdf",
            ".doc" => "application/msword",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ".xls" => "application/vnd.ms-excel",
            ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            _ => "application/octet-stream"
        };

    private void OnSearchInChatClicked(object sender, EventArgs e)
    {
        MessageSearchBar.IsVisible = !MessageSearchBar.IsVisible;
        if (MessageSearchBar.IsVisible)
        {
            MessageSearchBar.Focus();
        }
        else
        {
            MessageSearchBar.Text = string.Empty;
        }
    }

    private void OnMessageSearchChanged(object? sender, TextChangedEventArgs e)
    {
        _messageQuery = (e.NewTextValue ?? string.Empty).Trim();
        ApplySearchMatches();
    }

    private void OnInfoPanelClicked(object sender, EventArgs e)
    {
        if (InfoPanel.IsVisible)
        {
            CloseInfoPanel();
            return;
        }

        ShowInfoTab(ProfileTab);
    }

    // ================================================================
    // МЕНЮ ЧАТА (⋮)
    // ================================================================

    /// <summary>Готовит общие элементы контекстного меню к повторному открытию:
    /// после закрытия анимация скрывает Border и scrim, и без сброса меню
    /// открывалось бы только один раз.</summary>
    private bool PrepareContextMenu()
    {
        if (_contextMenuClosing)
        {
            return false;
        }

        ContextMenuScrim.IsVisible = true;
        ContextMenuScrim.Opacity = 0;
        ContextMenuBorder.IsVisible = true;
        ContextMenuBorder.Opacity = 1;
        ContextMenuBorder.Scale = 1;
        return true;
    }

    /// <summary>Кнопка ⋮ в шапке — меню чата в стиле Telegram.</summary>
    private void OnChatMenuClicked(object sender, EventArgs e)
    {
        ShowChatMenu();
    }

    /// <summary>Меню чата: профиль, обои, экспорт, настройки, очистка и удаление.</summary>
    private void ShowChatMenu()
    {
        if (!PrepareContextMenu())
        {
            return;
        }

        ContextMenuItems.Children.Clear();

        AddMenuItem(Loc.T("rs_199", "👤 Профиль, медиа и закреплённые"), () =>
        {
            OnInfoPanelClicked(this, EventArgs.Empty);
            return Task.CompletedTask;
        });

        AddMenuItem(Loc.T("stories_title", "Истории"), () =>
        {
            OnStoriesClicked(this, EventArgs.Empty);
            return Task.CompletedTask;
        });

        AddMenuItem(Loc.T("rs_219", "🖼 Обои чата"), SetWallpaperAsync);

        AddMenuItem(Loc.T("rs_206", "📤 Экспорт истории чата"), () =>
        {
            OnExportChatClicked(this, EventArgs.Empty);
            return Task.CompletedTask;
        });

        AddMenuItem(Loc.T("rs_187", "⚙ Настройки"), () =>
        {
            SettingsRequested?.Invoke();
            return Task.CompletedTask;
        });

        // «Избранное» — служебный чат: его нельзя очистить или удалить.
        if (!string.Equals(_username, ChatManager.SelfChatUsername, StringComparison.OrdinalIgnoreCase))
        {
            AddMenuItem("Очистить историю", ClearChatHistoryAsync);

            AddMenuItem(Loc.T("rs_221", "🗑 Удалить чат"), DeleteChatAsync, isDanger: true);
        }

        // Панель открывается под кнопкой ⋮ в правом верхнем углу.
        const double menuWidth = 248;
        var x = Math.Max(12, Width - menuWidth - 12);
        ContextMenuBorder.WidthRequest = menuWidth;
        ContextMenuBorder.Margin = new Thickness(x, 62, 0, 0);
        ContextMenuOverlay.IsVisible = true;
        ContextMenuScrim.Opacity = 0;
        _ = UiMotion.FadeInAsync(ContextMenuScrim, UiMotion.Fast);
        _ = UiMotion.PopInAsync(ContextMenuBorder);
    }

    /// <summary>Обои переписки: выбор картинки из галереи или файла.</summary>
    private async Task SetWallpaperAsync()
    {
        var walls = AppServices.Get<WallpaperService>();

        var applied = DeviceInfo.Platform == DevicePlatform.Android
            ? await walls.PickFromGalleryAsync()
            : await walls.PickFromFileAsync();

        if (!applied)
        {
            // На Android галереи может не быть — пробуем выбор файла.
            applied = await walls.PickFromFileAsync();
        }

        ShowHint(applied ? Loc.T("rs_111", "Обои чата обновлены") : Loc.T("rs_099", "Не удалось установить обои"), isError: !applied);
    }

    /// <summary>Очистка истории чата: «для всех» или «только у себя».</summary>
    private async Task ClearChatHistoryAsync()
    {
        var username = _username;
        var page = HostPage;
        if (string.IsNullOrWhiteSpace(username) || page is null)
        {
            return;
        }

        var scope = await page.DisplayActionSheet(
            Loc.T("dg_042", "Очистить историю?"),
            Loc.T("common_cancel", "Отмена"),
            null,
            Loc.T("dg_074", "Удалить для всех"),
            Loc.T("dg_073", "Только у себя"));
        if (scope is null || scope == Loc.T("common_cancel", "Отмена"))
        {
            return;
        }

        var forEveryone = string.Equals(scope, Loc.T("dg_074", "Удалить для всех"), StringComparison.OrdinalIgnoreCase);

        var confirmed = await page.DisplayAlert(
            Loc.T("dg_041", "Очистить историю"),
            forEveryone
                ? string.Format(Loc.T("dg_031"), username)
                : string.Format(Loc.T("dg_030"), username),
            Loc.T("common_delete", "Удалить"), Loc.T("common_cancel", "Отмена"));
        if (!confirmed)
        {
            return;
        }

        var cleared = await _chatManager.ClearConversationAsync(username, forEveryone);
        ShowHint(cleared
            ? forEveryone ? Loc.T("rs_058", "История удалена у всех") : Loc.T("rs_057", "История удалена только у вас")
            : Loc.T("rs_089", "Не удалось очистить историю"), isError: !cleared);
    }

    /// <summary>Удаление чата: «для всех» или «только у себя».</summary>
    private async Task DeleteChatAsync()
    {
        var username = _username;
        var page = HostPage;
        if (string.IsNullOrWhiteSpace(username) || page is null)
        {
            return;
        }

        var scope = await page.DisplayActionSheet(
            Loc.T("dg_081", "Удалить чат?"),
            Loc.T("common_cancel", "Отмена"),
            null,
            Loc.T("dg_074", "Удалить для всех"),
            Loc.T("dg_075", "Удалить для себя"));
        if (scope is null || scope == Loc.T("common_cancel", "Отмена"))
        {
            return;
        }

        var forEveryone = string.Equals(scope, Loc.T("dg_074", "Удалить для всех"), StringComparison.OrdinalIgnoreCase);

        var confirmed = await page.DisplayAlert(
            Loc.T("dg_080", "Удалить чат"),
            forEveryone
                ? string.Format(Loc.T("dg_046"), username)
                : string.Format(Loc.T("dg_085"), username),
            Loc.T("common_delete", "Удалить"), Loc.T("common_cancel", "Отмена"));
        if (!confirmed)
        {
            return;
        }

        var deleted = await _chatManager.DeleteConversationAsync(username, forEveryone);
        ShowHint(deleted
            ? forEveryone ? Loc.T("rs_172", "Чат удалён у всех") : Loc.T("rs_171", "Чат удалён только у вас")
            : Loc.T("rs_098", "Не удалось удалить чат"), isError: !deleted);

        if (deleted)
        {
            CloseRequested?.Invoke();
        }
    }

    private void OnCloseInfoPanelClicked(object sender, EventArgs e) => CloseInfoPanel();

    private void OnInfoPanelScrimTapped(object sender, TappedEventArgs e) => CloseInfoPanel();

    private void CloseInfoPanel()
    {
        var distance = InfoPanel.WidthRequest > 0 ? InfoPanel.WidthRequest : 320;
        _ = UiMotion.DrawerToggleAsync(InfoPanel, InfoPanelScrim, false, distance);
    }

    private void OnProfileTabClicked(object sender, EventArgs e) => ShowInfoTab(ProfileTab);

    private void OnMediaTabClicked(object sender, EventArgs e) => ShowInfoTab(MediaTab);

    private void OnPinnedTabClicked(object sender, EventArgs e) => ShowInfoTab(PinnedTab);

    private void ShowInfoTab(string tab)
    {
        ProfileSection.IsVisible = tab == ProfileTab;
        MediaSection.IsVisible = tab == MediaTab;
        PinnedSection.IsVisible = tab == PinnedTab;
        InfoPanelTitle.Text = tab switch
        {
            ProfileTab => Loc.T("settings_profile", "Профиль"),
            MediaTab => Loc.T("ui_063", "Медиа и файлы"),
            _ => Loc.T("ui_042", "Закреплённые сообщения")
        };
        UpdateInfoTabButtons(tab);

        // Панель могла быть закрыта, пока приходили сообщения.
        if (!InfoPanel.IsVisible)
        {
            RefreshMediaPanel();
        }
        RefreshSidePanels();
        InfoPanelSubtitle.Text = tab switch
        {
            ProfileTab => _conversation?.PublicTag ?? string.Empty,
            MediaTab => InfoPanelSubtitle.Text,
            _ => GetPinned().Count > 0
                ? $"{GetPinned().Count} · {Loc.T("ui_042", "Закреплённые сообщения")}"
                : string.Empty
        };

        var distance = InfoPanel.WidthRequest > 0 ? InfoPanel.WidthRequest : 320;
        _ = UiMotion.DrawerToggleAsync(InfoPanel, InfoPanelScrim, true, distance);
    }

    private void UpdateInfoTabButtons(string activeTab)
    {
        var tabs = new (string Key, Button Button)[]
        {
            (ProfileTab, ProfileTabButton),
            (MediaTab, MediaTabButton),
            (PinnedTab, PinnedTabButton)
        };
        foreach (var (key, button) in tabs)
        {
            var active = string.Equals(key, activeTab, StringComparison.Ordinal);
            if (active)
            {
                button.SetDynamicResource(Button.BackgroundColorProperty, "AccentSoft");
                button.Opacity = 1;
                button.Scale = 1.04;
            }
            else
            {
                button.BackgroundColor = Colors.Transparent;
                button.Opacity = 0.65;
                button.Scale = 1;
            }
        }
        ExportTabButton.Opacity = 0.65;
    }

    private void OnSettingsClicked(object sender, EventArgs e) => SettingsRequested?.Invoke();

    private void OnCloseClicked(object sender, EventArgs e) => CloseRequested?.Invoke();

    private void OnBackClicked(object sender, EventArgs e) => CloseRequested?.Invoke();

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        if (width <= 0)
        {
            return;
        }

        // Фиксируем читаемую колонку: MaximumWidthRequest сам по себе
        // на Windows не ограничивает CollectionView и шапку.
        var column = Math.Min(960, width);
        if (Math.Abs(MessagesColumn.WidthRequest - column) < 1 &&
            Math.Abs(Composer.WidthRequest - column) < 1)
        {
            return;
        }

        MessagesColumn.WidthRequest = column;
        Composer.WidthRequest = column;
    }

    private void OnMessagesScrolled(object? sender, ItemsViewScrolledEventArgs e)
    {
        _lastVisibleIndex = e.LastVisibleItemIndex;
        var lastIndex = _messages.Count - 1;
        if (lastIndex < 3)
        {
            ScrollToBottomButton.IsVisible = false;
            return;
        }
        var remaining = lastIndex - e.LastVisibleItemIndex;
        ScrollToBottomButton.IsVisible = remaining > 0;
        ScrollToBottomButton.Text = remaining > 99
            ? "↓ 99+"
            : remaining > 0 ? $"↓ {remaining}" : "↓";

        // Догружаем предыдущую страницу сообщений у верхней границы.
        // Откладываем на короткий интервал, чтобы не менять коллекцию
        // прямо во время прокрутки/ layout (на некоторых Android-устройствах
        // это приводит к нативному падению RecyclerView).
        if (!_isOpening && !_olderLoadScheduled && _loadedStartIndex > 0 &&
            e.FirstVisibleItemIndex <= 3)
        {
            _olderLoadScheduled = true;
            Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(180), () =>
            {
                _olderLoadScheduled = false;
                _ = LoadOlderMessagesAsync();
            });
        }

        // Догружаем медиа для только что появившихся в зоне просмотра сообщений.
        OnMessagesScrolledLoadMedia(e);
    }

    private void OnScrollToBottomClicked(object sender, EventArgs e)
    {
        if (_messages.Count == 0) return;
        MessagesView.ScrollTo(_messages[^1], position: ScrollToPosition.End, animate: true);
        ScrollToBottomButton.IsVisible = false;
    }

    private void HideScrollToBottom() => ScrollToBottomButton.IsVisible = false;

    private void UpdateScrollToBottomButton()
    {
        var remaining = _messages.Count - 1 - Math.Max(0, _lastVisibleIndex);
        ScrollToBottomButton.IsVisible = remaining > 0;
        ScrollToBottomButton.Text = remaining > 99
            ? "↓ 99+"
            : remaining > 0 ? $"↓ {remaining}" : "↓";
    }

    private void OnMessageRowLoaded(object? sender, EventArgs e)
    {
        if (sender is not VisualElement row ||
            row.BindingContext is not MessageVm message ||
            !message.PlayAppearMotion)
        {
            return;
        }

        message.PlayAppearMotion = false;
        if (_isOpening || !UiMotion.Enabled)
        {
            return;
        }

        _ = UiMotion.BubbleAppearAsync(row);
    }

    private void OnMessageRowUnloaded(object? sender, EventArgs e)
    {
        if (sender is not VisualElement row)
        {
            return;
        }

        UiMotion.Cancel(row);
        row.Opacity = 1;
        row.Scale = 1;
        row.TranslationY = 0;
    }

    private void OnBubbleTapped(object? sender, TappedEventArgs e)
    {
        if (GetMessage(sender) is not { } message)
        {
            return;
        }

        if (message.IsViewOnceTextHidden)
        {
            _ = OpenViewOnceTextAsync(message);
            return;
        }

        SelectMessage(message);
    }

    private void OnBubblePointerPressed(object? sender, PointerEventArgs e)
    {
        if (GetMessage(sender) is not { } message)
        {
            return;
        }

        if (message.IsViewOnceTextHidden)
        {
            // Контекстное меню не должно раскрывать скрытый текст до просмотра.
            return;
        }

        _menuPosition = e.GetPosition(this) ?? default;

#if WINDOWS
        object? platformArgs = e.PlatformArgs;
        if (platformArgs is Microsoft.UI.Xaml.Input.PointerRoutedEventArgs args &&
            args.GetCurrentPoint(null).Properties.IsRightButtonPressed)
        {
            ShowContextMenu(message);
        }
#else
        // Длинное нажатие открывает контекстное меню.
        _longPressCts = new CancellationTokenSource();
        _ = ShowContextMenuAfterLongPress(message, _longPressCts.Token);
#endif
    }

    private void SelectMessage(MessageVm message)
    {
        if (_selected is not null)
        {
            _selected.IsSelected = false;
        }

        _selected = ReferenceEquals(_selected, message) ? null : message;
        if (_selected is not null)
        {
            _selected.IsSelected = true;
        }
    }

    private async void OnQuickReactionClicked(object sender, EventArgs e)
    {
        if (sender is not Button button) return;
        if (button.BindingContext is not MessageVm message) return;
        var emoji = button.CommandParameter as string ?? "👍";
        try
        {
            await _chatManager.ToggleReactionAsync(message.Id, emoji);
        }
        catch { }
    }

    private async void OnActionCopyClicked(object sender, EventArgs e)
    {
        if (GetMessage(sender) is { } message)
        {
            await CopyMessageAsync(message);
        }
    }

    private async void OnActionMoreClicked(object sender, EventArgs e)
    {
        if (GetMessage(sender) is not { } message)
        {
            return;
        }

        var items = BuildExtraMenuItems(message);
        if (items.Count == 0)
        {
            return;
        }

        var page = HostPage;
        if (page is null)
        {
            return;
        }

        var labels = items.Select(item => item.Label).ToArray();
        var choice = await page.DisplayActionSheet(
            Loc.T("s_ui_065", "Действия"),
            Loc.T("common_cancel", "Отмена"),
            null,
            labels);
        if (string.IsNullOrWhiteSpace(choice))
        {
            return;
        }

        var chosen = items.FirstOrDefault(item => item.Label == choice);
        if (chosen.Action is not null)
        {
            await chosen.Action();
        }
    }

    private async void OnActionTranslateClicked(object sender, EventArgs e)
    {
        CrashLog.Step("translate clicked");
        if (GetMessage(sender) is not { } message)
        {
            CrashLog.Step("translate: message not found");
            return;
        }

        await TranslateMessageAsync(message);
    }

    private async Task TranslateMessageAsync(MessageVm message)
    {
        var text = message.DisplayText;
        if (string.IsNullOrWhiteSpace(text))
        {
            CrashLog.Step("translate: empty text");
            return;
        }

        var localization = AppServices.Get<LocalizationService>();
        try
        {
            var settings = AppServices.Get<TranslationSettingsService>();
            var target = settings.ResolveTarget(localization.Language);
            CrashLog.Step($"translate: target={target} len={text.Length}");
            message.SetTranslation(Loc.T("translate_progress", "Перевожу…"));
            var translated = await AppServices.Get<AiService>().TranslateAsync(text, target);
            message.SetTranslation(translated, !settings.ShowOriginal);
            CrashLog.Step($"translate ok len={translated.Length}");
        }
        catch (Exception ex)
        {
            CrashLog.Step($"translate error: {ex.Message}");
            message.SetTranslation(null);
            var page = HostPage;
            if (page is not null)
            {
                await page.DisplayAlert(Loc.T("common_error", "Ошибка"), ex.Message, "OK");
            }
        }
    }

    private void OnToggleTranslationClicked(object sender, EventArgs e)
    {
        if (GetMessage(sender) is { } message)
        {
            message.ToggleTranslationView();
        }
    }

    private async Task AutoTranslateAsync(MessageVm vm)
    {
        try
        {
            if (vm.IsViewOnceTextHidden)
            {
                return;
            }

            var settings = AppServices.Get<TranslationSettingsService>();
            if (!settings.AutoTranslate || string.IsNullOrWhiteSpace(vm.DisplayText)) return;

            var localization = AppServices.Get<LocalizationService>();
            var target = settings.ResolveTarget(localization.Language);
            var translated = await AppServices.Get<AiService>().TranslateAutoAsync(
                vm.DisplayText, target, settings.NeverCodes);
            if (!string.Equals(translated, vm.DisplayText, StringComparison.Ordinal))
            {
                vm.SetTranslation(translated);
            }
        }
        catch { }
    }

    private void OnActionReplyClicked(object sender, EventArgs e)
    {
        if (GetMessage(sender) is { } message)
        {
            ReplyTo(message);
        }
    }

    private async void OnActionReactionClicked(object sender, EventArgs e)
    {
        if (GetMessage(sender) is { } message)
        {
            await PickReactionAsync(message);
        }
    }

    private async void OnActionForwardClicked(object sender, EventArgs e)
    {
        if (GetMessage(sender) is { } message)
        {
            await ForwardAsync(message);
        }
    }

    private async void OnActionRetryClicked(object sender, EventArgs e)
    {
        if (GetMessage(sender) is { } message)
        {
            await RetryAsync(message);
        }
    }

    private async Task RetryAsync(MessageVm message)
    {
        var user = _username;
        if (user is null || !message.CanRetry || !IsCurrent(user))
        {
            return;
        }

        try
        {
            await _chatManager.RetryMessageAsync(user, message.Id);
            ShowHint(Loc.T("msg_retry_started", "Повторяем отправку…"), isError: false);
        }
        catch (Exception ex)
        {
            ShowHint(string.Format(Loc.T("rs_088"), ex.Message), isError: true);
        }
    }

    private async void OnActionPinClicked(object sender, EventArgs e)
    {
        if (GetMessage(sender) is { } message)
        {
            await TogglePinAsync(message);
        }
    }

    private async void OnActionBookmarkClicked(object sender, EventArgs e)
    {
        if (GetMessage(sender) is { } message)
        {
            await ToggleBookmarkAsync(message);
        }
    }

    private void OnActionEditClicked(object sender, EventArgs e)
    {
        if (GetMessage(sender) is { } message)
        {
            StartEdit(message);
        }
    }

    private async void OnActionDeleteClicked(object sender, EventArgs e)
    {
        if (GetMessage(sender) is { } message)
        {
            await DeleteAsync(message);
        }
    }

    // Чипы скрытых markdown-целей и карточки превью: три фиксированных слота.
    // Контекст у этих элементов — сам MessageVm, индекс слота известен из имени обработчика.

    private void OnChip0Tapped(object? sender, EventArgs e) => OpenSlotHref(sender, 0, preview: false);
    private void OnChip1Tapped(object? sender, EventArgs e) => OpenSlotHref(sender, 1, preview: false);
    private void OnChip2Tapped(object? sender, EventArgs e) => OpenSlotHref(sender, 2, preview: false);
    private void OnPreview0Tapped(object? sender, EventArgs e) => OpenSlotHref(sender, 0, preview: true);
    private void OnPreview1Tapped(object? sender, EventArgs e) => OpenSlotHref(sender, 1, preview: true);
    private void OnPreview2Tapped(object? sender, EventArgs e) => OpenSlotHref(sender, 2, preview: true);

    private void OpenSlotHref(object? sender, int slot, bool preview)
    {
        if (sender is not BindableObject { BindingContext: MessageVm vm })
        {
            return;
        }

        var url = preview ? vm.HrefForPreview(slot) : vm.HrefForChip(slot);
        if (!string.IsNullOrEmpty(url))
        {
            _ = OpenUrlAsync(url);
        }
    }

    /// <summary>Открывает ссылку: почту и телефон — в системных приложениях,
    /// веб — во встроенном браузере, при неудаче — в системном.</summary>
    private async Task OpenUrlAsync(string url)
    {
        if (url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("tel:", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                await Launcher.Default.OpenAsync(url);
            }
            catch (Exception ex)
            {
                ShowHint(string.Format(Loc.T("uc_035"), ex.Message), isError: true);
            }

            return;
        }

        var page = HostPage;
        if (page is null)
        {
            return;
        }

        try
        {
            await page.Navigation.PushAsync(new BrowserPage(url));
        }
        catch
        {
            // Встроенная навигация недоступна — открываем в системном браузере.
            try
            {
                await Browser.Default.OpenAsync(url, BrowserLaunchMode.SystemPreferred);
            }
            catch (Exception ex)
            {
                ShowHint(string.Format(Loc.T("uc_035"), ex.Message), isError: true);
            }
        }
    }

    private async Task CopyUrlsAsync(MessageVm message)
    {
        if (!EnsureSharingAllowed())
        {
            return;
        }

        try
        {
            await Clipboard.Default.SetTextAsync(string.Join("\n", message.Urls));
            ShowHint(Loc.T("fx_006"), isError: false);
        }
        catch (Exception ex)
        {
            ShowHint(string.Format(Loc.T("rs_095"), ex.Message), isError: true);
        }
    }

    private async Task CopyMessageLinkAsync(MessageVm message)
    {
        try
        {
            var link = DeepLink.BuildMessageLink("11", _username!, message.Id);
            await Clipboard.Default.SetTextAsync(link);
            ShowHint(Loc.T("rs_152", "Ссылка на сообщение скопирована."), isError: false);
        }
        catch (Exception ex)
        {
            ShowHint(string.Format(Loc.T("rs_094"), ex.Message), isError: true);
        }
    }

    private async Task CopyMessageAsync(MessageVm message)
    {
        if (!EnsureSharingAllowed())
        {
            return;
        }

        try
        {
            await Clipboard.Default.SetTextAsync(
                message.Kind is MessageKinds.Text or MessageKinds.Sticker ? message.Text : message.FileName);
            ShowHint(Loc.T("rs_146", "Скопировано."), isError: false);
        }
        catch (Exception ex)
        {
            ShowHint(string.Format(Loc.T("rs_095"), ex.Message), isError: true);
        }
    }

    private void ReplyTo(MessageVm message)
    {
        _replyingTo = message;
        _editingMessageId = null;
        EditBar.IsVisible = false;

        // Цитата ответа — это текст отвечаемого сообщения, а не его собственная цитата.
        var preview = string.IsNullOrWhiteSpace(message.Text)
            ? message.FileName
            : message.Text;
        var author = message.ReplyAuthorName;
        var who = string.IsNullOrWhiteSpace(author)
            ? string.Empty
            : string.Equals(author, _session.Username, StringComparison.OrdinalIgnoreCase)
                ? " на ваше сообщение"
                : $" на сообщение {author}";
        ReplyPreviewLabel.Text = string.Format(Loc.T("uc_072"), who, Shorten(preview, 70));
        ReplyBar.IsVisible = true;
        MessageEntry.FocusInput();
    }

    private void OnCancelReplyClicked(object sender, EventArgs e)
    {
        _replyingTo = null;
        ReplyBar.IsVisible = false;
        MessageEntry.FocusInput();
    }

    private void OnCancelEditClicked(object sender, EventArgs e)
    {
        _editingMessageId = null;
        EditBar.IsVisible = false;
        MessageEntry.Text = string.Empty;
        MessageEntry.FocusInput();
    }

    private async Task ShowContextMenuAfterLongPress(MessageVm message, CancellationToken token)
    {
        try
        {
            await Task.Delay(600, token);
            if (token.IsCancellationRequested)
            {
                return;
            }

            MainThread.BeginInvokeOnMainThread(() => ShowContextMenu(message));
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void StartEdit(MessageVm message)
    {
        if (message.Kind != MessageKinds.Text)
        {
            ShowHint(Loc.T("rs_141", "Редактирование доступно только для текстовых сообщений."), isError: true);
            return;
        }

        _editingMessageId = message.Id;
        _replyingTo = null;
        ReplyBar.IsVisible = false;
        EditPreviewLabel.Text = string.Format(Loc.T("uc_075"), message.TimeText);
        EditBar.IsVisible = true;
        MessageEntry.Text = message.Text;
        MessageEntry.FocusInput();
    }

    private void OnBubblePointerReleased(object? sender, PointerEventArgs e)
    {
        _longPressCts?.Cancel();
        _longPressCts = null;
    }

    private void OnBubblePointerExited(object? sender, PointerEventArgs e)
    {
        _longPressCts?.Cancel();
        _longPressCts = null;
    }

    private async Task PickReactionAsync(MessageVm message)
    {
        var page = HostPage;
        if (page is null || _username is null)
        {
            return;
        }

        var choice = await page.DisplayActionSheet(Loc.T("uc_063", "Реакция:"), Loc.T("common_cancel", "Отмена"), null, ReactionEmojis);
        if (string.IsNullOrEmpty(choice) || choice == Loc.T("common_cancel", "Отмена"))
        {
            return;
        }

        try
        {
            await _chatManager.ToggleReactionAsync(message.Id, choice);
        }
        catch (Exception ex)
        {
            ShowHint(string.Format(Loc.T("rs_119"), ex.Message), isError: true);
        }
    }

    private async Task ForwardAsync(MessageVm message)
    {
        if (!EnsureSharingAllowed() || !EnsureAttachmentSharingAllowed(message))
        {
            return;
        }

        var page = HostPage;
        if (page is null || _username is null)
        {
            return;
        }

        var targets = await ForwardPickerPage.ShowAsync(
            page.Navigation,
            excludeUsername: _username,
            title: Loc.T("dg_047", "Переслать в:"));
        if (targets.Count == 0)
        {
            return;
        }

        var conversations = await _chatManager.GetConversationsAsync();
        var sentTo = new List<string>();
        string? error = null;
        try
        {
            // Метка «Переслано от …» — автор исходного сообщения. Если сообщение
            // уже пересланное, сохраняем первоначального автора, а не ретранслятора.
            var origin = !string.IsNullOrWhiteSpace(message.ForwardedFrom)
                ? message.ForwardedFrom
                : !string.IsNullOrWhiteSpace(message.SenderDisplay)
                    ? message.SenderDisplay
                    : _username;

            var textLike = message.Kind is MessageKinds.Text or MessageKinds.Sticker;
            byte[]? mediaBytes = null;
            if (!textLike)
            {
                mediaBytes = await _chatManager.GetLocalMediaAsync(message.Id);
                if (mediaBytes is null)
                {
                    ShowHint(Loc.T("rs_022", "Вложение ещё не загружено на устройство."), isError: true);
                    return;
                }
            }

            foreach (var username in targets)
            {
                var target = conversations.FirstOrDefault(item =>
                    string.Equals(item.Username, username, StringComparison.OrdinalIgnoreCase));
                if (target is null)
                {
                    continue;
                }

                try
                {
                    if (textLike)
                    {
                        await _chatManager.SendMessageToUserAsync(
                            target.UserId,
                            target.Username,
                            message.Text,
                            target.EncryptionPublicKey,
                            isForwarded: true,
                            kind: message.Kind,
                            forwardedFrom: origin);
                    }
                    else
                    {
                        await _chatManager.SendMediaAsync(
                            target.Username,
                            message.FileName,
                            message.ContentType,
                            mediaBytes!,
                            isForwarded: true,
                            messageKind: message.Kind,
                            forwardedFrom: origin,
                            caption: message.Caption);
                    }
                    sentTo.Add(target.DisplayName);
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                }
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }

        if (sentTo.Count > 0)
        {
            ShowHint(string.Format(Loc.T("rs_125"), string.Join(", ", sentTo)), isError: false);
        }
        if (!string.IsNullOrWhiteSpace(error))
        {
            ShowHint(string.Format(Loc.T("rs_090"), error), isError: true);
        }
    }

    private async Task TogglePinAsync(MessageVm message)
    {
        try
        {
            await _chatManager.TogglePinnedAsync(message.Id, !message.IsPinned);
        }
        catch (Exception ex)
        {
            ShowHint(string.Format(Loc.T("rs_082"), ex.Message), isError: true);
        }
    }

    private async Task ToggleBookmarkAsync(MessageVm message)
    {
        try
        {
            message.IsBookmarked = await _chatManager.ToggleBookmarkAsync(message.Id);
        }
        catch (Exception ex)
        {
            ShowHint(string.Format(Loc.T("rs_082"), ex.Message), isError: true);
        }
    }

    private Task DeleteForMeAsync(MessageVm message) => DeleteAsync(message, false);

    private Task DeleteForEveryoneAsync(MessageVm message) => DeleteAsync(message, true);

    private async Task DeleteAsync(MessageVm message, bool? directDeleteForEveryone = null)
    {
        var page = HostPage;
        if (page is null)
        {
            return;
        }

        if (message.IsMine && directDeleteForEveryone.HasValue)
        {
            var directConfirm = await page.DisplayAlert(
                Loc.T("dg_078", "Удалить сообщение?"),
                directDeleteForEveryone.Value
                    ? Loc.T("msg_delete_for_all", "Сообщение будет удалено у вас и у собеседника.")
                    : Loc.T("msg_delete_for_me", "Сообщение будет удалено только у вас."),
                Loc.T("common_delete", "Удалить"),
                Loc.T("common_cancel", "Отмена"));
            if (!directConfirm) return;

            try
            {
                await _chatManager.DeleteMessageAsync(message.Id, directDeleteForEveryone.Value);
            }
            catch (Exception ex)
            {
                ShowHint(string.Format(Loc.T("rs_097"), ex.Message), isError: true);
            }
            return;
        }

        if (!message.IsMine)
        {
            // Не своё сообщение — можно только скрыть у себя.
            var confirmed = await page.DisplayAlert(
                Loc.T("dg_078", "Удалить сообщение?"),
                Loc.T("dg_062", "Сообщение будет скрыто только у вас. Собеседник увидит его как раньше."),
                Loc.T("dg_060", "Скрыть у себя"),
                Loc.T("common_cancel", "Отмена"));
            if (!confirmed)
            {
                return;
            }

            try
            {
                await _chatManager.DeleteMessageAsync(message.Id, deleteForEveryone: false);
            }
            catch (Exception ex)
            {
                ShowHint(string.Format(Loc.T("rs_096"), ex.Message), isError: true);
            }
            return;
        }

        // Своё сообщение — можно удалить для себя или для всех.
        var choice = await page.DisplayActionSheet(
            Loc.T("dg_078", "Удалить сообщение?"),
            Loc.T("common_cancel", "Отмена"),
            null,
            Loc.T("dg_074", "Удалить для всех"),
            Loc.T("dg_075", "Удалить для себя"));

        if (choice == Loc.T("common_cancel", "Отмена") || choice is null)
        {
            return;
        }

        var deleteForEveryone = string.Equals(choice, Loc.T("dg_074", "Удалить для всех"), StringComparison.OrdinalIgnoreCase);

        try
        {
            await _chatManager.DeleteMessageAsync(message.Id, deleteForEveryone: deleteForEveryone);
        }
        catch (Exception ex)
        {
            ShowHint(string.Format(Loc.T("rs_097"), ex.Message), isError: true);
        }
    }

    private void OnMessageDeleted(string messageId)
    {
        var index = -1;
        for (var i = 0; i < _messages.Count; i++)
        {
            if (_messages[i].Id == messageId)
            {
                index = i;
                break;
            }
        }

        if (index >= 0)
        {
            var message = _messages[index];
            _messages.RemoveAt(index);
            if (ReferenceEquals(_selected, message))
            {
                _selected = null;
            }
            RefreshDerivedAround(index);
            UpdateAlbumPreviewsAround(index - 1, index + 1, message.IsAlbum ? message.AlbumId : null);
            RefreshSidePanels();
        }
    }

    private void OnConversationDeleted(string username)
    {
        // Наш чат удалён собеседником — если это текущий чат, закрываем его.
        if (_username is null || !string.Equals(_username, username, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        // В Windows-клиенте чат живёт в сайдбаре — закрываем его там,
        // на Android убираем экран переписки из стека навигации.
        if (HostPage is DesktopMainPage desktop)
        {
            desktop.CloseChatFromPeer();
            return;
        }

        HostPage?.Navigation.PopAsync();
    }

    private void OnConversationCleared(string username)
    {
        // Собеседник очистил всю историю — если это текущий чат, очищаем ленту.
        if (_username is not null && string.Equals(_username, username, StringComparison.OrdinalIgnoreCase))
        {
            _messages.Clear();
        HideScrollToBottom();
            RefreshDerived();
        }
    }

    private async void OnAudioCallClicked(object? sender, EventArgs e) =>
        await StartCallAsync(video: false);

    private async void OnVideoCallClicked(object? sender, EventArgs e) =>
        await StartCallAsync(video: true);

    private async Task StartCallAsync(bool video)
    {
        var conversation = _conversation;
        if (conversation is null ||
            string.Equals(conversation.Username, ChatManager.SelfChatUsername, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(conversation.UserId))
        {
            ShowHint(Loc.T("call_self_unavailable", "Звонки доступны только в личных чатах."), isError: true);
            return;
        }

        if (!_chatManager.IsOnline)
        {
            ShowHint(Loc.T("call_no_connection", "Нет соединения с сервером."), isError: true);
            return;
        }

        if (!await CallPermissions.EnsureAsync(video))
        {
            ShowHint(Loc.T("call_permission_denied", "Нужен доступ к микрофону и камере."), isError: true);
            return;
        }

        var started = await AppServices.Get<CallService>().StartCallAsync(
            conversation.Username,
            conversation.UserId,
            video);
        if (!started)
        {
            ShowHint(Loc.T("call_no_connection", "Нет соединения с сервером."), isError: true);
        }
    }

    private async void OnOpenViewOnceTextClicked(object? sender, EventArgs e)
    {
        if (GetMessage(sender) is { } message)
        {
            await OpenViewOnceTextAsync(message);
        }
    }

    private async Task OpenViewOnceTextAsync(MessageVm message)
    {
        var page = HostPage;
        if (page is null || !message.IsViewOnceTextHidden)
        {
            return;
        }

        if (!_viewOnceTextOpening.Add(message.Id))
        {
            return;
        }

        try
        {
            await page.Navigation.PushAsync(new TextViewerPage(message.DisplayText));
            if (message.IsOnce && !message.IsMine)
            {
                await _chatManager.ConsumeViewOnceAsync(message.Id);
            }
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
            ShowHint(string.Format(Loc.T("rs_086"), ex.Message), isError: true);
        }
        finally
        {
            _viewOnceTextOpening.Remove(message.Id);
        }
    }

    private async void OnOpenImageClicked(object sender, EventArgs e)
    {
        var message = GetMessage(sender);
        var page = HostPage;
        if (message is null || page is null)
        {
            return;
        }

        try
        {
            var bytes = await _chatManager.GetLocalMediaAsync(message.Id);
            if (bytes is null && !string.IsNullOrEmpty(_username))
            {
                if (!_chatManager.IsOnline)
                {
                    ShowHint(Loc.T("rs_105", "Нет подключения: фото загрузится, когда связь восстановится."), isError: true);
                    return;
                }

                await _chatManager.EnsureMediaAsync(_username, message.Id, manual: true);
                bytes = await _chatManager.GetLocalMediaAsync(message.Id);
            }

            if (bytes is null)
            {
                ShowHint(Loc.T("rs_056", "Изображение ещё не загружено."), isError: true);
                return;
            }

            await page.Navigation.PushAsync(
                new ImageViewerPage(bytes, message.FileName, message.IsOnce));

            // Одноразовое сообщение исчезает после закрытия просмотрщика.
            if (message.IsOnce && !message.IsMine)
            {
                await _chatManager.ConsumeViewOnceAsync(message.Id);
            }
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
            ShowHint(string.Format(Loc.T("rs_086"), ex.Message), isError: true);
        }
    }

    private void OnVideoCardTapped(object? sender, TappedEventArgs e) =>
        OnMediaActionClicked(sender, EventArgs.Empty);

    private async void OnMediaActionClicked(object sender, EventArgs e)
    {
        var message = GetMessage(sender);
        var user = _username;
        if (message is null || user is null)
        {
            return;
        }

        // Голосовые и видеокружки имеют свои инлайн-обработчики, не открываем в MediaPlayer
        if (message.IsVoice || message.IsVideoCircle)
        {
            return;
        }

        // Нажатие на кнопку внутри карточки может всплыть и к TapGestureRecognizer
        // самой карточки: защищаемся от двойного открытия и параллельного экспорта.
        if (!_mediaActionInProgress.Add(message.Id))
        {
            return;
        }

        try
        {
        try
        {
            if (!message.MediaDownloaded)
            {
                if (!_chatManager.IsOnline)
                {
                    ShowHint(Loc.T("rs_103", "Нет подключения: вложение загрузится, когда связь восстановится."), isError: true);
                    return;
                }

                await _chatManager.EnsureMediaAsync(user, message.Id, manual: true);
            }

            var path = message.IsOnce
                ? SafeMediaPath.ForViewOnce(message.Id, message.FileName)
                : SafeMediaPath.ForMessage(message.Id, message.FileName);
            var exported = await _chatManager.ExportLocalMediaAsync(message.Id, path);
            if (!exported)
            {
                var bytes = await _chatManager.GetLocalMediaAsync(message.Id);
                if (bytes is null && message.MediaDownloaded)
                {
                    // В базе помечено как загруженное, но локальный файл отсутствует
                    // (например, после переустановки) — принудительно скачиваем заново.
                    if (!_chatManager.IsOnline)
                    {
                        ShowHint(Loc.T("rs_103", "Нет подключения: вложение загрузится, когда связь восстановится."), isError: true);
                        return;
                    }

                    message.SetMediaDownloaded(false);
                    await _chatManager.EnsureMediaAsync(user, message.Id, manual: true, force: true);
                    exported = await _chatManager.ExportLocalMediaAsync(message.Id, path);
                    bytes = exported ? null : await _chatManager.GetLocalMediaAsync(message.Id);
                }

                if (bytes is not null)
                {
                    await File.WriteAllBytesAsync(path, bytes);
                    exported = true;
                }

                if (!exported)
                {
                    ShowHint(Loc.T("uc_008", "Вложение недоступно на этом устройстве."), isError: true);
                    return;
                }
            }

            var page = HostPage;
            if (page is null)
            {
                ShowHint(Loc.T("uc_008", "Вложение недоступно на этом устройстве."), isError: true);
                return;
            }

            message.SetMediaDownloaded(true);

            if (!await AttachmentSafety.ConfirmOpenAsync(page, message.FileName, message.ContentType))
            {
                return;
            }

            // Старые видео без превью: первый кадр можно извлечь из уже
            // расшифрованного файла в кеше, не загружая его целиком в память.
            if (message.IsVideoFile && !message.HasVideoThumbnail)
            {
                _ = EnsureVideoThumbnailAsync(message, path, user);
            }

            // Видео и аудио открываем во встроенном плеере, остальное — системным приложением.
            if (!message.IsVoice && IsAudioAttachment(message.ContentType, message.FileName))
            {
                await _voicePlayback.PlayAsync(BuildAudioQueue(), message.Id);
                if (message.IsOnce && !message.IsMine)
                {
                    await _chatManager.ConsumeViewOnceAsync(message.Id);
                }
                return;
            }

            if (IsPlayableMedia(message.ContentType, message.FileName))
            {
                await page.Navigation.PushModalAsync(
                    new NavigationPage(new MediaPlayerPage(
                        path,
                        message.FileName,
                        message.ContentType,
                        sensitive: message.IsOnce,
                        onClosed: message.IsOnce
                            ? () => SafeMediaPath.DeleteViewOnceCopies(message.Id)
                            : null)));
                if (message.IsOnce && !message.IsMine)
                {
                    await _chatManager.ConsumeViewOnceAsync(message.Id);
                }
                return;
            }

            await Launcher.Default.OpenAsync(new OpenFileRequest(message.FileName, new ReadOnlyFile(path)));

            if (message.IsOnce)
            {
                // Внешнее приложение ещё может читать файл: удаляем отложенно,
                // а при следующем запуске папка viewonce очищается целиком.
                _ = DeleteViewOnceAfterDelayAsync(message.Id);
            }

            if (message.IsOnce && !message.IsMine)
            {
                await _chatManager.ConsumeViewOnceAsync(message.Id);
            }
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
            ShowHint(string.Format(Loc.T("rs_084"), ex.Message), isError: true);
        }
        }
        finally
        {
            _mediaActionInProgress.Remove(message.Id);
        }
    }

    /// <summary>Отложенная очистка временной копии, открытой во внешнем приложении.</summary>
    private static async Task DeleteViewOnceAfterDelayAsync(string messageId)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(5));
            SafeMediaPath.DeleteViewOnceCopies(messageId);
        }
        catch
        {
            // Не критично.
        }
    }

    private async Task EnsureVideoThumbnailAsync(MessageVm message, string path, string username)
    {
        try
        {
            if (!File.Exists(path) || message.IsViewOnceHidden)
            {
                return;
            }

            var (thumbBytes, thumbWidth, thumbHeight) = await Task.Run(
                () => MediaCompression.MakeVideoThumbnailFromFile(path));
            if (thumbBytes.Length == 0 || thumbBytes.Length > 48 * 1024)
            {
                return;
            }

            var thumbBase64 = Convert.ToBase64String(thumbBytes);
            MainThread.BeginInvokeOnMainThread(() => message.SetThumbnailBytes(thumbBytes));
            await _chatManager.SaveMessageThumbnailAsync(
                username, message.Id, thumbBase64, thumbWidth, thumbHeight);
        }
        catch
        {
            // Превью не критично: карточка видео покажет заглушку.
        }
    }

    private async void OnPlayVoiceClicked(object sender, EventArgs e)
    {
        if (GetMessage(sender) is not { } message)
        {
            return;
        }

        var queue = BuildVoiceQueue();
        await _voicePlayback.PlayAsync(queue, message.Id);
    }

    private static bool IsAudioAttachment(string? contentType, string? fileName)
    {
        if (!string.IsNullOrWhiteSpace(contentType) &&
            contentType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        var ext = Path.GetExtension(fileName ?? string.Empty).ToLowerInvariant();
        return ext is ".mp3" or ".wav" or ".ogg" or ".oga" or ".aac" or ".flac" or ".wma" or ".m4a";
    }

    private List<VoicePlaybackItem> BuildAudioQueue()
    {
        var user = _username;
        var queue = new List<VoicePlaybackItem>();
        foreach (var message in _messages
                     .Where(item => !item.IsVoice && IsAudioAttachment(item.ContentType, item.FileName))
                     .ToList())
        {
            var current = message;
            var peer = user;
            var title = string.IsNullOrWhiteSpace(current.FileName) ? Loc.T("s_media_audio", "Аудио") : current.FileName;
            queue.Add(new VoicePlaybackItem(
                current.Id,
                title,
                _conversation?.DisplayName ?? peer ?? "SecureChat",
                async () =>
                {
                    if (string.IsNullOrWhiteSpace(peer)) return null;
                    var path = current.IsOnce
                        ? SafeMediaPath.ForViewOnce(current.Id, current.FileName)
                        : SafeMediaPath.ForMessage(current.Id, current.FileName);
                    if (File.Exists(path)) return path;
                    var bytes = await _chatManager.GetLocalMediaAsync(current.Id);
                    if (bytes is null)
                    {
                        if (!_chatManager.IsOnline)
                        {
                            ShowHint(Loc.T("rs_104", "Нет соединения: невозможно загрузить файл."), isError: true);
                            return null;
                        }
                        await _chatManager.EnsureMediaAsync(peer, current.Id, manual: true);
                        bytes = await _chatManager.GetLocalMediaAsync(current.Id);
                    }
                    if (bytes is null)
                    {
                        ShowHint(Loc.T("rs_037", "Не удалось загрузить медиафайл."), isError: true);
                        return null;
                    }
                    await File.WriteAllBytesAsync(path, bytes);
                    if (current.IsOnce && !current.IsMine)
                    {
                        await _chatManager.ConsumeViewOnceAsync(current.Id);
                    }
                    return path;
                },
                () =>
                {
                    if (current.IsOnce) SafeMediaPath.DeleteViewOnceCopies(current.Id);
                }));
        }
        return queue;
    }

    private List<VoicePlaybackItem> BuildVoiceQueue()
    {
        var user = _username;
        var queue = new List<VoicePlaybackItem>();
        foreach (var message in _messages.Where(item => item.IsVoice).ToList())
        {
            var current = message;
            var peer = user;
            queue.Add(new VoicePlaybackItem(
                current.Id,
                _conversation?.DisplayName ?? peer ?? "SecureChat",
                current.PinnedPreviewText,
                async () =>
                {
                    if (string.IsNullOrWhiteSpace(peer))
                    {
                        return null;
                    }

                    var bytes = await _chatManager.GetLocalMediaAsync(current.Id);
                    if (bytes is null)
                    {
                        if (!_chatManager.IsOnline)
                        {
                            ShowHint(Loc.T("rs_104", "Нет соединения: сообщение скачивается, повторите попытку."), isError: true);
                            return null;
                        }

                        await _chatManager.EnsureMediaAsync(peer, current.Id, manual: true);
                        bytes = await _chatManager.GetLocalMediaAsync(current.Id);
                    }

                    if (bytes is null)
                    {
                        ShowHint(Loc.T("rs_037", "Не удалось загрузить вложение."), isError: true);
                        return null;
                    }

                    var path = current.IsOnce
                        ? SafeMediaPath.ForViewOnceWithExtension(current.Id, ".m4a")
                        : SafeMediaPath.ForMessageWithExtension(current.Id, ".m4a");
                    await File.WriteAllBytesAsync(path, bytes);
                    if (current.IsOnce && !current.IsMine)
                    {
                        await _chatManager.ConsumeViewOnceAsync(current.Id);
                    }
                    return path;
                },
                () =>
                {
                    if (current.IsOnce)
                    {
                        SafeMediaPath.DeleteViewOnceCopies(current.Id);
                    }
                }));
        }
        return queue;
    }

    private void OnGlobalVoiceStateChanged(object? sender, VoicePlaybackState state)
    {
        if (string.IsNullOrWhiteSpace(state.ItemId))
        {
            return;
        }

        var message = _messages.FirstOrDefault(item => item.Id == state.ItemId);
        if (message is null)
        {
            return;
        }

        message.IsPlaying = state.IsPlaying;
        message.UpdatePlayback(state.PositionSeconds, state.DurationSeconds);
    }

    private void OnVoiceProgressTapped(object sender, TappedEventArgs e)
    {
        if (sender is View view && e.GetPosition(view) is { } point)
        {
            SeekVoice(view, point.X / Math.Max(1, view.Width));
        }
    }

    private void OnVoiceSeekRequested(object? sender, VoiceSeekEventArgs e) =>
        SeekVoice(sender as View, e.Ratio);

    private void SeekVoice(View? view, double ratio)
    {
        if (view?.BindingContext is not MessageVm message ||
            !string.Equals(_voicePlayback.State.ItemId, message.Id, StringComparison.Ordinal))
        {
            return;
        }

        _voicePlayback.SeekRatio(ratio);
        var state = _voicePlayback.State;
        message.UpdatePlayback(state.PositionSeconds, state.DurationSeconds);
    }

    private async void OnTranscribeVoiceClicked(object? sender, EventArgs e)
    {
        if ((sender as Element)?.BindingContext is not MessageVm message ||
            string.IsNullOrEmpty(_username))
        {
            return;
        }

        try
        {
            ShowHint(Loc.T("voice_transcribing", "Распознавание речи…"), isError: false);
            var bytes = await _chatManager.GetLocalMediaAsync(message.Id);
            if (bytes is null)
            {
                if (!_chatManager.IsOnline)
                {
                    ShowHint(Loc.T("rs_104", "Нет соединения: сообщение скачивается, повторите попытку."), isError: true);
                    return;
                }

                await _chatManager.EnsureMediaAsync(_username, message.Id, manual: true);
                bytes = await _chatManager.GetLocalMediaAsync(message.Id);
            }

            if (bytes is null)
            {
                ShowHint(Loc.T("rs_037", "Не удалось загрузить вложение."), isError: true);
                return;
            }

            var result = await AppServices.Get<IVoiceTranscriber>().TranscribeAsync(bytes);
            if (!result.Success)
            {
                ShowHint(string.Format(
                    Loc.T("voice_transcribe_error", "Расшифровка недоступна: {0}"),
                    result.Error ?? Loc.T("common_error", "Ошибка")), isError: true);
                return;
            }

            if (string.IsNullOrWhiteSpace(result.Text))
            {
                ShowHint(Loc.T("voice_transcript_empty", "Речь не распознана"), isError: true);
                return;
            }

            message.SetVoiceTranscript(result.Text);
        }
        catch (Exception ex)
        {
            ShowHint(string.Format(
                Loc.T("voice_transcribe_error", "Расшифровка недоступна: {0}"),
                ex.Message), isError: true);
        }
    }

    private void OnVoiceTimeTapped(object? sender, TappedEventArgs e)
    {
        ((sender as Element)?.BindingContext as MessageVm)?.TogglePlaybackTimeMode();
    }

    private void OnVoiceSpeedClicked(object? sender, EventArgs e)
    {
        var message = (sender as Element)?.BindingContext as MessageVm;
        _ = VoicePlaybackSpeed.Next();
        _voicePlayback.ApplySpeed();
        message?.UpdatePlaybackSpeed();
    }

    private async void OnPlayVideoCircleClicked(object sender, EventArgs e)
    {
        if (GetMessage(sender) is not { } message || string.IsNullOrEmpty(_username))
        {
            return;
        }

        try
        {
            if (!message.MediaDownloaded)
            {
                if (!_chatManager.IsOnline)
                {
                    ShowHint(Loc.T("rs_102", "Нет подключения: видеокружок загрузится, когда связь восстановится."), isError: true);
                    return;
                }

                await _chatManager.EnsureMediaAsync(_username, message.Id, manual: true);
            }

            var bytes = await _chatManager.GetLocalMediaAsync(message.Id);
            var page = HostPage;
            if (bytes is null || page is null)
            {
                ShowHint(Loc.T("rs_020", "Видеокружок недоступен на этом устройстве."), isError: true);
                return;
            }

            var path = message.IsOnce
                ? SafeMediaPath.ForViewOnceWithExtension(message.Id, ".mp4")
                : SafeMediaPath.ForMessageWithExtension(message.Id, ".mp4");
            await File.WriteAllBytesAsync(path, bytes);

            await page.Navigation.PushModalAsync(
                new NavigationPage(new MediaPlayerPage(
                    path,
                    message.FileName,
                    message.ContentType,
                    isVideoCircle: true,
                    sensitive: message.IsOnce,
                    onClosed: message.IsOnce
                        ? () => SafeMediaPath.DeleteViewOnceCopies(message.Id)
                        : null)));

            if (message.IsOnce && !message.IsMine)
            {
                await _chatManager.ConsumeViewOnceAsync(message.Id);
            }
        }
        catch (Exception ex)
        {
            ShowHint(string.Format(Loc.T("rs_083"), ex.Message), isError: true);
        }
    }

    private static bool IsPlayableMedia(string contentType, string fileName)
    {
        if (contentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase) ||
            contentType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return Path.GetExtension(fileName).ToLowerInvariant() is
            ".mp4" or ".mov" or ".webm" or ".mkv" or ".mp3" or ".m4a" or ".wav" or ".ogg";
    }

    private void OnMediaItemTapped(object sender, TappedEventArgs e)
    {
        if (GetMessage(sender) is { } message)
        {
            ScrollToMessage(message);
        }
    }

    private void OnPinnedItemTapped(object sender, TappedEventArgs e)
    {
        if (GetMessage(sender) is not { } message)
        {
            return;
        }

        var pinned = GetPinned();
        var index = pinned.FindIndex(item => item.Id == message.Id);
        if (index >= 0)
        {
            _pinnedIndex = index;
            _pinnedNavigated = true;
            RefreshSidePanels();
        }
        ScrollToMessage(message);
    }

    private void OnPinnedBannerTapped(object sender, TappedEventArgs e)
    {
        var pinned = GetPinned();
        if (pinned.Count == 0)
        {
            return;
        }

        if (!_pinnedNavigated)
        {
            // Первый тап — всегда к самому свежему закреплённому сообщению.
            _pinnedIndex = 0;
            _pinnedNavigated = true;
        }
        else if (pinned.Count > 1)
        {
            // Дальше — к предыдущему закрепу, после самого старого снова к свежему.
            _pinnedIndex = (_pinnedIndex + 1) % pinned.Count;
        }
        else
        {
            _pinnedIndex = 0;
        }

        RefreshSidePanels();
        ScrollToMessage(pinned[_pinnedIndex]);
    }

    private void OnPinnedUpClicked(object sender, EventArgs e) => MovePinned(-1);

    private void OnPinnedDownClicked(object sender, EventArgs e) => MovePinned(1);

    private void MovePinned(int delta)
    {
        var pinned = GetPinned();
        if (pinned.Count == 0)
        {
            return;
        }

        _pinnedIndex = Math.Clamp(_pinnedIndex + delta, 0, pinned.Count - 1);
        _pinnedNavigated = true;
        RefreshSidePanels();
        ScrollToMessage(pinned[_pinnedIndex]);
    }

    private async void OnUnpinBannerClicked(object sender, EventArgs e)
    {
        var pinned = GetPinned();
        if (pinned.Count == 0)
        {
            return;
        }

        await TogglePinAsync(pinned[Math.Clamp(_pinnedIndex, 0, pinned.Count - 1)]);
    }

    private void OnContextMenuDismissed(object sender, TappedEventArgs e) => HideContextMenu();

    private void ShowContextMenu(MessageVm message)
    {
        if (message.IsViewOnceTextHidden)
        {
            return;
        }

        if (!PrepareContextMenu())
        {
            return;
        }

        ContextMenuItems.Children.Clear();
        if (!IsProtectedChat)
        {
            AddMenuItem(Loc.T("rs_201", "📋 Копировать"), () => CopyMessageAsync(message));
        }
        AddMenuItem(Loc.T("rs_185", "↩ Ответить"), () => { ReplyTo(message); return Task.CompletedTask; });
        AddMenuItem(Loc.T("rs_223", "😊 Реакция"), () => PickReactionAsync(message));
        if (!IsProtectedChat)
        {
            AddMenuItem(Loc.T("rs_210", "🔄 Переслать"), () => ForwardAsync(message));
        }
        foreach (var item in BuildExtraMenuItems(message))
        {
            AddMenuItem(item.Label, item.Action, item.Danger);
        }

        ClampContextMenuPosition();
        ContextMenuOverlay.IsVisible = true;
        ContextMenuScrim.Opacity = 0;
        _ = UiMotion.FadeInAsync(ContextMenuScrim, UiMotion.Fast);
        _ = UiMotion.PopInAsync(ContextMenuBorder);
    }

    private List<(string Label, Func<Task> Action, bool Danger)> BuildExtraMenuItems(MessageVm message)
    {
        var items = new List<(string Label, Func<Task> Action, bool Danger)>();
        if (message.CanRetry)
        {
            items.Add((Loc.T("msg_retry_send", "Повторить отправку"),
                () => RetryAsync(message), false));
        }

        if (!IsProtectedChat)
        {
            items.Add((Loc.T("msg_translate", "Перевести"),
                    () => TranslateMessageAsync(message), false));

            if (!string.IsNullOrWhiteSpace(message.DisplayText))
            {
                items.Add((Loc.T("ai_action_summary", "Кратко о переписке"),
                    () => AiSummarizeAsync(), false));
                items.Add((Loc.T("ai_action_explain", "Объяснить сообщение"),
                    () => AiExplainAsync(message), false));
                items.Add((Loc.T("ai_action_reply", "Ответить за меня"),
                    () => AiDraftReplyAsync(message), false));
            }
        }

        items.Add((message.IsPinned ? Loc.T("rs_204", "Открепить") : Loc.T("rs_203", "Закрепить"),
            () => TogglePinAsync(message), false));
        items.Add((message.IsBookmarked ? Loc.T("bookmark_remove", "Убрать из закладок") : Loc.T("bookmark_add", "В закладки"),
            () => ToggleBookmarkAsync(message), false));

        if (message.IsMine)
        {
            if (message.Kind == MessageKinds.Text)
            {
                items.Add((Loc.T("rs_192", "Редактировать"),
                    () => { StartEdit(message); return Task.CompletedTask; }, false));
            }

            if (message.IsEdited)
            {
                items.Add((Loc.T("edit_history_action", "История правок"),
                    () => ShowEditHistoryAsync(message), false));
            }

            items.Add((Loc.T("dg_075", "Удалить для себя"),
                () => DeleteForMeAsync(message), true));
            items.Add((Loc.T("dg_074", "Удалить для всех"),
                () => DeleteForEveryoneAsync(message), true));
        }
        else
        {
            items.Add((Loc.T("dg_060", "Скрыть у себя"),
                () => DeleteForMeAsync(message), true));
        }

        if (message.HasUrls)
        {
            foreach (var url in message.Urls.Take(3))
            {
                var u = url;
                items.Add((Shorten(u, 38), () => OpenUrlAsync(u), false));
            }
            if (!IsProtectedChat)
            {
                items.Add((Loc.T("rs_202", "Копировать ссылку"), () => CopyUrlsAsync(message), false));
            }
        }

        items.Add((Loc.T("rs_218", "Ссылка на сообщение"), () => CopyMessageLinkAsync(message), false));
        if (!IsProtectedChat && message.Kind is not MessageKinds.Text and not MessageKinds.Sticker)
        {
            items.Add((Loc.T("rs_200", "Сохранить на устройство"), () => SaveMessageMediaAsync(message), false));
        }
        if (!string.Equals(_username, ChatManager.SelfChatUsername, StringComparison.OrdinalIgnoreCase))
        {
            items.Add((message.IsArchived ? Loc.T("rs_205", "Разархивировать") : Loc.T("rs_207", "Архивировать"),
                () => ToggleArchiveAsync(message), false));
        }
        items.Add((Loc.T("rs_184", "Информация"), () => ShowMessageInfo(message), false));
        return items;
    }

    /// <summary>Показывает предыдущие версии текста отредактированного сообщения.</summary>
    private async Task ShowEditHistoryAsync(MessageVm message)
    {
        var page = HostPage;
        var user = _username;
        if (page is null || user is null)
        {
            return;
        }

        var title = Loc.T("edit_history_title", "История правок");
        IReadOnlyList<MessageEditVersion> versions;
        try
        {
            versions = await _chatManager.GetMessageEditHistoryAsync(user, message.Id);
        }
        catch
        {
            versions = LocalStore.ReadEditHistory(message.EditHistoryJson);
        }

        if (versions.Count == 0)
        {
            await page.DisplayAlert(
                title,
                Loc.T("edit_history_empty", "Предыдущие версии текста не сохранены."),
                Loc.T("common_ok", "Ок"));
            return;
        }

        var sb = new StringBuilder();
        sb.Append(Loc.T("edit_history_current", "Текущая версия"));
        sb.Append(" (").Append(FormatEditTime(message.SentAtUnixMs)).Append("):\n");
        sb.Append(message.DisplayText).Append('\n');

        foreach (var version in versions.AsEnumerable().Reverse().Take(20))
        {
            if (sb.Length > 3500)
            {
                sb.Append(Loc.T("edit_history_truncated", "…Старшие версии скрыты."));
                break;
            }

            sb.Append('\n').Append(FormatEditTime(version.AtUnixMs)).Append(":\n");
            sb.Append(version.Text).Append('\n');
        }

        await page.DisplayAlert(title, sb.ToString(), Loc.T("common_ok", "Ок"));
    }

    private static string FormatEditTime(long unixMs) =>
        unixMs > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(unixMs)
                .ToLocalTime().ToString("dd.MM.yyyy HH:mm")
            : string.Empty;

    /// <summary>Контекст переписки для ИИ: последние сообщения в хронологическом порядке.</summary>
    private string AiChatContext(int count)
    {
        var lines = _messages
            .Where(item => item.ShowText && !string.IsNullOrWhiteSpace(item.Text))
            .OrderByDescending(item => item.SentAtUnixMs)
            .Take(count)
            .Reverse()
            .Select(item =>
            {
                var text = item.Text.Replace('\r', ' ').Replace('\n', ' ');
                if (text.Length > 300) text = text[..300] + "…";
                var author = item.IsMine
                    ? Loc.T("ai_action_me", "я")
                    : "@" + item.SenderDisplay;
                return $"{author}: {text}";
            });
        return string.Join("\n", lines);
    }

    private async Task<bool> ConfirmAiActionAsync()
    {
        var provider = AppServices.Get<AiSettingsService>().Provider;
        if (provider.Code == "ollama")
        {
            return true;
        }

        var page = HostPage;
        if (page is null) return false;

        return await page.DisplayAlert(
            Loc.T("ai_action_privacy_title", "ИИ и приватность"),
            string.Format(
                Loc.T("ai_action_privacy_body",
                    "Текст переписки будет отправлен провайдеру «{0}». Продолжить?"),
                provider.Display),
            Loc.T("ai_action_continue", "Продолжить"),
            Loc.T("common_cancel", "Отмена"));
    }

    private async Task OpenAiActionAsync(string title, string prompt, Action<string>? onApply = null)
    {
        if (!await ConfirmAiActionAsync()) return;

        var page = HostPage;
        if (page is null) return;
        HideContextMenu();
        await page.Navigation.PushAsync(new AiActionPage(title, prompt, onApply));
    }

    private Task AiSummarizeAsync() => OpenAiActionAsync(
        Loc.T("ai_action_summary", "Кратко о переписке"),
        Loc.T("ai_action_summary_prompt",
            "Кратко перескажи переписку ниже. Выдели главное, решения и открытые вопросы. Отвечай по-русски.\n\n") +
        AiChatContext(40));

    private Task AiExplainAsync(MessageVm message)
    {
        var text = message.Text?.Replace('\r', ' ').Replace('\n', ' ') ?? string.Empty;
        if (text.Length > 1500) text = text[..1500] + "…";

        return OpenAiActionAsync(
            Loc.T("ai_action_explain", "Объяснить сообщение"),
            Loc.T("ai_action_explain_prompt",
                "Объясни сообщение простыми словами, учти контекст переписки. Отвечай по-русски.\n\nКонтекст:\n") +
            AiChatContext(8) +
            "\n\nСообщение: " + text);
    }

    private Task AiDraftReplyAsync(MessageVm message)
    {
        var text = message.Text?.Replace('\r', ' ').Replace('\n', ' ') ?? string.Empty;
        if (text.Length > 1500) text = text[..1500] + "…";

        return OpenAiActionAsync(
            Loc.T("ai_action_reply", "Ответить за меня"),
            Loc.T("ai_action_reply_prompt",
                "Напиши короткий вежливый ответ на последнее сообщение. Только текст ответа, без пояснений. Учитывай контекст.\n\nКонтекст:\n") +
            AiChatContext(10) +
            "\n\nПоследнее сообщение: " + text,
            answer =>
            {
                MessageEntry.Text = answer;
                MessageEntry.CursorPosition = answer.Length;
                MessageEntry.Focus();
            });
    }

    /// <summary>Сохраняет вложение сообщения в галерею или в папку на устройстве.</summary>
    private async Task SaveMessageMediaAsync(MessageVm message)
    {
        if (!EnsureSharingAllowed() || !EnsureAttachmentSharingAllowed(message))
        {
            return;
        }

        var username = _username;
        if (string.IsNullOrWhiteSpace(username))
        {
            return;
        }

        try
        {
            var bytes = await _chatManager.GetLocalMediaAsync(message.Id);
            if (bytes is null)
            {
                if (!_chatManager.IsOnline)
                {
                    ShowHint(Loc.T("rs_103", "Нет подключения: вложение загрузится, когда связь восстановится."), isError: true);
                    return;
                }

                await _chatManager.EnsureMediaAsync(username, message.Id, manual: true);
                bytes = await _chatManager.GetLocalMediaAsync(message.Id);
            }

            if (bytes is null)
            {
                ShowHint(Loc.T("uc_008", "Вложение недоступно на этом устройстве."), isError: true);
                return;
            }

            var fileName = string.IsNullOrWhiteSpace(message.FileName) ? "file" : message.FileName;
            var result = await AppServices.Get<MediaSaveService>()
                .SaveAsync(fileName, message.ContentType, bytes);

            if (string.IsNullOrEmpty(result))
            {
                return;
            }

            ShowHint(
                result.StartsWith(Loc.T("uc_022", "Не удалось"), StringComparison.Ordinal)
                    ? result
                    : string.Format(Loc.T("rs_151"), result),
                isError: result.StartsWith(Loc.T("uc_022", "Не удалось"), StringComparison.Ordinal));
        }
        catch (Exception ex)
        {
            ShowHint(string.Format(Loc.T("uc_045"), ex.Message), isError: true);
        }
    }

    private async Task ToggleArchiveAsync(MessageVm message)    {
        if (_username is null)
        {
            return;
        }

        if (string.Equals(_username, ChatManager.SelfChatUsername, StringComparison.OrdinalIgnoreCase))
        {
            HideContextMenu();
            if (HostPage is not null)
            {
                await HostPage.DisplayAlert("Избранное",
                    Loc.T("dg_089", "Это служебный чат для сохранения сообщений. Его нельзя заархивировать."), "OK");
            }
            return;
        }

        await _chatManager.ArchiveConversationAsync(_username, !message.IsArchived);
        HideContextMenu();
    }

    private void ClampContextMenuPosition()
    {
        if (Width <= 0 || Height <= 0)
        {
            return;
        }

        var x = Math.Clamp(_menuPosition.X, 0, Math.Max(0, Width - 260));
        var y = Math.Clamp(_menuPosition.Y, 0, Math.Max(0, Height - 400));
        ContextMenuBorder.Margin = new Thickness(x, y, 0, 0);
    }

    private async Task ShowMessageInfo(MessageVm message)
    {
        HideContextMenu();
        var page = HostPage;
        if (page is null)
        {
            return;
        }

        var kindLabel = message.Kind switch
        {
            MessageKinds.Image => "Изображение",
            MessageKinds.Voice => "Голосовое сообщение",
            MessageKinds.VideoCircle => "Видеокружок",
            MessageKinds.File => "Файл",
            MessageKinds.Sticker => "Стикер",
            _ => "Текст"
        };

        var text = new StringBuilder();
        text.AppendLine(string.Format(Loc.T("rs_160"), kindLabel));
        text.AppendLine(string.Format(Loc.T("rs_113"), message.SenderDisplay));
        text.AppendLine(string.Format(Loc.T("rs_026"), message.TimeText, message.LocalDate));
        text.AppendLine(string.Format(Loc.T("rs_153"), message.DeliveryStatus));
        if (!string.IsNullOrEmpty(message.FileName))
        {
            text.AppendLine(string.Format(Loc.T("rs_164"), message.FileName, message.FileSizeText));
        }
        if (message.IsForwarded)
        {
            text.AppendLine(string.IsNullOrWhiteSpace(message.ForwardedFrom)
                ? Loc.T("rs_127", "Переслано: да")
                : string.Format(Loc.T("rs_126"), message.ForwardedFrom));
        }
        if (message.IsEdited)
        {
            text.AppendLine(Loc.T("rs_117", "Отредактировано: да"));
        }
        text.AppendLine(string.Format(Loc.T("rs_052"), message.Id));

        await page.DisplayAlert(Loc.T("uc_014", "Информация о сообщении"), text.ToString(), "OK");
    }

    private void AddMenuItem(string text, Func<Task> action, bool isDanger = false)
    {
        var button = new Button
        {
            Text = text,
            BackgroundColor = Colors.Transparent,
            TextColor = isDanger ? Res("Danger") : Res("TextPrimary"),
            HorizontalOptions = LayoutOptions.Fill
        };
        button.Clicked += async (_, _) =>
        {
            HideContextMenu();
            await action();
        };
        ContextMenuItems.Children.Add(button);
    }

    private bool _contextMenuClosing;

    private void HideContextMenu()
    {
        if (!ContextMenuOverlay.IsVisible || _contextMenuClosing)
        {
            return;
        }

        // Сначала анимация, потом скрытие: иначе меню исчезает рывком.
        _ = HideContextMenuAsync();
    }

    private async Task HideContextMenuAsync()
    {
        _contextMenuClosing = true;
        try
        {
            await Task.WhenAll(
                UiMotion.HideAsync(ContextMenuBorder, UiMotion.Fast),
                UiMotion.HideAsync(ContextMenuScrim, UiMotion.Fast));
            ContextMenuOverlay.IsVisible = false;
            ContextMenuItems.Children.Clear();
        }
        finally
        {
            _contextMenuClosing = false;
        }
    }

    private static MessageVm? GetMessage(object? sender) => sender switch
    {
        Button { CommandParameter: MessageVm button } => button,
        BindableObject { BindingContext: MediaListItemVm media } => media.Message,
        BindableObject { BindingContext: MessageVm item } => item,
        _ => null
    };

    private void ScrollToMessage(MessageVm message) =>
        MessagesView.ScrollTo(message, position: ScrollToPosition.Center, animate: true);

    /// <summary>Нажатие на цитату ответа — перейти к исходному сообщению.</summary>
    private async void OnReplyQuoteTapped(object sender, TappedEventArgs e)
    {
        var source = GetMessage(sender);
        if (source?.ReplyToMessageId is not { } id || string.IsNullOrWhiteSpace(id))
        {
            return;
        }

        var target = await FindOrLoadMessageAsync(id);
        if (target is null)
        {
            ShowHint(Loc.T("reply_origin_missing", "Исходное сообщение не найдено."), isError: true);
            return;
        }

        ScrollToMessage(target);
    }

    /// <summary>Превью для первых ссылок сообщения: загрузки идут последовательно,
    /// чтобы не создавать шквал запросов.</summary>
    private async Task EnsurePreviewAsync(MessageVm message)
    {
        if (message.IsViewOnceTextHidden || IsProtectedChat)
        {
            return;
        }

        foreach (var url in message.Urls.Take(MessageVm.MaxPreviews))
        {
            if (message.HasPreviewFor(url))
            {
                continue;
            }

            var preview = await _previewService.GetPreviewAsync(url);
            if (preview is not null)
            {
                MainThread.BeginInvokeOnMainThread(() => message.AddPreview(preview));
            }
        }
    }

    /// <summary>Превью ссылок в уже открытой истории: начиная с последних сообщений.</summary>
    private async Task EnsurePreviewsForLoadedAsync()
    {
        foreach (var vm in _messages.Where(m => m.ShowText && m.HasUrls && !m.IsViewOnceTextHidden && !IsProtectedChat).Reverse().Take(30).ToList())
        {
            await EnsurePreviewAsync(vm);
        }
    }

    private void ScrollToBottom()
    {
        if (_messages.Count > 0)
        {
            MessagesView.ScrollTo(_messages[^1], position: ScrollToPosition.End, animate: false);
            _lastVisibleIndex = _messages.Count - 1;
        }
    }

    private void ShowHint(string text, bool isError)
    {
        HintLabel.Text = text;
        HintLabel.TextColor = Res(isError ? "Danger" : "TextMuted");
        HintLabel.IsVisible = true;
        _ = UiMotion.ShowAsync(HintLabel, UiMotion.Fast);

        _hintCts?.Cancel();
        _hintCts = new CancellationTokenSource();
        _ = HideHintLaterAsync(isError ? 6000 : 4000, _hintCts.Token);
    }

    private void HideHint()
    {
        _hintCts?.Cancel();
        _ = UiMotion.HideAsync(HintLabel, UiMotion.Fast);
    }

    private async Task HideHintLaterAsync(int delayMs, CancellationToken token)
    {
        try
        {
            await Task.Delay(delayMs, token);
            MainThread.BeginInvokeOnMainThread(() => _ = UiMotion.HideAsync(HintLabel, UiMotion.Fast));
        }
        catch (OperationCanceledException)
        {
            // Новая подсказка заменила предыдущую.
        }
    }

    private static Color Res(string key) => (Color)Application.Current!.Resources[key];

    private static ImageSource? AvatarSource(string? base64) =>
        AvatarImageCache.Get(base64);

    private static string FormatDateLabel(DateTime date, DateTime today)
    {
        if (date == today)
        {
            return Loc.T("rs_142", "Сегодня");
        }

        if (date == today.AddDays(-1))
        {
            return Loc.T("rs_027", "Вчера");
        }

        return date.Year == today.Year
            ? date.ToString("d MMMM", Loc.Culture)
            : date.ToString("d MMMM yyyy", Loc.Culture);
    }

    private static string Shorten(string text, int maxLength) =>
        text.Length <= maxLength ? text : text[..maxLength] + "…";

    private async Task<(byte[] Data, string ContentType, long DurationMs)?> RecordVoiceMessageAsync(Page page)
    {
#if WINDOWS
        if (!await WindowsRecording.EnsureMicrophoneAllowedAsync(page))
        {
            return null;
        }
#else
        // Запрашиваем право на микрофон перед записью.
        try
        {
            var status = await Permissions.RequestAsync<Permissions.Microphone>();
            if (status != PermissionStatus.Granted)
            {
                ShowHint(Loc.T("uc_053", "Нет права на запись аудио. Разрешите доступ к микрофону в настройках."), isError: true);
                return null;
            }
        }
        catch (Exception ex)
        {
            ShowHint(string.Format(Loc.T("uc_031"), ex.Message), isError: true);
            return null;
        }
#endif

        var recorded = await VoiceRecorderUi.ShowAsync(page, _audioRecorder);
        if (recorded is null || !recorded.Send || string.IsNullOrEmpty(recorded.Path))
        {
            return null;
        }

        var path = recorded.Path;
        try
        {
            var data = await File.ReadAllBytesAsync(path);
            DeleteQuietly(path);
            return (data, "audio/mp4", _audioRecorder.LastDurationMs);
        }
        catch (Exception ex)
        {
            DeleteQuietly(path);
            ShowHint(string.Format(Loc.T("uc_040"), ex.Message), isError: true);
            return null;
        }
    }

    private static void DeleteQuietly(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch
        {
            // Временный файл мог быть уже удалён.
        }
    }

    private async Task<(byte[] Data, string ContentType)?> RecordVideoCircleAsync(Page page)
    {
#if WINDOWS || ANDROID
#if WINDOWS
        if (!await WindowsRecording.EnsureCameraReadyAsync(page))
        {
            return null;
        }
#endif
        try
        {
            var status = await Permissions.RequestAsync<Permissions.Camera>();
            if (status != PermissionStatus.Granted)
            {
                ShowHint(Loc.T("uc_054", "Нет права на камеру. Разрешите доступ к камере в настройках."), isError: true);
                return null;
            }
        }
        catch (Exception ex)
        {
            ShowHint(string.Format(Loc.T("uc_030"), ex.Message), isError: true);
            return null;
        }

        try
        {
            // Открываем системную камеру: у неё есть предпросмотр, запись,
            // остановка и подтверждение — пользователь видит, что записывает.
            var captured = await MediaPicker.Default.CaptureVideoAsync(new MediaPickerOptions
            {
                Title = Loc.T("rs_046", "Запись видеокружка")
            });

            if (captured is null)
            {
                return null;
            }

            await using var stream = await captured.OpenReadAsync();
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer);

            if (buffer.Length == 0)
            {
                ShowHint(Loc.T("uc_016", "Камера вернула пустой видеофайл."), isError: true);
                return null;
            }

            if (buffer.Length > MediaLimits.MaxBytes)
            {
                ShowHint(string.Format(Loc.T("uc_006"), MediaLimits.MaxBytes / (1024 * 1024)), isError: true);
                return null;
            }

            var contentType = !string.IsNullOrWhiteSpace(captured.ContentType) &&
                              captured.ContentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase)
                ? captured.ContentType
                : "video/mp4";

            return (buffer.ToArray(), contentType);
        }
        catch (FeatureNotSupportedException)
        {
            ShowHint(Loc.T("uc_017", "На устройстве нет приложения камеры, поддерживающего запись видео."), isError: true);
            return null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            ShowHint(string.Format(Loc.T("uc_029"), ex.Message), isError: true);
            return null;
        }
#else
        await Task.CompletedTask;
        ShowHint(Loc.T("uc_011", "Запись видеокружков на этой платформе недоступна."), isError: true);
        return null;
#endif
    }

    /// <summary>Подтверждение смены ключа после сверки отпечатка с собеседником.</summary>
    private async void OnKeyWarningTapped(object? sender, EventArgs e)
    {
        if (_conversation is null)
        {
            return;
        }

        var page = HostPage;
        if (page is null)
        {
            return;
        }

        var confirmed = await page.DisplayAlert(
            Loc.T("bug_key_title", "Проверка ключа"),
            string.Format(Loc.T("bug_key_msg", "Отпечаток ключа {0}\n\nСверьте его с собеседником по другому каналу. Если совпадает — подтвердите."),
                _conversation.Fingerprint),
            Loc.T("bug_key_yes", "Подтверждён"),
            Loc.T("bug_key_no", "Отмена"));
        if (!confirmed)
        {
            return;
        }

        try
        {
            await _chatManager.AcceptNewKeysAsync(_conversation.Username);
            KeyWarningLabel.IsVisible = false;
        }
        catch (Exception ex)
        {
            ShowHint(string.Format(
                Loc.T("bug_key_failed", "Не удалось подтвердить ключ: {0}"), ex.Message),
                isError: true);
        }
    }


    private void OnMessageHashtagTapped(object sender, string tag)
    {
        if (!string.IsNullOrWhiteSpace(tag))
        {
            _ = Navigation.PushAsync(new GlobalSearchPage("#" + tag));
        }
    }

    private async void OnCreatePollClicked(object? sender, EventArgs e)
    {
        var user = _username;
        var page = HostPage;
        if (user is null || page is null) return;

        var createPage = new PollCreatePage();
        createPage.PollCreated += async (_, poll) =>
        {
            var json = JsonSerializer.Serialize(poll);
            await _chatManager.SendMessageAsync(user, json, kind: MessageKinds.Poll);
        };
        await page.Navigation.PushAsync(createPage);
    }

    private void ApplyPollVotes()
    {
        var polls = _messages.Where(m => m.Poll is not null)
            .GroupBy(m => m.Poll!.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Poll!, StringComparer.OrdinalIgnoreCase);
        var own = AppServices.Get<SecureChat.App.Services.AppSession>().User?.Username;

        // Хронологический порядок: повторный голос того же участника заменяет предыдущий.
        foreach (var vote in _allPollVotes.OrderBy(item => item.SentAtUnixMs))
        {
            var data = PollLogic.ParseVote(vote.Text);
            if (data is null || !polls.TryGetValue(data.PollId, out var poll)) continue;

            var voter = vote.IsMine ? own ?? "me" : vote.SenderDisplay;
            var mine = vote.IsMine ||
                (!string.IsNullOrWhiteSpace(own) &&
                 string.Equals(voter, own, StringComparison.OrdinalIgnoreCase));
            poll.ApplyVote(data.ResolveIndexes(), voter, mine);
        }
    }

    private async void OnPollVoteRequested(MessageVm message, IReadOnlyList<int> indexes)
    {
        var user = _username;
        var poll = message.Poll;
        if (user is null || poll is null) return;

        var data = PollVoteData.FromIndices(poll.Id, indexes);
        var normalized = data.ResolveIndexes();
        if (normalized.Count == 0) return; // пустой выбор из интерфейса не отправляем

        var ownName = AppServices.Get<SecureChat.App.Services.AppSession>().User?.Username ?? user ?? "me";
        var previous = poll.MySelection.ToArray();
        poll.ApplyVote(normalized, ownName, mine: true);
        try
        {
            await _chatManager.SendMessageAsync(user!, JsonSerializer.Serialize(data), kind: MessageKinds.PollVote);
        }
        catch (Exception ex)
        {
            poll.ApplyVote(previous, ownName, mine: true);
            ShowHint(ex.Message, isError: true);
        }
    }

    private async void OnQuickRepliesClicked(object? sender, EventArgs e)
    {
        var page = HostPage;
        if (page is null) return;

        var items = await AppServices.Get<QuickRepliesService>().GetAllAsync();
        var options = items.Count == 0
            ? new[] { "Управление быстрыми ответами" }
            : items.Concat(new[] { "Управление быстрыми ответами" }).ToArray();
        var choice = await page.DisplayActionSheet("Быстрый ответ", "Отмена", null, options);
        if (string.IsNullOrEmpty(choice) || choice == "Отмена") return;

        if (choice == "Управление быстрыми ответами")
        {
            await page.Navigation.PushAsync(new QuickRepliesPage());
            return;
        }

        var text = MessageEntry.Text ?? string.Empty;
        MessageEntry.Text = string.IsNullOrEmpty(text) ? choice : text + " " + choice;
        MessageEntry.CursorPosition = MessageEntry.Text.Length;
        MessageEntry.Focus();
    }

    private async void OnStoriesClicked(object? sender, EventArgs e)
    {
        var page = HostPage;
        if (page is null) return;
        await page.Navigation.PushAsync(new StoriesPage());
    }

    private async Task<long?> ChatTtlForNextAsync()
    {
        if (string.IsNullOrWhiteSpace(_username)) return null;
        var minutes = await _chatManager.GetChatTtlAsync(_username);
        return minutes > 0
            ? DateTimeOffset.UtcNow.AddMinutes(minutes).ToUnixTimeMilliseconds()
            : null;
    }

    private async void OnTtlClicked(object? sender, EventArgs e)
    {
        var page = HostPage;
        if (page is null || string.IsNullOrWhiteSpace(_username)) return;
        var off = Loc.T("ttl_off", "Off");
        var one = Loc.T("ttl_1m", "1 minute");
        var hour = Loc.T("ttl_1h", "1 hour");
        var day = Loc.T("ttl_1d", "1 day");
        var next = Loc.T("ttl_next", "Only next message");
        var choice = await page.DisplayActionSheet(
            Loc.T("ttl_title", "Auto-delete messages"),
            Loc.T("common_cancel", "Cancel"), off, one, hour, day, next);

        if (string.IsNullOrWhiteSpace(choice) || choice == Loc.T("common_cancel", "Cancel")) return;
        if (choice == next)
        {
            _ttlNext = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeMilliseconds();
        }
        else
        {
            var minutes = choice switch
            {
                _ when choice == one => 1,
                _ when choice == hour => 60,
                _ when choice == day => 1440,
                _ => 0
            };
            await _chatManager.SetChatTtlAsync(_username, minutes);
            _ttlNext = null;
            if (minutes > 0) ShowHint(Loc.T("ttl_set", "Chat auto-delete set"), isError: false);
        }
        UpdateActionsButton();
    }

    private void UpdateActionsButton()
    {
        if (ActionsButton is not null)
            ActionsButton.ImageSource = _ttlNext.HasValue ? "icon_clock_light.png" : "icon_more_light.png";
    }

    private void OnActionsClicked(object? sender, EventArgs e)
    {
        AttachMenuPanel.IsVisible = false;
        ActionsMenuPanel.IsVisible = !ActionsMenuPanel.IsVisible;
    }

    private async void OnActionsMenuItemTapped(object? sender, EventArgs e)
    {
        ActionsMenuPanel.IsVisible = false;
        var action = (sender as Element)?.StyleId;
        switch (action)
        {
            case "poll":
                OnCreatePollClicked(sender!, EventArgs.Empty);
                break;
            case "replies":
                OnQuickRepliesClicked(sender!, EventArgs.Empty);
                break;
            case "ttl":
                OnTtlClicked(sender!, EventArgs.Empty);
                break;
        }
        await Task.CompletedTask;
    }

}

