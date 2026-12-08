using SecureChat.App.Services;

namespace SecureChat.App.Pages;

/// <summary>
/// Телефонное меню настроек: список разделов, каждый открывает
/// отдельный экран с соответствующими параметрами.
/// </summary>
public partial class SettingsHubPage : ContentPage
{
    public SettingsHubPage()
    {
        InitializeComponent();

        ProfileButton.Text = $"👤 {Loc.T("s_settings_profile", "Профиль")}";
        PrivacyButton.Text = $"🔒 {Loc.T("s_settings_privacy", "Приватность")}";
        ServerButton.Text = $"🌐 {Loc.T("s_settings_server", "Сервер")}";
        SyncButton.Text = $"☁️ {Loc.T("s_sync_title", "Синхронизация истории")}";
        DiagnosticsButton.Text = $"🩺 {Loc.T("crash_log_title", "Лог ошибок")}";
        AccountButton.Text = $"🔑 {Loc.T("s_set_013", "Аккаунт")}";
        AppearanceButton.Text = $"🎨 {Loc.T("s_settings_appearance", "Оформление")}";
        WallpaperButton.Text = $"🖼 {Loc.T("s_set_095", "Обои чата")}";
        MediaButton.Text = $"💾 {Loc.T("s_set_075", "Медиа и память")}";
        UpdateButton.Text = $"🔄 {Loc.T("update_check", "Проверить обновления")}";
    }

    private async void OnUpdateClicked(object sender, EventArgs e)
    {
        await AppServices.Get<UpdateService>().CheckManuallyAsync(this);
    }

    private async void OnSectionClicked(object sender, EventArgs e)
    {
        if (sender is Button { CommandParameter: string section })
        {
            await Navigation.PushAsync(new SettingsPage(section));
        }
    }
}
