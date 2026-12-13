using System.Runtime.CompilerServices;
using Microsoft.Maui.Controls;

namespace SecureChat.App.Services;

/// <summary>
/// Единая система коротких анимаций SecureChat.
/// Только transform-свойства (Opacity/Scale/Translation) — без пересчёта layout.
/// Отключается в режиме экономии и при системном «уменьшить движение».
/// </summary>
public static class UiMotion
{
    /// <summary>Нажатия и мелкие бейджи.</summary>
    public const uint Fast = 120;

    /// <summary>Появление и исчезновение элементов.</summary>
    public const uint Normal = 160;

    /// <summary>Меню, панели, смена экранов внутри страницы.</summary>
    public const uint Medium = 200;

    /// <summary>Смена историй.</summary>
    public const uint Slow = 240;

    public static Easing Ease => Easing.CubicOut;

    private static readonly ConditionalWeakTable<VisualElement, MotionState> States = new();

    private sealed class MotionState
    {
        public int Version;
    }

    private static int Begin(VisualElement element) =>
        ++States.GetOrCreateValue(element).Version;

    private static bool IsCurrent(VisualElement element, int version) =>
        States.TryGetValue(element, out var state) && state.Version == version;

    private static bool LowResource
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

    private static bool SystemReduceMotion
    {
        get
        {
#if WINDOWS
            try
            {
                return !new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
            }
            catch
            {
                return false;
            }
#elif ANDROID
            try
            {
                var resolver = Android.App.Application.Context.ContentResolver;
                var scale = Android.Provider.Settings.Global.GetFloat(
                    resolver,
                    Android.Provider.Settings.Global.AnimatorDurationScale,
                    1f);
                return scale <= 0f;
            }
            catch
            {
                return false;
            }
#else
            return false;
#endif
        }
    }

    /// <summary>Анимации разрешены прямо сейчас.</summary>
    public static bool Enabled => !LowResource && !SystemReduceMotion;

    private static bool CanAnimate(VisualElement element) =>
        Enabled &&
        element.IsVisible &&
        element.Handler is not null &&
        element.Window is not null;

    /// <summary>Прерывает все анимации элемента, чтобы не было гонок.</summary>
    public static void Cancel(VisualElement element)
    {
        element.AbortAnimation("ui.fade");
        element.AbortAnimation("ui.scale");
        element.AbortAnimation("ui.translate");
        element.AbortAnimation("ui.pulse");
    }

    private static Task AnimateAsync(
        VisualElement element,
        string key,
        Action<double> apply,
        double from,
        double to,
        uint duration)
    {
        if (duration == 0 || Math.Abs(from - to) < 0.0001)
        {
            apply(to);
            return Task.CompletedTask;
        }

        var completion = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        new Animation(apply, from, to, Ease).Commit(
            element,
            key,
            16,
            duration,
            Ease,
            (_, canceled) => completion.TrySetResult(!canceled));
        return completion.Task;
    }

    /// <summary>Показывает элемент и плавно проявляет, не мигая повторно.</summary>
    public static async Task ShowAsync(VisualElement element, uint duration = Normal)
    {
        if (!element.IsVisible)
        {
            element.Opacity = 0;
            element.IsVisible = true;
        }

        if (!CanAnimate(element))
        {
            element.Opacity = 1;
            return;
        }

        // Отменяем возможный fade-out до проверки: иначе уже видимый
        // элемент мог бы продолжить скрываться.
        Begin(element);
        Cancel(element);
        if (element.Opacity > 0.99f)
        {
            return;
        }

        await AnimateAsync(element, "ui.fade", value => element.Opacity = value,
            element.Opacity, 1, duration);
    }

    /// <summary>Плавно скрывает и только потом убирает из layout.</summary>
    public static async Task HideAsync(VisualElement element, uint duration = Fast)
    {
        var version = Begin(element);
        Cancel(element);

        if (CanAnimate(element))
        {
            await AnimateAsync(element, "ui.fade", value => element.Opacity = value,
                element.Opacity, 0, duration);
        }

        if (!IsCurrent(element, version))
        {
            return;
        }

        element.IsVisible = false;
        element.Opacity = 1;
    }

    public static async Task FadeInAsync(VisualElement element, uint duration = Normal)
    {
        if (!CanAnimate(element))
        {
            element.Opacity = 1;
            return;
        }

        Begin(element);
        Cancel(element);
        element.Opacity = 0;
        await AnimateAsync(element, "ui.fade", value => element.Opacity = value, 0, 1, duration);
    }

    public static async Task FadeOutAsync(VisualElement element, uint duration = Fast)
    {
        if (!CanAnimate(element))
        {
            element.Opacity = 0;
            return;
        }

        Begin(element);
        Cancel(element);
        await AnimateAsync(element, "ui.fade", value => element.Opacity = value,
            element.Opacity, 0, duration);
    }

