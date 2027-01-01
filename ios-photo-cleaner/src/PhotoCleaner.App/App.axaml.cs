using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using PhotoCleaner.App.Device;
using PhotoCleaner.App.ViewModels;
using PhotoCleaner.App.Views;

namespace PhotoCleaner.App;

public class App : Application
{
    public static IDeviceFinder Finder { get; set; } =
#if WINDOWS
        new WpdDeviceFinder();
#else
        new NoDeviceFinder();
#endif

    public static string ModelDir => Path.Combine(AppContext.BaseDirectory, "models");

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var vm = new MainViewModel(Finder, ModelDir, new Settings());
            desktop.MainWindow = new MainWindow { DataContext = vm };
            desktop.Exit += (_, _) => vm.Dispose();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
