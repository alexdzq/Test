using ImageMagick;
using PhotoCleaner.Core;
using PhotoCleaner.Core.Analysis;

namespace PhotoCleaner.Tests;

public sealed class RecognizerFixture : IDisposable
{
    public Recognizer R { get; } = new(Fx.Models);
    public void Dispose() => R.Dispose();
}

/// <summary>用真实模型识别样图。</summary>
public class EndToEndTests(RecognizerFixture fx) : IClassFixture<RecognizerFixture>
{
    private static readonly DateTime Today = new(2026, 12, 31);

    private static byte[] Edit(string file, Action<MagickImage> f, MagickFormat fmt = MagickFormat.Jpeg, bool camera = true)
    {
        using var i = new MagickImage(Fx.File(file));
        f(i);
        if (camera)
        {
            var e = new ExifProfile();
            e.SetValue(ExifTag.Make, "Apple");
            i.SetProfile(e);
        }
        return i.ToByteArray(fmt);
    }

    private async Task<Dictionary<string, AnalyzedPhoto>> Run(World w)
    {
        Assert.Empty((await w.Backup()).Failures);
        var r = await new AnalysisService(w.Library, fx.R, w.Source.Id)
            .RunAsync(AssetGrouper.Group(await w.Files()), Today, null, default);
        return r.ToDictionary(p => p.Asset.Primary.Stem);
    }

    [Fact]
    public async Task Recognizes_real_images()
    {
        using var w = new World();
        foreach (var n in new[] { "shot_pickup", "shot_order", "shot_contract", "shot_plain" })
            w.Add($"A/{n}.PNG", File.ReadAllBytes(Fx.File(n + ".png")));
        w.Add("A/person.JPG", Edit("person.jpg", _ => { }));
        w.Add("A/cat.JPG", Edit("cat.jpg", _ => { }));
        w.Add("A/blur.JPG", Edit("coffee.jpg", i => i.GaussianBlur(0, 25)));
        using (var black = new MagickImage(MagickColors.Black, 800, 600)) w.Add("A/black.JPG", black.ToByteArray(MagickFormat.Jpeg));
        var r = await Run(w);

        Assert.Contains("取件码", r["shot_pickup"].Features!.Text);
        Assert.Equal(Category.PickupCode, r["shot_pickup"].Verdict.Category);
        Assert.Equal(Category.OrderOrRide, r["shot_order"].Verdict.Category);
        Assert.Equal(Category.Document, r["shot_contract"].Verdict.Category);
        Assert.Equal(Category.OtherScreenshot, r["shot_plain"].Verdict.Category);
        Assert.Equal(Category.People, r["person"].Verdict.Category);
        Assert.Equal(1, r["person"].Features!.Faces);
        Assert.Equal(Category.Pet, r["cat"].Verdict.Category);
        Assert.Equal(Bucket.Junk, r["blur"].Verdict.Bucket);
        Assert.Equal(Category.Blank, r["black"].Verdict.Category);
    }

    [Fact]
    public async Task Burst_keeps_sharpest_and_duplicates_are_preselected()
    {
        using var w = new World();
        var t = new DateTime(2026, 5, 1, 10, 0, 0);
        w.Add("A/b1.JPG", Edit("cat.jpg", i => i.GaussianBlur(0, 2)), t);
        w.Add("A/b2.JPG", Edit("cat.jpg", i => i.Crop(new MagickGeometry(8, 6, 430, 290))), t.AddSeconds(1));
        w.Add("A/b3.JPG", Edit("cat.jpg", i => i.GaussianBlur(0, 3)), t.AddSeconds(2));
        var coffee = Edit("coffee.jpg", _ => { });
        w.Add("A/c1.JPG", coffee, t.AddDays(1));
        w.Add("B/c2.JPG", coffee, t.AddDays(40));
        var r = await Run(w);

        Assert.True(r["b2"].IsBest);
        Assert.Equal(Bucket.Keep, r["b2"].Verdict.Bucket);
        Assert.All(new[] { "b1", "b3" }, k => Assert.Equal((Category.Similar, r["b2"].Group, false),
            (r[k].Verdict.Category, r[k].Group, r[k].Preselected)));
        Assert.True(r["c2"].Preselected);
        Assert.False(r["c1"].Preselected);
        Assert.NotEqual(Category.ExactDuplicate, r["c1"].Verdict.Category);
    }

    [Fact]
    public async Task Different_scenes_and_screenshots_are_not_grouped()
    {
        using var w = new World();
        w.Add("A/cat.JPG", Edit("cat.jpg", _ => { }));
        w.Add("A/coffee.JPG", Edit("coffee.jpg", _ => { }));
        w.Add("A/s1.PNG", File.ReadAllBytes(Fx.File("shot_plain.png")));
        w.Add("A/s2.PNG", File.ReadAllBytes(Fx.File("shot_contract.png")));
        Assert.All((await Run(w)).Values, p => Assert.Equal(0, p.Group));
    }

    [Fact]
    public async Task Corrupt_image_does_not_break_analysis()
    {
        using var w = new World();
        w.Add("A/bad.JPG", "xx"u8.ToArray());
        w.Add("A/cat.JPG", Edit("cat.jpg", _ => { }));
        var r = await Run(w);
        Assert.Equal(Category.Unreadable, r["bad"].Verdict.Category);
        Assert.Equal(Bucket.Keep, r["cat"].Verdict.Bucket);
    }

    [Fact]
    public async Task Photos_without_backup_are_left_out_and_cache_is_reused()
    {
        using var w = new World();
        w.Add("A/cat.JPG", Edit("cat.jpg", _ => { }));
        await Run(w);
        w.Add("A/new.JPG", Edit("coffee.jpg", _ => { }));
        var svc = new AnalysisService(w.Library, fx.R, w.Source.Id);
        var again = await svc.RunAsync(AssetGrouper.Group(await w.Files()), Today, null, default);
        Assert.Equal("cat", Assert.Single(again).Asset.Primary.Stem);
        Assert.NotEmpty(again[0].Features!.Embedding);
    }

    [Fact]
    public async Task Export_contains_selected_photos()
    {
        using var w = new World();
        w.Add("A/cat.JPG", Edit("cat.jpg", _ => { }));
        var r = await Run(w);
        var path = Path.Combine(w.Base, "list.html");
        DeletionListExporter.Write(path, r.Values, w.Library);
        var html = File.ReadAllText(path);
        Assert.Contains("cat.JPG", html);
        Assert.Contains("data:image/jpeg;base64,", html);
    }

    [Fact]
    public async Task Reads_heic_with_camera_info()
    {
        using var w = new World();
        w.Add("A/IMG_0001.HEIC", File.ReadAllBytes(Fx.File("cat.heic")));
        var p = (await Run(w))["IMG_0001"];
        Assert.Equal(Category.Pet, p.Verdict.Category);
        Assert.True(p.Features!.HasCamera);
        Assert.Equal(new DateTime(2026, 3, 4, 5, 6, 7), p.TakenAt);
    }
}
