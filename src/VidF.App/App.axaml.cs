using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace VidF.App;

public class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var args = desktop.Args ?? [];
            var window = new MainWindow();
            desktop.MainWindow = window;
            if (args is ["--selftest", var video, var output])
                window.Opened += async (_, _) => desktop.Shutdown(await SelfTest.Run(window, video, output));
            else
                window.Opened += (_, _) => window.OpenFiles(args.Where(File.Exists));
        }
        base.OnFrameworkInitializationCompleted();
    }
}
