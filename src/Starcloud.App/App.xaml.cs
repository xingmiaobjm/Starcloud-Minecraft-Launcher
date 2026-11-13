using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Controls.ApplicationLifetimes;

namespace Starcloud.App;

public partial class App : Application
{
    private bool _shutdownStarted;
    private bool _shutdownComplete;
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow();
            desktop.ShutdownRequested += async (_, args) =>
            {
                if (_shutdownComplete) return;
                args.Cancel = true;
                if (_shutdownStarted) return;
                _shutdownStarted = true;
                try { await Services.AppServices.Instance.ShutdownAsync(); }
                catch (Exception error) { System.Diagnostics.Trace.TraceError($"Launcher shutdown failed: {error}"); }
                finally
                {
                    _shutdownComplete = true;
                    desktop.Shutdown();
                }
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
