namespace SecureChat.App.Views;

/// <summary>Цифровая клавиатура для ввода PIN-кода.</summary>
public partial class PinPadView : ContentView
{
    private bool _inputEnabled = true;

    public PinPadView()
    {
        InitializeComponent();
    }

    public event Action<string>? DigitEntered;
    public event Action? BackspacePressed;

    public void SetInputEnabled(bool enabled)
    {
        _inputEnabled = enabled;
        KeysGrid.IsEnabled = enabled;
        KeysGrid.Opacity = enabled ? 1.0 : 0.45;
    }

    private void OnDigitClicked(object? sender, EventArgs e)
    {
        if (!_inputEnabled)
        {
            return;
        }

        if (sender is Button { CommandParameter: string digit })
        {
            DigitEntered?.Invoke(digit);
        }
    }

    private void OnBackspaceClicked(object? sender, EventArgs e)
    {
        if (_inputEnabled)
        {
            BackspacePressed?.Invoke();
        }
    }
}
