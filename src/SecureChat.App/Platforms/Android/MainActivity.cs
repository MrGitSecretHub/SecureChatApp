using System.Text;
using System.Linq;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Provider;
using Android.Views;
using Microsoft.Maui;
using SecureChat.App.Services;
using SecureChat.Core.Contracts;

namespace SecureChat.App;

[Activity(
    Theme = "@style/Maui.SplashTheme",
    MainLauncher = true,
    LaunchMode = LaunchMode.SingleTask,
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
[IntentFilter(
    new[] { Intent.ActionView },
    Categories = new[] { Intent.CategoryDefault, Intent.CategoryBrowsable },
    DataScheme = "https",
    DataHost = "*",
    DataPathPrefix = "/invite/")]
[IntentFilter(
    new[] { Intent.ActionView },
    Categories = new[] { Intent.CategoryDefault, Intent.CategoryBrowsable },
    DataScheme = "https",
    DataHost = "*",
    DataPathPrefix = "/u/")]
[IntentFilter(
    new[] { Intent.ActionView },
    Categories = new[] { Intent.CategoryDefault, Intent.CategoryBrowsable },
    DataScheme = "http",
    DataHost = "*",
    DataPathPrefix = "/invite/")]
[IntentFilter(
    new[] { Intent.ActionView },
    Categories = new[] { Intent.CategoryDefault, Intent.CategoryBrowsable },
    DataScheme = "http",
    DataHost = "*",
    DataPathPrefix = "/u/")]
[IntentFilter(
    new[] { Intent.ActionSend },
    Categories = new[] { Intent.CategoryDefault },
    DataMimeTypes = new[] { "video/*", "image/*", "audio/*", "application/*", "text/plain" })]
[IntentFilter(
    new[] { Intent.ActionSendMultiple },
    Categories = new[] { Intent.CategoryDefault },
    DataMimeTypes = new[] { "video/*", "image/*", "audio/*", "application/*", "text/plain" })]
public class MainActivity : MauiAppCompatActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        HandleShareIntent(Intent);
        HandleDeepLink(Intent?.DataString);
        HandleNotificationIntent(Intent);
        HandleCallIntent(Intent);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        SetIntent(intent, null);
        HandleShareIntent(intent);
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

    private static void HandleShareIntent(Intent? intent)
    {
        if (intent?.Action is not (Intent.ActionSend or Intent.ActionSendMultiple))
        {
            return;
        }

        _ = ReadSharedFilesAsync(intent);
    }

    private static async Task ReadSharedFilesAsync(Intent intent)
    {
        var files = new List<SharedIncomingFile>();
        try
        {
            var text = NormalizeSharedText(intent.GetStringExtra(Intent.ExtraText));
            var uris = new List<Android.Net.Uri>();

            if (string.Equals(intent.Action, Intent.ActionSendMultiple, StringComparison.Ordinal))
            {
                var clip = intent.ClipData;
                if (clip is not null)
                {
                    for (var i = 0; i < clip.ItemCount; i++)
                    {
                        var item = clip.GetItemAt(i);
                        if (item?.Uri is not null)
                        {
                            uris.Add(item.Uri);
                        }
                        else if (string.IsNullOrWhiteSpace(text) && !string.IsNullOrWhiteSpace(item?.Text))
                        {
                            text = NormalizeSharedText(item.Text);
                        }
                    }
                }

                var stream = intent.GetParcelableExtra(Intent.ExtraStream) as Android.Net.Uri;
                if (uris.Count == 0 && stream is not null)
                {
                    uris.Add(stream);
                }
            }
            else
            {
                var uri = intent.GetParcelableExtra(Intent.ExtraStream) as Android.Net.Uri;
                if (uri is null && intent.ClipData is { ItemCount: > 0 })
                {
                    uri = intent.ClipData.GetItemAt(0)?.Uri;
                }
                if (uri is not null)
                {
                    uris.Add(uri);
                }
            }

            var captionAssigned = false;
            foreach (var uri in uris.Distinct())
            {
                var before = files.Count;
                await AddSharedUriAsync(files, uri, intent.Type);
                if (files.Count > before && !captionAssigned)
                {
                    captionAssigned = true;
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        files[^1] = files[^1] with { Caption = text };
                    }
                }
            }

            if (files.Count == 0 && !string.IsNullOrWhiteSpace(text))
            {
                if (!App.HandleIncomingLink(text))
                {
                    files.Add(new SharedIncomingFile("shared-text.txt", "text/plain", Array.Empty<byte>())
                    {
                        SharedText = text
                    });
                }
            }

            if (files.Count > 0)
            {
                App.HandleIncomingShare(files);
            }
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
        }
    }

    private static string? NormalizeSharedText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        return text.Trim();
    }

    private static async Task AddSharedUriAsync(
        List<SharedIncomingFile> files,
        Android.Net.Uri uri,
        string? fallbackType)
    {
        var resolver = Android.App.Application.Context.ContentResolver;
        if (resolver is null)
        {
            return;
        }

        try
        {
            using var descriptor = resolver.OpenAssetFileDescriptor(uri, "r");
            if (descriptor is { Length: > MediaLimits.MaxBytes })
            {
                return;
            }
        }
        catch
        {
            // Некоторые провайдеры не отдают длину — проверим при чтении.
        }

        using var input = resolver.OpenInputStream(uri);
        if (input is null)
        {
            return;
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        long total = 0;
        int read;
        while ((read = await input.ReadAsync(chunk, 0, chunk.Length)) > 0)
        {
            total += read;
            if (total > MediaLimits.MaxBytes)
            {
                return;
            }
            await buffer.WriteAsync(chunk, 0, read);
        }
        if (buffer.Length == 0)
        {
            return;
        }

        var contentType = resolver.GetType(uri);
        if (string.IsNullOrWhiteSpace(contentType) || contentType == "*/*")
        {
            contentType = string.IsNullOrWhiteSpace(fallbackType) ? "application/octet-stream" : fallbackType!;
        }
        var fileName = ResolveDisplayName(resolver, uri)
            ?? $"shared-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}{ExtensionFor(contentType)}";
        files.Add(new SharedIncomingFile(fileName, contentType, buffer.ToArray()));
    }

    private static string? ResolveDisplayName(Android.Content.ContentResolver resolver, Android.Net.Uri uri)
    {
        try
        {
            using var cursor = resolver.Query(
                uri, new[] { Android.Provider.OpenableColumns.DisplayName }, null, null, null);
            if (cursor is null || !cursor.MoveToFirst())
            {
                return null;
            }

            var index = cursor.GetColumnIndex(Android.Provider.OpenableColumns.DisplayName);
            if (index < 0)
            {
                return null;
            }

            var name = cursor.GetString(index);
            return string.IsNullOrWhiteSpace(name) ? null : name;
        }
        catch
        {
            return null;
        }
    }

    private static string ExtensionFor(string contentType)
    {
        if (contentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase)) return ".mp4";
        if (contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) return ".jpg";
        if (contentType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase)) return ".m4a";
        if (contentType.Contains("pdf", StringComparison.OrdinalIgnoreCase)) return ".pdf";
        return ".bin";
    }

    protected override void OnResume()
    {
        base.OnResume();
        AppLifecycle.IsForeground = true;
        try { HomeWidgetUpdater.RequestRefresh(100); } catch { }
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
        else if (requestCode == AndroidScreenShare.RequestCode)
        {
            AndroidScreenShare.Complete(resultCode, data);
        }
    }
}
