using Microsoft.Maui.Graphics.Platform;
using SkiaSharp;

namespace SecureChat.App.Services;

/// <summary>Подготовка изображений перед отправкой в чат.</summary>
public static class MediaCompression
{
    /// <summary>
    /// Масштабирует фото до 2560 px по длинной стороне и пережимает:
    /// камера отдаёт многомегабайтные снимки, в чат уходят разумные размеры.
    /// Если пережать не удалось или результат больше оригинала — возвращается
    /// исходный файл.
    /// </summary>
    public static (byte[] Data, string ContentType) CompressImage(byte[] data, string contentType)
    {
        if (data.Length < 400 * 1024 ||
            !contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            return (data, contentType);
        }

        try
        {
            using var source = new MemoryStream(data);
            var image = PlatformImage.FromStream(source);
            if (image is null)
            {
                return (data, contentType);
            }

            const int maxSide = 2560;
            var scale = Math.Min(1.0, (double)maxSide / Math.Max(image.Width, image.Height));
            var targetW = Math.Max(1, (int)Math.Round(image.Width * scale));
            var targetH = Math.Max(1, (int)Math.Round(image.Height * scale));

            using var resized = image.Resize(targetW, targetH, ResizeMode.Fit);
            using var target = new MemoryStream();

            var keepPng = contentType.Contains("png", StringComparison.OrdinalIgnoreCase) ||
                          contentType.Contains("webp", StringComparison.OrdinalIgnoreCase);
            resized.Save(target, keepPng ? ImageFormat.Png : ImageFormat.Jpeg, keepPng ? 100 : 85);

            var result = target.ToArray();
            if (result.Length == 0 || result.Length >= data.Length)
            {
                return (data, contentType);
            }

            return (result, keepPng ? contentType : "image/jpeg");
        }
        catch
        {
            // Не удалось пережать (формат без кодека) — отправляем оригинал.
            return (data, contentType);
        }
    }

    /// <summary>
    /// Статичный кадр анимированного GIF для ленты. Полный GIF на несколько
    /// мегабайт при повторном открытии чата декодируется CollectionView и
    /// роняет приложение на телефоне — показываем лёгкий JPEG-превью.
    /// Возвращает null, если кадр не удалось извлечь.
    /// </summary>
    public static byte[]? MakeStaticPreview(byte[] data, string contentType, int maxSide = 480)
    {
        if (!contentType.Contains("gif", StringComparison.OrdinalIgnoreCase))
        {
            return MakeThumbnail(data, contentType, maxSide);
        }

        try
        {
            // SKBitmap.Decode берёт первый кадр анимированного GIF.
            using var decoded = SKBitmap.Decode(data);
            if (decoded is null) return null;

            var scale = Math.Min(1.0, (double)maxSide / Math.Max(decoded.Width, decoded.Height));
            var width = Math.Max(1, (int)Math.Round(decoded.Width * scale));
            var height = Math.Max(1, (int)Math.Round(decoded.Height * scale));
            using var resized = decoded.Resize(new SKImageInfo(width, height), SKFilterQuality.Low);
            if (resized is null) return null;

            using var image = SKImage.FromBitmap(resized);
            using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 70);
            using var target = new MemoryStream();
            encoded.SaveTo(target);
            var preview = target.ToArray();
            return preview.Length > 0 && preview.Length < data.Length ? preview : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Небольшая копия для предпросмотра в ленте: full-size картинка после
    /// закрытия просмотрщика заставляла CollectionView заново декодировать
    /// многомегабайтный файл, и окно могло зависнуть.
    /// </summary>
    /// <summary>Миниатюра фиксированного размера для вложения внутри E2E-конверта.</summary>
    public static (byte[] Data, int Width, int Height) MakeAttachmentThumbnail(
        byte[] data, string contentType, int maxSide = 320)
    {
        if (!contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ||
            contentType.Contains("gif", StringComparison.OrdinalIgnoreCase))
        {
            return (Array.Empty<byte>(), 0, 0);
        }

        try
        {
            using var bitmap = SKBitmap.Decode(data);
            if (bitmap is null) return (Array.Empty<byte>(), 0, 0);

            var scale = Math.Min(1.0, (double)maxSide / Math.Max(bitmap.Width, bitmap.Height));
            var w = Math.Max(1, (int)Math.Round(bitmap.Width * scale));
            var h = Math.Max(1, (int)Math.Round(bitmap.Height * scale));
            using var resized = bitmap.Resize(new SKImageInfo(w, h), SKFilterQuality.Medium);
            if (resized is null) return (Array.Empty<byte>(), bitmap.Width, bitmap.Height);
            using var image = SKImage.FromBitmap(resized);
            using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 62);
            using var target = new MemoryStream();
            encoded.SaveTo(target);
            return (target.ToArray(), w, h);
        }
        catch
        {
            return (Array.Empty<byte>(), 0, 0);
        }
    }

    public static byte[] MakeThumbnail(byte[] data, string contentType, int maxSide = 640)
    {
        if (data.Length < 200 * 1024 ||
            !contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ||
            contentType.Contains("gif", StringComparison.OrdinalIgnoreCase))
        {
            return data;
        }

        try
        {
            using var bitmap = SKBitmap.Decode(data);
            if (bitmap is null) return data;

            var scale = Math.Min(1.0, (double)maxSide / Math.Max(bitmap.Width, bitmap.Height));
            if (scale >= 1.0) return data;
            var w = Math.Max(1, (int)Math.Round(bitmap.Width * scale));
            var h = Math.Max(1, (int)Math.Round(bitmap.Height * scale));
            using var resized = bitmap.Resize(new SKImageInfo(w, h), SKFilterQuality.Medium);
            if (resized is null) return data;
            using var image = SKImage.FromBitmap(resized);
            using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 72);
            using var target = new MemoryStream();
            encoded.SaveTo(target);
            var result = target.ToArray();
            return result.Length > 0 && result.Length < data.Length ? result : data;
        }
        catch
        {
            return data;
        }
    }
}
