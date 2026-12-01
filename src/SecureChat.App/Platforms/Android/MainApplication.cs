using Android.App;
using Android.Runtime;
using Microsoft.Maui;
using SecureChat.App.Services;

namespace SecureChat.App;

[Application]
public class MainApplication : MauiApplication
{
    public MainApplication(IntPtr handle, JniHandleOwnership ownership)
        : base(handle, ownership)
    {
    }

    public override void OnCreate()
    {
        base.OnCreate();

        // Ловим исключения, которые не доходят до AppDomain на Android.
        AndroidEnvironment.UnhandledExceptionRaiser += (_, e) =>
        {
            CrashLog.Step("AndroidEnvironment unhandled");
            CrashLog.Write(e.Exception);
        };
    }

    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
