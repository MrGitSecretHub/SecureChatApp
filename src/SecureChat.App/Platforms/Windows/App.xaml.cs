using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Maui;
using Microsoft.UI.Dispatching;
using Microsoft.Windows.AppLifecycle;
using Microsoft.Windows.AppNotifications;
using SecureChat.App.Services;
using Windows.ApplicationModel.Activation;

namespace SecureChat.App.WinUI;

public partial class App : MauiWinUIApplication
{
    private const string InstanceKey = "SecureChat.WinUI.SingleInstance";
    private static DispatcherQueue? _uiDispatcher;

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    public App()
    {
        InitializeComponent();
        _uiDispatcher = DispatcherQueue.GetForCurrentThread();
        SetupSingleInstance();
    }

    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();

    private static void SetupSingleInstance()
    {
        var currentActivation = AppInstance.GetCurrent().GetActivatedEventArgs();
        var mainInstance = AppInstance.FindOrRegisterForKey(InstanceKey);

        // Второй запуск (securechat:// или ярлык) не создаёт новое окно:
        // переадресуем активацию уже работающему экземпляру и завершаем процесс.
        if (!mainInstance.IsCurrent)
        {
            try
            {
                mainInstance.RedirectActivationToAsync(currentActivation)
                    .AsTask()
                    .Wait(TimeSpan.FromSeconds(2));
                Environment.Exit(0);
                return;
            }
            catch
            {
                // Основной процесс мог закрыться — запускаем этот экземпляр.
            }
        }

        mainInstance.Activated += OnInstanceActivated;
        HandleActivation(currentActivation, bringToFront: false);
    }

    private static void OnInstanceActivated(object? sender, AppActivationArguments args)
    {
        _uiDispatcher?.TryEnqueue(() =>
        {
            HandleActivation(args, bringToFront: true);
        });
    }

    private static void HandleActivation(AppActivationArguments args, bool bringToFront)
    {
        try
        {
            if (args.Kind == ExtendedActivationKind.AppNotification &&
                args.Data is AppNotificationActivatedEventArgs notificationArgs)
            {
                // Приложение могло запуститься по клику на toast до готовности
                // DI/сессии — NotificationService обработает или поставит в очередь.
                NotificationService.BufferActivation(notificationArgs, bringToFront);
                return;
            }

            if (args.Data is IProtocolActivatedEventArgs protocol)
            {
                HandleIncomingUri(protocol.Uri?.ToString(), bringToFront);
                return;
            }

            if (args.Data is ILaunchActivatedEventArgs launch)
            {
                HandleIncomingUri(launch.Arguments, bringToFront);
            }
        }
        catch
        {
            // Некорректная активация не должна ронять приложение.
        }

        if (bringToFront)
        {
            BringExistingWindowToFront();
        }
    }

    private static void HandleIncomingUri(string? raw, bool bringToFront)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return;
        }

        var text = raw.Trim();
        if (text.StartsWith("securechat:", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("/invite/", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("/u/", StringComparison.OrdinalIgnoreCase))
        {
            global::SecureChat.App.App.HandleIncomingLink(text);
            if (bringToFront)
            {
                BringExistingWindowToFront();
            }
        }
    }

    private static void BringExistingWindowToFront()
    {
        try
        {
            var mauiWindow = Microsoft.Maui.Controls.Application.Current?.Windows.FirstOrDefault();
            var window = mauiWindow?.Handler?.PlatformView as Microsoft.UI.Xaml.Window;
            if (window is null)
            {
                return;
            }

            window.Activate();
            var handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
            if (handle != IntPtr.Zero)
            {
                ShowWindow(handle, 9); // SW_RESTORE
                SetForegroundWindow(handle);
            }
        }
        catch
        {
            // Окно могло закрываться в момент активации.
        }
    }
}
