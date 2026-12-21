using SkiaSharp;

namespace SecureChat.App.Services;

/// <summary>Подготовленное изображение для выбора фрагмента аватара.</summary>
public sealed record PreparedAvatarCrop(byte[] JpegBytes, int Width, int Height);

/// <summary>
/// Подготовка и обрезка аватара: учитывает EXIF-ориентацию, ограничивает
/// рабочую копию 2048 px и сохраняет выбранный квадратный фрагмент в 512×512 JPEG.
/// В профиль и историю попадает именно выбранный фрагмент, а не полный снимок.
/// </summary>
public static class AvatarCropProcessor
{
    public const int OutputSize = 512;
    private const int MaxPreparedSide = 2048;
    private const int MaxOutputBytes = 360_000;

    private static readonly int[] JpegQualities = { 88, 82, 76, 70, 64 };

    public static PreparedAvatarCrop? Prepare(byte[] input)
    {
        if (input is null || input.Length == 0)
        {
            return null;
        }

        SKBitmap? oriented = null;
        SKBitmap? normalized = null;
        try
        {
            oriented = DecodeOriented(input);
            if (oriented is null || oriented.Width <= 0 || oriented.Height <= 0)
            {
                return null;
            }

            var scale = Math.Min(1.0, (double)MaxPreparedSide / Math.Max(oriented.Width, oriented.Height));
            var width = Math.Max(1, (int)Math.Round(oriented.Width * scale));
            var height = Math.Max(1, (int)Math.Round(oriented.Height * scale));
            var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
            normalized = new SKBitmap(info);
            using (var canvas = new SKCanvas(normalized))
            {
                canvas.Clear(SKColors.White);
                using var paint = new SKPaint { FilterQuality = SKFilterQuality.High };
                canvas.DrawBitmap(
                    oriented,
                    new SKRect(0, 0, oriented.Width, oriented.Height),
                    new SKRect(0, 0, width, height),
                    paint);
            }

            using var image = SKImage.FromBitmap(normalized);
            using var data = image.Encode(SKEncodedImageFormat.Jpeg, 92);
            if (data is null)
            {
                return null;
            }

            return new PreparedAvatarCrop(data.ToArray(), width, height);
        }
        catch
        {
            return null;
        }
        finally
        {
            normalized?.Dispose();
            oriented?.Dispose();
        }
    }

    public static byte[]? Crop(byte[] normalizedJpeg, double x, double y, double side)
    {
        if (normalizedJpeg is null || normalizedJpeg.Length == 0 || side <= 0)
        {
            return null;
        }

        try
        {
            using var source = SKBitmap.Decode(normalizedJpeg);
            if (source is null || source.Width <= 0 || source.Height <= 0)
            {
                return null;
            }

            var maxSide = Math.Min(source.Width, source.Height);
            side = Math.Clamp(side, 1, maxSide);
            x = Math.Clamp(x, 0, source.Width - side);
            y = Math.Clamp(y, 0, source.Height - side);

            var info = new SKImageInfo(OutputSize, OutputSize, SKColorType.Rgba8888, SKAlphaType.Premul);
            using var output = new SKBitmap(info);
            using (var canvas = new SKCanvas(output))
            {
                canvas.Clear(SKColors.White);
                using var paint = new SKPaint
                {
                    FilterQuality = SKFilterQuality.High,
                    IsAntialias = true
                };
                canvas.DrawBitmap(
                    source,
                    new SKRect((float)x, (float)y, (float)(x + side), (float)(y + side)),
                    new SKRect(0, 0, OutputSize, OutputSize),
                    paint);
            }

            using var image = SKImage.FromBitmap(output);
            byte[]? result = null;
            foreach (var quality in JpegQualities)
            {
                using var data = image.Encode(SKEncodedImageFormat.Jpeg, quality);
                if (data is null)
                {
                    continue;
                }

                result = data.ToArray();
                if (result.Length <= MaxOutputBytes)
                {
                    return result;
                }
            }

            return result;
        }
        catch
        {
            return null;
        }
    }

    private static SKBitmap? DecodeOriented(byte[] data)
    {
        using var stream = new MemoryStream(data, writable: false);
        using var codec = SKCodec.Create(stream);
        if (codec is null || codec.Info.Width <= 0 || codec.Info.Height <= 0)
        {
            return null;
        }

        var info = new SKImageInfo(
            codec.Info.Width,
            codec.Info.Height,
            SKColorType.Rgba8888,
            SKAlphaType.Premul);
        var decoded = new SKBitmap(info);
        var status = codec.GetPixels(info, decoded.GetPixels());
        if (status is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
        {
            decoded.Dispose();
            return null;
        }

        var origin = codec.EncodedOrigin;
        if (origin == SKEncodedOrigin.TopLeft)
        {
            return decoded;
        }

        var transformed = ApplyOrigin(decoded, origin);
        decoded.Dispose();
        return transformed;
    }

    private static SKBitmap? ApplyOrigin(SKBitmap source, SKEncodedOrigin origin)
    {
        var width = source.Width;
        var height = source.Height;
        var swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
            or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var targetWidth = swap ? height : width;
        var targetHeight = swap ? width : height;

        SKMatrix matrix;
        switch (origin)
        {
            case SKEncodedOrigin.TopRight:
                matrix = Matrix(-1, 0, width, 0, 1, 0);
                break;
            case SKEncodedOrigin.BottomRight:
                matrix = Matrix(-1, 0, width, 0, -1, height);
                break;
            case SKEncodedOrigin.BottomLeft:
                matrix = Matrix(1, 0, 0, 0, -1, height);
                break;
            case SKEncodedOrigin.LeftTop:
                matrix = Matrix(0, 1, 0, 1, 0, 0);
                break;
            case SKEncodedOrigin.RightTop:
                matrix = Matrix(0, -1, height, 1, 0, 0);
                break;
            case SKEncodedOrigin.RightBottom:
                matrix = Matrix(0, -1, height, -1, 0, width);
                break;
            case SKEncodedOrigin.LeftBottom:
                matrix = Matrix(0, 1, 0, -1, 0, width);
                break;
            default:
                matrix = SKMatrix.Identity;
                break;
        }

        var targetInfo = new SKImageInfo(
            targetWidth,
            targetHeight,
            SKColorType.Rgba8888,
            SKAlphaType.Premul);
        var target = new SKBitmap(targetInfo);
        using (var canvas = new SKCanvas(target))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Concat(ref matrix);
            canvas.DrawBitmap(source, 0, 0);
        }

        return target;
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
