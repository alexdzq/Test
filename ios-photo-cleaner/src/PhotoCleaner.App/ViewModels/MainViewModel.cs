using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PhotoCleaner.App.Device;
using PhotoCleaner.Core;
using PhotoCleaner.Core.Analysis;
using PhotoCleaner.Core.Data;

namespace PhotoCleaner.App.ViewModels;

public enum Screen { Connect, Working, Review, Done }

public sealed partial class MainViewModel(IDeviceFinder finder, string modelDir, Settings settings) : ObservableObject, IDisposable
{
    private const string TransferHint =
        "请在 iPhone 上打开“设置 → App → 照片”（旧系统是“设置 → 照片”），把最下方“传输到 Mac 或 PC”改为“保留原片”，然后重新备份。";

    private IPhotoSource? _source;
    private Library? _library;
    private Recognizer? _recognizer;
    private CancellationTokenSource? _cts;
    private ThumbCache _thumbs = new();
    private List<PhotoVm> _photos = [];
    private int _columns = 5;
    private bool _bulk;

    // ---- 整体状态 ----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConnect), nameof(IsWorking), nameof(IsReview), nameof(IsDone), nameof(Step1), nameof(Step2), nameof(Step3), nameof(Step4))]
    private Screen _screen = Screen.Connect;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Step2), nameof(Step4))]
    private bool _cleaning;

    public bool IsConnect => Screen == Screen.Connect;
    public bool IsWorking => Screen == Screen.Working;
    public bool IsReview => Screen == Screen.Review;
    public bool IsDone => Screen == Screen.Done;
    public bool Step1 => IsConnect;
    public bool Step2 => IsWorking && !Cleaning;
    public bool Step3 => IsReview;
    public bool Step4 => IsDone || IsWorking && Cleaning;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasError))] private string _error = "";
    public bool HasError => Error.Length > 0;

    // ---- 连接 ----
    public ObservableCollection<FoundDevice> Devices { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    [NotifyPropertyChangedFor(nameof(HasDevice), nameof(DeviceText))]
    private FoundDevice? _device;

    public bool HasDevice => Device != null;
    public string DeviceText => Device == null ? "正在等待 iPhone…" : $"已找到：{Device.Name}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FreeSpace))]
    private string _backupFolder = settings.BackupFolder;

    public string FreeSpace
    {
        get
        {
            try
            {
                var root = Path.GetPathRoot(Path.GetFullPath(BackupFolder));
                return string.IsNullOrEmpty(root) ? "" : $"这个磁盘还剩 {Names.Bytes(new DriveInfo(root).AvailableFreeSpace)}";
            }
            catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException) { return ""; }
        }
    }

    public async Task RefreshDevicesAsync()
    {
        if (!IsConnect) return;
        IReadOnlyList<FoundDevice> found;
        try { found = await finder.FindAsync(); }
        catch (Exception e)
        {
            CrashLog.Write(e);
            Error = "无法查询已连接的设备：" + Root(e).Message;
            return;
        }
        if (found.Select(d => d.Id).SequenceEqual(Devices.Select(d => d.Id))) return;
        var keep = Device?.Id;
        Devices.Clear();
        foreach (var d in found) Devices.Add(d);
        Device = Devices.FirstOrDefault(d => d.Id == keep) ?? Devices.FirstOrDefault();
    }

    // ---- 备份与分析 ----
    [ObservableProperty] private string _workTitle = "";
    [ObservableProperty] private string _workDetail = "";
    [ObservableProperty] private double _workPercent;
    [ObservableProperty] private bool _workUnknown;
    [ObservableProperty] private bool _cancelling;

    [RelayCommand(CanExecute = nameof(HasDevice))]
    private async Task StartAsync()
    {
        Error = "";
        Cleaning = false;
        Screen = Screen.Working;
        var ct = NewToken();
        using var awake = new KeepAwake();
        try
        {
            Work("正在连接手机", "请保持 iPhone 解锁，不要拔线", null);
            CloseSource();
            _source = await Device!.Open();
            _library?.Dispose();
            _library = null;
            _library = new Library(BackupFolder);
            settings.BackupFolder = BackupFolder;

            var files = await _source.ListAsync(
                new Progress<int>(n => WorkDetail = $"已找到 {n:N0} 个文件"), ct);
            if (files.Count == 0)
                throw new InvalidOperationException("没有读到照片。请解锁 iPhone，在弹出的提示里点“信任”或“允许”，然后重试。");

            CheckSpace(files);
            var title = "正在备份并逐张校验";
            Work(title, "", 0);
            var source = _source;
            var library = _library;
            // 进度对象要在界面线程创建，回调才会回到界面线程。
            var progress = Throttled<BackupProgress>(p => Work(title,
                $"{p.Done:N0} / {p.Total:N0}　{Names.Bytes(p.BytesDone)} / {Names.Bytes(p.BytesTotal)}　{p.Current}",
                p.BytesTotal == 0 ? 0 : 100.0 * p.BytesDone / p.BytesTotal));
            var backup = await Task.Run(() => new BackupService(source, library).RunAsync(files, progress, ct), ct);

            await AnalyzeAsync(files, ct);
            BackupSummary = $"新备份 {backup.Copied:N0} 个文件，{backup.Skipped:N0} 个之前已备份。";
            Warning = backup.Failures.Count == 0 ? "" :
                $"有 {backup.Failures.Count:N0} 个文件没有通过校验，已排除，不会被删除。"
                + (backup.Failures.Any(f => f.SizeMismatch) ? TransferHint : "第一个原因：" + backup.Failures[0].Reason);
            Screen = Screen.Review;
        }
        catch (Exception e) { Fail(e); }
    }

    private async Task AnalyzeAsync(IReadOnlyList<DeviceFile> files, CancellationToken ct)
    {
        const string title = "正在识别照片内容";
        Work(title, "第一次会比较久，结果会保存下来，下次只分析新照片", null);
        var library = _library!;
        var id = _source!.Id;
        var progress = Throttled<AnalysisProgress>(p => Work(title, $"{p.Done:N0} / {p.Total:N0} 张，全部在这台电脑上完成",
            p.Total == 0 ? 100 : 100.0 * p.Done / p.Total));
        var result = await Task.Run(() =>
        {
            _recognizer ??= new Recognizer(modelDir);
            return new AnalysisService(library, _recognizer, id).RunAsync(AssetGrouper.Group(files), DateTime.Now, progress, ct);
        }, ct);
        _thumbs = new ThumbCache();
        _photos = result.Select(p => new PhotoVm(p, library.ThumbPath(p.PrimaryHash), _thumbs, this)).ToList();
        BuildCategories();
    }

    private void CheckSpace(IReadOnlyList<DeviceFile> files)
    {
        var known = _library!.Backups(_source!.Id);
        var need = files.Where(f => !known.ContainsKey(f.Path)).Sum(f => f.Size);
        var root = Path.GetPathRoot(_library.Root);
        if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\")) return; // 网络位置查不到剩余空间
        var free = new DriveInfo(root).AvailableFreeSpace;
        if (need + (500L << 20) > free)
            throw new InvalidOperationException($"磁盘空间不够：需要约 {Names.Bytes(need)}，只剩 {Names.Bytes(free)}。请换一个备份位置。");
    }

    [RelayCommand]
    private void Cancel()
    {
        Cancelling = true;
        _cts?.Cancel();
    }

    // ---- 挑选 ----
    public ObservableCollection<CategoryVm> Categories { get; } = [];
    public ObservableCollection<RowVm> Rows { get; } = [];
    [ObservableProperty] private string _backupSummary = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasWarning))] private string _warning = "";
    public bool HasWarning => Warning.Length > 0;
    [ObservableProperty] private string _note = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ListTitle), nameof(CanSelectAll), nameof(ListHint))]
    private CategoryVm? _category;

    public string ListTitle => Category == null ? "没有可显示的照片" : $"{Category.Name}　{Category.Count} 张，{Category.Size}";
    public bool CanSelectAll => Category is { Bucket: not (Bucket.Keep or Bucket.Unsure) };
    public string ListHint => Category?.Bucket switch
    {
        Bucket.Junk => "完全重复的照片已经自动勾选，每组会保留一张。其余请看过再决定。",
        Bucket.Expired => "这些信息多半已经用不上。不到 30 天的没有列在这里。",
        Bucket.Trim => "相似照片每组推荐保留最好的一张。“全选”不会勾选有人脸的照片。",
        Bucket.Unsure => "程序拿不准，所以不建议删除。需要的话可以逐张勾选。",
        _ => "这些照片建议保留。数据线读不到“个人收藏”标记，删除前请留意。"
    };

    public int SelectedCount => _photos.Count(p => p.Selected);
    public string SelectedText
    {
        get
        {
            var s = _photos.Where(p => p.Selected).ToList();
            return s.Count == 0 ? "还没有选中照片" : $"已选 {s.Count:N0} 张，可释放 {Names.Bytes(s.Sum(p => p.Photo.Asset.Size))}";
        }
    }

    private void BuildCategories()
    {
        var keep = Category;
        Categories.Clear();
        foreach (var b in _photos.GroupBy(p => p.Photo.Verdict.Bucket).OrderBy(g => g.Key))
        {
            Categories.Add(new CategoryVm(b.Key, null, b.ToList()));
            foreach (var c in b.GroupBy(p => p.Photo.Verdict.Category).OrderBy(g => g.Key))
                Categories.Add(new CategoryVm(b.Key, c.Key, c.ToList()));
        }
        Category = Categories.FirstOrDefault(c => keep != null && c.Bucket == keep.Bucket && c.Category == keep.Category)
                   ?? Categories.FirstOrDefault(c => !c.IsHeader);
        SelectionChanged();
    }

    partial void OnCategoryChanged(CategoryVm? value) => BuildRows();

    public void SetColumns(int n)
    {
        n = Math.Clamp(n, 1, 12);
        if (n == _columns) return;
        _columns = n;
        BuildRows();
    }

    private void BuildRows()
    {
        Rows.Clear();
        if (Category == null) return;
        if (Category.ByGroup)
        {
            var ids = Category.Photos.Select(p => p.Photo.Group).ToHashSet();
            var i = 0;
            foreach (var g in _photos.Where(p => ids.Contains(p.Photo.Group)).GroupBy(p => p.Photo.Group)
                         .OrderByDescending(g => g.Where(p => !p.IsBest).Sum(p => p.Photo.Asset.Size)))
            {
                var m = g.OrderByDescending(p => p.IsBest).ThenBy(p => p.Photo.TakenAt).ToList();
                Rows.Add(new GroupRow($"第 {++i} 组　{m.Count} 张，可省 {Names.Bytes(m.Where(p => !p.IsBest).Sum(p => p.Photo.Asset.Size))}", m));
                AddCards(m);
            }
        }
        else AddCards(Category.Photos.OrderByDescending(p => IsBig(p) ? p.Photo.Asset.Size : 0).ThenByDescending(p => p.Photo.TakenAt));

        static bool IsBig(PhotoVm p) => p.Photo.Verdict.Category == Core.Analysis.Category.LargeVideo;
        void AddCards(IEnumerable<PhotoVm> list) { foreach (var c in list.Chunk(_columns)) Rows.Add(new CardsRow(c)); }
    }

    public void SelectionChanged()
    {
        if (_bulk) return;
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectedText));
        AskDeleteCommand.NotifyCanExecuteChanged();
    }

    private void Bulk(Action a)
    {
        _bulk = true;
        try { a(); } finally { _bulk = false; }
        SelectionChanged();
    }

    [RelayCommand]
    private void SelectAll() => Bulk(() =>
    {
        foreach (var p in Category?.Photos ?? [])
            if (p.CanSelect && !p.IsBest && !p.Photo.Verdict.Guarded) p.Selected = true;
    });

    [RelayCommand]
    private void SelectNone() => Bulk(() => { foreach (var p in Category?.Photos ?? []) p.Selected = false; });

    // ---- 大图预览 ----
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasPreview))] private PhotoVm? _preview;
    [ObservableProperty] private Bitmap? _previewImage;
    public bool HasPreview => Preview != null;

    public async void RequestPreview(PhotoVm p)
    {
        Preview = p;
        PreviewImage = null;
        if (p.IsVideo || _library == null || _source == null) return;
        var library = _library;
        var id = _source.Id;
        try
        {
            var bmp = await Task.Run(() =>
            {
                var rec = library.Backups(id)[p.Photo.Asset.Primary.Path];
                return new Bitmap(new MemoryStream(ImageLoader.Preview(library.FullPath(rec), 1600)));
            });
            if (Preview == p) PreviewImage = bmp;
        }
        catch (Exception e) { CrashLog.Write(e); }
    }

    [RelayCommand]
    private void ClosePreview() { Preview = null; PreviewImage = null; }

    // ---- 删除 ----
    [ObservableProperty] private bool _confirming;
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(DeleteCommand))] private bool _confirmed;
    [ObservableProperty] private string _confirmTitle = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasConfirmWarning))] private string _confirmWarning = "";
    public bool HasConfirmWarning => ConfirmWarning.Length > 0;

    private bool AnySelected => SelectedCount > 0;

    [RelayCommand(CanExecute = nameof(AnySelected))]
    private void AskDelete()
    {
        var s = _photos.Where(p => p.Selected).ToList();
        ConfirmTitle = $"从 iPhone 删除 {s.Count:N0} 张照片？";
        var faces = s.Count(p => p.Photo.Features?.Faces > 0);
        var keep = s.Count(p => p.Photo.Verdict.Bucket == Bucket.Keep);
        // 整组都选中意味着手机上一张不留。
        var whole = _photos.Where(p => p.Photo.Group > 0).GroupBy(p => p.Photo.Group).Count(g => g.All(p => p.Selected));
        var notes = new List<string>();
        if (faces > 0) notes.Add($"其中 {faces:N0} 张里有人脸");
        if (keep > 0) notes.Add($"{keep:N0} 张是程序建议保留的");
        if (whole > 0) notes.Add($"{whole:N0} 组重复或相似照片会一张不留");
        ConfirmWarning = notes.Count == 0 ? "" : string.Join("；", notes) + "。";
        Confirmed = false;
        Confirming = true;
    }

    [RelayCommand] private void CancelDelete() => Confirming = false;

    [ObservableProperty] private string _resultTitle = "";
    [ObservableProperty] private string _resultDetail = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasStopReason))] private string _stopReason = "";
    public bool HasStopReason => StopReason.Length > 0;
    public ObservableCollection<string> Failures { get; } = [];
    public bool HasFailures => Failures.Count > 0;

    [RelayCommand(CanExecute = nameof(Confirmed))]
    private async Task DeleteAsync()
    {
        Confirming = false;
        Cleaning = true;
        Error = "";
        Screen = Screen.Working;
        var ct = NewToken();
        using var awake = new KeepAwake();
        const string title = "正在从 iPhone 删除";
        try
        {
            Work(title, "请保持 iPhone 解锁，不要拔线", null);
            var chosen = _photos.Where(p => p.Selected).Select(p => p.Photo).ToList();
            var source = _source!;
            var library = _library!;
            var progress = Throttled<CleanupProgress>(p => Work(title, $"{p.Done:N0} / {p.Total:N0}　{p.Current}",
                p.Done == 0 ? null : 100.0 * p.Done / p.Total));
            var r = await Task.Run(() => new CleanupService(source, library).RunAsync(chosen, progress, ct), CancellationToken.None);

            var gone = r.Deleted.ToHashSet();
            _photos = _photos.Where(p => !gone.Contains(p.Photo)).ToList();
            BuildCategories();
            ResultTitle = r.Deleted.Count == 0 ? "没有删除任何照片" : $"已删除 {r.Deleted.Count:N0} 张，释放 {Names.Bytes(r.FreedBytes)}";
            ResultDetail = r.Deleted.Count == 0 ? "手机上的照片没有变化。"
                : $"备份仍在 {library.Root}。如果手机显示的剩余空间没有马上变化，等几分钟再看。";
            StopReason = r.StoppedBecause ?? "";
            Failures.Clear();
            foreach (var f in r.Failures.Take(200)) Failures.Add($"{f.Photo.Asset.Primary.Name}：{f.Reason}");
            OnPropertyChanged(nameof(HasFailures));
            Screen = Screen.Done;
        }
        catch (Exception e)
        {
            Fail(e);
            // 分析结果还在，回到挑选界面即可。
            if (_photos.Count > 0) Screen = Screen.Review;
        }
        finally { Cleaning = false; }
    }

    [RelayCommand] private void BackToReview() => Screen = Screen.Review;

    [RelayCommand]
    private void Restart()
    {
        CloseSource();
        Devices.Clear();
        Device = null;
        Screen = Screen.Connect;
    }

    /// <summary>导出选中的照片；没有选中时导出当前分类。</summary>
    public async Task ExportAsync(string path)
    {
        var list = _photos.Where(p => p.Selected).Select(p => p.Photo).ToList();
        try
        {
            await Task.Run(() => DeletionListExporter.Write(path, list, _library!));
            Note = $"清单已保存到 {path}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Error = "清单没有保存成功：" + e.Message; }
    }

    // ---- 工具 ----
    private CancellationToken NewToken()
    {
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        Cancelling = false;
        return _cts.Token;
    }

    private void Work(string title, string detail, double? percent)
    {
        WorkTitle = title;
        WorkDetail = detail;
        WorkUnknown = percent == null;
        WorkPercent = percent ?? 0;
    }

    /// <summary>进度可能每秒上千次，界面每 80 毫秒更新一次就够。必须在界面线程创建。</summary>
    private static IProgress<T> Throttled<T>(Action<T> show)
    {
        IProgress<T> ui = new Progress<T>(show);
        long last = 0;
        return new Relay<T>(v =>
        {
            var now = Environment.TickCount64;
            var prev = Interlocked.Read(ref last);
            if (now - prev >= 80 && Interlocked.CompareExchange(ref last, now, prev) == prev) ui.Report(v);
        });
    }

    private sealed class Relay<T>(Action<T> f) : IProgress<T> { public void Report(T value) => f(value); }

    private static Exception Root(Exception e)
    {
        while (e is AggregateException && e.InnerException != null) e = e.InnerException;
        return e;
    }

    private void Fail(Exception e)
    {
        Screen = Screen.Connect;
        if (Root(e) is OperationCanceledException) { Error = "已取消。已经备份好的照片会保留，下次从这里继续。"; return; }
        CrashLog.Write(e);
        Error = Root(e).Message;
    }

    private void CloseSource()
    {
        _source?.Dispose();
        _source = null;
    }

    public void Dispose()
    {
        _cts?.Cancel();
        CloseSource();
        _library?.Dispose();
        _recognizer?.Dispose();
    }
}
