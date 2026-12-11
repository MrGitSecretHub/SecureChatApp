using SecureChat.App.Services;

namespace SecureChat.App.Pages;

public partial class LoginPage : ContentPage
{
    private readonly AccountService _account = AppServices.Get<AccountService>();
    private readonly SessionStore _sessionStore = AppServices.Get<SessionStore>();
    private readonly AppSession _session = AppServices.Get<AppSession>();
    private readonly ChatManager _chatManager = AppServices.Get<ChatManager>();
    private readonly KeyBackupService _keyBackup = AppServices.Get<KeyBackupService>();
    private readonly LocalizationService _localization = AppServices.Get<LocalizationService>();
    private bool _startupChecked;

    public LoginPage()
    {
        InitializeComponent();
        ServerEntry.Text = _session.ServerUrl;
        BuildLanguageButtons();
        RebuildPurposePicker();
    }

    /// <summary>Кнопки языков вверху экрана входа: EN, RU, ES, DE, …</summary>
    private void BuildLanguageButtons()
    {
        LanguageRow.Children.Clear();
        var resources = Application.Current!.Resources;
        var accent = (Color)resources["Accent"];
        var accentText = (Color)resources["AccentText"];
        var surface = (Color)resources["SurfaceAlt"];
        var muted = (Color)resources["TextMuted"];

        foreach (var (code, _) in LocalizationService.Languages)
        {
            var active = string.Equals(code, _localization.Language, StringComparison.OrdinalIgnoreCase);
            var button = new Button
            {
                Text = code.ToUpperInvariant(),
                CommandParameter = code,
                FontSize = 11,
                HeightRequest = 28,
                Padding = new Thickness(9, 2),
                CornerRadius = 14,
                BackgroundColor = active ? accent : surface,
                TextColor = active ? accentText : muted
            };
            button.Clicked += OnLanguageClicked;
            LanguageRow.Children.Add(button);
        }
    }

