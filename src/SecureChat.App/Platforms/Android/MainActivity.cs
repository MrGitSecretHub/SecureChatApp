using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Microsoft.Maui;
using SecureChat.App.Services;

namespace SecureChat.App;

[Activity(
    Theme = "@style/Maui.SplashTheme",
    MainLauncher = true,
    LaunchMode = LaunchMode.SingleTop,
    Exported = true,
    SupportsPictureInPicture = true,
    ConfigurationChanges =
        ConfigChanges.ScreenSize |
        ConfigChanges.Orientation |
        ConfigChanges.UiMode |
        ConfigChanges.ScreenLayout |
        ConfigChanges.SmallestScreenSize |
        ConfigChanges.Density)]
[IntentFilter(
    new[] { "android.intent.action.VIEW" },
    Categories = new[] { "android.intent.category.DEFAULT", "android.intent.category.BROWSABLE" },
    DataScheme = "securechat")]
public class MainActivity : MauiAppCompatActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        HandleDeepLink(Intent?.DataString);
        HandleNotificationIntent(Intent);
        HandleCallIntent(Intent);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        HandleDeepLink(intent?.DataString);
        HandleNotificationIntent(intent);
        HandleCallIntent(intent);
    }

    private static void HandleDeepLink(string? raw)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(raw))
            {
                App.HandleIncomingLink(raw);
            }
        }
        catch
        {
            // Некорректная ссылка не должна ронять приложение.
        }
    }

    protected override void OnResume()
    {
        base.OnResume();
        AppLifecycle.IsForeground = true;
    }

    protected override void OnPause()
    {
        AppLifecycle.IsForeground = false;
        base.OnPause();
    }

    private static void HandleNotificationIntent(Intent? intent)
    {
        var username = intent?.GetStringExtra("open_chat");
        if (string.IsNullOrWhiteSpace(username))
        {
            return;
        }

        // Убираем extra, чтобы повторное открытие Activity не открывало чат снова.
        intent!.RemoveExtra("open_chat");

        try
        {
            AppServices.Get<NotificationService>().ActivateFromNotification(username);
        }
        catch
        {
            // Приложение ещё инициализируется — уведомление откроется после входа.
        }
    }

    private static void HandleCallIntent(Intent? intent)
    {
        var callId = intent?.GetStringExtra("securechat_call_open");
        if (string.IsNullOrWhiteSpace(callId))
        {
            return;
        }

        intent!.RemoveExtra("securechat_call_open");
        try
        {
            AppServices.Get<CallService>().OnCallNotificationOpened(callId);
        }
        catch
        {
            // Приложение ещё инициализируется — звонок обработается при следующем сигнале.
        }
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode == VoiceTranscriberAndroid.RequestCode)
        {
            VoiceTranscriberAndroid.Complete(resultCode, data);
        }
    }
}
