using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PhotoCleaner.Core;
using PhotoCleaner.Core.Analysis;

namespace PhotoCleaner.App.ViewModels;

/// <summary>缩略图按需加载，只在内存里保留最近显示的若干张。</summary>
public sealed class ThumbCache(int capacity = 500)
{
    private readonly LinkedList<PhotoVm> _order = [];
    private readonly Dictionary<PhotoVm, LinkedListNode<PhotoVm>> _nodes = [];
    private readonly SemaphoreSlim _slots = new(4);

    /// <summary>只在界面线程调用。</summary>
    public async void Request(PhotoVm p)
    {
        if (_nodes.TryGetValue(p, out var n))
        {
            _order.Remove(n);
            _order.AddFirst(n);
            return;
        }
        _nodes[p] = _order.AddFirst(p);
        while (_order.Count > capacity)
        {
            var old = _order.Last!.Value;
            _order.RemoveLast();
            _nodes.Remove(old);
            old.ClearThumb();
        }
        await _slots.WaitAsync();
        try
        {
            if (!_nodes.ContainsKey(p)) return;
            var bmp = await Task.Run(() =>
            {
                try { return File.Exists(p.ThumbPath) ? new Bitmap(p.ThumbPath) : null; }
                catch (Exception) { return null; }
            });
            if (_nodes.ContainsKey(p)) p.SetThumb(bmp);
            else bmp?.Dispose();
        }
        finally { _slots.Release(); }
    }
}

public sealed partial class PhotoVm(AnalyzedPhoto photo, string thumbPath, ThumbCache cache, MainViewModel owner) : ObservableObject
{
    private Bitmap? _thumb;

    [ObservableProperty] private bool _selected = photo.Preselected;

    public AnalyzedPhoto Photo { get; } = photo;
    public string ThumbPath { get; } = thumbPath;
    public bool CanSelect => Photo.Verdict.Category != Category.Unreadable;
    public bool IsBest => Photo.IsBest;
    public bool IsVideo => Photo.Asset.Kind == AssetKind.Video;
    /// <summary>很长的截图显示完整画面，普通照片填满方格。</summary>
    public Avalonia.Media.Stretch ThumbStretch =>
        Photo.Features is { } f && Math.Max(f.Width, f.Height) > 1.6 * Math.Min(f.Width, f.Height)
            ? Avalonia.Media.Stretch.Uniform : Avalonia.Media.Stretch.UniformToFill;
    public string Title => $"{Photo.TakenAt:yyyy-MM-dd}　{Names.Bytes(Photo.Asset.Size)}";
    public string Reason => Photo.Verdict.Reason;
    public string Badge => Names.Of(Photo.Verdict.Confidence);
    public string Accessible => $"{Photo.Asset.Primary.Name}，{Photo.TakenAt:yyyy年M月d日}，{Reason}";

    public Bitmap? Thumb
    {
        get
        {
            cache.Request(this);
            return _thumb;
        }
    }

    public void SetThumb(Bitmap? b)
    {
        _thumb = b;
        OnPropertyChanged(nameof(Thumb));
    }

    public void ClearThumb()
    {
        var old = _thumb;
        _thumb = null;
        // 等界面不再引用后再释放。
        if (old != null) Dispatcher.UIThread.Post(old.Dispose, DispatcherPriority.Background);
    }

    partial void OnSelectedChanged(bool value) => owner.SelectionChanged();

    [RelayCommand]
    private void Toggle() { if (CanSelect) Selected = !Selected; }

    [RelayCommand]
    private void Preview() => owner.RequestPreview(this);
}

public abstract class RowVm;

public sealed class CardsRow(IReadOnlyList<PhotoVm> cards) : RowVm
{
    public IReadOnlyList<PhotoVm> Cards { get; } = cards;
}

public sealed partial class GroupRow(string title, IReadOnlyList<PhotoVm> members) : RowVm
{
    public string Title { get; } = title;

    /// <summary>用户点的是某一组，所以组里有人脸的也一并勾选；推荐的那张始终留下。</summary>
    [RelayCommand]
    private void SelectRest() { foreach (var m in members.Where(m => !m.IsBest && m.CanSelect)) m.Selected = true; }
}

public sealed partial class CategoryVm(Bucket bucket, Category? category, IReadOnlyList<PhotoVm> photos) : ObservableObject
{
    public Bucket Bucket { get; } = bucket;
    public Category? Category { get; } = category;
    public IReadOnlyList<PhotoVm> Photos { get; } = photos;
    public bool IsHeader => Category == null;
    public string Name => Category is { } c ? Names.Of(c) : Names.Of(Bucket);
    public string Count => Photos.Count.ToString("N0");
    public string Size => Names.Bytes(Photos.Sum(p => p.Photo.Asset.Size));
    public bool ByGroup => Category is Core.Analysis.Category.Similar or Core.Analysis.Category.ExactDuplicate;
}
