using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace SecureChat.App.Services;

/// <summary>Вложение, выбранное для отправки, но ещё не отправленное (ждёт подпись).</summary>
public sealed class StagedAttachmentVm : INotifyPropertyChanged
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public required string FileName { get; init; }
    public required string ContentType { get; init; }
    public required byte[] Data { get; init; }
    public string? MessageKind { get; init; }

    /// <summary>Изображение уже отредактировано — не пережимать при отправке.</summary>
    public bool SkipCompression { get; init; }

    /// <summary>Редактировать можно только растровые изображения, не GIF.</summary>
    public bool CanEditImage => ImageEditProcessor.IsEditableImage(ContentType, FileName);

    private ImageSource? _preview;
    public ImageSource? Preview => _preview;
    public bool HasPreview => _preview is not null;
    public bool HasNoPreview => _preview is null;

    public string KindEmoji => ContentType switch
    {
        var c when c.StartsWith("image/", StringComparison.OrdinalIgnoreCase) => "🖼",
        var c when c.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) => "🎵",
        var c when c.StartsWith("video/", StringComparison.OrdinalIgnoreCase) => "🎬",
        _ => "📄"
    };

    public string KindIconSource => ContentType switch
    {
        var c when c.StartsWith("image/", StringComparison.OrdinalIgnoreCase) => "icon_image_light.png",
        var c when c.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) => "icon_music_light.png",
        var c when c.StartsWith("video/", StringComparison.OrdinalIgnoreCase) => "icon_video_light.png",
        _ => "icon_file_light.png"
    };

    public string SizeText => FormatSize(Data.LongLength);

    /// <summary>Готовит лёгкую миниатюру для панели вложений.</summary>
    public async Task PreparePreviewAsync()
    {
        if (Data.Length == 0)
        {
            return;
        }

        try
        {
            var (thumbnail, _, _) = await Task.Run(
                () => MediaCompression.MakeAttachmentThumbnail(Data, ContentType, 96));
            if (thumbnail.Length == 0)
            {
                return;
            }

            _preview = SafeImageSource.FromBytes(thumbnail);
            OnPropertyChanged(nameof(Preview));
            OnPropertyChanged(nameof(HasPreview));
            OnPropertyChanged(nameof(HasNoPreview));
        }
        catch
        {
            // Превью необязательно: останется иконка типа файла.
        }
    }

    internal static string FormatSize(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} Б";
        }

        if (bytes < 1024 * 1024)
        {
            return $"{bytes / 1024.0:0.#} КБ";
        }

        return $"{bytes / (1024.0 * 1024.0):0.#} МБ";
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
