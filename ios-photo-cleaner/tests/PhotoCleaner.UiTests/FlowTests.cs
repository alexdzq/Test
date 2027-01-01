using Avalonia;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ImageMagick;
using PhotoCleaner.App.Device;
using PhotoCleaner.App.ViewModels;
using PhotoCleaner.App.Views;
using PhotoCleaner.Core;
using PhotoCleaner.Core.Analysis;

namespace PhotoCleaner.UiTests;

public static class HeadlessEntry
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App.App>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>不显示窗口，但真实地走完 连接 → 备份 → 识别 → 挑选 → 删除。</summary>
public class FlowTests
{
    private sealed class TempSettings(string folder) : App.Settings
    {
        public override string BackupFolder { get; set; } = folder;
    }

    private static readonly DateTime T = new(2026, 5, 1, 10, 0, 0);

    private static void Put(string root, string rel, byte[] data, DateTime at)
    {
        var p = Path.Combine(root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, data);
        File.SetLastWriteTime(p, at);
    }

    private static byte[] Edit(string name, Action<MagickImage> f)
    {
        using var i = new MagickImage(Path.Combine(AppContext.BaseDirectory, "fixtures", name));
        f(i);
        var e = new ExifProfile();
        e.SetValue(ExifTag.Make, "Apple");
        i.SetProfile(e);
        return i.ToByteArray(MagickFormat.Jpeg);
    }

    private static void Album(string phone)
    {
        var fx = Path.Combine(AppContext.BaseDirectory, "fixtures");
        Put(phone, "DCIM/100APPLE/IMG_0001.JPG", Edit("cat.jpg", i => i.GaussianBlur(0, 2)), T);
        Put(phone, "DCIM/100APPLE/IMG_0002.JPG", Edit("cat.jpg", _ => { }), T.AddSeconds(1));
        Put(phone, "DCIM/100APPLE/IMG_0002.MOV", [1, 2, 3], T.AddSeconds(1));
        Put(phone, "DCIM/100APPLE/IMG_0003.JPG", Edit("cat.jpg", i => i.GaussianBlur(0, 3)), T.AddSeconds(2));
        Put(phone, "DCIM/100APPLE/IMG_0004.JPG", Edit("person.jpg", _ => { }), T.AddDays(1));
        Put(phone, "DCIM/100APPLE/IMG_0005.JPG", Edit("coffee.jpg", _ => { }), T.AddDays(2));
        Put(phone, "DCIM/101APPLE/IMG_0006.JPG", Edit("coffee.jpg", _ => { }), T.AddDays(20));
        Put(phone, "DCIM/101APPLE/IMG_0007.JPG", Edit("coffee.jpg", i => i.GaussianBlur(0, 25)), T.AddDays(21));
        foreach (var (n, i) in new[] { "shot_pickup", "shot_order", "shot_contract", "shot_plain" }.Select((n, i) => (n, i)))
            Put(phone, $"DCIM/101APPLE/IMG_001{i}.PNG", File.ReadAllBytes(Path.Combine(fx, n + ".png")), T.AddDays(30 + i));
        Put(phone, "DCIM/101APPLE/IMG_0020.JPG", "broken"u8.ToArray(), T.AddDays(40));
    }

    private static async Task Until(Func<bool> ok)
    {
        for (var i = 0; i < 600 && !ok(); i++) { await Task.Delay(50); Dispatcher.UIThread.RunJobs(); }
        Assert.True(ok(), "等待超时");
    }

    private static async Task Shot(MainWindow w, string name)
    {
        for (var i = 0; i < 12; i++) { await Task.Delay(30); Dispatcher.UIThread.RunJobs(); }
        var dir = Environment.GetEnvironmentVariable("UI_SHOTS");
        using var f = w.CaptureRenderedFrame();
        Assert.NotNull(f);
        if (dir == null) return;
        Directory.CreateDirectory(dir);
        f.Save(Path.Combine(dir, name + ".png"), PngBitmapEncoderOptions.Default);
    }

    [Fact]
    public async Task Whole_flow()
    {
        var root = Directory.CreateTempSubdirectory("pc-ui-").FullName;
        var phone = Path.Combine(root, "phone");
        Album(phone);
        using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessEntry));
        await session.Dispatch(async () =>
        {
            var vm = new MainViewModel(new DemoDeviceFinder(phone), Path.Combine(AppContext.BaseDirectory, "models"),
                new TempSettings(Path.Combine(root, "backup")));
            var w = new MainWindow { DataContext = vm, Width = 1200, Height = 800 };
            w.Show();
            await Until(() => vm.HasDevice);
            await Shot(w, "1-connect");

            vm.StartCommand.Execute(null);
            await Until(() => vm.IsWorking && vm.WorkPercent > 0 || vm.IsReview);
            await Shot(w, "2-working");
            await Until(() => vm.IsReview || vm.HasError);
            Assert.Equal("", vm.Error);

            // 一开始只勾选完全重复的那一张。
            Assert.Equal(1, vm.SelectedCount);
            Assert.Equal(Category.ExactDuplicate, vm.Category!.Category);
            await Shot(w, "3-duplicates");

            vm.Category = vm.Categories.Single(c => c.Category == Category.Similar);
            var group = Assert.IsType<GroupRow>(vm.Rows[0]);
            group.SelectRestCommand.Execute(null);
            Assert.Equal(3, vm.SelectedCount);
            await Shot(w, "4-similar");

            vm.Category = vm.Categories.Single(c => c.Category == Category.PickupCode);
            await Shot(w, "5-pickup");
            vm.SelectAllCommand.Execute(null);
            Assert.Equal(4, vm.SelectedCount);

            vm.RequestPreview(vm.Category.Photos[0]);
            await Until(() => vm.PreviewImage != null);
            await Shot(w, "6-preview");
            vm.ClosePreviewCommand.Execute(null);

            await vm.ExportAsync(Path.Combine(root, "list.html"));
            Assert.Contains("IMG_0010.PNG", File.ReadAllText(Path.Combine(root, "list.html")));

            vm.AskDeleteCommand.Execute(null);
            Assert.False(vm.DeleteCommand.CanExecute(null));
            await Shot(w, "7-confirm");
            vm.Confirmed = true;
            vm.DeleteCommand.Execute(null);
            await Until(() => vm.IsDone);
            await Shot(w, "8-done");
            Assert.Empty(vm.Failures);
            Assert.Equal(0, vm.SelectedCount);

            var left = Directory.GetFiles(phone, "*", SearchOption.AllDirectories).Select(Path.GetFileName).ToHashSet();
            Assert.DoesNotContain("IMG_0001.JPG", left);
            Assert.DoesNotContain("IMG_0003.JPG", left);
            Assert.DoesNotContain("IMG_0006.JPG", left);
            Assert.DoesNotContain("IMG_0010.PNG", left);
            Assert.Equal(9, left.Count);

            vm.BackToReviewCommand.Execute(null);
            vm.Category = vm.Categories.Single(c => c.Category == Category.Unreadable);
            vm.Category.Photos[0].ToggleCommand.Execute(null);
            Assert.Equal(0, vm.SelectedCount);
            w.Close();
            vm.Dispose();
            return 0;
        }, CancellationToken.None);
        Directory.Delete(root, true);
    }
}
