using SecureChat.App.Services;

namespace SecureChat.App.Views;

/// <summary>
/// Открывает медиаплеер. На Windows — в отдельном окне приложения (как в Telegram Desktop),
/// на Android — модальной страницей поверх текущего окна.
/// </summary>
public static class MediaPlayerLauncher
{
    public static async Task OpenAsync(
        Page hostPage,
        string filePath,
        string? fileName,
        string? contentType,
        bool isVideoCircle = false,
        bool sensitive = false,
        Action? onClosed = null)
    {
#if WINDOWS
        var app = Application.Current;
        if (app is not null)
        {
            try
            {
                var player = new MediaPlayerPage(
                    filePath,
                    fileName,
                    contentType,
                    isVideoCircle,
                    sensitive,
                    onClosed,
                    closeWindowOnClose: true);
                var window = new Window(player)
                {
                    Title = string.IsNullOrWhiteSpace(fileName) ? "Медиа" : fileName,
                    Width = 1100,
                    Height = 760,
                    MinimumWidth = 640,
                    MinimumHeight = 420,
                    FlowDirection = LocalizationService.CurrentFlow,
                };
                window.Destroying += (_, _) => player.HandleHostClosed();
                app.OpenWindow(window);
                return;
            }
            catch
            {
                // Если отдельное окно создать не удалось — открываем встроенной страницей.
            }
        }
#endif

        await hostPage.Navigation.PushModalAsync(
            new NavigationPage(new MediaPlayerPage(
                filePath,
                fileName,
                contentType,
                isVideoCircle,
                sensitive,
                onClosed)));
    }
}