    /// <summary>Мягкое появление панели или меню.</summary>
    public static async Task PopInAsync(
        VisualElement element,
        uint duration = Medium,
        double fromScale = 0.96)
    {
        if (!CanAnimate(element))
        {
            element.Opacity = 1;
            element.Scale = 1;
            return;
        }

        Begin(element);
        Cancel(element);
        element.Opacity = 0;
        element.Scale = fromScale;
        await Task.WhenAll(
            AnimateAsync(element, "ui.fade", value => element.Opacity = value, 0, 1, duration),
            AnimateAsync(element, "ui.scale", value => element.Scale = value, fromScale, 1, duration));
    }

    /// <summary>Появление снизу: тосты, баннеры, панели.</summary>
    public static async Task SlideInAsync(
        VisualElement element,
        double fromY = 10,
        uint duration = Medium)
    {
        if (!CanAnimate(element))
        {
            element.Opacity = 1;
            element.TranslationY = 0;
            return;
        }

        Begin(element);
        Cancel(element);
        element.Opacity = 0;
        element.TranslationY = fromY;
        await Task.WhenAll(
            AnimateAsync(element, "ui.fade", value => element.Opacity = value, 0, 1, duration),
            AnimateAsync(element, "ui.translate", value => element.TranslationY = value,
                fromY, 0, duration));
    }

    /// <summary>Появление нового пузыря сообщения.</summary>
    public static async Task BubbleAppearAsync(VisualElement element)
    {
        if (!CanAnimate(element))
        {
            element.Opacity = 1;
            element.Scale = 1;
            element.TranslationY = 0;
            return;
        }

        Begin(element);
        Cancel(element);
        element.Opacity = 0;
        element.Scale = 0.97;
        element.TranslationY = 6;
        await Task.WhenAll(
            AnimateAsync(element, "ui.fade", value => element.Opacity = value, 0, 1, Normal),
            AnimateAsync(element, "ui.scale", value => element.Scale = value, 0.97, 1, Normal),
            AnimateAsync(element, "ui.translate", value => element.TranslationY = value, 6, 0, Normal));
    }

    /// <summary>Короткое нажатие: кнопки отправки и вложений.</summary>
    public static Task PressAsync(VisualElement element, double scale = 0.94)
    {
        if (!CanAnimate(element))
        {
            element.Scale = 1;
            return Task.CompletedTask;
        }

        Cancel(element);
        return AnimateAsync(element, "ui.scale", value => element.Scale = value,
            element.Scale, scale, Fast);
    }

    public static Task ReleaseAsync(VisualElement element)
    {
        if (!CanAnimate(element))
        {
            element.Scale = 1;
            return Task.CompletedTask;
        }

        Cancel(element);
        return AnimateAsync(element, "ui.scale", value => element.Scale = value,
            element.Scale, 1, Normal);
    }

    /// <summary>Короткий пульс для подтверждения действия.</summary>
    public static Task PulseAsync(VisualElement element)
    {
        if (!CanAnimate(element))
        {
            element.Scale = 1;
            return Task.CompletedTask;
        }

        Cancel(element);
        var completion = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        new Animation
        {
            { 0.0, 0.5, new Animation(v => element.Scale = v, 1, 1.06, Ease) },
            { 0.5, 1.0, new Animation(v => element.Scale = v, 1.06, 1, Ease) }
        }.Commit(element, "ui.pulse", 16, 220, Easing.Linear, (_, _) => completion.TrySetResult(true));
        return completion.Task;
    }

    /// <summary>Выдвижная панель со скримом: список диалогов, профиль.</summary>
    public static async Task DrawerToggleAsync(
        VisualElement panel,
        VisualElement? scrim,
        bool open,
        double distance = 320,
        uint duration = Medium)
    {
        var version = Begin(panel);
        Cancel(panel);

        // Панель могла быть скрыта: сначала добавляем её в дерево,
        // иначе анимация открытия не запустится.
        if (open)
        {
            panel.IsVisible = true;
        }

        if (!CanAnimate(panel))
        {
            panel.IsVisible = open;
            panel.TranslationX = 0;
            if (scrim is not null)
            {
                scrim.IsVisible = open;
                scrim.Opacity = open ? 0.45f : 0;
            }
            return;
        }

        if (open)
        {
            panel.TranslationX = distance;
            if (scrim is not null)
            {
                scrim.IsVisible = true;
                _ = AnimateAsync(scrim, "ui.fade",
                    value => scrim.Opacity = value, 0, 0.45f, duration);
            }

            await AnimateAsync(panel, "ui.translate", value => panel.TranslationX = value,
                distance, 0, duration);
            return;
        }

        await AnimateAsync(panel, "ui.translate", value => panel.TranslationX = value,
            panel.TranslationX, distance, duration);
        if (!IsCurrent(panel, version))
        {
            return;
        }

        panel.IsVisible = false;
        panel.TranslationX = 0;
        if (scrim is not null)
        {
            await AnimateAsync(scrim, "ui.fade", value => scrim.Opacity = value,
                scrim.Opacity, 0, duration);
            if (!IsCurrent(panel, version))
            {
                return;
            }
            scrim.IsVisible = false;
            scrim.Opacity = 1;
        }
    }
}
