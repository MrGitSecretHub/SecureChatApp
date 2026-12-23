#if ANDROID
using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Hardware.Display;
using Android.Media;
using Android.Media.Projection;
using Android.OS;
using Android.Views;
using Microsoft.Maui.ApplicationModel;
using SecureChat.App.Pages;
using AndroidImage = Android.Media.Image;
using Debug = System.Diagnostics.Debug;

namespace SecureChat.App.Services;

/// <summary>
/// Нативный захват экрана Android через MediaProjection для WebView-звонка.
/// Держит одно окно согласия (одноразовый токен), foreground-службу типа
/// mediaProjection, VirtualDisplay + ImageReader и отдаёт JPEG-кадры в JS
/// с ограничением FPS и backpressure «один кадр в полёте».
/// </summary>
internal static class AndroidScreenShare
{
    public const int RequestCode = 7791;

    private const int MaxLongSide = 840;
    private const int JpegQuality = 60;
    private const int FrameIntervalMs = 83; // ~12 fps
    private const int ConsentTimeoutMs = 120_000;
    private const string DisplayName = "SecureChatScreenShare";

    private static readonly object Gate = new();
    private static StartAttempt? _attempt;
    private static Task<bool>? _startTask;
    private static TaskCompletionSource<ConsentResult>? _pendingConsent;
    private static CaptureSession? _session;

    /// <summary>Запускает демонстрацию экрана; повторный вызов во время запуска объединяется.</summary>
    public static Task<bool> StartAsync(CallPage page)
    {
        if (page is null)
        {
            return Task.FromResult(false);
        }

        CaptureSession? supersededSession = null;
        var supersededAttempt = false;

        lock (Gate)
        {
            if (_attempt is not null)
            {
                if (_attempt.Matches(page) && _startTask is not null)
                {
                    return _startTask;
                }

                _attempt.Cancelled = true;
                _attempt = null;
                _startTask = null;
                supersededAttempt = true;
            }

            if (_session is not null)
            {
                if (_session.Matches(page))
                {
                    return Task.FromResult(true);
                }

                supersededSession = _session;
                _session = null;
            }
        }

        if (supersededAttempt)
        {
            CancelPendingConsent();
            ScreenShareForegroundService.Stop();
        }

        supersededSession?.Stop(notifyStopped: false, notifyError: false, systemStop: false);

        var attempt = new StartAttempt(page);
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (Gate)
        {
            if (_attempt is not null || _session is not null)
            {
                return Task.FromResult(false);
            }

            _attempt = attempt;
            _startTask = tcs.Task;
        }

        _ = RunStartAsync(attempt, tcs);
        return tcs.Task;
    }

    /// <summary>Остановка по инициативе пользователя/закрытия страницы: без screenShareStopped.</summary>
    public static void Stop(CallPage page)
    {
        if (page is null)
        {
            return;
        }

        var cancelAttempt = false;
        CaptureSession? session = null;

        lock (Gate)
        {
            if (_attempt is not null && _attempt.Matches(page))
            {
                _attempt.Cancelled = true;
                _attempt = null;
                _startTask = null;
                cancelAttempt = true;
            }

            if (_session is not null && _session.Matches(page))
            {
                session = _session;
                _session = null;
            }
        }

        if (cancelAttempt)
        {
            CancelPendingConsent();
            // Если согласие уже получено и служба стартует/стартовала, отменяем запуск.
            if (session is null)
            {
                ScreenShareForegroundService.Stop();
            }
        }

        session?.Stop(notifyStopped: false, notifyError: false, systemStop: false);
    }

    /// <summary>JS подтвердил обработку кадра — снимаем backpressure.</summary>
    public static void Ack(CallPage page)
    {
        lock (Gate)
        {
            if (_session is not null && _session.Matches(page))
            {
                _session.Ack();
            }
        }
    }

