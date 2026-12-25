using System.Runtime.InteropServices;

namespace SecureChat.App.Services;

/// <summary>
/// Защита окна от скриншотов и записи экрана: глобальная настройка,
/// экран блокировки и просмотрщики одноразовых вложений.
/// Android: FLAG_SECURE; Windows: SetWindowDisplayAffinity.
/// Внешние приложения (открытие файла системным приложением) защитить нельзя,
/// но временная копия удаляется после открытия.
/// </summary>
public static class ScreenshotProtection
{
    /// <summary>Локальная настройка «Защита от снимков экрана» (по умолчанию выключена).</summary>
    public const string GlobalProtectionKey = "security.screenCaptureProtection";

    private static int _activeCount;

    /// <summary>Изменяется при переключении настройки или состояния просмотрщиков.</summary>
    public static event Action? StateChanged;

#if WINDOWS
    private const uint WdaNone = 0;
    private const uint WdaMonitor = 1;
    private const uint WdaExcludeFromCapture = 0x11;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
#endif

    public static bool IsGlobalProtectionEnabled => Preferences.Get(GlobalProtectionKey, false);

    /// <summary>Защита должна быть включена хотя бы по одному из оснований.</summary>
    public static bool ShouldProtectWindow =>
        IsGlobalProtectionEnabled ||
        Volatile.Read(ref _activeCount) > 0 ||
        AppLockService.IsLocked;

    public static void SetGlobalProtectionEnabled(bool enabled)
    {
        Preferences.Set(GlobalProtectionKey, enabled);
        Refresh();
    }

    /// <summary>Повторно применяет актуальное состояние к окну.</summary>
    public static void Refresh()
    {
        Apply(ShouldProtectWindow);
        StateChanged?.Invoke();
    }

    public static void Enable()
    {
        Interlocked.Increment(ref _activeCount);
        Refresh();
    }

    public static void Disable()
    {
        if (Interlocked.Decrement(ref _activeCount) <= 0)
        {
            Interlocked.Exchange(ref _activeCount, 0);
        }

        Refresh();
    }

    private static void Apply(bool enabled)
    {
#if ANDROID
        try
        {
            var window = Microsoft.Maui.ApplicationModel.Platform.CurrentActivity?.Window;
            if (window is null)
            {
                return;
            }

            if (enabled)
            {
                window.SetFlags(
                    Android.Views.WindowManagerFlags.Secure,
                    Android.Views.WindowManagerFlags.Secure);
            }
            else
            {
                window.ClearFlags(Android.Views.WindowManagerFlags.Secure);
            }
        }
        catch
        {
            // Защита экрана — best-effort.
        }
#elif WINDOWS
        try
        {
            var window = Microsoft.Maui.Controls.Application.Current?.Windows.FirstOrDefault();
            var platformWindow = window?.Handler?.PlatformView as Microsoft.UI.Xaml.Window;
            if (platformWindow is null)
            {
                return;
            }

            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(platformWindow);
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            if (enabled)
            {
                if (!SetWindowDisplayAffinity(hwnd, WdaExcludeFromCapture))
                {
                    // Windows старше 10 2004 не знают WDA_EXCLUDEFROMCAPTURE.
                    SetWindowDisplayAffinity(hwnd, WdaMonitor);
                }
            }
            else
            {
                SetWindowDisplayAffinity(hwnd, WdaNone);
            }
        }
        catch
        {
            // Защита экрана — best-effort.
        }
#endif
    }
}
