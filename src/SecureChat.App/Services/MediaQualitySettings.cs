namespace SecureChat.App.Services;

/// <summary>Качество сжатия медиа перед отправкой.</summary>
public enum MediaUploadQuality
{
    Original = 0,
    High = 1,
    Medium = 2,
    Low = 3
}

/// <summary>Параметры и сохранённый выбор качества медиа для чатов и шаринга.</summary>
public static class MediaQualitySettings
{
    private const string PreferenceKey = "media.uploadQuality";

    public static MediaUploadQuality Current
    {
        get
        {
            try
            {
                var raw = Preferences.Get(PreferenceKey, nameof(MediaUploadQuality.High));
                return Enum.TryParse<MediaUploadQuality>(raw, ignoreCase: true, out var quality)
                    ? quality
                    : MediaUploadQuality.High;
            }
            catch
            {
                return MediaUploadQuality.High;
            }
        }
        set
        {
            try
            {
                Preferences.Set(PreferenceKey, value.ToString());
            }
            catch
            {
                // Настройка не критична для работы чата.
            }
        }
    }

    public static string LabelKey(MediaUploadQuality quality) => quality switch
    {
        MediaUploadQuality.Original => "media_quality_original",
        MediaUploadQuality.Medium => "media_quality_medium",
        MediaUploadQuality.Low => "media_quality_low",
        _ => "media_quality_high"
    };

    public static string FallbackLabel(MediaUploadQuality quality) => quality switch
    {
        MediaUploadQuality.Original => "Оригинал",
        MediaUploadQuality.Medium => "Среднее",
        MediaUploadQuality.Low => "Низкое",
        _ => "Высокое"
    };

    public static string Label(MediaUploadQuality quality) =>
        Loc.T(LabelKey(quality), FallbackLabel(quality));

    public static (int MaxSide, int JpegQuality) ImageParameters(MediaUploadQuality quality) => quality switch
    {
        MediaUploadQuality.High => (2560, 85),
        MediaUploadQuality.Medium => (1600, 70),
        MediaUploadQuality.Low => (1080, 55),
        _ => (0, 100)
    };

    public static int VideoMaxHeight(MediaUploadQuality quality) => quality switch
    {
        MediaUploadQuality.High => 1080,
        MediaUploadQuality.Medium => 720,
        MediaUploadQuality.Low => 480,
        _ => 0
    };
}