    /// <summary>Результат системного диалога согласия из MainActivity.OnActivityResult.</summary>
    internal static void Complete(Result resultCode, Intent? data)
    {
        TaskCompletionSource<ConsentResult>? pending;
        lock (Gate)
        {
            pending = _pendingConsent;
            _pendingConsent = null;
        }

        if (pending is null)
        {
            return;
        }

        if (resultCode == Result.Ok && data is not null)
        {
            // Токен согласия одноразовый: передаём его в GetMediaProjection ровно один раз.
            pending.TrySetResult(new ConsentResult(true, (int)resultCode, data));
        }
        else
        {
            pending.TrySetResult(ConsentResult.Denied);
        }
    }

    internal static void HandleProjectionStopped(CaptureSession session)
    {
        // Вызывается из MediaProjection.Callback.OnStop (поток захвата).
        MainThread.BeginInvokeOnMainThread(() =>
        {
            bool owned;
            lock (Gate)
            {
                owned = ReferenceEquals(_session, session);
                if (owned)
                {
                    _session = null;
                }
            }

            if (!owned)
            {
                return;
            }

            session.Stop(notifyStopped: true, notifyError: false, systemStop: true);
        });
    }

    internal static void HandleFrameError(CaptureSession session, Exception exception)
    {
        Debug.WriteLine($"AndroidScreenShare frame error: {exception}");
        MainThread.BeginInvokeOnMainThread(() =>
        {
            bool owned;
            lock (Gate)
            {
                owned = ReferenceEquals(_session, session);
                if (owned)
                {
                    _session = null;
                }
            }

            if (!owned)
            {
                return;
            }

            // Ошибка на активной трансляции: сообщаем об ошибке и останавливаем JS-демонстрацию.
            session.Stop(notifyStopped: true, notifyError: true, systemStop: false);
        });
    }

    internal static void HandlePageGone(CaptureSession session)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            lock (Gate)
            {
                if (ReferenceEquals(_session, session))
                {
                    _session = null;
                }
            }

