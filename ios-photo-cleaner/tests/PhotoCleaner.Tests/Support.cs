using ImageMagick;
using PhotoCleaner.Core;
using PhotoCleaner.Core.Analysis;
using PhotoCleaner.Core.Data;

namespace PhotoCleaner.Tests;

public static class Fx
{
    public static readonly string Dir = Path.Combine(AppContext.BaseDirectory, "fixtures");
    public static readonly string Models = Path.Combine(AppContext.BaseDirectory, "models");
    public static string File(string n) => Path.Combine(Dir, n);
}

/// <summary>一台假手机加一个备份文件夹，测试结束后清理。</summary>
public sealed class World : IDisposable
{
    public string Base { get; } = Directory.CreateTempSubdirectory("pc-test-").FullName;
    public string Phone => Path.Combine(Base, "phone");
    public Library Library { get; }
    public FakePhone Source { get; }

    public World()
    {
        Directory.CreateDirectory(Phone);
        Library = new Library(Path.Combine(Base, "backup"));
        Source = new FakePhone(new FolderPhotoSource(Phone));
    }

    public string Add(string path, byte[] data, DateTime? at = null)
    {
        var full = Path.Combine(Phone, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        System.IO.File.WriteAllBytes(full, data);
        System.IO.File.SetLastWriteTime(full, at ?? new DateTime(2026, 5, 1, 10, 0, 0));
        return path.Replace('/', '\\');
    }

    public string AddImage(string path, string color = "red", DateTime? at = null)
    {
        using var img = new MagickImage(new MagickColor(color), 64, 64);
        return Add(path, img.ToByteArray(MagickFormat.Jpeg), at);
    }

    public async Task<List<DeviceFile>> Files() => [.. await Source.ListAsync(null, default)];
    public async Task<BackupResult> Backup() => await new BackupService(Source, Library).RunAsync(await Files(), null, default);

    /// <summary>不跑识别，把所有照片直接包装成已选中的状态。</summary>
    public async Task<List<AnalyzedPhoto>> Selected()
    {
        var b = Library.Backups(Source.Id);
        return AssetGrouper.Group(await Files()).Select(a => new AnalyzedPhoto
        {
            Asset = a, Hashes = a.Files.Select(f => b.TryGetValue(f.Path, out var r) ? r.Sha256 : "").ToList(), PrimaryHash = "",
            TakenAt = a.Primary.Created, Verdict = new Verdict(Bucket.Junk, Category.Blurry, Confidence.High, "测试")
        }).ToList();
    }

    public CleanupService Cleanup() => new(Source, Library) { VerifyTimeout = TimeSpan.FromMilliseconds(300) };

    public void Dispose()
    {
        Library.Dispose();
        Directory.Delete(Base, true);
    }
}

public sealed class FakePhone(FolderPhotoSource inner) : IPhotoSource
{
    public Func<DeviceFile, Stream, Task>? OnDownload;
    public bool IgnoreDelete, Disconnected;
    public int? DisconnectAfterDeletes;
    public int Downloads, Deletes;

    public string Id => inner.Id;
    public string Name => inner.Name;
    private void Alive() { if (Disconnected) throw new IOException("断开"); }

    public Task<IReadOnlyList<DeviceFile>> ListAsync(IProgress<int>? p, CancellationToken ct) { Alive(); return inner.ListAsync(p, ct); }

    public async Task DownloadAsync(DeviceFile f, Stream t, CancellationToken ct)
    {
        Alive();
        Downloads++;
        if (OnDownload != null) await OnDownload(f, t);
        else await inner.DownloadAsync(f, t, ct);
    }

    public Task<DeviceFile?> StatAsync(string path, CancellationToken ct) { Alive(); return inner.StatAsync(path, ct); }

    public Task DeleteAsync(string path, CancellationToken ct)
    {
        Alive();
        if (Deletes >= DisconnectAfterDeletes) { Disconnected = true; Alive(); }
        Deletes++;
        return IgnoreDelete ? Task.CompletedTask : inner.DeleteAsync(path, ct);
    }

    public void Dispose() { }
}
