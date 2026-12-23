using Microsoft.Maui.ApplicationModel.DataTransfer;
using SecureChat.App.Services;

namespace SecureChat.App.Pages;

/// <summary>
/// Одноразовый ИИ-ответ по действию из чата: кратко, объяснить, черновик ответа.
/// Не сохраняется в истории диалогов — это быстрая помощь внутри переписки.
/// </summary>
public partial class AiActionPage : ContentPage
{
    private readonly AiService _ai = AppServices.Get<AiService>();
    private readonly string _prompt;
    private readonly Action<string>? _onApply;
    private string _answer = string.Empty;
    private bool _loaded;

    public AiActionPage(string title, string prompt, Action<string>? onApply = null)
    {
        InitializeComponent();
        Title = title;
        TitleLabel.Text = title;
        _prompt = prompt;
        _onApply = onApply;
        ApplyButton.IsVisible = onApply is not null;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_loaded) return;
        _loaded = true;

        try
        {
            _answer = await _ai.SendAsync(_prompt, Array.Empty<AiChatMessage>());
            AnswerLabel.Text = string.IsNullOrWhiteSpace(_answer)
                ? Loc.T("ai_action_empty", "Ассистент не вернул ответ.")
                : _answer;
        }
        catch (Exception ex)
        {
            AnswerLabel.Text = string.Format(
                Loc.T("ai_action_error", "Не удалось получить ответ: {0}"), ex.Message);
        }
        finally
        {
            Busy.IsRunning = false;
            Busy.IsVisible = false;
            CopyButton.IsEnabled = !string.IsNullOrWhiteSpace(_answer);
            ApplyButton.IsEnabled = CopyButton.IsEnabled;
        }
    }

    private async void OnCopyClicked(object sender, EventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_answer))
        {
            await Clipboard.SetTextAsync(_answer);
        }
    }

    private async void OnApplyClicked(object sender, EventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_answer)) return;
        _onApply?.Invoke(_answer.Trim());
        await Navigation.PopAsync();
    }
}
