#if ANDROID
using System.Text.Json;
using Android.App;
using Android.Appwidget;
using Android.Content;
using Android.Runtime;
using Android.Views;
using Android.Widget;
using AndroidX.Core.App;
using Javax.Crypto;
using Javax.Crypto.Spec;
using SecureChat.App.Services;

namespace SecureChat.App.Services;

/// <summary>Снимок данных для home-screen виджета (без текстов сообщений).</summary>
public sealed class HomeWidgetSnapshot
{
    public string AppTitle { get; set; } = string.Empty;
    public string TotalText { get; set; } = string.Empty;
    public string EmptyTitle { get; set; } = string.Empty;
    public string EmptyHint { get; set; } = string.Empty;
    public List<HomeWidgetChat> Chats { get; set; } = new();
    public long UpdatedAtUnixMs { get; set; }
}

public sealed class HomeWidgetChat
{
    public string Username { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public int UnreadCount { get; set; }
}

/// <summary>Шифрует снимок виджета ключом Android Keystore (AES-GCM).</summary>
internal static class HomeWidgetStorage
{
    private const string PrefsName = "securechat.widget";
    private const string PrefKey = "snapshot";
    private const string KeyAlias = "securechat.widget.snapshot";
    private static readonly object Gate = new();

    public static void Save(HomeWidgetSnapshot snapshot)
    {
        lock (Gate)
        {
            try
            {
                var json = JsonSerializer.SerializeToUtf8Bytes(snapshot);
                using var cipher = Cipher.GetInstance("AES/GCM/NoPadding")
                    ?? throw new InvalidOperationException("cipher");
                var key = GetOrCreateKey();
                cipher.Init(CipherMode.EncryptMode, key);
                var iv = cipher.GetIV();
                if (iv is null || iv.Length == 0)
                {
                    return;
                }
                var encrypted = cipher.DoFinal(json) ?? Array.Empty<byte>();
                var payload = new byte[1 + iv.Length + encrypted.Length];
                payload[0] = 1;
                Buffer.BlockCopy(iv, 0, payload, 1, iv.Length);
                Buffer.BlockCopy(encrypted, 0, payload, 1 + iv.Length, encrypted.Length);
                var prefs = Android.App.Application.Context.GetSharedPreferences(
                    PrefsName, FileCreationMode.Private);
                prefs?.Edit()?.PutString(PrefKey, Convert.ToBase64String(payload))?.Apply();
            }
            catch
            {
                // Виджет не должен ломать приложение при недоступном Keystore.
            }
        }
    }

    public static HomeWidgetSnapshot? Load()
    {
        lock (Gate)
        {
            try
            {
                var prefs = Android.App.Application.Context.GetSharedPreferences(
                    PrefsName, FileCreationMode.Private);
                var raw = prefs?.GetString(PrefKey, null);
                if (string.IsNullOrWhiteSpace(raw))
                {
                    return null;
                }

                var payload = Convert.FromBase64String(raw);
                if (payload.Length < 1 + 12 + 16 || payload[0] != 1)
                {
                    return null;
                }

                var iv = new byte[12];
                Buffer.BlockCopy(payload, 1, iv, 0, iv.Length);
                var encrypted = new byte[payload.Length - 1 - iv.Length];
                Buffer.BlockCopy(payload, 1 + iv.Length, encrypted, 0, encrypted.Length);
                using var cipher = Cipher.GetInstance("AES/GCM/NoPadding")
                    ?? throw new InvalidOperationException("cipher");
                cipher.Init(CipherMode.DecryptMode, GetOrCreateKey(), new GCMParameterSpec(128, iv));
                var plain = cipher.DoFinal(encrypted);
                return plain is { Length: > 0 }
                    ? JsonSerializer.Deserialize<HomeWidgetSnapshot>(plain)
                    : null;
            }
            catch
            {
                return null;
            }
        }
    }

    public static void Clear()
    {
        lock (Gate)
        {
            try
            {
                var prefs = Android.App.Application.Context.GetSharedPreferences(
                    PrefsName, FileCreationMode.Private);
                prefs?.Edit()?.Remove(PrefKey)?.Apply();
            }
            catch
            {
                // ignore
            }
        }
    }

    private static Java.Security.IKey GetOrCreateKey()
    {
        var keyStore = Java.Security.KeyStore.GetInstance("AndroidKeyStore")
            ?? throw new InvalidOperationException("keystore");
        keyStore.Load(null);
        if (keyStore.GetKey(KeyAlias, null) is { } existing)
        {
            return existing;
        }

        var generator = Javax.Crypto.KeyGenerator.GetInstance(
            Android.Security.Keystore.KeyProperties.KeyAlgorithmAes,
            "AndroidKeyStore") ?? throw new InvalidOperationException("keygen");
        var spec = new Android.Security.Keystore.KeyGenParameterSpec.Builder(
            KeyAlias,
            Android.Security.Keystore.KeyStorePurpose.Encrypt |
            Android.Security.Keystore.KeyStorePurpose.Decrypt)
            .SetBlockModes(Android.Security.Keystore.KeyProperties.BlockModeGcm)
            .SetEncryptionPaddings(Android.Security.Keystore.KeyProperties.EncryptionPaddingNone)
            .SetRandomizedEncryptionRequired(true)
            .Build();
        generator.Init(spec);
        generator.GenerateKey();
        return keyStore.GetKey(KeyAlias, null)
            ?? throw new InvalidOperationException("key");
    }
}

/// <summary>Обновляет зашифрованный снимок виджета по событиям чатов.</summary>
public static class HomeWidgetUpdater
{
    private const int MaxRows = 4;
    private static readonly object Sync = new();
    private static readonly SemaphoreSlim UpdateGate = new(1, 1);
    private static ChatManager? _chat;
    private static CancellationTokenSource? _debounce;

