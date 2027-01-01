namespace PhotoCleaner.Core;

/// <summary>照片来源。真机由 Windows 便携设备接口实现，测试用普通文件夹实现。</summary>
public interface IPhotoSource : IDisposable
{
    string Id { get; }
    string Name { get; }
    Task<IReadOnlyList<DeviceFile>> ListAsync(IProgress<int>? found, CancellationToken ct);
    Task DownloadAsync(DeviceFile file, Stream target, CancellationToken ct);

    /// <summary>重新向设备查询该文件；已不存在时返回 null。设备断开时必须抛异常，不能返回 null。</summary>
    Task<DeviceFile?> StatAsync(string path, CancellationToken ct);
    Task DeleteAsync(string path, CancellationToken ct);
}

/// <summary>把本地文件夹当作手机，用于测试和演示。</summary>
public sealed class FolderPhotoSource(string root) : IPhotoSource
{
    private readonly string _root = Path.GetFullPath(root);
    public string Id => "folder:" + _root;
    public string Name => "演示文件夹";

    private string Full(string path) => Path.Combine(_root, path.Replace('\\', Path.DirectorySeparatorChar));

    private DeviceFile Make(string full)
    {
        var fi = new FileInfo(full);
        return new DeviceFile(Path.GetRelativePath(_root, full).Replace(Path.DirectorySeparatorChar, '\\'),
            fi.Length, fi.LastWriteTime);
    }

    private void RequireRoot()
    {
        if (!Directory.Exists(_root)) throw new IOException("设备已断开");
    }

    public Task<IReadOnlyList<DeviceFile>> ListAsync(IProgress<int>? found, CancellationToken ct)
    {
        RequireRoot();
        IReadOnlyList<DeviceFile> list = Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)
            .Where(f => MediaTypes.IsMedia(Path.GetExtension(f).ToLowerInvariant()))
            .Select(Make).OrderBy(f => f.Path, StringComparer.Ordinal).ToList();
        found?.Report(list.Count);
        return Task.FromResult(list);
    }

    public async Task DownloadAsync(DeviceFile file, Stream target, CancellationToken ct)
    {
        await using var s = File.OpenRead(Full(file.Path));
        await s.CopyToAsync(target, ct);
    }

    public Task<DeviceFile?> StatAsync(string path, CancellationToken ct)
    {
        RequireRoot();
        return Task.FromResult(File.Exists(Full(path)) ? Make(Full(path)) : null);
    }

    public Task DeleteAsync(string path, CancellationToken ct)
    {
        File.Delete(Full(path));
        return Task.CompletedTask;
    }

    public void Dispose() { }
}
