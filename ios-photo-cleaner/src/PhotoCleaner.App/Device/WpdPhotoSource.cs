#if WINDOWS
using System.Security.Cryptography;
using System.Text;
using MediaDevices;
using PhotoCleaner.Core;

namespace PhotoCleaner.App.Device;

public sealed class WpdDeviceFinder : IDeviceFinder
{
    public Task<IReadOnlyList<FoundDevice>> FindAsync() => Task.Run<IReadOnlyList<FoundDevice>>(() =>
        (MediaDeviceManager.Instance.GetDevices() ?? [])
        .Where(IsApple)
        .Select(d => new FoundDevice(d.DeviceId, NameOf(d), () => Task.Run<IPhotoSource>(() => new WpdPhotoSource(d))))
        .ToList());

    private static bool IsApple(MediaDevice d) =>
        // USB 厂商编号 05AC 是 Apple；名称可能被用户改过，不能只看名称。
        d.DeviceId.Contains("vid_05ac", StringComparison.OrdinalIgnoreCase)
        || (d.Manufacturer ?? "").Contains("Apple", StringComparison.OrdinalIgnoreCase);

    internal static string NameOf(MediaDevice d) =>
        new[] { d.FriendlyName, d.Description }.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) ?? "iPhone";
}

/// <summary>
/// 通过 Windows 便携设备接口访问 iPhone。
/// 注意：设备库按路径查找时会忽略读取错误，所以“文件是否还在”只按对象编号查询，
/// 只有设备明确答复“找不到”（FileNotFoundException）才算不存在，其余错误一律抛出。
/// </summary>
public sealed class WpdPhotoSource : IPhotoSource
{
    private readonly MediaDevice _device;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Dictionary<string, MediaFileInfo> _items = new(StringComparer.Ordinal);
    private HashSet<string> _ambiguous = [];

    public string Id { get; }
    public string Name { get; }

    public WpdPhotoSource(MediaDevice device)
    {
        _device = device;
        try { _device.Connect(MediaDeviceAccess.GenericRead | MediaDeviceAccess.GenericWrite); }
        catch (Exception)
        {
            // 手机不给写权限时仍可备份；之后删除会失败，并转为导出清单。
            _device.Connect(MediaDeviceAccess.GenericRead);
        }
        Name = WpdDeviceFinder.NameOf(device);
        var serial = string.IsNullOrWhiteSpace(device.SerialNumber) ? device.DeviceId : device.SerialNumber;
        // 数据库里只存序列号的哈希。
        Id = "iphone:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(serial)))[..16].ToLowerInvariant();
    }

    private async Task<T> Locked<T>(Func<T> f, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { return await Task.Run(f, ct); }
        finally { _gate.Release(); }
    }

    public Task<IReadOnlyList<DeviceFile>> ListAsync(IProgress<int>? found, CancellationToken ct) =>
        Locked<IReadOnlyList<DeviceFile>>(() =>
        {
            var items = new Dictionary<string, MediaFileInfo>(StringComparer.Ordinal);
            var ambiguous = new HashSet<string>(StringComparer.Ordinal);
            var list = new List<DeviceFile>();
            var todo = new Stack<MediaDirectoryInfo>();
            todo.Push(_device.GetRootDirectory());
            // 旧系统是“内部存储\DCIM\100APPLE”，新系统可能直接是“内部存储\202405__”，所以全部遍历。
            while (todo.TryPop(out var dir))
            {
                ct.ThrowIfCancellationRequested();
                foreach (var e in dir.EnumerateFileSystemInfos())
                {
                    ct.ThrowIfCancellationRequested();
                    if (e is MediaDirectoryInfo sub) { todo.Push(sub); continue; }
                    if (e is not MediaFileInfo file) continue;
                    var f = ToFile(file);
                    if (!MediaTypes.IsMedia(f.Ext)) continue;
                    if (items.ContainsKey(f.Path))
                    {
                        // 同一路径出现两次时照常备份，但无法保证按路径删对文件，所以两个都禁止删除。
                        ambiguous.Add(f.Path);
                        for (var n = 2; items.ContainsKey(f.Path); n++) f = f with { Path = $"{dir.FullName} ({n})\\{f.Name}" };
                        ambiguous.Add(f.Path);
                    }
                    items.Add(f.Path, file);
                    list.Add(f);
                    if (list.Count % 50 == 0) found?.Report(list.Count);
                }
            }
            if (!_device.IsConnected) throw new IOException("设备已断开");
            _items = items;
            _ambiguous = ambiguous;
            found?.Report(list.Count);
            return list;
        }, ct);

    private static DeviceFile ToFile(MediaFileInfo f) =>
        new(f.FullName, (long)f.Length, f.CreationTime ?? f.LastWriteTime ?? new DateTime(2000, 1, 1));

    private MediaFileInfo Item(string path) =>
        _items.TryGetValue(path, out var i) ? i : throw new IOException($"手机的文件列表里没有 {path}");

    public Task DownloadAsync(DeviceFile file, Stream target, CancellationToken ct) => Locked(() =>
    {
        using var s = Item(file.Path).OpenRead();
        var buf = new byte[1 << 20];
        int n;
        while ((n = s.Read(buf, 0, buf.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            target.Write(buf, 0, n);
        }
        return 0;
    }, ct);

    public Task<DeviceFile?> StatAsync(string path, CancellationToken ct) => Locked(() =>
    {
        var item = Item(path);
        try
        {
            item.Refresh();
            return ToFile(item) with { Path = path };
        }
        catch (FileNotFoundException) { return null; }
    }, ct);

    public Task DeleteAsync(string path, CancellationToken ct) => Locked(() =>
    {
        if (_ambiguous.Contains(path)) throw new IOException("手机上有同名文件，无法确定要删的是哪一个");
        _device.DeleteFile(path);
        return 0;
    }, ct);

    public void Dispose()
    {
        try { _device.Disconnect(); }
        catch (Exception) { /* 已经拔线时断开会报错，可以忽略 */ }
        _gate.Dispose();
    }
}
#endif