    private async void OnLanguageClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { CommandParameter: string code }) return;
        await _localization.SetLanguageAsync(code);
        BuildLanguageButtons();
        RebuildPurposePicker();
    }

    private void RebuildPurposePicker()
    {
        var selected = CodePurposePicker.SelectedIndex;
        CodePurposePicker.Items.Clear();
        CodePurposePicker.Items.Add(Loc.T("login_purpose_login", "Sign in"));
        CodePurposePicker.Items.Add(Loc.T("login_purpose_register", "Registration"));
        CodePurposePicker.Items.Add(Loc.T("login_purpose_reset", "Password reset"));
        CodePurposePicker.SelectedIndex = selected < 0 ? 0 : selected;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        // Язык мог быть восстановлен из хранилища уже после создания страницы.
        await _localization.RestoreAsync();
        BuildLanguageButtons();
        RebuildPurposePicker();

        if (_startupChecked)
        {
            return;
        }

        _startupChecked = true;
        try
        {
            await PrivacyStore.LoadAsync(AppServices.Get<AppSession>(), AppServices.Get<SecretStore>());

            // Канал уведомлений мог быть создан до загрузки настроек — обновляем
            // его звук под выбранный рингтон.
            AppServices.Get<NotificationService>().Initialize();

            var saved = await _sessionStore.LoadSessionAsync();
            if (saved is not null)
            {
                ServerEntry.Text = saved.ServerUrl;
                UsernameEntry.Text = saved.Username;
            }

            SetBusy(true, Loc.T("login_007", "Проверка сохранённой сессии…"));
            if (await _account.TryRestoreAsync())
            {
                await _chatManager.StartAsync();
                if (await PrivacyStore.HasPasscodeAsync(AppServices.Get<SecretStore>()))
                {
                    App.SetRoot(new LockPage());
                    return;
                }

                App.SetRoot(App.CreateMainPage());
                return;
            }

            StatusLabel.IsVisible = false;
        }
        catch (Exception ex)
        {
            ShowStatus(string.Format(Loc.T("login_fmt_001"), ex.Message));
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnImportKeysClicked(object sender, EventArgs e)
    {
        var payload = BackupKeyEntry.Text?.Trim();
        var password = BackupKeyPasswordEntry.Text ?? string.Empty;
        var username = UsernameEntry.Text?.Trim();
        if (string.IsNullOrWhiteSpace(payload) || string.IsNullOrWhiteSpace(password) || string.IsNullOrWhiteSpace(username))
        {
            ShowStatus(Loc.T("s_login_restore_fields", "Введите логин, бэкап и пароль к бэкапу."));
            return;
        }
        try
        {
            await _keyBackup.ImportAsync(payload, password, username);
            BackupKeyEntry.Text = string.Empty;
            BackupKeyPasswordEntry.Text = string.Empty;
            ShowStatus(Loc.T("s_login_restore_ok", "Ключи восстановлены. Теперь можно войти."));
            StatusLabel.TextColor = Colors.LightGreen;
        }
        catch (Exception ex)
        {
            ShowStatus(string.Format(Loc.T("s_login_restore_error", "Не удалось восстановить ключи: {0}"), ex.Message));
        }
    }

    private async void OnSendCodeClicked(object sender, EventArgs e)
    {
        var server = ServerEntry.Text?.Trim() ?? string.Empty;
        var email = EmailEntry.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(server) || string.IsNullOrWhiteSpace(email))
        {
            ShowStatus(Loc.T("set_017", "Введите сервер и e-mail."));
            return;
        }
        var purpose = CodePurposePicker.SelectedIndex switch
        {
            1 => "register",
            2 => "reset",
            _ => "login"
        };
        try
        {
            SetBusy(true, Loc.T("login_002", "Отправка кода…"));
            await _account.RequestEmailCodeAsync(server, email, purpose);
            ShowStatus(Loc.T("login_code_sent", "Код отправлен"), isError: false);
        }
        catch (Exception ex)
        {
            ShowStatus(ex.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnResetClicked(object sender, EventArgs e)
    {
        var server = ServerEntry.Text?.Trim() ?? string.Empty;
        var email = EmailEntry.Text?.Trim() ?? string.Empty;
        var code = CodeEntry.Text?.Trim() ?? string.Empty;
        var password = PasswordEntry.Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(server) || string.IsNullOrWhiteSpace(email) ||
            string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(password))
        {
            ShowStatus("Введите сервер, e-mail, код и новый пароль.");
            return;
        }
        try
        {
            SetBusy(true, "Сброс пароля…");
            await _account.ResetPasswordAsync(server, email, code, password);
            ShowStatus("Пароль сброшен. Войдите с новым паролем.", isError: false);
        }
        catch (Exception ex)
        {
            ShowStatus(ex.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnLoginClicked(object sender, EventArgs e)
    {
        StatusLabel.IsVisible = false;
        var server = ServerEntry.Text?.Trim() ?? string.Empty;
        var username = UsernameEntry.Text?.Trim() ?? string.Empty;
        var password = PasswordEntry.Text ?? string.Empty;

        try
        {
        var normalizedServer = AppSession.NormalizeServerUrl(server);
        if (!InsecureHttpCheck.IsChecked &&
            normalizedServer.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            ShowStatus(Loc.T("login_insecure_warn",
                "HTTP передаёт пароль и токен открытым текстом. Используйте HTTPS или поставьте галочку «Разрешить HTTP»."));
            return;
        }

            AccountService.Validate(server, username, password);
        }
        catch (ArgumentException ex)
        {
            ShowStatus(ex.Message);
            return;
        }

        SetBusy(true, Loc.T("login_002", "Вход…"));

        try
        {
            var recoveryCode = await _account.LoginAsync(
                server, username, password,
                string.IsNullOrWhiteSpace(CodeEntry.Text) ? null : CodeEntry.Text!.Trim());

            if (!string.IsNullOrWhiteSpace(recoveryCode))
            {
                await PresentRecoveryCodeAsync(username, recoveryCode);
            }

            await LaunchChatsAsync();
        }
        catch (Exception ex)
        {
            ShowStatus(ex.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    /// <summary>Показывает одноразовый резервный код и предлагает скачать TXT.</summary>
    private Task PresentRecoveryCodeAsync(string username, string code) =>
        RecoveryCodeFile.PresentAsync(this, username, code);

    /// <summary>Сброс пароля по резервному коду (без SMTP).</summary>
    private async void OnRecoverByCodeClicked(object sender, EventArgs e)
    {
        var server = ServerEntry.Text?.Trim() ?? string.Empty;
        var username = await DisplayPromptAsync(
            Loc.T("recovery_title", "Резервный код"),
            Loc.T("recovery_username_prompt", "Логин аккаунта"),
            Loc.T("common_ok", "OK"),
            Loc.T("common_cancel", "Отмена"));
        if (string.IsNullOrWhiteSpace(username)) return;

        var code = await PasswordPromptPage.ShowAsync(
            Navigation,
            Loc.T("recovery_title", "Резервный код"),
            Loc.T("recovery_code_prompt", "Введите резервный код из TXT-файла"),
            Loc.T("recovery_next", "Далее"));
        if (string.IsNullOrWhiteSpace(code)) return;

        var password = await PasswordPromptPage.ShowAsync(
            Navigation,
            Loc.T("recovery_title", "Резервный код"),
            Loc.T("recovery_new_password", "Новый пароль (не менее 8 символов)"),
            Loc.T("recovery_next", "Далее"));
        if (string.IsNullOrWhiteSpace(password)) return;

        var confirm = await PasswordPromptPage.ShowAsync(
            Navigation,
            Loc.T("recovery_title", "Резервный код"),
            Loc.T("recovery_repeat_password", "Повторите новый пароль"),
            Loc.T("recovery_apply", "Сбросить пароль"));
        if (string.IsNullOrWhiteSpace(confirm)) return;

        if (!string.Equals(password, confirm, StringComparison.Ordinal))
        {
            ShowStatus(Loc.T("login_005", "Пароли не совпадают."));
            return;
        }

        try
        {
            SetBusy(true, Loc.T("recovery_busy", "Сброс пароля…"));
            var newCode = await _account.RecoverAsync(server, username, code, password);
            SetBusy(false);
            await PresentRecoveryCodeAsync(username, newCode);
            ShowStatus(Loc.T("recovery_done", "Пароль изменён. Войдите с новым паролем."), isError: false);
        }
        catch (Exception ex)
        {
            SetBusy(false);
            ShowStatus(ex.Message);
        }
    }

    private async void OnRegisterClicked(object sender, EventArgs e)
    {
        StatusLabel.IsVisible = false;
        var server = ServerEntry.Text?.Trim() ?? string.Empty;
        var username = UsernameEntry.Text?.Trim() ?? string.Empty;
        var password = PasswordEntry.Text ?? string.Empty;
        var confirm = ConfirmEntry.Text ?? string.Empty;

        try
        {
        var normalizedServer = AppSession.NormalizeServerUrl(server);
        if (!InsecureHttpCheck.IsChecked &&
            normalizedServer.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            ShowStatus(Loc.T("login_insecure_warn",
                "HTTP передаёт пароль и токен открытым текстом. Используйте HTTPS или поставьте галочку «Разрешить HTTP»."));
            return;
        }

            AccountService.Validate(server, username, password);
            if (!string.Equals(password, confirm, StringComparison.Ordinal))
            {
                throw new ArgumentException(Loc.T("login_005", "Пароли не совпадают."));
            }
        }
        catch (ArgumentException ex)
        {
            ShowStatus(ex.Message);
            return;
        }

        SetBusy(true, Loc.T("login_008", "Создание аккаунта и ключей…"));

        try
        {
            var recoveryCode = await _account.RegisterAsync(
                server, username, EmailEntry.Text?.Trim(), password,
                string.IsNullOrWhiteSpace(CodeEntry.Text) ? null : CodeEntry.Text!.Trim());

            if (!string.IsNullOrWhiteSpace(recoveryCode))
            {
                await PresentRecoveryCodeAsync(username, recoveryCode);
            }

            await LaunchChatsAsync();
        }
        catch (Exception ex)
        {
            ShowStatus(ex.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task LaunchChatsAsync()
    {
        PasswordEntry.Text = string.Empty;
        ConfirmEntry.Text = string.Empty;
        await _chatManager.StartAsync();
        App.SetRoot(App.CreateMainPage());
        AppServices.Get<NotificationService>().EnsurePermission();
    }

    private void SetBusy(bool busy, string? message = null)
    {
        BusyIndicator.IsRunning = busy;
        BusyIndicator.IsVisible = busy;
        LoginButton.IsEnabled = !busy;
        RegisterButton.IsEnabled = !busy;
        ServerEntry.IsEnabled = !busy;
        UsernameEntry.IsEnabled = !busy;
        PasswordEntry.IsEnabled = !busy;
        ConfirmEntry.IsEnabled = !busy;

        if (busy && message is not null)
        {
            ShowStatus(message, isError: false);
        }
    }

    private void ShowStatus(string message, bool isError = true)
    {
        StatusLabel.Text = message;
        StatusLabel.TextColor = isError
            ? (Color)Application.Current!.Resources["Danger"]
            : (Color)Application.Current!.Resources["Muted"];
        StatusLabel.IsVisible = true;
    }

    /// <summary>Подсказывает адреса сервера, доступные с телефона или эмулятора.</summary>
    private async void OnServerHintTapped(object sender, TappedEventArgs e)
    {
        var candidates = HostAddress.Candidates();
        if (candidates.Length == 0)
        {
            await DisplayAlert(
                Loc.T("login_000", "Адрес сервера"),
                "Не удалось определить адрес автоматически. " +
                Loc.T("login_009", "Узнайте IP-адрес компьютера командой ipconfig и введите его вручную."),
                "OK");
            return;
        }

        var choice = await DisplayActionSheet(
            Loc.T("login_001", "Адрес сервера:"),
            "Отмена",
            null,
            candidates);
        if (string.IsNullOrWhiteSpace(choice) || choice == "Отмена")
        {
            return;
        }

        ServerEntry.Text = choice;
    }
}
