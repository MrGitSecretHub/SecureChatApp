#if WINDOWS
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using SecureChat.App.Pages;
using Bitmap = System.Drawing.Bitmap;
using Graphics = System.Drawing.Graphics;
using Size = System.Drawing.Size;
using ImageFormat = System.Drawing.Imaging.ImageFormat;
using PixelFormat = System.Drawing.Imaging.PixelFormat;

namespace SecureChat.App.Services;

/// <summary>
/// Демонстрация экрана на Windows без браузерного picker: выбор монитора/окна
/// в приложении, захват GDI и отправка JPEG-кадров в WebView-канвас звонка.
/// </summary>
internal static class WindowsScreenShare
{
    private const int MaxLongSide = 1280;
    private const int JpegQuality = 60;
    private const int FrameDelayMs = 130;

    private static readonly object Gate = new();
    private static CaptureSession? _session;

    public static async Task<bool> StartAsync(CallPage page)
    {
        if (page is null) return false;

        List<CaptureSource> sources;
        try
        {
            sources = EnumerateSources();
        }
        catch
        {
            sources = new List<CaptureSource>
            {
                CaptureSource.CreateVirtualScreen()
            };
        }
        if (sources.Count == 0)
        {
            page.NotifyNativeScreenError();
            return false;
        }

        string? picked;
        try
        {
            picked = await MainThread.InvokeOnMainThreadAsync(() =>
                page.DisplayActionSheet(
                    Loc.T("call_screen_choose", "Выберите, чем поделиться"),
                    Loc.T("common_cancel", "Отмена"),
                    null,
                    sources.Select(item => item.Label).ToArray()));
        }
        catch
        {
            picked = null;
        }

        if (string.IsNullOrWhiteSpace(picked)) return false;
        var source = sources.FirstOrDefault(item => string.Equals(item.Label, picked, StringComparison.Ordinal));
        if (source is null) return false;

        CaptureSession? old;
        lock (Gate)
        {
            old = _session;
            _session = null;
        }
        old?.Stop(notify: false);

        var session = new CaptureSession(page, source);
        lock (Gate)
        {
            _session = session;
        }

        try
        {
            session.Start();
            page.NotifyNativeScreenReady(session.OutputWidth, session.OutputHeight);
            return true;
        }
        catch
        {
            lock (Gate)
            {
                if (ReferenceEquals(_session, session)) _session = null;
            }
            session.Stop(notify: false);
            page.NotifyNativeScreenError();
            return false;
        }
    }

    public static void Stop(CallPage page)
    {
        CaptureSession? session = null;
        lock (Gate)
        {
            if (_session is not null && _session.Matches(page))
            {
                session = _session;
                _session = null;
            }
        }
        session?.Stop(notify: false);
    }

    public static void Ack(CallPage page)
    {
        // Отправка кадров последовательная (await ExecuteScriptAsync), ack не требуется.
    }

