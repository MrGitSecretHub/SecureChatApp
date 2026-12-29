using Microsoft.Extensions.Logging;
using SecureChat.App.Pages;
using ZXing.Net.Maui.Controls;
using SecureChat.App.Scheduling;
using SecureChat.App.Services;
using SecureChat.App.Views;

namespace SecureChat.App;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>().UseBarcodeReader();

        builder.Services.AddSingleton<SecretStore>();
        builder.Services.AddSingleton<QuickRepliesService>();
        builder.Services.AddSingleton<StoryService>();
        builder.Services.AddSingleton<LocalizationService>();
        builder.Services.AddSingleton<SessionStore>();
        builder.Services.AddSingleton<SessionManagementService>();
        builder.Services.AddSingleton<DevicePairingService>();
        builder.Services.AddSingleton<KeyBackupService>();
        builder.Services.AddSingleton<HistorySyncService>();
        builder.Services.AddSingleton<NotificationService>();
        builder.Services.AddSingleton<MessageNotificationActionService>();
        builder.Services.AddSingleton<NotificationRulesService>();
        builder.Services.AddSingleton<SoundService>();
        builder.Services.AddSingleton<AppSession>();
        builder.Services.AddSingleton<WallpaperService>();
        builder.Services.AddSingleton<MediaSaveService>();
        builder.Services.AddSingleton<ImageClipboardService>();
        builder.Services.AddSingleton<VoicePlaybackService>();
        builder.Services.AddSingleton<VoiceMiniPlayer>();
        builder.Services.AddSingleton<NtfyPushService>();
        builder.Services.AddSingleton<MediaUploadQueueService>();
#if WINDOWS
        builder.Services.AddSingleton<IVoiceTranscriber, VoiceTranscriberWindows>();
#elif ANDROID
        builder.Services.AddSingleton<IVoiceTranscriber, VoiceTranscriberAndroid>();
#endif
        builder.Services.AddSingleton<ApiClient>();
        builder.Services.AddSingleton<LocalStore>();
        builder.Services.AddSingleton<ChatService>();
        builder.Services.AddSingleton<ChatManager>();
        builder.Services.AddSingleton<DeviceSyncService>();
        builder.Services.AddSingleton<LinkPreviewService>();
        builder.Services.AddSingleton<SpaceService>();
        builder.Services.AddSingleton<CustomPackService>();
        builder.Services.AddSingleton<AccountService>();
        builder.Services.AddSingleton<SpaceMentionNotifier>();
        builder.Services.AddSingleton<ScheduledPostService>();
        builder.Services.AddSingleton<AiSettingsService>();
        builder.Services.AddSingleton<AiChatStore>();
        builder.Services.AddSingleton<StoryHighlightStore>();
        builder.Services.AddSingleton<AiService>();
        builder.Services.AddSingleton<SearchSettingsService>();
        builder.Services.AddSingleton<TranslationSettingsService>();

#if ANDROID
        builder.Services.AddSingleton<IAudioRecorder, AudioRecorderAndroid>();
        builder.Services.AddSingleton<IVideoRecorder, VideoRecorderAndroid>();
#elif WINDOWS
        builder.Services.AddSingleton<IAudioRecorder, AudioRecorderWindows>();
        builder.Services.AddSingleton<IVideoRecorder, VideoRecorderWindows>();
#endif

        builder.Services.AddTransient<LoginPage>();
        builder.Services.AddTransient<ChatsPage>();
        builder.Services.AddTransient<ContactsPage>();
        builder.Services.AddTransient<SearchUsersPage>();
        builder.Services.AddTransient<SettingsPage>();
        builder.Services.AddTransient<SettingsHubPage>();
        builder.Services.AddTransient<AboutSupportPage>();
        builder.Services.AddSingleton(new GitHubStarService("MrGitSecretHub/RTCH"));
        builder.Services.AddSingleton<UpdateService>();
        builder.Services.AddSingleton<VaultService>();
        builder.Services.AddSingleton<CallLogService>();
        builder.Services.AddSingleton<CallService>();
        builder.Services.AddTransient<SpacesPage>();
        builder.Services.AddTransient<BrowserPage>();

#if DEBUG
        builder.Logging.AddDebug();
#endif

        var app = builder.Build();
        AppServices.Provider = app.Services;

        // Ключ из версий до 2.6.0 переносим в хранилище провайдера OpenAI.
        _ = Task.Run(async () =>
        {
            try { await AppServices.Get<AiSettingsService>().MigrateLegacyAsync(); }
            catch { }
        });

        return app;
    }
}
