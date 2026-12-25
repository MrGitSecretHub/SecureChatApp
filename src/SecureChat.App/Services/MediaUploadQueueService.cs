using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.Maui.ApplicationModel;
using SecureChat.Core.Contracts;

namespace SecureChat.App.Services;

/// <summary>
/// Глобальная очередь исходящих медиафайлов. Обрабатывает вложения последовательно
/// независимо от открытого чата, поддерживает паузу/возобновление, повтор после
/// ошибки и восстановление незавершённых загрузок после перезапуска приложения.
/// </summary>
public sealed class MediaUploadQueueService
{
    private readonly ObservableCollection<MediaUploadItem> _items = new();
    private readonly object _gate = new();
    private bool _processing;
    private bool _pausedAll;
    private bool _started;
    private string? _currentItemId;
    private DateTime _lastForegroundSyncUtc = DateTime.MinValue;

    public ObservableCollection<MediaUploadItem> Items => _items;

    public bool PausedAll
    {
        get
        {
            lock (_gate)
            {
                return _pausedAll;
            }
        }
    }

    public event Action? Changed;

    public event Action<string>? Error;

    private static ChatManager Chat => AppServices.Get<ChatManager>();

    private static LocalStore Store => AppServices.Get<LocalStore>();

    public void Start()
    {
        lock (_gate)
        {
            if (_started)
            {
                return;
            }
            _started = true;
        }

        try
        {
            Chat.ConnectionStateChanged += OnConnectionStateChanged;
        }
        catch
        {
            // Чат-менеджер ещё не готов — подпишемся при первом использовании.
        }

        _ = LoadPendingAsync();
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (!_started)
            {
                return;
            }
            _started = false;
        }

        try
        {
            Chat.ConnectionStateChanged -= OnConnectionStateChanged;
        }
        catch
        {
            // ignore
        }

