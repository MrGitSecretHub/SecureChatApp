using Microsoft.Maui.Graphics.Platform;
using Microsoft.Maui.Storage;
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
    public static (byte[] Data, string ContentType) CompressImage(
        byte[] data,
        string contentType,
        int maxSide = 2560,
        int jpegQuality = 85)
    {
        if (data.Length < 400 * 1024 ||
            !contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ||
            contentType.Contains("gif", StringComparison.OrdinalIgnoreCase) ||
            contentType.Contains("webp", StringComparison.OrdinalIgnoreCase) ||
            IsGifBytes(data))
        {
            // GIF (в том числе анимированные) и WebP не пережимаем во избежание
            // склеивания кадров и несоответствия байтов заявленному ContentType.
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

            var scale = Math.Min(1.0, (double)maxSide / Math.Max(image.Width, image.Height));
            var targetW = Math.Max(1, (int)Math.Round(image.Width * scale));
            var targetH = Math.Max(1, (int)Math.Round(image.Height * scale));

            using var resized = image.Resize(targetW, targetH, ResizeMode.Fit);
            using var target = new MemoryStream();

            var keepPng = contentType.Contains("png", StringComparison.OrdinalIgnoreCase);
            resized.Save(
                target,
                keepPng ? ImageFormat.Png : ImageFormat.Jpeg,
                keepPng ? 100 : Math.Clamp(jpegQuality, 40, 95));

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

    private static bool IsGifBytes(byte[] data)
    {
        return data.Length >= 6 &&
               data[0] == (byte)'G' &&
               data[1] == (byte)'I' &&
               data[2] == (byte)'F' &&
               data[3] == (byte)'8' &&
               (data[4] == (byte)'7' || data[4] == (byte)'9') &&
               data[5] == (byte)'a';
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
    /// <summary>Миниатюра (первый кадр) видеофайла для превью в пузыре.</summary>
    public static (byte[] Data, int Width, int Height) MakeVideoThumbnailFromFile(
        string filePath, int maxSide = 320)
    {
        try
        {
#if ANDROID
            using var retriever = new Android.Media.MediaMetadataRetriever();
            retriever.SetDataSource(filePath);
            using var frame = retriever.GetFrameAtTime(0);
            if (frame is null || frame.Width <= 0 || frame.Height <= 0)
            {
                return (Array.Empty<byte>(), 0, 0);
            }

            var scale = Math.Min(1.0, (double)maxSide / Math.Max(frame.Width, frame.Height));
            var width = Math.Max(1, (int)Math.Round(frame.Width * scale));
            var height = Math.Max(1, (int)Math.Round(frame.Height * scale));
            using var scaled = Android.Graphics.Bitmap.CreateScaledBitmap(
                frame, width, height, true);
            using var output = new MemoryStream();
            scaled.Compress(
                Android.Graphics.Bitmap.CompressFormat.Jpeg,
                62,
                output);
            var bytes = output.ToArray();
            return bytes.Length > 0
                ? (bytes, width, height)
                : (Array.Empty<byte>(), 0, 0);
#elif WINDOWS
            var file = Windows.Storage.StorageFile
                .GetFileFromPathAsync(filePath)
                .AsTask().GetAwaiter().GetResult();
            var clip = Windows.Media.Editing.MediaClip
                .CreateFromFileAsync(file)
                .AsTask().GetAwaiter().GetResult();
            var composition = new Windows.Media.Editing.MediaComposition();
            composition.Clips.Add(clip);
            using var stream = composition.GetThumbnailAsync(
                    TimeSpan.Zero,
                    maxSide,
                    maxSide,
                    Windows.Media.Editing.VideoFramePrecision.NearestFrame)
                .AsTask().GetAwaiter().GetResult();
            using var net = stream.AsStreamForRead();
            using var bitmap = SKBitmap.Decode(net);
            if (bitmap is null || bitmap.Width <= 0 || bitmap.Height <= 0)
            {
                return (Array.Empty<byte>(), 0, 0);
            }

            var scale = Math.Min(1.0, (double)maxSide / Math.Max(bitmap.Width, bitmap.Height));
            var width = Math.Max(1, (int)Math.Round(bitmap.Width * scale));
            var height = Math.Max(1, (int)Math.Round(bitmap.Height * scale));
            using var resized = bitmap.Resize(new SKImageInfo(width, height), SKFilterQuality.Medium);
            if (resized is null)
            {
                return (Array.Empty<byte>(), 0, 0);
            }

            using var image = SKImage.FromBitmap(resized);
            using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 62);
            using var target = new MemoryStream();
            encoded.SaveTo(target);
            return (target.ToArray(), width, height);
#else
            _ = filePath;
            _ = maxSide;
            return (Array.Empty<byte>(), 0, 0);
#endif
        }
        catch
        {
            return (Array.Empty<byte>(), 0, 0);
        }
    }

    private static (byte[] Data, int Width, int Height) MakeVideoThumbnail(
        byte[] data, int maxSide)
    {
        string? temp = null;
        try
        {
            temp = Path.Combine(
                FileSystem.CacheDirectory,
                $"vthumb_{Guid.NewGuid():N}.mp4");
            File.WriteAllBytes(temp, data);
            return MakeVideoThumbnailFromFile(temp, maxSide);
        }
        catch
        {
            return (Array.Empty<byte>(), 0, 0);
        }
        finally
        {
            if (temp is not null)
            {
                try { File.Delete(temp); } catch { }
            }
        }
    }

    public static (byte[] Data, int Width, int Height) MakeAttachmentThumbnail(
        byte[] data, string contentType, int maxSide = 320)
    {
        if (contentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
        {
            return MakeVideoThumbnail(data, maxSide);
        }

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

    /// <summary>
    /// Перекодирует видео до 720p (или ниже) платформенным кодеком для варианта
    /// «Сжато» перед отправкой. Если перекодировка не удалась или файл не стал
    /// меньше — возвращает исходные байты и ContentType.
    /// </summary>
    public static async Task<(byte[] Data, string ContentType)> CompressVideoAsync(
        byte[] data,
        string contentType,
        int maxHeight = 720)
    {
        if (data.Length < 512 * 1024 ||
            !contentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
        {
            return (data, contentType);
        }

        var id = Guid.NewGuid().ToString("N");
        var sourcePath = Path.Combine(FileSystem.CacheDirectory, $"vq_{id}.mp4");
        var targetPath = Path.Combine(FileSystem.CacheDirectory, $"vq_{id}_out.mp4");
        try
        {
            await File.WriteAllBytesAsync(sourcePath, data);
            var ok = await Task.Run(() => TranscodeVideoFile(sourcePath, targetPath, maxHeight));
            if (!ok)
            {
                return (data, contentType);
            }

            var info = new FileInfo(targetPath);
            if (!info.Exists || info.Length <= 0 || info.Length >= data.Length)
            {
                return (data, contentType);
            }

            var result = await File.ReadAllBytesAsync(targetPath);
            return result.Length > 0 && result.Length < data.Length
                ? (result, "video/mp4")
                : (data, contentType);
        }
        catch
        {
            return (data, contentType);
        }
        finally
        {
            TryDelete(sourcePath);
            TryDelete(targetPath);
        }
    }

    private static bool TranscodeVideoFile(string sourcePath, string destinationPath, int maxHeight)
    {
#if ANDROID
        return TryTranscodeVideoAndroid(sourcePath, destinationPath, maxHeight);
#elif WINDOWS
        return TryTranscodeVideoWindowsAsync(sourcePath, destinationPath, maxHeight)
            .GetAwaiter().GetResult();
#else
        _ = sourcePath;
        _ = destinationPath;
        _ = maxHeight;
        return false;
#endif
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Временный файл удалит система.
        }
    }

#if WINDOWS
    private static async Task<bool> TryTranscodeVideoWindowsAsync(
        string sourcePath, string destinationPath, int maxHeight)
    {
        try
        {
            var source = await Windows.Storage.StorageFile.GetFileFromPathAsync(sourcePath);
            await File.WriteAllBytesAsync(destinationPath, Array.Empty<byte>());
            var target = await Windows.Storage.StorageFile.GetFileFromPathAsync(destinationPath);
            var clip = await Windows.Media.Editing.MediaClip.CreateFromFileAsync(source);
            var composition = new Windows.Media.Editing.MediaComposition();
            composition.Clips.Add(clip);
            var quality = maxHeight <= 480
                ? Windows.Media.MediaProperties.VideoEncodingQuality.Vga
                : maxHeight <= 720
                    ? Windows.Media.MediaProperties.VideoEncodingQuality.HD720p
                    : Windows.Media.MediaProperties.VideoEncodingQuality.HD1080p;
            var profile = Windows.Media.MediaProperties.MediaEncodingProfile.CreateMp4(quality);
            await composition.RenderToFileAsync(
                target,
                Windows.Media.Editing.MediaTrimmingPreference.Fast,
                profile).AsTask();
            return true;
        }
        catch
        {
            return false;
        }
    }
#endif

#if ANDROID
    private static bool TryTranscodeVideoAndroid(
        string sourcePath, string destinationPath, int maxHeight)
    {
        // На Android WebView/MediaCodec-перекодирование недоступно без нативных зависимостей:
        // возвращаем false — отправитель использует оригинал файла.
        _ = sourcePath;
        _ = destinationPath;
        _ = maxHeight;
        return false;
    }
#endif
}
