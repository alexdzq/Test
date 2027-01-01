using PhotoCleaner.Core.Analysis;
using PhotoCleaner.Core.Data;

namespace PhotoCleaner.Core;

public sealed record CleanupProgress(int Done, int Total, string Current);

public sealed record CleanupFailure(AnalyzedPhoto Photo, string Reason);

public sealed record CleanupResult(
    IReadOnlyList<AnalyzedPhoto> Deleted, long FreedBytes, IReadOnlyList<CleanupFailure> Failures, string? StoppedBecause);

/// <summary>唯一会从手机删除照片的地方。任何一项核对不通过就不删。</summary>
public sealed class CleanupService(IPhotoSource source, Library library)
{
    public const string CannotDelete =
        "手机不允许从电脑删除照片，已停止，没有继续尝试。最常见的原因是开启了“iCloud 照片”。请导出待删清单，在手机上删除。";

    /// <summary>手机处理删除需要一点时间，最多等这么久。</summary>
    public TimeSpan VerifyTimeout { get; init; } = TimeSpan.FromSeconds(6);

    public async Task<CleanupResult> RunAsync(IReadOnlyList<AnalyzedPhoto> selected,
        IProgress<CleanupProgress>? progress, CancellationToken ct)
    {
        var deleted = new List<AnalyzedPhoto>();
        var failures = new List<CleanupFailure>();
        long freed = 0;
        string? stop = null;

        // 重新列一遍手机上的文件：备份之后可能又编辑过，多出同编号的新文件。
        progress?.Report(new CleanupProgress(0, selected.Count, "正在重新核对手机上的照片…"));
        var current = (await source.ListAsync(null, ct)).ToLookup(AssetGrouper.NumberKey);
        var backups = library.Backups(source.Id);
        var refusedInARow = 0;

        for (var i = 0; i < selected.Count && stop == null; i++)
        {
            if (ct.IsCancellationRequested) { stop = "已取消。"; break; }
            var photo = selected[i];
            progress?.Report(new CleanupProgress(i, selected.Count, photo.Asset.Primary.Name));

            if (await CheckAsync(photo, current, backups, ct) is { } problem)
            {
                failures.Add(new CleanupFailure(photo, problem));
                continue;
            }

            var gone = true;
            try
            {
                foreach (var f in photo.Asset.Files)
                {
                    // 删除实况照片的图片后，手机可能已连带删掉它的视频。
                    if (await source.StatAsync(f.Path, ct) is { } now)
                    {
                        if (!Library.SameFile(now, f)) { gone = false; break; }
                        await source.DeleteAsync(f.Path, ct);
                    }
                    if (!await WaitGoneAsync(f.Path, ct)) { gone = false; break; }
                    library.LogDeletion(source.Id, backups[f.Path], photo.Verdict.Reason);
                    freed += f.Size;
                }
            }
            catch (OperationCanceledException) { stop = "已取消。"; failures.Add(new CleanupFailure(photo, "取消时正在处理，可能只删除了一部分")); break; }
            catch (Exception e)
            {
                if (!await IsConnectedAsync(photo.Asset.Key))
                {
                    stop = "与手机的连接断开了。已删除的部分有记录，重新连接后可以继续。";
                    failures.Add(new CleanupFailure(photo, "连接断开，结果未知"));
                    break;
                }
                failures.Add(new CleanupFailure(photo, "手机拒绝删除：" + e.Message));
                if (deleted.Count == 0 || ++refusedInARow >= 3) stop = CannotDelete;
                continue;
            }

            if (gone)
            {
                deleted.Add(photo);
                refusedInARow = 0;
            }
            else
            {
                failures.Add(new CleanupFailure(photo, "发出删除后，照片仍在手机上"));
                if (deleted.Count == 0 || ++refusedInARow >= 3) stop = CannotDelete;
            }
        }
        progress?.Report(new CleanupProgress(deleted.Count, selected.Count, ""));
        return new CleanupResult(deleted, freed, failures, stop);
    }

    private async Task<string?> CheckAsync(AnalyzedPhoto photo, ILookup<string, DeviceFile> current,
        Dictionary<string, BackupRecord> backups, CancellationToken ct)
    {
        var onPhone = current[AssetGrouper.NumberKey(photo.Asset.Primary)].ToList();
        if (onPhone.Count == 0) return "手机上已经没有这张照片";
        // 列表少了文件，可能是手机没读全；此时不能确定状态，宁可不删。
        if (photo.Asset.Files.Any(f => onPhone.All(o => o.Path != f.Path)))
            return "手机上的文件与备份时不一致，请重新备份";
        foreach (var f in onPhone)
        {
            if (!backups.TryGetValue(f.Path, out var b)) return $"{f.Name} 还没有备份";
            if (!Library.SameFile(b.File, f)) return $"{f.Name} 在备份之后有改动，请重新备份";
            if (!b.Decodable) return $"{f.Name} 的备份无法打开";
            var local = library.FullPath(b);
            if (!File.Exists(local)) return $"电脑上的备份 {b.LocalPath} 不见了";
            if (await BackupService.HashAsync(local, ct) != b.Sha256) return $"电脑上的备份 {b.LocalPath} 已被改动。把它移走后重新备份即可";
        }
        return null;
    }

    private async Task<bool> WaitGoneAsync(string path, CancellationToken ct)
    {
        var until = DateTime.UtcNow + VerifyTimeout;
        while (await source.StatAsync(path, ct) != null)
        {
            if (DateTime.UtcNow >= until) return false;
            await Task.Delay(200, ct);
        }
        return true;
    }

    private async Task<bool> IsConnectedAsync(string path)
    {
        try { await source.StatAsync(path, CancellationToken.None); return true; }
        catch { return false; }
    }
}
