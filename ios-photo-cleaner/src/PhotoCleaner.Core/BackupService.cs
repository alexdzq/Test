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
                    await CopyOneAsync(f, ct);
                    copied++;
                }
                catch (OperationCanceledException) { throw; }
                catch (BackupRejectedException e) { failures.Add(new BackupFailure(f, e.Message, e.SizeMismatch)); }
                catch (Exception e)
                {
                    // 单个文件读不出来就跳过；整台设备断开则停下，已完成的部分保留。
                    if (!await IsAliveAsync(f, ct))
                        throw new IOException("与手机的连接断开了。重新连接后再点“开始备份”，会从中断处继续。", e);
                    failures.Add(new BackupFailure(f, "读取失败：" + e.Message, false));
                }
            }
            bytes += f.Size;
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

    private async Task CopyOneAsync(DeviceFile f, CancellationToken ct)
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

            // 解不开的图片仍然备份，但会标记出来，不建议删除。
            var decodable = !f.IsImage || ImageLoader.CanDecode(tmp);
            var rel = ChooseLocalPath(f, written);
            var dest = Path.Combine(library.Root, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            if (!File.Exists(dest))
            {
                File.Move(tmp, dest);
                try { File.SetLastWriteTime(dest, f.Created); } catch (Exception e) when (e is IOException or ArgumentException) { }
            }
            library.SaveBackup(source.Id, new BackupRecord(f, rel, written, decodable));
        }
        finally
        {
            File.Delete(tmp);
        }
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
