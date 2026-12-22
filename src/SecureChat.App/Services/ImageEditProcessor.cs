using SkiaSharp;

namespace SecureChat.App.Services;

/// <summary>Параметры редактирования фото перед отправкой.</summary>
public sealed record ImageEditOptions(
    int RotationQuarterTurns = 0,
    bool FlipHorizontal = false,
    int Brightness = 0,
    int MaxOutputSide = 0,
    int JpegQuality = 80)
{
    public static ImageEditOptions Default { get; } = new();

    internal ImageEditOptions Normalized() => new(
        ((RotationQuarterTurns % 4) + 4) % 4,
        FlipHorizontal,
        Math.Clamp(Brightness, -100, 100),
        MaxOutputSide <= 0 ? 0 : Math.Min(MaxOutputSide, ImageEditProcessor.MaxPreparedSide),
        Math.Clamp(JpegQuality, 1, 100));
}

/// <summary>Готовое отредактированное изображение с согласованными именем и MIME-типом.</summary>
public sealed record ImageEditResult(byte[] Data, string FileName, string ContentType);

/// <summary>
/// Неизменяемый подготовленный источник для редактора: уже декодирован с учётом
/// EXIF-ориентации и ограничен по длинной стороне 2560 px. Освобождается через Dispose.
/// </summary>
public sealed class PreparedImageEdit : IDisposable
{
    internal enum ImageOutputFormat
    {
        Jpeg,
        Png,
        Webp
    }

    internal readonly SKBitmap Bitmap;
    internal readonly object Gate = new();
    internal readonly ImageOutputFormat Format;
    internal readonly string BaseFileName;
    internal bool Disposed;

    public int Width { get; }
    public int Height { get; }
    public string OutputContentType { get; }
    public string FormatName { get; }

    internal PreparedImageEdit(SKBitmap bitmap, ImageOutputFormat format, string fileName)
    {
        Bitmap = bitmap;
        Format = format;
        BaseFileName = fileName;
        Width = bitmap.Width;
        Height = bitmap.Height;
        (OutputContentType, FormatName) = format switch
        {
            ImageOutputFormat.Png => ("image/png", "PNG"),
            ImageOutputFormat.Webp => ("image/webp", "WebP"),
            _ => ("image/jpeg", "JPEG")
        };
    }

    public void Dispose()
    {
        lock (Gate)
        {
            if (Disposed)
            {
                return;
            }

            Disposed = true;
            Bitmap.Dispose();
        }
    }
}

/// <summary>
/// Редактор фото перед отправкой на SkiaSharp: одно декодирование с учётом EXIF,
/// повороты/отражение/яркость, ограничение размера и кодирование в байты.
/// Все методы синхронные и CPU-ёмкие — вызывать только из фонового потока.
/// </summary>
public static class ImageEditProcessor
{
    public const int MaxPreparedSide = 2560;

    private const float PreviewMaxSideDefault = 720f;

