namespace SecureChat.App.Services;

public sealed partial class MediaSaveService
{
    /// <summary>Диалог «Сохранить как...» Windows с выбором папки и имени файла.</summary>
    private partial async Task<string?> SaveAsCoreAsync(string fileName, string contentType, byte[] bytes)
    {
        var mauiWindow = Microsoft.Maui.Controls.Application.Current?.Windows.FirstOrDefault();
        var nativeWindow = mauiWindow?.Handler?.PlatformView as Microsoft.UI.Xaml.Window;
        if (nativeWindow is null)
        {
            return await SaveCoreAsync(fileName, contentType, bytes);
        }

        var extension = Path.GetExtension(fileName);
        if (string.IsNullOrWhiteSpace(extension))
        {
            extension = ".jpg";
        }

        var picker = new Windows.Storage.Pickers.FileSavePicker
        {
            SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.PicturesLibrary,
            SuggestedFileName = Path.GetFileNameWithoutExtension(fileName)
        };
        picker.FileTypeChoices.Add(Loc.T("rs_055", "Изображение"), new List<string> { extension });
        WinRT.Interop.InitializeWithWindow.Initialize(
            picker,
            WinRT.Interop.WindowNative.GetWindowHandle(nativeWindow));

        var file = await picker.PickSaveFileAsync();
        if (file is null)
        {
            return null;
        }

        await Windows.Storage.FileIO.WriteBytesAsync(file, bytes);
        return file.Path;
    }

    private partial async Task<string?> SaveCoreAsync(string fileName, string contentType, byte[] bytes)
    {
        var folder = SelectFolder(contentType);
        Directory.CreateDirectory(folder);

        var target = Path.Combine(folder, SanitizeFileName(fileName));
        await File.WriteAllBytesAsync(target, bytes);
        return target;
    }

    /// <summary>Куда складывать файл: фото — в «Pictures», видео — в «Videos».</summary>
    private static string SelectFolder(string contentType)
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        if (string.IsNullOrWhiteSpace(root))
        {
            root = FileSystem.AppDataDirectory;
        }

        if (contentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
        {
            var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            if (!string.IsNullOrWhiteSpace(videos))
            {
                return Path.Combine(videos, "SecureChat");
            }
        }

        if (contentType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
        {
            var music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
            if (!string.IsNullOrWhiteSpace(music))
            {
                return Path.Combine(music, "SecureChat");
            }
        }

        return Path.Combine(root, "SecureChat");
    }

    /// <summary>Имя файла без недопустимых символов.</summary>
    private static string SanitizeFileName(string fileName)
    {
        var name = string.IsNullOrWhiteSpace(fileName) ? "file" : fileName;
        foreach (var invalid in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(invalid, '_');
        }

        return name;
    }
}
