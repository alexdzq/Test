using PhotoCleaner.Core;

namespace PhotoCleaner.App.Device;

/// <summary>找到的一台手机；Open 之后才真正连接。</summary>
public sealed record FoundDevice(string Id, string Name, Func<Task<IPhotoSource>> Open);

public interface IDeviceFinder
{
    Task<IReadOnlyList<FoundDevice>> FindAsync();
}

/// <summary>用 --demo 文件夹 启动时，把该文件夹当作手机。删除会真的删掉文件夹里的文件。</summary>
public sealed class DemoDeviceFinder(string folder) : IDeviceFinder
{
    public Task<IReadOnlyList<FoundDevice>> FindAsync() => Task.FromResult<IReadOnlyList<FoundDevice>>(
        Directory.Exists(folder)
            ? [new FoundDevice(folder, "演示文件夹", () => Task.FromResult<IPhotoSource>(new FolderPhotoSource(folder)))]
            : []);
}

public sealed class NoDeviceFinder : IDeviceFinder
{
    public Task<IReadOnlyList<FoundDevice>> FindAsync() => Task.FromResult<IReadOnlyList<FoundDevice>>([]);
}
