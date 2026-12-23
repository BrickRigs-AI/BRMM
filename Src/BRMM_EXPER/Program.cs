using Avalonia;
using Avalonia.Threading;
using BRMM_EXPER.Functions;
using System;

namespace BRMM_EXPER;

sealed class Program
{
    private static SingleInstanceService? _singleInstance;
    internal static event Action<string>? ProtocolUriReceived;

    internal static void ReleaseSingleInstanceForRestart()
    {
        var instance = _singleInstance;
        _singleInstance = null;
        instance?.Dispose();
    }

    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        ProtocolAuthService.RegisterUrlProtocol();

        string? incomingUri = ProtocolAuthService.ExtractProtocolUri(args);

        _singleInstance = new SingleInstanceService("BRMM");
        try
        {
            if (!_singleInstance.IsPrimaryInstance)
            {
                if (incomingUri != null)
                    _singleInstance.SendToPrimary(incomingUri);

                return;
            }

            _singleInstance.MessageReceived += uri =>
            {
                Dispatcher.UIThread.Post(() => ProtocolUriReceived?.Invoke(uri));
            };

            BuildAvaloniaApp()
                .AfterSetup(_ => _singleInstance?.StartListening())
                .StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            ReleaseSingleInstanceForRestart();
        }
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new SkiaOptions
            {
                MaxGpuResourceSizeBytes = 32 * 1024 * 1024
            })
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}