using PhotoCleaner.Core;

namespace PhotoCleaner.Tests;

public class BackupTests
{
    [Fact]
    public async Task Copies_by_year_month_then_skips_next_time()
    {
        using var w = new World();
        var p = w.AddImage("100APPLE/IMG_0001.JPG");
        Assert.Equal((1, 0), ((await w.Backup()) is var r ? (r.Copied, r.Skipped) : default));
        Assert.True(File.Exists(Path.Combine(w.Library.Root, "2026", "05", "IMG_0001.JPG")));
        Assert.True(w.Library.Backups(w.Source.Id)[p].Decodable);

        w.AddImage("100APPLE/IMG_0002.JPG");
        r = await w.Backup();
        Assert.Equal((1, 1), (r.Copied, r.Skipped));
    }

    [Fact]
    public async Task Same_name_different_content_never_overwrites()
    {
        using var w = new World();
        var a = w.AddImage("100APPLE/IMG_0001.JPG", "red");
        var b = w.AddImage("101APPLE/IMG_0001.JPG", "blue");
        await w.Backup();
        var m = w.Library.Backups(w.Source.Id);
        Assert.NotEqual(m[a].LocalPath, m[b].LocalPath);
        foreach (var r in m.Values) Assert.Equal(r.Sha256, await BackupService.HashAsync(w.Library.FullPath(r), default));
    }

    [Fact]
    public async Task Size_mismatch_is_rejected_and_flagged()
    {
        using var w = new World();
        w.AddImage("100APPLE/IMG_0001.JPG");
        w.Source.OnDownload = (_, t) => t.WriteAsync(new byte[] { 1, 2, 3 }).AsTask();
        var f = Assert.Single((await w.Backup()).Failures);
        Assert.True(f.SizeMismatch);
        Assert.Empty(w.Library.Backups(w.Source.Id));
        Assert.Empty(Directory.GetFiles(Path.Combine(w.Library.DataDir, "partial")));
    }

    [Fact]
    public async Task Unplug_keeps_finished_files_and_resumes()
    {
        using var w = new World();
        for (var i = 1; i <= 3; i++) w.AddImage($"100APPLE/IMG_000{i}.JPG", i == 1 ? "red" : i == 2 ? "blue" : "green");
        var inner = new FolderPhotoSource(w.Phone);
        w.Source.OnDownload = async (f, t) =>
        {
            if (f.Name == "IMG_0002.JPG")
            {
                await t.WriteAsync(new byte[] { 0xFF });
                w.Source.Disconnected = true;
                throw new IOException("unplugged");
            }
            await inner.DownloadAsync(f, t, default);
        };
        var e = await Assert.ThrowsAsync<IOException>(w.Backup);
        Assert.Contains("断开", e.Message);
        Assert.Single(w.Library.Backups(w.Source.Id));

        w.Source.OnDownload = null;
        w.Source.Disconnected = false;
        var r = await w.Backup();
        Assert.Equal((2, 1), (r.Copied, r.Skipped));
    }

    [Fact]
    public async Task Corrupt_image_is_backed_up_but_marked()
    {
        using var w = new World();
        var bad = w.Add("100APPLE/IMG_0001.JPG", "not an image"u8.ToArray());
        w.AddImage("100APPLE/IMG_0002.JPG");
        var r = await w.Backup();
        Assert.Equal(2, r.Copied);
        Assert.False(w.Library.Backups(w.Source.Id)[bad].Decodable);
    }

    [Fact]
    public async Task Missing_local_copy_is_copied_again()
    {
        using var w = new World();
        var p = w.AddImage("100APPLE/IMG_0001.JPG");
        await w.Backup();
        File.Delete(w.Library.FullPath(w.Library.Backups(w.Source.Id)[p]));
        Assert.Equal(1, (await w.Backup()).Copied);
    }

    [Fact]
    public async Task Tampered_local_copy_with_same_size_is_not_trusted_for_new_file()
    {
        using var w = new World();
        var p = w.AddImage("100APPLE/IMG_0001.JPG");
        await w.Backup();
        var local = w.Library.FullPath(w.Library.Backups(w.Source.Id)[p]);
        var bytes = File.ReadAllBytes(local);
        bytes[^3] ^= 0xFF;
        File.WriteAllBytes(local, [.. bytes, 0]);
        await w.Backup();
        var rec = w.Library.Backups(w.Source.Id)[p];
        Assert.Equal(rec.Sha256, await BackupService.HashAsync(w.Library.FullPath(rec), default));
    }
}
