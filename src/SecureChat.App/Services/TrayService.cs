using Microsoft.Maui.Controls;

namespace SecureChat.App.Services;

/// <summary>Системный трей Windows (на других платформах — no-op).</summary>
public static partial class TrayService
{
    public static void Attach(Window window, Action onShow, Action onExit) =>
        AttachCore(window, onShow, onExit);

    public static void Update(int unread) => UpdateCore(unread);

    public static void Finish() => FinishCore();

    static partial void AttachCore(Window window, Action onShow, Action onExit);
    static partial void UpdateCore(int unread);
    static partial void FinishCore();
}
