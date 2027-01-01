using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using PhotoCleaner.App.ViewModels;

namespace PhotoCleaner.App.Views;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _timer;
    private bool _finding;
    private MainViewModel Vm => (MainViewModel)DataContext!;

    public MainWindow()
    {
        InitializeComponent();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += (_, _) => Find();
        Opened += (_, _) => { Find(); _timer.Start(); };
        Closed += (_, _) => _timer.Stop();
        // 每张卡片宽 168，左右各留 6。
        Rows.SizeChanged += (_, e) => (DataContext as MainViewModel)?.SetColumns((int)((e.NewSize.Width - 48) / 180));
    }

    private async void Find()
    {
        if (_finding || DataContext is not MainViewModel vm) return;
        _finding = true;
        try { await vm.RefreshDevicesAsync(); }
        finally { _finding = false; }
    }

    private async void PickFolder(object? sender, RoutedEventArgs e)
    {
        var r = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "选择备份位置" });
        if (r.Count > 0 && r[0].TryGetLocalPath() is { } p) Vm.BackupFolder = p;
    }

    private async void Export(object? sender, RoutedEventArgs e)
    {
        var f = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "保存待删清单",
            SuggestedFileName = $"待删照片 {DateTime.Now:yyyy-MM-dd}.html",
            DefaultExtension = "html",
            FileTypeChoices = [new FilePickerFileType("网页") { Patterns = ["*.html"] }]
        });
        if (f?.TryGetLocalPath() is { } p) await Vm.ExportAsync(p);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Vm.HasPreview) { Vm.ClosePreviewCommand.Execute(null); e.Handled = true; }
        else if (e.Key == Key.Escape && Vm.Confirming) { Vm.CancelDeleteCommand.Execute(null); e.Handled = true; }
        base.OnKeyDown(e);
    }
}