    /// <summary>Можно ли редактировать файл по MIME-типу и имени (GIF запрещён).</summary>
    public static bool IsEditableImage(string? contentType, string? fileName)
    {
        if (string.IsNullOrWhiteSpace(contentType) ||
            !contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return !IsGif(contentType, fileName);
    }

    public static bool IsGif(string? contentType, string? fileName)
    {
        if (!string.IsNullOrWhiteSpace(contentType) &&
            contentType.Contains("gif", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(fileName) &&
               fileName.EndsWith(".gif", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Декодирует изображение один раз (сэмплированный декод для больших снимков),
    /// применяет EXIF-ориентацию и масштабирует так, чтобы длинная сторона была не
    /// больше 2560 px. GIF, многокадровые и неоддерживаемые файлы возвращают null.
    /// </summary>
    public static PreparedImageEdit? Prepare(byte[]? data, string? fileName, string? contentType)
    {
        if (data is null || data.Length == 0 || IsGif(contentType, fileName))
        {
            return null;
        }

        SKCodec? codec = null;
        SKBitmap? decoded = null;
        SKBitmap? prepared = null;
        MemoryStream? stream = null;
        try
        {
            stream = new MemoryStream(data, writable: false);
            codec = SKCodec.Create(stream);
            if (codec is null || codec.Info.Width <= 0 || codec.Info.Height <= 0)
            {
                return null;
            }

            if (codec.FrameCount > 1)
            {
                return null;
            }

            var encodedFormat = codec.EncodedFormat;
            if (encodedFormat == SKEncodedImageFormat.Gif)
            {
                return null;
            }

            var outputFormat = encodedFormat switch
            {
                SKEncodedImageFormat.Png => PreparedImageEdit.ImageOutputFormat.Png,
                SKEncodedImageFormat.Webp => PreparedImageEdit.ImageOutputFormat.Webp,
                _ => PreparedImageEdit.ImageOutputFormat.Jpeg
            };

            var originalWidth = codec.Info.Width;
            var originalHeight = codec.Info.Height;
            var originalLongSide = Math.Max(originalWidth, originalHeight);
            var desiredScale = originalLongSide > MaxPreparedSide
                ? (float)MaxPreparedSide / originalLongSide
                : 1f;

            SKSizeI scaled;
            try
            {
                scaled = codec.GetScaledDimensions(desiredScale);
            }
            catch
            {
                scaled = new SKSizeI(originalWidth, originalHeight);
            }

            var decodeWidth = scaled.Width > 0 ? Math.Min(scaled.Width, originalWidth) : originalWidth;
            var decodeHeight = scaled.Height > 0 ? Math.Min(scaled.Height, originalHeight) : originalHeight;
            if (decodeWidth <= 0 || decodeHeight <= 0)
            {
                return null;
            }

            var decodeInfo = new SKImageInfo(
                decodeWidth,
                decodeHeight,
                SKColorType.Rgba8888,
                SKAlphaType.Premul);
            decoded = new SKBitmap(decodeInfo);
            var status = codec.GetPixels(decodeInfo, decoded.GetPixels());
            if (status is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
            {
                return null;
            }

            var origin = codec.EncodedOrigin;
            var swapDimensions = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
                or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
            var orientedWidth = swapDimensions ? decodeHeight : decodeWidth;
            var orientedHeight = swapDimensions ? decodeWidth : decodeHeight;
            var orientedLongSide = Math.Max(orientedWidth, orientedHeight);
            var finalScale = orientedLongSide > MaxPreparedSide
                ? (double)MaxPreparedSide / orientedLongSide
                : 1.0;
            var targetWidth = Math.Max(1, (int)Math.Round(orientedWidth * finalScale));
            var targetHeight = Math.Max(1, (int)Math.Round(orientedHeight * finalScale));

            var targetInfo = new SKImageInfo(
                targetWidth,
                targetHeight,
                SKColorType.Rgba8888,
                SKAlphaType.Premul);
            prepared = new SKBitmap(targetInfo);
            using (var canvas = new SKCanvas(prepared))
            {
                canvas.Clear(SKColors.Transparent);
                canvas.Scale((float)finalScale);
                if (origin != SKEncodedOrigin.TopLeft)
                {
                    var matrix = BuildOriginMatrix(origin, decodeWidth, decodeHeight);
                    canvas.Concat(ref matrix);
                }

                using var paint = new SKPaint
                {
                    FilterQuality = SKFilterQuality.High,
                    IsAntialias = true
                };
                canvas.DrawBitmap(decoded, 0, 0, paint);
            }

            var result = new PreparedImageEdit(prepared, outputFormat, fileName ?? string.Empty);
            prepared = null;
            return result;
        }
        catch
        {
            return null;
        }
        finally
        {
            prepared?.Dispose();
            decoded?.Dispose();
            codec?.Dispose();
            stream?.Dispose();
        }
    }

    /// <summary>Рендерит финальное изображение в байты и возвращает согласованные имя и MIME-тип.</summary>
    public static ImageEditResult? Render(PreparedImageEdit? source, ImageEditOptions? options)
    {
        if (source is null || options is null)
        {
            return null;
        }

        var normalized = options.Normalized();
        var bytes = RenderCore(source, normalized, normalized.MaxOutputSide);
        if (bytes is null || bytes.Length == 0)
        {
            return null;
        }

        return new ImageEditResult(
            bytes,
            BuildOutputFileName(source.BaseFileName, source.Format),
            source.OutputContentType);
    }

    /// <summary>Рендерит уменьшенное превью для редактора (не более previewMaxSide по длинной стороне).</summary>
    public static byte[]? RenderPreview(
        PreparedImageEdit? source,
        ImageEditOptions? options,
        int previewMaxSide = (int)PreviewMaxSideDefault)
    {
        if (source is null || options is null || previewMaxSide <= 0)
        {
            return null;
        }

        return RenderCore(source, options.Normalized(), previewMaxSide);
    }

    private static byte[]? RenderCore(
        PreparedImageEdit source,
        ImageEditOptions options,
        int maxSideLimit)
    {
        try
        {
            lock (source.Gate)
            {
                if (source.Disposed)
                {
                    return null;
                }

                var bitmap = source.Bitmap;
                var sourceWidth = bitmap.Width;
                var sourceHeight = bitmap.Height;
                if (sourceWidth <= 0 || sourceHeight <= 0)
                {
                    return null;
                }

                var quarterTurns = options.RotationQuarterTurns;
                var oddTurn = (quarterTurns & 1) == 1;
                var rotatedWidth = oddTurn ? sourceHeight : sourceWidth;
                var rotatedHeight = oddTurn ? sourceWidth : sourceHeight;

                var scale = maxSideLimit > 0
                    ? Math.Min(1.0, maxSideLimit / (double)Math.Max(rotatedWidth, rotatedHeight))
                    : 1.0;
                var outputWidth = Math.Max(1, (int)Math.Round(rotatedWidth * scale));
                var outputHeight = Math.Max(1, (int)Math.Round(rotatedHeight * scale));

                var info = new SKImageInfo(
                    outputWidth,
                    outputHeight,
                    SKColorType.Rgba8888,
                    SKAlphaType.Premul);
                using var output = new SKBitmap(info);
                using (var canvas = new SKCanvas(output))
                {
                    if (source.Format == PreparedImageEdit.ImageOutputFormat.Jpeg)
                    {
                        canvas.Clear(SKColors.White);
                    }
                    else
                    {
                        canvas.Clear(SKColors.Transparent);
                    }

                    canvas.Translate(outputWidth / 2f, outputHeight / 2f);
                    canvas.Scale((float)scale);
                    if (options.FlipHorizontal)
                    {
                        canvas.Scale(-1f, 1f);
                    }

                    canvas.RotateDegrees(90f * quarterTurns);
                    canvas.Translate(-sourceWidth / 2f, -sourceHeight / 2f);

                    using var paint = new SKPaint
                    {
                        IsAntialias = true,
                        FilterQuality = SKFilterQuality.High
                    };
                    SKColorFilter? filter = null;
                    try
                    {
                        if (options.Brightness != 0)
                        {
                            // Translation column SkiaSharp expects in 0..1 space.
                            var offset = options.Brightness / 100f;
                            filter = SKColorFilter.CreateColorMatrix(new[]
                            {
                                1f, 0f, 0f, 0f, offset,
                                0f, 1f, 0f, 0f, offset,
                                0f, 0f, 1f, 0f, offset,
                                0f, 0f, 0f, 1f, 0f
                            });
                            paint.ColorFilter = filter;
                        }

                        canvas.DrawBitmap(bitmap, 0, 0, paint);
                    }
                    finally
                    {
                        paint.ColorFilter = null;
                        filter?.Dispose();
                    }
                }

                using var image = SKImage.FromBitmap(output);
                var encodeFormat = source.Format switch
                {
                    PreparedImageEdit.ImageOutputFormat.Png => SKEncodedImageFormat.Png,
                    PreparedImageEdit.ImageOutputFormat.Webp => SKEncodedImageFormat.Webp,
                    _ => SKEncodedImageFormat.Jpeg
                };
                var quality = source.Format == PreparedImageEdit.ImageOutputFormat.Png
                    ? 100
                    : options.JpegQuality;
                using var encoded = image.Encode(encodeFormat, quality);
                if (encoded is null || encoded.Size == 0)
                {
                    return null;
                }

                var bytes = encoded.ToArray();
                return bytes.Length > 0 ? bytes : null;
            }
        }
        catch
        {
            return null;
        }
    }

    private static string BuildOutputFileName(string? fileName, PreparedImageEdit.ImageOutputFormat format)
    {
        var name = Path.GetFileName(fileName ?? string.Empty);
        var stem = Path.GetFileNameWithoutExtension(name);
        if (string.IsNullOrWhiteSpace(stem))
        {
            stem = "image";
        }

        var extension = format switch
        {
            PreparedImageEdit.ImageOutputFormat.Png => ".png",
            PreparedImageEdit.ImageOutputFormat.Webp => ".webp",
            _ => ".jpg"
        };
        return stem + extension;
    }

    private static SKMatrix BuildOriginMatrix(SKEncodedOrigin origin, int width, int height)
    {
        // Матрица повторяет логику AvatarCropProcessor: переводит сырые пиксели
        // в ориентированные с учётом EXIF-тега.
        return origin switch
        {
            SKEncodedOrigin.TopRight => Matrix(-1, 0, width, 0, 1, 0),
            SKEncodedOrigin.BottomRight => Matrix(-1, 0, width, 0, -1, height),
            SKEncodedOrigin.BottomLeft => Matrix(1, 0, 0, 0, -1, height),
            SKEncodedOrigin.LeftTop => Matrix(0, 1, 0, 1, 0, 0),
            SKEncodedOrigin.RightTop => Matrix(0, -1, height, 1, 0, 0),
            SKEncodedOrigin.RightBottom => Matrix(0, -1, height, -1, 0, width),
            SKEncodedOrigin.LeftBottom => Matrix(0, 1, 0, -1, 0, width),
            _ => SKMatrix.Identity
        };
    }

    private static SKMatrix Matrix(
        float scaleX, float skewX, float transX,
        float skewY, float scaleY, float transY) => new()
    {
        ScaleX = scaleX,
        SkewX = skewX,
        TransX = transX,
        SkewY = skewY,
        ScaleY = scaleY,
        TransY = transY,
        Persp2 = 1
    };
}
