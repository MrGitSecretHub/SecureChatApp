using Microsoft.Maui.Controls;

namespace SecureChat.App.Services;

/// <summary>
/// Единые быстрые анимации интерфейса в стиле Telegram.
/// Длительности короткие, без «прыжков»; в режиме экономии ресурсов
/// анимации полностью отключаются.
/// </summary>
public static class UiMotion
{
    /// <summary>Обычная обратная связь: появление меню, подсказок.</summary>
    public const uint Fast = 140;

    /// <summary>Чуть заметнее: всплывающие панели.</summary>
    public const uint Medium = 180;

    public static Easing Ease => Easing.CubicOut;

    private static bool Disabled
    {
        get
        {
            try
            {
                return AppServices.Get<AppSession>().LowResourceMode;
            }
            catch
            {
                return false;
            }
        }
    }

    public static async Task FadeInAsync(VisualElement element, uint duration = Fast)
    {
        if (Disabled)
        {
            element.Opacity = 1;
            return;
        }

        element.Opacity = 0;
        await element.FadeTo(1, duration, Ease);
    }

    public static async Task FadeOutAsync(VisualElement element, uint duration = Fast)
    {
        if (Disabled)
        {
            element.Opacity = 0;
            return;
        }

        await element.FadeTo(0, duration, Ease);
    }

    /// <summary>Мягкое появление панели с лёгким масштабированием.</summary>
    public static async Task PopInAsync(VisualElement element, uint duration = Medium)
    {
        if (Disabled)
        {
            element.Opacity = 1;
            element.Scale = 1;
            return;
        }

        element.Opacity = 0;
        element.Scale = 0.97;
        await Task.WhenAll(
            element.FadeTo(1, duration, Ease),
            element.ScaleTo(1, duration, Ease));
    }

    /// <summary>Короткое нажатие: кнопки отправки и вложений.</summary>
    public static Task PressAsync(VisualElement element, double scale = 0.9) =>
        Disabled ? Task.CompletedTask : element.ScaleTo(scale, Fast, Ease);

    public static Task ReleaseAsync(VisualElement element) =>
        Disabled ? Task.CompletedTask : element.ScaleTo(1, Medium, Ease);
}
