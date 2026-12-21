namespace SecureChat.App.Services;

/// <summary>
/// Копирование изображения в системный буфер обмена (Windows/Android).
/// </summary>
public sealed partial class ImageClipboardService
{
    /// <summary>
    /// Копирует изображение в буфер обмена. Возвращает null при успехе
    /// или текст ошибки для показа пользователю.
    /// </summary>
    public async Task<string?> CopyAsync(byte[] bytes, string contentType)
    {
        if (bytes is not { Length: > 0 })
        {
            return Loc.T("common_error", "Ошибка");
        }

        try
        {
            await MainThread.InvokeOnMainThreadAsync(
                async () => await CopyCoreAsync(bytes, contentType));
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    private partial Task CopyCoreAsync(byte[] bytes, string contentType);
}