    private static List<CaptureSource> EnumerateSources()
    {
        var result = new List<CaptureSource>();
        var monitors = new List<MonitorInfo>();
        MonitorEnumProc monitorCallback = (IntPtr hMonitor, IntPtr hdc, ref RECT lprc, IntPtr data) =>
        {
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(hMonitor, ref info))
            {
                monitors.Add(new MonitorInfo(info.rcMonitor, info.dwFlags));
            }
            return true;
        };
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, monitorCallback, IntPtr.Zero);

        monitors = monitors
            .OrderByDescending(m => (m.Flags & MONITORINFOF_PRIMARY) != 0)
            .ThenBy(m => m.Bounds.Left)
            .ThenBy(m => m.Bounds.Top)
            .ToList();
        for (var i = 0; i < monitors.Count; i++)
        {
            var m = monitors[i];
            var w = Math.Max(1, m.Bounds.Right - m.Bounds.Left);
            var h = Math.Max(1, m.Bounds.Bottom - m.Bounds.Top);
            result.Add(new CaptureSource(
                string.Format(Loc.T("call_screen_monitor", "Экран {0} ({1}×{2})"), i + 1, w, h),
                m.Bounds.Left, m.Bounds.Top, w, h, IntPtr.Zero));
        }
        if (result.Count == 0)
        {
            result.Add(CaptureSource.CreateVirtualScreen());
        }

        var windows = new List<CaptureSource>();
        var ownPid = Environment.ProcessId;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
            var length = GetWindowTextLength(hwnd);
            if (length <= 0 || length > 120) return true;
            var sb = new StringBuilder(length + 2);
            GetWindowText(hwnd, sb, sb.Capacity);
            var title = sb.ToString().Trim();
            if (title.Length == 0) return true;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == ownPid) return true;
            var exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
            if ((exStyle & WS_EX_TOOLWINDOW) != 0) return true;
            if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            {
                return true;
            }
            if (!GetWindowRect(hwnd, out var rect)) return true;
            var w = rect.Right - rect.Left;
            var h = rect.Bottom - rect.Top;
            if (w < 120 || h < 80) return true;
            // Не добавляем окна, целиком находящиеся за пределами виртуального экрана.
            var visibleOnScreen = false;
            foreach (var m in monitors)
            {
                if (rect.Left < m.Bounds.Right && rect.Right > m.Bounds.Left &&
                    rect.Top < m.Bounds.Bottom && rect.Bottom > m.Bounds.Top)
                {
                    visibleOnScreen = true;
                    break;
                }
            }
            if (!visibleOnScreen) return true;
            var label = string.Format(Loc.T("call_screen_window", "Окно: {0}"),
                title.Length > 48 ? title[..48] + "…" : title);
            if (windows.Any(item => string.Equals(item.Label, label, StringComparison.Ordinal))) return true;
            if (windows.Count < 18)
            {
                windows.Add(new CaptureSource(label, rect.Left, rect.Top, w, h, hwnd));
            }
            return true;
        }, IntPtr.Zero);

        result.AddRange(windows);
        return result;
    }

    private sealed record MonitorInfo(RECT Bounds, uint Flags);

    private sealed record CaptureSource(string Label, int Left, int Top, int Width, int Height, IntPtr Hwnd)
    {
        public static CaptureSource CreateVirtualScreen()
        {
            var x = GetSystemMetrics(SM_XVIRTUALSCREEN);
            var y = GetSystemMetrics(SM_YVIRTUALSCREEN);
            var w = Math.Max(1, GetSystemMetrics(SM_CXVIRTUALSCREEN));
            var h = Math.Max(1, GetSystemMetrics(SM_CYVIRTUALSCREEN));
            return new CaptureSource(Loc.T("call_screen_whole", "Весь экран"), x, y, w, h, IntPtr.Zero);
        }
    }

    private sealed class CaptureSession
    {
        private readonly WeakReference<CallPage> _page;
        private readonly CaptureSource _source;
        private readonly CancellationTokenSource _cts = new();
        private Bitmap? _sourceBitmap;
        private Graphics? _sourceGraphics;
        private Bitmap? _outputBitmap;
        private Graphics? _outputGraphics;
        private ImageCodecInfo? _jpegEncoder;
        private EncoderParameters? _encoderParams;
        private int _stopped;

        public CaptureSession(CallPage page, CaptureSource source)
        {
            _page = new WeakReference<CallPage>(page);
            _source = source;
            var srcW = Math.Max(1, source.Width);
            var srcH = Math.Max(1, source.Height);
            var scale = Math.Min(1.0, (double)MaxLongSide / Math.Max(srcW, srcH));
            OutputWidth = Math.Max(2, (int)Math.Round(srcW * scale));
            OutputHeight = Math.Max(2, (int)Math.Round(srcH * scale));
        }

        public int OutputWidth { get; }
        public int OutputHeight { get; }

        public bool Matches(CallPage page) => _page.TryGetTarget(out var p) && ReferenceEquals(p, page);

        public void Start()
        {
            _sourceBitmap = new Bitmap(Math.Max(1, _source.Width), Math.Max(1, _source.Height), PixelFormat.Format32bppRgb);
            _sourceGraphics = Graphics.FromImage(_sourceBitmap);
            _outputBitmap = new Bitmap(OutputWidth, OutputHeight, PixelFormat.Format24bppRgb);
            _outputGraphics = Graphics.FromImage(_outputBitmap);
            _outputGraphics.InterpolationMode = InterpolationMode.Bilinear;
            _outputGraphics.PixelOffsetMode = PixelOffsetMode.HighSpeed;
            _jpegEncoder = ImageCodecInfo.GetImageEncoders()
                .FirstOrDefault(item => item.FormatID == ImageFormat.Jpeg.Guid);
            _encoderParams = new EncoderParameters(1);
            _encoderParams.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)JpegQuality);
            _ = Task.Run(CaptureLoopAsync);
        }

        private async Task CaptureLoopAsync()
        {
            var token = _cts.Token;
            try { await Task.Delay(200, token); } catch (OperationCanceledException) { return; }
            while (!token.IsCancellationRequested && Volatile.Read(ref _stopped) == 0)
            {
                try
                {
                    if (!_page.TryGetTarget(out var page)) break;
                    if (_source.Hwnd != IntPtr.Zero)
                    {
                        if (!IsWindow(_source.Hwnd)) break;
                    }
                    if (_sourceBitmap is null || _sourceGraphics is null ||
                        _outputBitmap is null || _outputGraphics is null) break;

                    _sourceGraphics.CopyFromScreen(
                        _source.Left, _source.Top, 0, 0,
                        new Size(_source.Width, _source.Height),
                        CopyPixelOperation.SourceCopy);
                    _outputGraphics.DrawImage(
                        _sourceBitmap, 0, 0, OutputWidth, OutputHeight);

                    using var ms = new MemoryStream();
                    if (_jpegEncoder is not null && _encoderParams is not null)
                    {
                        _outputBitmap.Save(ms, _jpegEncoder, _encoderParams);
                    }
                    else
                    {
                        _outputBitmap.Save(ms, ImageFormat.Jpeg);
                    }
                    var base64 = Convert.ToBase64String(ms.ToArray());
                    await page.SendNativeScreenFrameAsync(base64, OutputWidth, OutputHeight);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    if (token.IsCancellationRequested) break;
                }

                try
                {
                    await Task.Delay(FrameDelayMs, token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }

            if (Interlocked.Exchange(ref _stopped, 1) == 0)
            {
                if (_page.TryGetTarget(out var page))
                {
                    page.NotifyNativeScreenStopped();
                }
            }
        }

        public void Stop(bool notify)
        {
            if (Interlocked.Exchange(ref _stopped, 1) == 0)
            {
                try { _cts.Cancel(); } catch { }
                try { _sourceGraphics?.Dispose(); } catch { }
                try { _sourceBitmap?.Dispose(); } catch { }
                try { _outputGraphics?.Dispose(); } catch { }
                try { _outputBitmap?.Dispose(); } catch { }
                try { _encoderParams?.Dispose(); } catch { }
                if (notify && _page.TryGetTarget(out var page))
                {
                    page.NotifyNativeScreenStopped();
                }
            }
        }
    }

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int DWMWA_CLOAKED = 14;
    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;
    private const uint MONITORINFOF_PRIMARY = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);
}
#endif
