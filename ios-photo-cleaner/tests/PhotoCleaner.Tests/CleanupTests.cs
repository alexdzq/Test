using PhotoCleaner.Core;

namespace PhotoCleaner.Tests;

public class CleanupTests
{
    private static async Task<World> Ready(int n = 3)
    {
        var w = new World();
        string[] colors = ["red", "blue", "green", "white", "black"];
        for (var i = 0; i < n; i++) w.AddImage($"100APPLE/IMG_000{i}.JPG", colors[i]);
        await w.Backup();
        return w;
    }

    [Fact]
    public async Task Deletes_verified_photos_and_logs()
    {
        using var w = await Ready();
        var sel = await w.Selected();
        var r = await w.Cleanup().RunAsync(sel, null, default);
        Assert.Equal(3, r.Deleted.Count);
        Assert.Null(r.StoppedBecause);
        Assert.Equal(sel.Sum(s => s.Asset.Size), r.FreedBytes);
        Assert.Empty(await w.Files());
        Assert.Equal(3, w.Library.DeletionCount());
    }

    [Fact]
    public async Task Live_photo_deletes_both_files()
    {
        using var w = new World();
        w.AddImage("A/IMG_0001.JPG");
        w.Add("A/IMG_0001.MOV", [1, 2, 3]);
        await w.Backup();
        Assert.Single((await w.Cleanup().RunAsync(await w.Selected(), null, default)).Deleted);
        Assert.Empty(await w.Files());
    }

    [Fact]
    public async Task Stops_after_first_photo_when_phone_ignores_delete()
    {
        using var w = await Ready();
        w.Source.IgnoreDelete = true;
        var r = await w.Cleanup().RunAsync(await w.Selected(), null, default);
        Assert.Empty(r.Deleted);
        Assert.Equal(CleanupService.CannotDelete, r.StoppedBecause);
        Assert.Equal(1, w.Source.Deletes);
        Assert.Equal(0, w.Library.DeletionCount());
    }

    [Fact]
    public async Task Refuses_when_local_backup_missing_or_changed()
    {
        using var w = await Ready(2);
        var sel = await w.Selected();
        var recs = w.Library.Backups(w.Source.Id).Values.Select(w.Library.FullPath).ToList();
        File.Delete(recs[0]);
        File.AppendAllText(recs[1], "x");
        var r = await w.Cleanup().RunAsync(sel, null, default);
        Assert.Equal(2, r.Failures.Count);
        Assert.Equal(0, w.Source.Deletes);
        Assert.Equal(2, (await w.Files()).Count);
    }

    [Fact]
    public async Task Refuses_when_new_sibling_or_edit_not_backed_up()
    {
        using var w = await Ready(2);
        var sel = await w.Selected();
        w.AddImage("100APPLE/IMG_E0000.JPG", "pink");
        w.AddImage("100APPLE/IMG_0001.JPG", "yellow", new DateTime(2026, 6, 1));
        var r = await w.Cleanup().RunAsync(sel, null, default);
        Assert.Equal(2, r.Failures.Count);
        Assert.Equal(0, w.Source.Deletes);
    }

    [Fact]
    public async Task Refuses_undecodable_photo()
    {
        using var w = new World();
        w.Add("A/IMG_0001.JPG", "garbage"u8.ToArray());
        await w.Backup();
        Assert.Single((await w.Cleanup().RunAsync(await w.Selected(), null, default)).Failures);
        Assert.Equal(0, w.Source.Deletes);
    }

    [Fact]
    public async Task Disconnect_midway_keeps_record_of_what_was_deleted()
    {
        using var w = await Ready();
        w.Source.DisconnectAfterDeletes = 1;
        var r = await w.Cleanup().RunAsync(await w.Selected(), null, default);
        Assert.Single(r.Deleted);
        Assert.Contains("断开", r.StoppedBecause);
        Assert.Equal(1, w.Library.DeletionCount());
    }

    [Fact]
    public async Task Cancel_before_start_deletes_nothing()
    {
        using var w = await Ready();
        var cts = new CancellationTokenSource();
        var sel = await w.Selected();
        cts.Cancel();
        var r = await w.Cleanup().RunAsync(sel, null, cts.Token);
        Assert.Empty(r.Deleted);
        Assert.Equal(0, w.Source.Deletes);
    }

    [Fact]
    public async Task Refuses_when_part_of_live_photo_is_missing_from_listing()
    {
        using var w = new World();
        w.AddImage("A/IMG_0001.JPG");
        w.Add("A/IMG_0001.MOV", [1, 2, 3]);
        await w.Backup();
        var sel = await w.Selected();
        File.Delete(Path.Combine(w.Phone, "A", "IMG_0001.MOV"));
        Assert.Single((await w.Cleanup().RunAsync(sel, null, default)).Failures);
        Assert.Equal(0, w.Source.Deletes);
    }
}
