#if WINDOWS
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Input;
using Windows.UI.Core;

namespace SecureChat.App.Views;

/// <summary>Windows: ↑/↓ двигают выделение в меню @упоминаний, Enter выбирает,
/// Esc закрывает — как в Telegram. Хуки вешаются на нативный TextBox.</summary>
public partial class MentionEntryView
{
    private Microsoft.UI.Xaml.Controls.TextBox? _nativeEntry;
    private bool _hooksAttached;

    partial void AttachPlatformHooks()
    {
        if (_hooksAttached)
        {
            return;
        }

        if (InnerEntry.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.TextBox native)
        {
            _nativeEntry = native;
            _nativeEntry.KeyDown += OnNativeKeyDown;
            _hooksAttached = true;
        }
    }

    partial void DetachPlatformHooks()
    {
        if (_nativeEntry is not null && _hooksAttached)
        {
            _nativeEntry.KeyDown -= OnNativeKeyDown;
        }

        _hooksAttached = false;
        _nativeEntry = null;
    }

    private void OnNativeKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (MentionMenu.IsVisible)
        {
            switch (e.Key)
            {
                case Windows.System.VirtualKey.Up:
                    OnMenuNavigationCommand(-1);
                    e.Handled = true;
                    return;

                case Windows.System.VirtualKey.Down:
                    OnMenuNavigationCommand(1);
                    e.Handled = true;
                    return;

                case Windows.System.VirtualKey.Escape:
                    OnMenuDismissCommand();
                    e.Handled = true;
                    return;

                case Windows.System.VirtualKey.Enter when _rowUsernames.Count > 0:
                    OnMenuAcceptCommand();
                    e.Handled = true;
                    return;
            }
        }

        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            var shift = InputKeyboardSource.GetKeyStateForCurrentThread(
                Windows.System.VirtualKey.Shift);
            if ((shift & CoreVirtualKeyStates.Down) == 0)
            {
                // Enter отправляет, Shift+Enter оставляет перенос строки.
                OnInnerCompleted(this, EventArgs.Empty);
                e.Handled = true;
            }
        }
    }
}
#else
namespace SecureChat.App.Views;

/// <summary>Android: Enter отправляет сообщение, Shift+Enter добавляет перенос строки.</summary>
public partial class MentionEntryView
{
    private Android.Widget.EditText? _nativeEditor;
    private bool _androidHooksAttached;

    partial void AttachPlatformHooks()
    {
        if (_androidHooksAttached ||
            InnerEntry.Handler?.PlatformView is not Android.Widget.EditText native)
        {
            return;
        }

        _nativeEditor = native;
        _nativeEditor.KeyPress += OnNativeKeyPress;
        _androidHooksAttached = true;
    }

    partial void DetachPlatformHooks()
    {
        if (_nativeEditor is not null && _androidHooksAttached)
        {
            _nativeEditor.KeyPress -= OnNativeKeyPress;
        }

        _androidHooksAttached = false;
        _nativeEditor = null;
    }

    private void OnNativeKeyPress(object? sender, Android.Views.View.KeyEventArgs e)
    {
        if (e.KeyCode != Android.Views.Keycode.Enter ||
            e.Event?.IsShiftPressed == true)
        {
            return;
        }

        OnInnerCompleted(this, EventArgs.Empty);
        e.Handled = true;
    }
}
#endif
