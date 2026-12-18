using Android.Webkit;
using Java.Interop;

namespace SecureChat.App.Pages;

public partial class CallPage
{
    private partial Task PrepareWebViewPlatformAsync() =>
        MainThread.InvokeOnMainThreadAsync(async () =>
        {
            Android.Webkit.WebView? webView = null;
            for (var i = 0; i < 40 && webView is null; i++)
            {
                webView = CallWebViewControl?.Handler?.PlatformView as Android.Webkit.WebView;
                if (webView is null)
                {
                    await Task.Delay(50);
                }
            }

            if (webView is null)
            {
                throw new InvalidOperationException("WebView недоступен.");
            }

            var settings = webView.Settings;
            if (settings is not null)
            {
                settings.JavaScriptEnabled = true;
                settings.DomStorageEnabled = true;
                settings.MediaPlaybackRequiresUserGesture = false;
                settings.AllowFileAccess = true;
            }

            webView.SetWebChromeClient(new CallChromeClient());
            webView.AddJavascriptInterface(new CallJsBridge(this), "SecureChatCall");
        });

    private partial Task SendWebCommandRawAsync(string json) =>
        MainThread.InvokeOnMainThreadAsync(() =>
        {
            if (CallWebViewControl?.Handler?.PlatformView is Android.Webkit.WebView webView)
            {
                webView.EvaluateJavascript($"window.callBridge && window.callBridge({json});", null);
            }
        });

    private partial void CleanupWebViewPlatform()
    {
        try
        {
            if (CallWebViewControl?.Handler?.PlatformView is Android.Webkit.WebView webView)
            {
                webView.StopLoading();
            }
        }
        catch
        {
            // WebView уже уничтожен.
        }
    }

    private partial void ApplySpeakerphone(bool enabled)
    {
        try
        {
            var context = Android.App.Application.Context;
            if (context.GetSystemService(Android.Content.Context.AudioService) is not Android.Media.AudioManager audio)
            {
                return;
            }

            audio.Mode = Android.Media.Mode.InCommunication;
            audio.SpeakerphoneOn = enabled;
        }
        catch
        {
            // Маршрутизация звука недоступна.
        }
    }

    private partial void ResetCallAudioRouting()
    {
        try
        {
            var context = Android.App.Application.Context;
            if (context.GetSystemService(Android.Content.Context.AudioService) is not Android.Media.AudioManager audio)
            {
                return;
            }

            audio.SpeakerphoneOn = false;
            audio.Mode = Android.Media.Mode.Normal;
        }
        catch
        {
            // ignore
        }
    }

    private partial bool EnterCallPip()
    {
        try
        {
            var activity = Microsoft.Maui.ApplicationModel.Platform.CurrentActivity;
            if (activity is null || Android.OS.Build.VERSION.SdkInt < Android.OS.BuildVersionCodes.O)
            {
                return false;
            }

            var parameters = new Android.App.PictureInPictureParams.Builder()
                .SetAspectRatio(new Android.Util.Rational(9, 16))
                .Build();
            activity.EnterPictureInPictureMode(parameters);
        }
        catch
        {
            // Picture-in-Picture недоступен на устройстве.
        }

        // Android сам управляет сворачиванием/разворачиванием PiP, состояние кнопки не переключаем.
        return false;
    }

    private partial bool ExitCallPip() => false;

    private sealed class CallChromeClient : WebChromeClient
    {
        public override void OnPermissionRequest(PermissionRequest? request)
        {
            try
            {
                request?.Grant(request.GetResources());
            }
            catch
            {
                // Пользователь уже закрыл звонок.
            }
        }
    }
}

internal sealed class CallJsBridge : Java.Lang.Object
{
    private readonly WeakReference<CallPage> _page;

    public CallJsBridge(CallPage page)
    {
        _page = new WeakReference<CallPage>(page);
    }

    [JavascriptInterface]
    [Export("postMessage")]
    public void PostMessage(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return;
        }

        if (_page.TryGetTarget(out var page))
        {
            MainThread.BeginInvokeOnMainThread(() => page.OnJsMessage(json));
        }
    }
}