            session.Stop(notifyStopped: false, notifyError: false, systemStop: false);
        });
    }

    /// <summary>Службу остановила система — гасим захват и уведомляем страницу.</summary>
    internal static void HandleForegroundServiceDestroyed()
    {
        CaptureSession? session = null;
        var cancelAttempt = false;
        lock (Gate)
        {
            if (_session is not null)
            {
                session = _session;
                _session = null;
            }

            if (_attempt is not null)
            {
                _attempt.Cancelled = true;
                _attempt = null;
                _startTask = null;
                cancelAttempt = true;
            }
        }

        if (cancelAttempt)
        {
            CancelPendingConsent();
        }

        session?.Stop(notifyStopped: true, notifyError: false, systemStop: true);
    }

    private static async Task RunStartAsync(StartAttempt attempt, TaskCompletionSource<bool> tcs)
    {
        CaptureSession? session = null;
        MediaProjection? projection = null;
        var serviceStarted = false;
        var published = false;
        var ok = false;

        try
        {
            if (IsAttemptCancelled(attempt))
            {
                return;
            }

            var consent = await RequestConsentAsync(attempt);
            if (!consent.Granted || IsAttemptCancelled(attempt))
            {
                return;
            }

            // На Android 14+ FGS типа mediaProjection обязана быть запущена до GetMediaProjection.
            var serviceOk = await ScreenShareForegroundService.StartAsync();
            serviceStarted = serviceOk;
            if (!serviceOk || IsAttemptCancelled(attempt))
            {
                return;
            }

            // GetMediaProjection вызываем на главном потоке ровно один раз с токеном согласия.
            var resultCode = consent.ResultCode;
            var resultData = consent.Data!;
            projection = await MainThread.InvokeOnMainThreadAsync(() =>
            {
                try
                {
                    var manager = Android.App.Application.Context
                        .GetSystemService(Context.MediaProjectionService) as MediaProjectionManager;
                    return manager?.GetMediaProjection(resultCode, resultData);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"AndroidScreenShare.GetMediaProjection failed: {ex}");
                    return null;
                }
            });

            if (projection is null || IsAttemptCancelled(attempt))
            {
                return;
            }

            session = new CaptureSession(attempt.Page, projection);
            projection = null; // владение переходит сессии
            session.Initialize();

            lock (Gate)
            {
                if (!attempt.Cancelled && ReferenceEquals(_attempt, attempt) && _session is null)
                {
                    _session = session;
                    _attempt = null;
                    _startTask = null;
                    published = true;
                }
            }

            if (!published)
            {
                return;
            }

            if (!session.TryGetPage(out var page))
            {
                return;
            }

            // Сначала отправляем ready в JS, и только потом разрешаем кадры.
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                if (session.IsStopped)
                {
                    return;
                }

                try
                {
                    page.NotifyNativeScreenReady(session.CaptureWidth, session.CaptureHeight);
                }
                catch
                {
                    // Страница уже закрывается.
                }

                session.MarkReady();
            });

            if (session.IsStopped)
            {
                return;
            }

            ok = true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"AndroidScreenShare.StartAsync failed: {ex}");
        }
        finally
        {
            if (!ok)
            {
                if (session is not null)
                {
                    lock (Gate)
                    {
                        if (published && ReferenceEquals(_session, session))
                        {
                            _session = null;
                        }
                    }

                    // Ошибка запуска: teardown без уведомления JS (ошибку отправит shared при false).
                    session.Stop(notifyStopped: false, notifyError: false, systemStop: false);
                }
                else if (projection is not null)
                {
                    try
                    {
                        projection.Stop();
                    }
                    catch
                    {
                        // ignore
                    }

                    try
                    {
                        projection.Dispose();
                    }
                    catch
                    {
                        // ignore
                    }
                }

                lock (Gate)
                {
                    if (ReferenceEquals(_attempt, attempt))
                    {
                        _attempt = null;
                    }

                    if (ReferenceEquals(_startTask, tcs.Task))
                    {
                        _startTask = null;
                    }
                }

                if (serviceStarted)
                {
                    StopServiceIfNoOwner();
                }
            }

            tcs.TrySetResult(ok);
        }
    }

    private static void StopServiceIfNoOwner()
    {
        bool shouldStop;
        lock (Gate)
        {
            shouldStop = _session is null && _attempt is null;
        }

        if (shouldStop)
        {
            ScreenShareForegroundService.Stop();
        }
    }

    private static bool IsAttemptCancelled(StartAttempt attempt)
    {
        lock (Gate)
        {
            return attempt.Cancelled || !ReferenceEquals(_attempt, attempt);
        }
    }

    private static async Task<ConsentResult> RequestConsentAsync(StartAttempt attempt)
    {
        var tcs = new TaskCompletionSource<ConsentResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (Gate)
        {
            if (attempt.Cancelled || !ReferenceEquals(_attempt, attempt))
            {
                return ConsentResult.Denied;
            }

            _pendingConsent?.TrySetResult(ConsentResult.Denied);
            _pendingConsent = tcs;
        }

        var activity = Microsoft.Maui.ApplicationModel.Platform.CurrentActivity;
        if (activity is null)
        {
            ClearPendingConsent(tcs);
            tcs.TrySetResult(ConsentResult.Denied);
            return await tcs.Task.ConfigureAwait(false);
        }

        MainThread.BeginInvokeOnMainThread(() =>
        {
            try
            {
                if (IsAttemptCancelled(attempt))
                {
                    ClearPendingConsent(tcs);
                    tcs.TrySetResult(ConsentResult.Denied);
                    return;
                }

                if (activity.GetSystemService(Context.MediaProjectionService) is not MediaProjectionManager manager)
                {
                    ClearPendingConsent(tcs);
                    tcs.TrySetResult(ConsentResult.Denied);
                    return;
                }

                var intent = manager.CreateScreenCaptureIntent();
                activity.StartActivityForResult(intent, RequestCode);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"AndroidScreenShare consent request failed: {ex}");
                ClearPendingConsent(tcs);
                tcs.TrySetResult(ConsentResult.Denied);
            }
        });

        var completed = await Task.WhenAny(tcs.Task, Task.Delay(ConsentTimeoutMs)).ConfigureAwait(false);
        if (completed == tcs.Task)
        {
            return await tcs.Task.ConfigureAwait(false);
        }

        ClearPendingConsent(tcs);
        tcs.TrySetResult(ConsentResult.Denied);
        return ConsentResult.Denied;
    }

    private static void ClearPendingConsent(TaskCompletionSource<ConsentResult> tcs)
    {
        lock (Gate)
        {
            if (ReferenceEquals(_pendingConsent, tcs))
            {
                _pendingConsent = null;
            }
        }
    }

    private static void CancelPendingConsent()
    {
        TaskCompletionSource<ConsentResult>? pending;
        lock (Gate)
        {
            pending = _pendingConsent;
            _pendingConsent = null;
        }

        pending?.TrySetResult(ConsentResult.Denied);
    }

    private static (int Width, int Height) ScaleSize(int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            return (0, 0);
        }

        var longSide = Math.Max(width, height);
        var scale = longSide > MaxLongSide ? (double)MaxLongSide / longSide : 1.0;
        var scaledWidth = Math.Max(2, (int)Math.Round(width * scale));
        var scaledHeight = Math.Max(2, (int)Math.Round(height * scale));
        // Чётные размеры безопаснее для поверхностей и кодеков.
        scaledWidth &= ~1;
        scaledHeight &= ~1;
        if (scaledWidth < 2) scaledWidth = 2;
        if (scaledHeight < 2) scaledHeight = 2;
        return (scaledWidth, scaledHeight);
    }

    private static (int Width, int Height, int DensityDpi) ResolveDisplayMetrics()
    {
        var context = Android.App.Application.Context;
        var dm = context.Resources?.DisplayMetrics;
        var width = dm?.WidthPixels ?? 0;
        var height = dm?.HeightPixels ?? 0;
        var density = 0;
        if (dm is not null)
        {
            density = (int)dm.DensityDpi;
        }

        if (width <= 0 || height <= 0)
        {
            width = 720;
            height = 1280;
        }

        if (density <= 0)
        {
            density = 320;
        }

        return (width, height, density);
    }

    private sealed class StartAttempt
    {
        private readonly WeakReference<CallPage> _page;

        public StartAttempt(CallPage page)
        {
            _page = new WeakReference<CallPage>(page);
        }

        public bool Cancelled { get; set; }

        public WeakReference<CallPage> Page => _page;

        public bool Matches(CallPage page) =>
            _page.TryGetTarget(out var target) && ReferenceEquals(target, page);
    }

    private readonly struct ConsentResult
    {
        public static readonly ConsentResult Denied = new(false, 0, null);

        public ConsentResult(bool granted, int resultCode, Intent? data)
        {
            Granted = granted;
            ResultCode = resultCode;
            Data = data;
        }

        public bool Granted { get; }

        public int ResultCode { get; }

        public Intent? Data { get; }
    }

    internal sealed class CaptureSession
    {
        private readonly object _sync = new();
        private readonly WeakReference<CallPage> _pageRef;
        private MediaProjection? _projection;
        private MediaProjection.Callback? _projectionCallback;
        private VirtualDisplay? _virtualDisplay;
        private ImageReader? _reader;
        private FrameListener? _listener;
        private HandlerThread? _thread;
        private Handler? _handler;
        private Bitmap? _bitmap;
        private byte[]? _tightPixels;
        private MemoryStream? _jpegStream;
        private int _width;
        private int _height;
        private int _density;
        private long _lastFrameSentTick;
        private int _frameInFlight;
        private int _stopInitiated;
        private int _systemStopSignaled;
        private volatile bool _stopped;
        private volatile bool _suppressStopCallback;
        private volatile bool _ready;

        public CaptureSession(WeakReference<CallPage> page, MediaProjection projection)
        {
            _pageRef = page;
            _projection = projection;
        }

        public int CaptureWidth => _width;

        public int CaptureHeight => _height;

        public bool IsStopped => _stopped;

        public bool Matches(CallPage page) =>
            _pageRef.TryGetTarget(out var target) && ReferenceEquals(target, page);

        public bool TryGetPage(out CallPage page)
        {
            if (_pageRef.TryGetTarget(out var target) && target is not null)
            {
                page = target;
                return true;
            }

            page = null!;
            return false;
        }

        /// <summary>Создаёт HandlerThread, ImageReader, колбэк и VirtualDisplay.</summary>
        public void Initialize()
        {
            var metrics = ResolveDisplayMetrics();
            var (width, height) = ScaleSize(metrics.Width, metrics.Height);
            if (width <= 0 || height <= 0)
            {
                throw new InvalidOperationException("Некорректный размер экрана.");
            }

            _width = width;
            _height = height;
            _density = metrics.DensityDpi;

            var thread = new HandlerThread("SecureChatScreenShare");
            thread.Start();
            _thread = thread;
            var looper = thread.Looper ?? throw new InvalidOperationException("HandlerThread не готов.");
            var handler = new Handler(looper);
            _handler = handler;

            // PixelFormat.RGBA_8888 == 1; ImageReader принимает его в параметре format.
            var reader = ImageReader.NewInstance(
                width,
                height,
                (Android.Graphics.ImageFormatType)(int)Android.Graphics.Format.Rgba8888,
                2);
            _reader = reader;
            _listener = new FrameListener(this);
            reader.SetOnImageAvailableListener(_listener, handler);

            // На Android 14+ Callback обязан быть зарегистрирован до CreateVirtualDisplay.
            _projectionCallback = new ProjectionCallback(this);
            _projection!.RegisterCallback(_projectionCallback, handler);

            var flags = (DisplayFlags)(int)VirtualDisplayFlags.AutoMirror;
            var display = _projection.CreateVirtualDisplay(
                DisplayName,
                width,
                height,
                _density,
                flags,
                reader.Surface,
                null,
                handler);
            _virtualDisplay = display ?? throw new InvalidOperationException("VirtualDisplay не создан.");
        }

        public void MarkReady()
        {
            if (!_stopped)
            {
                _ready = true;
            }
        }

        public void Ack()
        {
            Volatile.Write(ref _frameInFlight, 0);
        }

        public void OnImageAvailable(ImageReader? reader)
        {
            if (_stopped)
            {
                return;
            }

            try
            {
                HandleImageAvailable(reader);
            }
            catch (Exception ex)
            {
                if (!_stopped)
                {
                    HandleFrameError(this, ex);
                }
            }
        }

        private void HandleImageAvailable(ImageReader? reader)
        {
            if (reader is null)
            {
                return;
            }

            lock (_sync)
            {
                if (_stopped || _reader is null || reader.Handle != _reader.Handle)
                {
                    return;
                }

                AndroidImage? image = null;
                try
                {
                    // Всегда забираем и закрываем кадр, чтобы не переполнять буфер ImageReader.
                    image = reader.AcquireLatestImage();
                }
                catch
                {
                    // Кадр мог быть уже недоступен.
                    return;
                }

                if (image is null)
                {
                    return;
                }

                try
                {
                    if (!_ready || Volatile.Read(ref _frameInFlight) != 0)
                    {
                        return;
                    }

                    var now = SystemClock.ElapsedRealtime();
                    if (_lastFrameSentTick != 0 && now - _lastFrameSentTick < FrameIntervalMs)
                    {
                        return;
                    }

                    if (Interlocked.CompareExchange(ref _frameInFlight, 1, 0) != 0)
                    {
                        return;
                    }

                    var sent = false;
                    try
                    {
                        var base64 = EncodeLocked(image);
                        if (string.IsNullOrEmpty(base64))
                        {
                            return;
                        }

                        if (!TryGetPage(out var page))
                        {
                            HandlePageGone(this);
                            return;
                        }

                        if (_stopped)
                        {
                            return;
                        }

                        _lastFrameSentTick = now;
                        page.SendNativeScreenFrame(base64!, _width, _height);
                        sent = true;
                    }
                    finally
                    {
                        if (!sent)
                        {
                            Volatile.Write(ref _frameInFlight, 0);
                        }
                    }
                }
                finally
                {
                    try
                    {
                        image.Close();
                    }
                    catch
                    {
                        // ignore
                    }
                }
            }
        }

        private string? EncodeLocked(AndroidImage image)
        {
            var width = _width;
            var height = _height;
            var planes = image.GetPlanes();
            if (planes is null || planes.Length == 0)
            {
                return null;
            }

            var plane = planes[0];
            var buffer = plane.Buffer;
            if (buffer is null || width <= 0 || height <= 0)
            {
                return null;
            }

            var bitmap = _bitmap;
            if (bitmap is null || bitmap.Width != width || bitmap.Height != height)
            {
                try
                {
                    bitmap?.Recycle();
                    bitmap?.Dispose();
                }
                catch
                {
                    // ignore
                }

                bitmap = Bitmap.CreateBitmap(width, height, Bitmap.Config.Argb8888!)
                    ?? throw new InvalidOperationException("Bitmap не создан.");
                _bitmap = bitmap;
            }

            var rowBytes = width * 4;
            var rowStride = plane.RowStride;
            var pixelStride = plane.PixelStride;
            if (rowStride == rowBytes && pixelStride == 4)
            {
                buffer.Rewind();
                bitmap.CopyPixelsFromBuffer(buffer);
            }
            else
            {
                // Учитываем выравнивание строк (rowStride может быть больше width * 4).
                var tight = _tightPixels;
                if (tight is null || tight.Length != rowBytes * height)
                {
                    tight = new byte[rowBytes * height];
                    _tightPixels = tight;
                }

                buffer.Rewind();
                for (var y = 0; y < height; y++)
                {
                    buffer.Position(y * rowStride);
                    buffer.Get(tight, y * rowBytes, rowBytes);
                }

                using var wrapped = Java.Nio.ByteBuffer.Wrap(tight);
                if (wrapped is null)
                {
                    return null;
                }

                bitmap.CopyPixelsFromBuffer(wrapped);
            }

            var stream = _jpegStream ??= new MemoryStream(64 * 1024);
            stream.SetLength(0);
            stream.Position = 0;
            if (!bitmap.Compress(Bitmap.CompressFormat.Jpeg!, JpegQuality, stream))
            {
                return null;
            }

            var length = (int)stream.Length;
            if (length <= 0)
            {
                return null;
            }

            return Convert.ToBase64String(stream.ToArray());
        }

        public void OnContentResize(int contentWidth, int contentHeight)
        {
            if (_stopped || _suppressStopCallback)
            {
                return;
            }

            try
            {
                ResizeLocked(contentWidth, contentHeight);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"AndroidScreenShare resize failed: {ex}");
            }
        }

        private void ResizeLocked(int contentWidth, int contentHeight)
        {
            var (width, height) = ScaleSize(contentWidth, contentHeight);
            if (width <= 0 || height <= 0)
            {
                return;
            }

            lock (_sync)
            {
                if (_stopped || _virtualDisplay is null || _handler is null || _reader is null)
                {
                    return;
                }

                if (width == _width && height == _height)
                {
                    return;
                }

                ImageReader? newReader = null;
                FrameListener? newListener = null;
                var surfaceSwapped = false;
                try
                {
                    newReader = ImageReader.NewInstance(
                        width,
                        height,
                        (Android.Graphics.ImageFormatType)(int)Android.Graphics.Format.Rgba8888,
                        2);
                    newListener = new FrameListener(this);
                    newReader.SetOnImageAvailableListener(newListener, _handler);
                    var surface = newReader.Surface;
                    if (surface is null)
                    {
                        return;
                    }

                    _virtualDisplay.Surface = surface;
                    surfaceSwapped = true;
                    _virtualDisplay.Resize(width, height, _density);

                    var oldReader = _reader;
                    var oldListener = _listener;
                    _reader = newReader;
                    _listener = newListener;
                    newReader = null;
                    newListener = null;

                    _width = width;
                    _height = height;
                    _lastFrameSentTick = 0;
                    Volatile.Write(ref _frameInFlight, 0);

                    try
                    {
                        _bitmap?.Recycle();
                        _bitmap?.Dispose();
                    }
                    catch
                    {
                        // ignore
                    }

                    _bitmap = null;
                    _tightPixels = null;
                    try
                    {
                        _jpegStream?.Dispose();
                    }
                    catch
                    {
                        // ignore
                    }

                    _jpegStream = null;

                    try
                    {
                        oldReader?.SetOnImageAvailableListener(null, null);
                    }
                    catch
                    {
                        // ignore
                    }

                    try
                    {
                        oldReader?.Close();
                    }
                    catch
                    {
                        // ignore
                    }

                    try
                    {
                        oldListener?.Dispose();
                    }
                    catch
                    {
                        // ignore
                    }

                    try
                    {
                        oldReader?.Dispose();
                    }
                    catch
                    {
                        // ignore
                    }
                }
                catch
                {
                    if (surfaceSwapped && _virtualDisplay is not null)
                    {
                        try
                        {
                            _virtualDisplay.Surface = _reader.Surface;
                            _virtualDisplay.Resize(_width, _height, _density);
                        }
                        catch
                        {
                            // ignore
                        }
                    }

                    if (newReader is not null)
                    {
                        try
                        {
                            newReader.SetOnImageAvailableListener(null, null);
                        }
                        catch
                        {
                            // ignore
                        }

                        try
                        {
                            newReader.Close();
                        }
                        catch
                        {
                            // ignore
                        }

                        try
                        {
                            newReader.Dispose();
                        }
                        catch
                        {
                            // ignore
                        }
                    }

                    try
                    {
                        newListener?.Dispose();
                    }
                    catch
                    {
                        // ignore
                    }

                    throw;
                }
            }
        }

        /// <summary>Колбэк MediaProjection (поток захвата).</summary>
        public void OnProjectionStopped()
        {
            if (_suppressStopCallback || _stopped)
            {
                return;
            }

            if (Interlocked.Exchange(ref _systemStopSignaled, 1) != 0)
            {
                return;
            }

            // Сразу перестаём принимать кадры, teardown выполняем на главном потоке.
            _stopped = true;
            HandleProjectionStopped(this);
        }

        /// <summary>Полный teardown ресурсов и FGS. Идемпотентно.</summary>
        public void Stop(bool notifyStopped, bool notifyError, bool systemStop)
        {
            if (Interlocked.Exchange(ref _stopInitiated, 1) != 0)
            {
                return;
            }

            var wasReady = _ready;
            if (!systemStop)
            {
                _suppressStopCallback = true;
            }

            _stopped = true;

            MediaProjection? projection;
            MediaProjection.Callback? callback;
            VirtualDisplay? display;
            ImageReader? reader;
            FrameListener? listener;
            Handler? handler;
            HandlerThread? thread;
            Bitmap? bitmap;
            MemoryStream? stream;

            lock (_sync)
            {
                projection = _projection;
                _projection = null;
                callback = _projectionCallback;
                _projectionCallback = null;
                display = _virtualDisplay;
                _virtualDisplay = null;
                reader = _reader;
                _reader = null;
                listener = _listener;
                _listener = null;
                handler = _handler;
                _handler = null;
                thread = _thread;
                _thread = null;
                bitmap = _bitmap;
                _bitmap = null;
                stream = _jpegStream;
                _jpegStream = null;
                _tightPixels = null;

                try
                {
                    reader?.SetOnImageAvailableListener(null, null);
                }
                catch
                {
                    // ignore
                }

                // Сначала отвязываем/освобождаем VirtualDisplay, затем закрываем ImageReader.
                try
                {
                    display?.Release();
                }
                catch
                {
                    // ignore
                }

                try
                {
                    reader?.Close();
                }
                catch
                {
                    // ignore
                }

                try
                {
                    if (callback is not null && projection is not null)
                    {
                        projection.UnregisterCallback(callback);
                    }
                }
                catch
                {
                    // ignore
                }

                try
                {
                    callback?.Dispose();
                }
                catch
                {
                    // ignore
                }

                try
                {
                    // OnStop мог прийти уже после системной остановки; повторный Stop безопасен,
                    // а при уничтожении FGS извне — обязателен, чтобы не оставить проекцию живой.
                    projection?.Stop();
                }
                catch
                {
                    // projection уже остановлен системой
                }

                try
                {
                    projection?.Dispose();
                }
                catch
                {
                    // ignore
                }

                try
                {
                    listener?.Dispose();
                }
                catch
                {
                    // ignore
                }

                try
                {
                    bitmap?.Recycle();
                    bitmap?.Dispose();
                }
                catch
                {
                    // ignore
                }

                try
                {
                    stream?.Dispose();
                }
                catch
                {
                    // ignore
                }

                try
                {
                    reader?.Dispose();
                }
                catch
                {
                    // ignore
                }

                try
                {
                    display?.Dispose();
                }
                catch
                {
                    // ignore
                }
            }

            // Поток захвата останавливаем вне lock, чтобы не блокировать колбэки.
            var threadId = -1;
            if (thread is not null)
            {
                try
                {
                    threadId = thread.ThreadId;
                }
                catch
                {
                    // ignore
                }
            }

            try
            {
                handler?.Dispose();
            }
            catch
            {
                // ignore
            }

            if (thread is not null)
            {
                try
                {
                    thread.QuitSafely();
                }
                catch
                {
                    // ignore
                }

                try
                {
                    var current = Java.Lang.Thread.CurrentThread();
                    if (current is null || current.Id != threadId)
                    {
                        thread.Join(500);
                    }
                }
                catch
                {
                    // ignore
                }

                try
                {
                    thread.Dispose();
                }
                catch
                {
                    // ignore
                }
            }

            ScreenShareForegroundService.Stop();

            if (notifyError)
            {
                NotifyPage(page => page.NotifyNativeScreenError());
            }

            if (notifyStopped && wasReady)
            {
                NotifyPage(page => page.NotifyNativeScreenStopped());
            }
        }

        private void NotifyPage(Action<CallPage> action)
        {
            if (!TryGetPage(out var page))
            {
                return;
            }

            MainThread.BeginInvokeOnMainThread(() =>
            {
                try
                {
                    action(page);
                }
                catch
                {
                    // Страница уже закрыта.
                }
            });
        }
    }

    private sealed class FrameListener : Java.Lang.Object, ImageReader.IOnImageAvailableListener
    {
        private readonly CaptureSession _session;

        public FrameListener(CaptureSession session)
        {
            _session = session;
        }

        public void OnImageAvailable(ImageReader? reader)
        {
            _session.OnImageAvailable(reader);
        }
    }

    private sealed class ProjectionCallback : MediaProjection.Callback
    {
        private readonly CaptureSession _session;

        public ProjectionCallback(CaptureSession session)
        {
            _session = session;
        }

        public override void OnStop()
        {
            _session.OnProjectionStopped();
        }

        public override void OnCapturedContentResize(int width, int height)
        {
            _session.OnContentResize(width, height);
        }
    }
}
#endif
