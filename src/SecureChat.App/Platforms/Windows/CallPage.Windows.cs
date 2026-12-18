using Microsoft.Web.WebView2.Core;

namespace SecureChat.App.Pages;

public partial class CallPage
{
    private CoreWebView2? _windowsCore;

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
        MainThread.InvokeOnMainThreadAsync(() =>
        {
            try
            {
                _windowsCore?.PostWebMessageAsJson(json);
            }
            catch
            {
                // WebView2 уже закрыт.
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
}
