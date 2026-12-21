using Android.Content;
using Android.Provider;

namespace SecureChat.App.Services;

public sealed partial class ImageClipboardService
{
    private partial async Task CopyCoreAsync(byte[] bytes, string contentType)
    {
        var context = Android.App.Application.Context;
        var cacheRoot = context.CacheDir?.AbsolutePath
            ?? throw new InvalidOperationException("Кэш приложения недоступен.");
        var directory = Path.Combine(cacheRoot, "clipboard");
        Directory.CreateDirectory(directory);

        var extension = contentType.ToLowerInvariant() switch
        {
            "image/png" => "png",
            "image/webp" => "webp",
            "image/gif" => "gif",
            _ => "jpg"
        };
        var fileName = $"avatar-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}.{extension}";
        var path = Path.Combine(directory, fileName);
        await File.WriteAllBytesAsync(path, bytes);

        var javaFile = new Java.IO.File(path);
        var uri = AndroidX.Core.Content.FileProvider.GetUriForFile(
            context,
            $"{context.PackageName}.fileprovider",
            javaFile);
        var resolver = context.ContentResolver
            ?? throw new InvalidOperationException("ContentResolver недоступен.");
        var clip = ClipData.NewUri(resolver, "SecureChat avatar", uri);
        var clipboard = (ClipboardManager?)context.GetSystemService(Context.ClipboardService)
            ?? throw new InvalidOperationException("Буфер обмена недоступен.");
        clipboard.PrimaryClip = clip;

        try
        {
            foreach (var old in Directory.EnumerateFiles(directory))
            {
                if (!string.Equals(Path.GetFileName(old), fileName, StringComparison.Ordinal))
                {
                    File.Delete(old);
                }
            }
        }
        catch
        {
            // Старые временные файлы не критичны для работы буфера обмена.
        }
    }
}
