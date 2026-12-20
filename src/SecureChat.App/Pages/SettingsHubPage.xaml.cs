using SecureChat.App.Services;

namespace SecureChat.App.Pages;

/// <summary>
/// Телефонное меню настроек: сгруппированные карточки-строки, каждая
/// открывает отдельный экран с соответствующими параметрами.
/// </summary>
public partial class SettingsHubPage : ContentPage
{
    public SettingsHubPage()
    {
        InitializeComponent();
    }

    private async void OnUpdateClicked(object sender, EventArgs e)
    {
        await AppServices.Get<UpdateService>().CheckManuallyAsync(this);
    }

    private async void OnSectionTapped(object? sender, TappedEventArgs e)
    {
        var section = e.Parameter as string ??
                      (sender as TapGestureRecognizer)?.CommandParameter as string;
        if (string.IsNullOrWhiteSpace(section))
        {
            return;
        }

        await Navigation.PushAsync(new SettingsPage(section));
    }
}