        MainThread.BeginInvokeOnMainThread(() =>
        {
            foreach (var item in _items.ToList())
            {
                try { item.Cts.Cancel(); } catch { }
            }
            _items.Clear();
            Changed?.Invoke();
            NotifyForeground();
        });
    }

    /// <summary>Добавляет новое вложение в глобальную очередь и запускает обработку.</summary>
    public MediaUploadItem Enqueue(
        string username,
        string fileName,
        string contentType,
        byte[] data,
        string? messageKind,
        long durationMs,
        bool skipCompression,
        MediaUploadQuality quality,
        bool isOnce,
        string? caption,
        string? albumId,
        int albumIndex,
        int albumCount,
        string? replyToMessageId,
        string? replyToText,
        string? replyToFileName,
        string? replyToSender)
    {
        var item = new MediaUploadItem
        {
            Username = username,
            FileName = fileName,
            ContentType = contentType,
            Data = data,
            MessageKind = messageKind,
            DurationMs = durationMs,
            SkipCompression = skipCompression,
            Quality = quality,
            IsOnce = isOnce,
            Caption = caption,
            AlbumId = albumId,
            AlbumIndex = albumIndex,
            AlbumCount = albumCount,
            ReplyToMessageId = replyToMessageId,
            ReplyToText = replyToText,
            ReplyToFileName = replyToFileName,
            ReplyToSender = replyToSender,
            IsPrepared = !CanApplyMediaQuality(quality, skipCompression, messageKind, contentType)
        };
        if (PausedAll)
        {
            item.SetPaused(true);
        }

        RunOnMain(() =>
        {
            _items.Add(item);
            Changed?.Invoke();
            NotifyForeground();
            _ = ProcessAsync();
        });
        return item;
    }

    public void TogglePauseItem(string id)
    {
        var item = FindItem(id);
        if (item is null || item.IsFailed)
        {
            return;
        }

        item.SetPaused(!item.IsPaused);
        UpdateItemPauseStatus(item);
        Changed?.Invoke();
        NotifyForeground();
        if (!item.IsPaused)
        {
            _ = ProcessAsync();
        }
    }

    public void TogglePauseAll()
    {
        bool paused;
        lock (_gate)
        {
            _pausedAll = !_pausedAll;
            paused = _pausedAll;
        }

        foreach (var item in _items.Where(entry => !entry.IsFailed))
        {
            item.SetPaused(paused);
            UpdateItemPauseStatus(item);
        }

        Changed?.Invoke();
        NotifyForeground();
        if (!paused)
        {
            _ = ProcessAsync();
        }
    }

    public void RetryItem(string id)
    {
        var item = FindItem(id);
        if (item is null || !item.IsFailed)
        {
            return;
        }

        item.ClearFailure();
        item.SetPaused(false);
        item.Progress = 0;
        item.Status = item.IsPrepared
            ? Loc.T("upload_status_preparing", "Подготовка…")
            : Loc.T("upload_status_compressing", "Сжатие…");
        Changed?.Invoke();
        NotifyForeground();
        _ = ProcessAsync();
    }

    public void CancelItem(string id)
    {
        var item = FindItem(id);
        if (item is null)
        {
            return;
        }

        item.Cts.Cancel();
        bool isCurrent;
        lock (_gate)
        {
            isCurrent = string.Equals(_currentItemId, id, StringComparison.Ordinal);
        }

        if (!isCurrent)
        {
            _ = RemoveFromQueueAsync(item, deleteMessage: true, continueProcessing: true);
        }
    }

    private MediaUploadItem? FindItem(string id) =>
        _items.FirstOrDefault(entry => string.Equals(entry.Id, id, StringComparison.Ordinal));

    private async Task LoadPendingAsync()
    {
        try
        {
            var pending = await Store.GetPendingUploadMessagesAsync();
            if (pending.Count == 0)
            {
                return;
            }

            var restored = new List<MediaUploadItem>();
            foreach (var entry in pending)
            {
                var item = MediaUploadItem.FromPendingMessage(entry.Username, entry.Message);
                if (_items.Any(existing => string.Equals(existing.Id, item.Id, StringComparison.Ordinal)))
                {
                    continue;
                }
                restored.Add(item);
            }

            if (restored.Count == 0)
            {
                return;
            }

            var online = Chat.IsOnline;
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                if (!_started)
                {
                    return;
                }

                foreach (var item in restored)
                {
                    if (_items.Any(existing => string.Equals(existing.Id, item.Id, StringComparison.Ordinal)))
                    {
                        continue;
                    }
                    if (!online)
                    {
                        item.MarkFailed(
                            waitingNetwork: true,
                            Loc.T("upload_status_waiting_network", "Ожидание сети"));
                    }
                    _items.Add(item);
                }

                Changed?.Invoke();
                NotifyForeground();
            });

            if (online)
            {
                _ = ProcessAsync();
            }
        }
        catch (Exception ex)
        {
            CrashLog.Step($"upload-queue:load {ex.GetType().Name}");
        }
    }

    private void OnConnectionStateChanged(bool connected)
    {
        if (!connected)
        {
            return;
        }

        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (!_started)
            {
                return;
            }

            var changed = false;
            foreach (var item in _items.Where(entry => entry.IsFailed && entry.IsWaitingNetwork))
            {
                item.ClearFailure();
                item.Progress = 0;
                item.Status = Loc.T("upload_status_preparing", "Подготовка…");
                changed = true;
            }

            if (changed)
            {
                Changed?.Invoke();
            }
            _ = ProcessAsync();
        });
    }

    private async Task ProcessAsync()
    {
        lock (_gate)
        {
            if (_processing)
            {
                return;
            }
            _processing = true;
        }

        try
        {
            while (true)
            {
                MediaUploadItem? item = null;
                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    if (_items.Count > 0)
                    {
                        item = _items[0];
                        _currentItemId = item?.Id;
                    }
                });

                if (item is null)
                {
                    break;
                }

                if (item.Cts.Token.IsCancellationRequested)
                {
                    await RemoveFromQueueAsync(item, deleteMessage: true, continueProcessing: false);
                    continue;
                }

                if (item.IsFailed)
                {
                    break;
                }

                if (item.IsPaused)
                {
                    item.SetUploading(false);
                    item.Status = Loc.T("upload_status_paused", "Пауза");
                    break;
                }

                item.ClearFailure();
                var chat = Chat;
                var onlineBeforeSend = chat.IsOnline;
                try
                {
                    if (!item.IsPrepared)
                    {
                        item.SetUploading(true);
                        item.Status = Loc.T("upload_status_compressing", "Сжатие…");
                        NotifyForeground();
                        await PrepareQueuedMediaAsync(item);
                        item.IsPrepared = true;
                        if (item.Cts.Token.IsCancellationRequested)
                        {
                            await RemoveFromQueueAsync(item, deleteMessage: true, continueProcessing: false);
                            continue;
                        }
                        if (item.IsPaused)
                        {
                            item.SetUploading(false);
                            item.Status = Loc.T("upload_status_paused", "Пауза");
                            NotifyForeground();
                            break;
                        }
                    }

                    item.SetUploading(true);
                    item.Progress = 0;
                    item.Status = item.IsPaused
                        ? Loc.T("upload_status_paused", "Пауза")
                        : QueueProgressText(0);
                    NotifyForeground();

                    var progress = new Progress<int>(percent => OnItemProgress(item, percent));

                    if (item.ResumeFromPending || item.PendingMessageCreated)
                    {
                        if (!onlineBeforeSend)
                        {
                            item.SetUploading(false);
                            item.MarkFailed(
                                waitingNetwork: true,
                                Loc.T("upload_status_waiting_network", "Ожидание сети"));
                            NotifyForeground();
                            break;
                        }

                        var resumed = await chat.RetryPendingMediaUploadAsync(
                            item.Username,
                            item.Id,
                            progress,
                            item.Cts.Token,
                            item.PauseGateAsync);
                        if (!resumed)
                        {
                            item.SetUploading(false);
                            await RemoveFromQueueAsync(item, deleteMessage: false, continueProcessing: true);
                            RaiseError(Loc.T(
                                "upload_retry_missing",
                                "Не удалось продолжить загрузку. Повторите отправку сообщения."));
                            continue;
                        }
                    }
                    else
                    {
                        await chat.SendMediaAsync(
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
                        item.PendingMessageCreated = true;

                        if (!onlineBeforeSend)
                        {
                            item.SetUploading(false);
                            item.MarkFailed(
                                waitingNetwork: true,
                                Loc.T("upload_status_waiting_network", "Ожидание сети"));
                            NotifyForeground();
                            break;
                        }
                    }

                    item.SetUploading(false);
                    item.Progress = 100;
                    item.Status = Loc.T("upload_status_sent", "Отправлено");
                    Changed?.Invoke();
                    try { await Task.Delay(350, item.Cts.Token); } catch { }
                    await RemoveFromQueueAsync(item, deleteMessage: false, continueProcessing: false);
                }
                catch (OperationCanceledException)
                {
                    item.SetUploading(false);
                    await RemoveFromQueueAsync(item, deleteMessage: true, continueProcessing: false);
                }
                catch (Exception ex)
                {
                    item.SetUploading(false);
                    if (IsPermanentQueueError(ex))
                    {
                        RaiseError(string.Format(Loc.T("uc_036"), item.FileName, ex.Message));
                        await RemoveFromQueueAsync(item, deleteMessage: true, continueProcessing: false);
                    }
                    else
                    {
                        item.PendingMessageCreated = true;
                        var waiting = !chat.IsOnline;
                        item.MarkFailed(
                            waiting,
                            waiting
                                ? Loc.T("upload_status_waiting_network", "Ожидание сети")
                                : Loc.T("upload_status_error", "Ошибка отправки"));
                        RaiseError(string.Format(Loc.T("uc_036"), item.FileName, ex.Message));
                        NotifyForeground();
                        break;
                    }
                }
                finally
                {
                    lock (_gate)
                    {
                        _currentItemId = null;
                    }
                }
            }
        }
        finally
        {
            lock (_gate)
            {
                _processing = false;
                _currentItemId = null;
            }

            RunOnMain(() =>
            {
                Changed?.Invoke();
                NotifyForeground();
            });
        }
    }

    private async Task RemoveFromQueueAsync(
        MediaUploadItem item,
        bool deleteMessage,
        bool continueProcessing)
    {
        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            if (_items.Remove(item))
            {
                Changed?.Invoke();
            }
            NotifyForeground();
        });

        if (deleteMessage)
        {
            try
            {
                await Chat.DeleteMessageAsync(item.Id, item.Username);
            }
            catch
            {
                // Локальное сообщение могло ещё не успеть сохраниться.
            }
        }

        if (continueProcessing)
        {
            _ = ProcessAsync();
        }
    }

    private void OnItemProgress(MediaUploadItem item, int percent)
    {
        var value = Math.Clamp(percent, 0, 100);
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (item.Cts.Token.IsCancellationRequested)
            {
                return;
            }
            item.Progress = value;
            if (!item.IsPaused)
            {
                item.Status = QueueProgressText(value);
            }
            RequestForegroundSync();
        });
    }

    private void UpdateItemPauseStatus(MediaUploadItem item)
    {
        if (item.IsFailed)
        {
            return;
        }

        SetStatus(
            item,
            item.IsPaused
                ? Loc.T("upload_status_paused", "Пауза")
                : item.IsUploading
                    ? QueueProgressText(item.Progress)
                    : Loc.T("upload_status_preparing", "Подготовка…"));
    }

    private static void SetStatus(MediaUploadItem item, string status)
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

    private static bool CanApplyMediaQuality(
        MediaUploadQuality quality,
        bool skipCompression,
        string? messageKind,
        string contentType)
    {
        if (skipCompression || quality == MediaUploadQuality.Original)
        {
            return false;
        }
        if (messageKind is not null && messageKind != MessageKinds.File)
        {
            return false;
        }
        if (contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            return messageKind is null;
        }
        return contentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task PrepareQueuedMediaAsync(MediaUploadItem item)
    {
        if (!CanApplyMediaQuality(item.Quality, item.SkipCompression, item.MessageKind, item.ContentType))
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

    private static bool IsPermanentQueueError(Exception ex) =>
        (ex is ApiException api &&
            (int)api.StatusCode < 500 &&
            api.StatusCode != System.Net.HttpStatusCode.RequestTimeout) ||
        ex is InvalidOperationException or ArgumentException
            or System.Security.Cryptography.CryptographicException;

    private static string QueueProgressText(int percent) =>
        string.Format(
            Loc.T("upload_status_progress_fmt", "Загрузка… {0}%"),
            Math.Clamp(percent, 0, 100));

    private void RaiseError(string message) =>
        RunOnMain(() => Error?.Invoke(message));

    private void RequestForegroundSync()
    {
        var now = DateTime.UtcNow;
        if ((now - _lastForegroundSyncUtc).TotalMilliseconds < 700)
        {
            return;
        }
        _lastForegroundSyncUtc = now;
        NotifyForeground();
    }

    private void NotifyForeground()
    {
#if ANDROID
        try
        {
            UploadQueueForegroundService.Sync(_items.ToList());
        }
        catch
        {
            // Уведомление foreground-сервиса — best-effort.
        }
#endif
    }

    private static void RunOnMain(Action action)
    {
        if (MainThread.IsMainThread)
        {
            action();
        }
        else
        {
            MainThread.BeginInvokeOnMainThread(action);
        }
    }
}

/// <summary>Один элемент глобальной очереди исходящих медиафайлов.</summary>
public sealed class MediaUploadItem : INotifyPropertyChanged
{
    private static readonly ImageSource PauseIcon = ImageSource.FromFile("icon_pause_light.png");
    private static readonly ImageSource ResumeIcon = ImageSource.FromFile("icon_play_light.png");

    public string Id { get; init; } = Guid.NewGuid().ToString("N");

    public string Username { get; init; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public byte[] Data { get; set; } = Array.Empty<byte>();
    public string? MessageKind { get; set; }
    public long DurationMs { get; set; }
    public bool SkipCompression { get; set; }
    public MediaUploadQuality Quality { get; set; } = MediaUploadQuality.High;
    public bool IsOnce { get; set; }
    public string? Caption { get; set; }
    public string? AlbumId { get; set; }
    public int AlbumIndex { get; set; }
    public int AlbumCount { get; set; }
    public string? ReplyToMessageId { get; set; }
    public string? ReplyToText { get; set; }
    public string? ReplyToFileName { get; set; }
    public string? ReplyToSender { get; set; }

    /// <summary>Элемент восстановлен из .pending после перезапуска приложения.</summary>
    public bool ResumeFromPending { get; init; }

    /// <summary>Локальное сообщение и .pending уже созданы (повтор идёт через догрузку).</summary>
    internal bool PendingMessageCreated { get; set; }

    internal bool IsPrepared { get; set; }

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

    public string QualityText => ResumeFromPending
        ? Loc.T("upload_item_resumed", "Из очереди")
        : string.Format(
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

    public static MediaUploadItem FromPendingMessage(string username, StoredMessage message)
    {
        return new MediaUploadItem
        {
            Id = message.Id,
            Username = username,
            FileName = string.IsNullOrWhiteSpace(message.FileName) ? "file" : message.FileName,
            ContentType = string.IsNullOrWhiteSpace(message.ContentType)
                ? "application/octet-stream"
                : message.ContentType,
            MessageKind = message.Kind,
            DurationMs = message.MediaDurationMs,
            IsOnce = message.IsOnce,
            Caption = message.Caption,
            AlbumId = message.AlbumId,
            AlbumIndex = message.AlbumIndex,
            AlbumCount = message.AlbumCount,
            ReplyToMessageId = message.ReplyToMessageId,
            ReplyToText = message.ReplyToText,
            ReplyToFileName = message.ReplyToFileName,
            ReplyToSender = message.ReplyToSender,
            Quality = MediaUploadQuality.Original,
            ResumeFromPending = true,
            PendingMessageCreated = true,
            IsPrepared = true,
            Status = Loc.T("upload_status_preparing", "Подготовка…")
        };
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Notify([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}


/// <summary>Сообщение с незавершённой загрузкой, найденное в локальном хранилище.</summary>
public sealed record PendingUploadMessage(string Username, StoredMessage Message);
