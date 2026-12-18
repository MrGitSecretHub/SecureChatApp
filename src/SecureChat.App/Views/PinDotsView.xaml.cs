namespace SecureChat.App.Views;

/// <summary>Индикатор введённых цифр PIN-кода (4 точки).</summary>
public partial class PinDotsView : ContentView
{
    private const int Total = 4;
    private readonly BoxView[] _dots = new BoxView[Total];

    public PinDotsView()
    {
        InitializeComponent();
        for (var i = 0; i < Total; i++)
        {
            _dots[i] = new BoxView
            {
                WidthRequest = 16,
                HeightRequest = 16,
                CornerRadius = new CornerRadius(8),
                VerticalOptions = LayoutOptions.Center
            };
            Dots.Add(_dots[i]);
        }

        SetCount(0);
    }

    public void SetCount(int count)
    {
        var filled = Math.Clamp(count, 0, Total);
        var accent = ResourceColor("Accent", Colors.DodgerBlue);
        var empty = ResourceColor("TextDisabled", Colors.Gray);
        for (var i = 0; i < Total; i++)
        {
            _dots[i].Color = i < filled ? accent : empty;
        }
    }

    public async Task ShakeAsync()
    {
        try
        {
            await Dots.TranslateTo(-8, 0, 35, Easing.Linear);
            await Dots.TranslateTo(8, 0, 55, Easing.Linear);
            await Dots.TranslateTo(-5, 0, 45, Easing.Linear);
            await Dots.TranslateTo(0, 0, 35, Easing.Linear);
        }
        catch
        {
            Dots.TranslationX = 0;
        }
    }

    private static Color ResourceColor(string key, Color fallback) =>
        Application.Current?.Resources.TryGetValue(key, out var value) == true && value is Color color
            ? color
            : fallback;
}