    public static void Attach(ChatManager chat)
    {
        lock (Sync)
        {
            if (!ReferenceEquals(_chat, chat))
            {
                if (_chat is not null)
                {
                    _chat.ConversationsChanged -= OnConversationsChanged;
                }
                _chat = chat;
                chat.ConversationsChanged += OnConversationsChanged;
            }
        }
        RequestRefresh(120);
    }

    private static void OnConversationsChanged() => RequestRefresh(350);

    public static void RequestRefresh(int delayMs = 350)
    {
        ChatManager? chat;
        CancellationTokenSource cts;
        lock (Sync)
        {
            chat = _chat;
            if (chat is null)
            {
                return;
            }
            _debounce?.Cancel();
            _debounce?.Dispose();
            cts = new CancellationTokenSource();
            _debounce = cts;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                if (delayMs > 0)
                {
                    await Task.Delay(delayMs, cts.Token).ConfigureAwait(false);
                }
                await RefreshNowAsync(chat, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch
            {
                // Обновление виджета не должно влиять на работу приложения.
            }
        });
    }

    private static async Task RefreshNowAsync(ChatManager chat, CancellationToken cancellationToken)
    {
        await UpdateGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var conversations = await chat.GetConversationsAsync().ConfigureAwait(false);
            var visible = conversations
                .Where(item => !item.IsHidden &&
                               !item.IsArchived &&
                               !string.IsNullOrWhiteSpace(item.Username))
                .ToList();
            var totalUnread = visible.Sum(item => Math.Max(0, item.UnreadCount));
            var chats = visible
                .OrderByDescending(item => item.UnreadCount > 0)
                .ThenByDescending(item => item.UnreadCount)
                .ThenByDescending(item => item.LastMessageAtUnixMs)
                .Take(MaxRows)
                .Select(item => new HomeWidgetChat
                {
                    Username = item.Username.Trim(),
                    Title = string.IsNullOrWhiteSpace(item.DisplayName)
                        ? item.Username.Trim()
                        : item.DisplayName.Trim(),
                    UnreadCount = Math.Max(0, item.UnreadCount)
                })
                .ToList();

            var snapshot = new HomeWidgetSnapshot
            {
                AppTitle = Loc.T("app_name", "SecureChat"),
                TotalText = string.Format(
                    Loc.T("home_widget_total_fmt", "Непрочитанных: {0}"),
                    totalUnread),
                EmptyTitle = visible.Count == 0
                    ? Loc.T("home_widget_no_chats", "Нет чатов")
                    : Loc.T("home_widget_empty", "Нет новых сообщений"),
                EmptyHint = Loc.T("home_widget_open_app", "Откройте приложение"),
                Chats = chats,
                UpdatedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            };

            HomeWidgetStorage.Save(snapshot);
            HomeWidgetProvider.UpdateAllWidgets(Android.App.Application.Context);
        }
        finally
        {
            UpdateGate.Release();
        }
    }

    public static void Clear()
    {
        CancellationTokenSource? cts;
        lock (Sync)
        {
            cts = _debounce;
            _debounce = null;
        }
        try { cts?.Cancel(); } catch { }
        cts?.Dispose();
        HomeWidgetStorage.Clear();
        try
        {
            HomeWidgetProvider.UpdateAllWidgets(Android.App.Application.Context);
        }
        catch
        {
            // ignore
        }
    }
}

[BroadcastReceiver(Enabled = true, Exported = true)]
[IntentFilter(new[] { AppWidgetManager.ActionAppwidgetUpdate })]
[MetaData("android.appwidget.provider", Resource = "@xml/scwidget_info")]
public sealed class HomeWidgetProvider : AppWidgetProvider
{
    private static readonly int[] RowIds =
    {
        Resource.Id.scwidget_row_0,
        Resource.Id.scwidget_row_1,
        Resource.Id.scwidget_row_2,
        Resource.Id.scwidget_row_3
    };

    private static readonly int[] NameIds =
    {
        Resource.Id.scwidget_name_0,
        Resource.Id.scwidget_name_1,
        Resource.Id.scwidget_name_2,
        Resource.Id.scwidget_name_3
    };

    private static readonly int[] BadgeIds =
    {
        Resource.Id.scwidget_badge_0,
        Resource.Id.scwidget_badge_1,
        Resource.Id.scwidget_badge_2,
        Resource.Id.scwidget_badge_3
    };

