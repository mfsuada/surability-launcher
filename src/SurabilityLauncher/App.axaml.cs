using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using SurabilityLauncher.Core;
using SurabilityLauncher.Core.Services;
using SurabilityLauncher.ViewModels;
using SurabilityLauncher.Views;

namespace SurabilityLauncher;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var svc = LauncherService.CreateDefault();
            AppLog.Info($"{AppInfo.AppName} {AppInfo.Version} started (data: {svc.Paths.Root})");
            var args = Program.Args;
            if (args.PlayProfile != null)
            {
                var vm = new PlayViewModel(svc, args.PlayProfile, launch: !args.NoLaunch);
                desktop.MainWindow = new PlayWindow { DataContext = vm };
            }
            else
            {
                var window = new MainWindow();
                var vm = new MainViewModel(svc, window, args);
                window.DataContext = vm;
                desktop.MainWindow = window;
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
}
