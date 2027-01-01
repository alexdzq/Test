using Avalonia;
using Avalonia.Media;
using PhotoCleaner.App.Device;

namespace PhotoCleaner.App;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains("--self-test")) return SelfTest.Run();
        var i = Array.IndexOf(args, "--demo");
        if (i >= 0 && i + 1 < args.Length) App.Finder = new DemoDeviceFinder(args[i + 1]);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => CrashLog.Write(e.ExceptionObject);
        try
        {
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception e)
        {
            CrashLog.Write(e);
            throw;
        }
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .With(new FontManagerOptions { DefaultFamilyName = OperatingSystem.IsWindows() ? "Microsoft YaHei UI" : null });
}

public static class CrashLog
{
    public static string Folder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "iPhonePhotoCleaner");

    public static void Write(object? e)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.AppendAllText(Path.Combine(Folder, "error.log"), $"{DateTime.Now:s} {e}\n\n");
        }
        catch (Exception) { /* 写日志失败时没有更好的办法 */ }
    }
}
