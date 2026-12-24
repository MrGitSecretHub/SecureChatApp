using System.Text.Json;
using SecureChat.App.Services;
using Microsoft.UI.Windowing;
using Microsoft.Web.WebView2.Core;
using Windows.Graphics;

namespace SecureChat.App.Pages;

public partial class CallPage
{
    private CoreWebView2? _windowsCore;
    private AppWindowPresenter? _previousPresenter;
    private SizeInt32 _previousWindowSize;

    // На Windows демонстрация экрана идёт через WebRTC getDisplayMedia, нативный захват не нужен.
    private partial Task<bool> StartNativeScreenShareAsync() => WindowsScreenShare.StartAsync(this);

    private partial void StopNativeScreenShare() => WindowsScreenShare.Stop(this);

    private partial void AckNativeScreenShare() => WindowsScreenShare.Ack(this);

    internal async Task SendNativeScreenFrameAsync(string base64Jpeg, int width, int height)
    {
        if (string.IsNullOrEmpty(base64Jpeg)) return;
        var core = _windowsCore;
        if (core is null) return;
        try
        {
            var js = $"window.__scNativeScreenFrame&&window.__scNativeScreenFrame('{base64Jpeg}',{width},{height});";
            await MainThread.InvokeOnMainThreadAsync(() => core.ExecuteScriptAsync(js));
        }
        catch
        {
            // WebView закрыт или занят.
        }
    }

    private partial async Task PrepareWebViewPlatformAsync()
    {
        Microsoft.UI.Xaml.Controls.WebView2? webView = null;
        for (var i = 0; i < 40 && webView is null; i++)
        {
            webView = CallWebViewControl?.Handler?.PlatformView as Microsoft.UI.Xaml.Controls.WebView2;
            if (webView is null)
            {
                await Task.Delay(50);
            }
        }

        if (webView is null)
        {
            throw new InvalidOperationException("WebView2 недоступен.");
        }

        await webView.EnsureCoreWebView2Async();
        _windowsCore = webView.CoreWebView2
            ?? throw new InvalidOperationException("WebView2 не инициализирован.");
        _windowsCore.Settings.IsWebMessageEnabled = true;
        _windowsCore.PermissionRequested += OnWindowsPermissionRequested;
        _windowsCore.WebMessageReceived += OnWindowsWebMessageReceived;
    }

    private void OnWindowsPermissionRequested(
        CoreWebView2 sender,
        CoreWebView2PermissionRequestedEventArgs args)
    {
        if (args.PermissionKind is CoreWebView2PermissionKind.Microphone or CoreWebView2PermissionKind.Camera)
        {
            args.State = CoreWebView2PermissionState.Allow;
        }
    }

    private void OnWindowsWebMessageReceived(
        CoreWebView2 sender,
        CoreWebView2WebMessageReceivedEventArgs args)
    {
        try
        {
            var message = args.TryGetWebMessageAsString();
            if (!string.IsNullOrWhiteSpace(message))
            {
                OnJsMessage(message);
            }
        }
        catch
        {
            // Сообщение не является строкой JSON — игнорируем.
        }
    }

    private partial Task SendWebCommandRawAsync(string json) =>
        MainThread.InvokeOnMainThreadAsync(async () =>
        {
            try
            {
                var core = _windowsCore;
                if (core is null)
                {
                    return;
                }

                // getDisplayMedia в WebView2 требует пользовательского жеста:
                // нативную кнопку «Экран» выполняем через DevTools с userGesture=true.
                if (json.Contains("\"name\":\"screenShare\"", StringComparison.Ordinal))
                {
                    var expression = $"window.callBridge && window.callBridge({json})";
                    var parameters = JsonSerializer.Serialize(new
                    {
                        expression,
                        userGesture = true,
                        awaitPromise = false
                    });
                    await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", parameters);
                    return;
                }

                core.PostWebMessageAsJson(json);
            }
            catch
            {
                // WebView2 уже закрыт или команда недоступна.
            }
        });

    private partial void CleanupWebViewPlatform()
    {
        if (_windowsCore is not null)
        {
            _windowsCore.PermissionRequested -= OnWindowsPermissionRequested;
            _windowsCore.WebMessageReceived -= OnWindowsWebMessageReceived;
            _windowsCore = null;
        }
    }

    private partial void ApplySpeakerphone(bool enabled)
    {
        // На Windows отдельного маршрута «динамик/телефон» нет.
    }

    private partial void ResetCallAudioRouting()
    {
        // На Windows отдельного маршрута «динамик/телефон» нет.
    }

    private static AppWindow? CurrentAppWindow()
    {
        var window = Microsoft.Maui.Controls.Application.Current?.Windows.FirstOrDefault();
        var nativeWindow = window?.Handler?.PlatformView as Microsoft.UI.Xaml.Window;
        return nativeWindow?.AppWindow;
    }

    private partial bool EnterCallPip()
    {
        try
        {
            var appWindow = CurrentAppWindow();
            if (appWindow is null)
            {
                return false;
            }

            _previousPresenter = appWindow.Presenter;
            _previousWindowSize = appWindow.Size;
            appWindow.SetPresenter(CompactOverlayPresenter.Create());
            try
            {
                appWindow.Resize(new SizeInt32(340, 420));
            }
            catch
            {
                // Размер компактного окна задаёт система.
            }

            return true;
        }
        catch
        {
            // CompactOverlay недоступен в этой версии Windows.
            return false;
        }
    }

    private partial bool ExitCallPip()
    {
        try
        {
            var appWindow = CurrentAppWindow();
            if (appWindow is null)
            {
                return false;
            }

            if (_previousPresenter is not null)
            {
                appWindow.SetPresenter(_previousPresenter);
                _previousPresenter = null;
            }
            else
            {
                appWindow.SetPresenter(OverlappedPresenter.Create());
            }

            if (_previousWindowSize.Width > 0 && _previousWindowSize.Height > 0)
            {
                appWindow.Resize(_previousWindowSize);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }
}
