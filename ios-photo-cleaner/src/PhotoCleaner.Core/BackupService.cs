using System.Security.Cryptography;
using PhotoCleaner.Core.Analysis;
using PhotoCleaner.Core.Data;

namespace PhotoCleaner.Core;

public sealed record BackupProgress(int Done, int Total, long BytesDone, long BytesTotal, string Current);

public sealed record BackupFailure(DeviceFile File, string Reason, bool SizeMismatch);

public sealed record BackupResult(int Copied, int Skipped, IReadOnlyList<BackupFailure> Failures);

public sealed class BackupService(IPhotoSource source, Library library)
{
    public async Task<BackupResult> RunAsync(IReadOnlyList<DeviceFile> files,
        IProgress<BackupProgress>? progress, CancellationToken ct)
    {
        var known = library.Backups(source.Id);
        var failures = new List<BackupFailure>();
        int copied = 0, skipped = 0;
        long total = files.Sum(f => f.Size), bytes = 0;
        // 解码检查较慢（HEIC 每张约三分之一秒），与后面的复制同时进行。
        using var slots = new SemaphoreSlim(Math.Max(1, Environment.ProcessorCount - 1));
        var checks = new List<Task>();
        try
        {
            for (var i = 0; i < files.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var f = files[i];
                progress?.Report(new BackupProgress(i, files.Count, bytes, total, f.Name));
                if (known.TryGetValue(f.Path, out var old) && Library.SameFile(old.File, f)
                    && new FileInfo(library.FullPath(old)) is { Exists: true } fi && fi.Length == f.Size)
                {
                    skipped++;
                }
                else
                {
                    try
                    {
                        var (rel, sha) = await CopyOneAsync(f, ct);
                        await slots.WaitAsync(ct);
                        checks.Add(Task.Run(() =>
                        {
                            try { Register(f, rel, sha); }
                            finally { slots.Release(); }
                        }, CancellationToken.None));
                        copied++;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (BackupRejectedException e) { failures.Add(new BackupFailure(f, e.Message, e.SizeMismatch)); }
                    catch (Exception e)
                    {
                        // 单个文件读不出来就跳过；整台设备断开则停下，已完成的部分保留。
                        if (!await IsAliveAsync(f, ct))
                            throw new IOException("与手机的连接断开了。重新连接后再点“开始备份”，会从中断处继续。", e);
                        failures.Add(new BackupFailure(f, "没有备份成功：" + e.Message, false));
                    }
                }
                bytes += f.Size;
            }
        }
        finally
        {
            // 无论正常结束、取消还是断线，已复制的文件都要登记完，下次才能接着来。
            await Task.WhenAll(checks);
        }
        progress?.Report(new BackupProgress(files.Count, files.Count, total, total, ""));
        return new BackupResult(copied, skipped, failures);
    }

    private async Task<bool> IsAliveAsync(DeviceFile f, CancellationToken ct)
    {
        try { await source.StatAsync(f.Path, ct); return true; }
        catch (OperationCanceledException) { throw; }
        catch { return false; }
    }

    private async Task<(string LocalPath, string Sha256)> CopyOneAsync(DeviceFile f, CancellationToken ct)
    {
        var tmpDir = Path.Combine(library.DataDir, "partial");
        Directory.CreateDirectory(tmpDir);
        var tmp = Path.Combine(tmpDir, Guid.NewGuid().ToString("N") + f.Ext);
        try
        {
            string written;
            await using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write))
            using (var sha = SHA256.Create())
            {
                await using (var cs = new CryptoStream(fs, sha, CryptoStreamMode.Write, leaveOpen: true))
                    await source.DownloadAsync(f, cs, ct);
                fs.Flush(flushToDisk: true);
                written = Convert.ToHexString(sha.Hash!).ToLowerInvariant();
            }

            var len = new FileInfo(tmp).Length;
            if (len != f.Size)
                throw new BackupRejectedException($"大小与手机上不一致（手机 {f.Size:N0}，电脑 {len:N0} 字节）", true);
            if (await HashAsync(tmp, ct) != written)
                throw new BackupRejectedException("写入电脑后重新读取，内容不一致，请检查硬盘", false);

            var rel = ChooseLocalPath(f, written);
            var dest = Path.Combine(library.Root, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            if (!File.Exists(dest))
            {
                File.Move(tmp, dest);
                try { File.SetLastWriteTime(dest, f.Created); } catch (Exception e) when (e is IOException or ArgumentException) { }
            }
            return (rel, written);
        }
        finally
        {
            File.Delete(tmp);
        }
    }

    private void Register(DeviceFile f, string rel, string sha)
    {
        // 解不开的图片仍然备份，但会标记出来，不允许删除。
        var full = Path.Combine(library.Root, rel.Replace('/', Path.DirectorySeparatorChar));
        var decodable = !f.IsImage || ImageLoader.CanDecode(full);
        library.SaveBackup(source.Id, new BackupRecord(f, rel, sha, decodable));
    }

    /// <summary>年/月/文件名；同名但内容不同时加上哈希前缀，绝不覆盖已有文件。</summary>
    private string ChooseLocalPath(DeviceFile f, string sha)
    {
        var dir = $"{f.Created:yyyy}/{f.Created:MM}";
        var safe = string.Concat(f.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        foreach (var name in new[]
                 {
                     safe,
                     $"{Path.GetFileNameWithoutExtension(safe)}_{sha[..8]}{f.Ext}",
                     $"{Path.GetFileNameWithoutExtension(safe)}_{sha}{f.Ext}"
                 })
        {
            var full = Path.Combine(library.Root, $"{f.Created:yyyy}", $"{f.Created:MM}", name);
            if (!File.Exists(full) || HashAsync(full, CancellationToken.None).GetAwaiter().GetResult() == sha)
                return $"{dir}/{name}";
        }
        throw new BackupRejectedException("电脑上已有同名的损坏文件", false);
    }

    public static async Task<string> HashAsync(string path, CancellationToken ct)
    {
        await using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, true);
        return Convert.ToHexString(await SHA256.HashDataAsync(s, ct)).ToLowerInvariant();
    }

    private sealed class BackupRejectedException(string message, bool sizeMismatch) : Exception(message)
    {
        public bool SizeMismatch { get; } = sizeMismatch;
    }
}
