using SecureChat.App.Services;

namespace SecureChat.App.Pages;

/// <summary>Просмотр и редактирование записи локального сейфа.</summary>
public partial class VaultItemPage : ContentPage
{
    private readonly VaultService _vault = AppServices.Get<VaultService>();
    private readonly string _type;
    private readonly string? _itemId;
    private readonly Action? _onBackgroundLock;

    private VaultItem? _item;
    private bool _screenshotProtection;
    private bool _backgroundSubscribed;

    public VaultItemPage(string type, string? itemId = null, Action? onBackgroundLock = null)
    {
        _type = type;
        _itemId = itemId;
        _onBackgroundLock = onBackgroundLock;
        InitializeComponent();
        ConfigureVisibility(type);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (!_screenshotProtection)
        {
            _screenshotProtection = true;
            ScreenshotProtection.Enable();
        }

        if (!_backgroundSubscribed)
        {
            _backgroundSubscribed = true;
            AppLifecycle.EnteredBackground += OnEnteredBackground;
        }

        if (_item is not null)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(_itemId))
        {
            try
            {
                _item = await _vault.GetItemAsync(_itemId);
            }
            catch (Exception ex)
            {
                await DisplayAlert(Loc.T("common_error", "Ошибка"), ex.Message, "OK");
            }

            if (_item is null)
            {
                if (Navigation.NavigationStack.Count > 1)
                {
                    await Navigation.PopAsync();
                }

                return;
            }

            ConfigureVisibility(_item.Type);
            Populate(_item);
            return;
        }

        _item = new VaultItem { Type = _type };
        ConfigureVisibility(_type);
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        if (_screenshotProtection)
        {
            _screenshotProtection = false;
            ScreenshotProtection.Disable();
        }

        if (_backgroundSubscribed)
        {
            _backgroundSubscribed = false;
            AppLifecycle.EnteredBackground -= OnEnteredBackground;
        }

        ClearSensitiveFields();
    }

    private void OnEnteredBackground()
    {
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            _onBackgroundLock?.Invoke();
            ClearSensitiveFields();
            if (Navigation.NavigationStack.Count > 1)
            {
                await Navigation.PopAsync();
            }
        });
    }

    private void ClearSensitiveFields()
    {
        TitleEntry.Text = string.Empty;
        NoteEditor.Text = string.Empty;
        LoginEntry.Text = string.Empty;
        PasswordEntry.Text = string.Empty;
        UrlEntry.Text = string.Empty;
        NotesEditor.Text = string.Empty;
    }

    private void ConfigureVisibility(string type)
    {
        var isFile = type == VaultItemTypes.File;
        var isPassword = type == VaultItemTypes.Password;
        TitleStack.IsVisible = !isFile;
        NoteStack.IsVisible = !isFile && !isPassword;
        PasswordStack.IsVisible = isPassword;
        FileStack.IsVisible = isFile;
        SaveButton.IsVisible = !isFile;
    }

    private void Populate(VaultItem item)
    {
        TitleEntry.Text = item.Title;
        if (item.Type == VaultItemTypes.Password)
        {
            LoginEntry.Text = item.Login;
            PasswordEntry.Text = item.Password;
            UrlEntry.Text = item.Url;
            NotesEditor.Text = item.Text;
            return;
        }

        NoteEditor.Text = item.Text;
        if (item.Type == VaultItemTypes.File)
        {
            FileInfoLabel.Text = $"{item.FileName} · {FormatSize(item.Size)}";
        }
    }

    private async void OnCopyPasswordClicked(object? sender, EventArgs e)
    {
        var password = PasswordEntry.Text ?? string.Empty;
        if (string.IsNullOrEmpty(password))
        {
            return;
        }

        await Clipboard.Default.SetTextAsync(password);
        await DisplayAlert(
            Loc.T("vault_title", "Сейф"),
            Loc.T("rs_146", "Скопировано."),
            "OK");
    }

    private async void OnOpenFileClicked(object? sender, EventArgs e)
    {
        if (_item is null || string.IsNullOrWhiteSpace(_item.FileBase64))
        {
            return;
        }

        try
        {
            var bytes = Convert.FromBase64String(_item.FileBase64);
            var name = string.IsNullOrWhiteSpace(_item.FileName) ? "file.bin" : _item.FileName;
            var safeName = Path.GetFileName(name);
            var directory = Path.Combine(FileSystem.CacheDirectory, "vault");
            Directory.CreateDirectory(directory);
            var extension = Path.GetExtension(safeName);
            if (extension.Length > 10)
            {
                extension = string.Empty;
            }

            var path = Path.Combine(directory, _item.Id + extension);
            await File.WriteAllBytesAsync(path, bytes);
            await Launcher.Default.OpenAsync(new OpenFileRequest(safeName, new ReadOnlyFile(path)));
            _ = DeleteTempFileLaterAsync(path);
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("common_error", "Ошибка"), ex.Message, "OK");
        }
    }

    private static async Task DeleteTempFileLaterAsync(string path)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(5));
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Не критично.
        }
    }

    private async void OnSaveClicked(object? sender, EventArgs e)
    {
        if (_item is null || _item.Type == VaultItemTypes.File)
        {
            return;
        }

        var title = (TitleEntry.Text ?? string.Empty).Trim();
        if (title.Length == 0)
        {
            await DisplayAlert(
                Loc.T("vault_title", "Сейф"),
                Loc.T("vault_fill_title", "Введите название."),
                "OK");
            return;
        }

        try
        {
            _item.Title = title;
            if (_item.Type == VaultItemTypes.Password)
            {
                _item.Login = (LoginEntry.Text ?? string.Empty).Trim();
                _item.Password = PasswordEntry.Text ?? string.Empty;
                _item.Url = (UrlEntry.Text ?? string.Empty).Trim();
                _item.Text = NotesEditor.Text ?? string.Empty;
            }
            else
            {
                _item.Text = NoteEditor.Text ?? string.Empty;
            }

            await _vault.SaveItemAsync(_item);
            if (Navigation.NavigationStack.Count > 1)
            {
                await Navigation.PopAsync();
            }
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("common_error", "Ошибка"), ex.Message, "OK");
        }
    }

    private async void OnDeleteClicked(object? sender, EventArgs e)
    {
        var confirmed = await DisplayAlert(
            Loc.T("vault_title", "Сейф"),
            Loc.T("vault_delete_confirm", "Удалить запись из сейфа?"),
            Loc.T("vault_delete", "Удалить"),
            Loc.T("set_102", "Отмена"));
        if (!confirmed)
        {
            return;
        }

        try
        {
            if (_item is not null && !string.IsNullOrWhiteSpace(_itemId))
            {
                await _vault.DeleteItemAsync(_item.Id);
            }

            if (Navigation.NavigationStack.Count > 1)
            {
                await Navigation.PopAsync();
            }
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("common_error", "Ошибка"), ex.Message, "OK");
        }
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} Б",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} КБ",
        _ => $"{bytes / (1024.0 * 1024.0):0.#} МБ"
    };
}