    public override void OnUpdate(
        Context? context,
        AppWidgetManager? appWidgetManager,
        int[]? appWidgetIds)
    {
        if (context is null || appWidgetManager is null || appWidgetIds is null)
        {
            return;
        }

        UpdateWidgets(context, appWidgetManager, appWidgetIds);
        try
        {
            HomeWidgetUpdater.RequestRefresh(150);
        }
        catch
        {
            // ignore
        }
    }

    public static void UpdateAllWidgets(Context context)
    {
        try
        {
            if (Android.OS.Looper.MyLooper() != Android.OS.Looper.MainLooper)
            {
                new Android.OS.Handler(Android.OS.Looper.MainLooper!).Post(
                    () => UpdateAllWidgets(context));
                return;
            }

            var manager = AppWidgetManager.GetInstance(context);
            if (manager is null)
            {
                return;
            }
            var component = new ComponentName(
                context,
                Java.Lang.Class.FromType(typeof(HomeWidgetProvider)));
            var ids = manager.GetAppWidgetIds(component);
            if (ids is { Length: > 0 })
            {
                UpdateWidgets(context, manager, ids);
            }
        }
        catch
        {
            // ignore
        }
    }

    private static void UpdateWidgets(
        Context context,
        AppWidgetManager manager,
        int[] widgetIds)
    {
        var snapshot = HomeWidgetStorage.Load();
        foreach (var widgetId in widgetIds)
        {
            try
            {
                manager.UpdateAppWidget(widgetId, BuildViews(context, snapshot));
            }
            catch
            {
                // ignore
            }
        }
    }

    private static RemoteViews BuildViews(Context context, HomeWidgetSnapshot? snapshot)
    {
        var views = new RemoteViews(context.PackageName!, Resource.Layout.scwidget_layout);
        var appTitle = string.IsNullOrWhiteSpace(snapshot?.AppTitle)
            ? context.GetString(Resource.String.scwidget_title) ?? string.Empty
            : snapshot!.AppTitle;
        views.SetTextViewText(Resource.Id.scwidget_title, appTitle);
        views.SetTextViewText(
            Resource.Id.scwidget_total,
            snapshot?.TotalText ?? string.Empty);
        views.SetOnClickPendingIntent(
            Resource.Id.scwidget_root,
            CreateOpenIntent(context, null, 7300));

        var chats = snapshot?.Chats ?? new List<HomeWidgetChat>();
        var hasRows = chats.Count > 0;
        for (var i = 0; i < RowIds.Length; i++)
        {
            if (i < chats.Count)
            {
                var chat = chats[i];
                views.SetViewVisibility(RowIds[i], ViewStates.Visible);
                views.SetTextViewText(NameIds[i], chat.Title);
                var badgeText = chat.UnreadCount > 99
                    ? "99+"
                    : chat.UnreadCount.ToString();
                views.SetTextViewText(BadgeIds[i], badgeText);
                views.SetViewVisibility(
                    BadgeIds[i],
                    chat.UnreadCount > 0 ? ViewStates.Visible : ViewStates.Gone);
                views.SetOnClickPendingIntent(
                    RowIds[i],
                    CreateOpenIntent(context, chat.Username, 7310 + i));
            }
            else
            {
                views.SetViewVisibility(RowIds[i], ViewStates.Gone);
            }
        }

        if (!hasRows)
        {
            views.SetViewVisibility(Resource.Id.scwidget_empty, ViewStates.Visible);
            views.SetTextViewText(
                Resource.Id.scwidget_empty,
                string.IsNullOrWhiteSpace(snapshot?.EmptyTitle)
                    ? context.GetString(Resource.String.scwidget_empty) ?? string.Empty
                    : snapshot!.EmptyTitle);
            views.SetViewVisibility(Resource.Id.scwidget_hint, ViewStates.Visible);
            views.SetTextViewText(
                Resource.Id.scwidget_hint,
                string.IsNullOrWhiteSpace(snapshot?.EmptyHint)
                    ? context.GetString(Resource.String.scwidget_hint) ?? string.Empty
                    : snapshot!.EmptyHint);
        }
        else
        {
            views.SetViewVisibility(Resource.Id.scwidget_empty, ViewStates.Gone);
            views.SetViewVisibility(Resource.Id.scwidget_hint, ViewStates.Gone);
        }

        return views;
    }

    private static PendingIntent CreateOpenIntent(
        Context context,
        string? username,
        int requestCode)
    {
        var intent = new Intent(context, typeof(MainActivity));
        intent.AddFlags(ActivityFlags.ClearTop | ActivityFlags.SingleTop | ActivityFlags.NewTask);
        if (!string.IsNullOrWhiteSpace(username))
        {
            intent.PutExtra("open_chat", username.Trim());
        }
        return PendingIntent.GetActivity(
            context,
            requestCode,
            intent,
            PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent)
            ?? throw new InvalidOperationException("pending-intent");
    }
}
#endif
