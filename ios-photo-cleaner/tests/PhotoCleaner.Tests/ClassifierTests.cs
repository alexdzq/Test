using PhotoCleaner.Core;
using PhotoCleaner.Core.Analysis;

namespace PhotoCleaner.Tests;

public class ClassifierTests
{
    private static readonly DateTime Today = new(2026, 12, 31);
    private static readonly string[] Keys =
    [
        "person", "child", "pet", "travel", "food", "event", "plant", "object", "vehicle", "art", "document", "idcard",
        "handwriting", "receipt", "screen", "parking", "meme", "webimage", "screenshot", "accident", "blurry"
    ];

    private static readonly Features Photo = new()
    {
        Width = 4032, Height = 3024, HasCamera = true, Sharpness = 300, Brightness = 120, Contrast = 50
    };
    private static readonly Features Shot = Photo with { HasCamera = false, IsScreenshot = true };

    private static Verdict Run(Features f, int daysAgo = 100, params (string, double)[] p)
    {
        var d = Keys.ToDictionary(k => k, _ => 0.0);
        foreach (var (k, v) in p) d[k] = v;
        return Classifier.Classify(f, d, Today.AddDays(-daysAgo), Today);
    }

    [Theory]
    [InlineData("取件码：8-3-2046", Category.PickupCode)]
    [InlineData("您的验 证 码是 123456", Category.PickupCode)]
    [InlineData("向商家付款", Category.PaymentCode)]
    [InlineData("骑手正在配送 预计送达", Category.OrderOrRide)]
    public void Expired_screenshots(string text, Category c)
    {
        var v = Run(Shot with { Text = text });
        Assert.Equal((Bucket.Expired, c), (v.Bucket, v.Category));
    }

    [Theory]
    [InlineData(29, Bucket.Unsure)]
    [InlineData(30, Bucket.Expired)]
    public void Thirty_day_boundary(int days, Bucket b) => Assert.Equal(b, Run(Shot with { Text = "取件码 1234" }, days).Bucket);

    [Theory]
    [InlineData("劳动合同 取件码 123")]
    [InlineData("凭身份证取件")]
    [InlineData("门诊病历")]
    [InlineData("电子发票")]
    public void Important_words_always_win(string text) => Assert.Equal(Bucket.Keep, Run(Shot with { Text = text }).Bucket);

    [Fact]
    public void One_weak_word_is_not_enough() => Assert.Equal(Category.OtherScreenshot, Run(Shot with { Text = "行程安排" }).Category);

    [Fact]
    public void Blurry_needs_both_signals()
    {
        Assert.Equal(Category.Blurry, Run(Photo with { Sharpness = 5 }, 100, ("blurry", .7)).Category);
        // 晴朗的天空很平滑，但看上去不模糊。
        Assert.Equal(Bucket.Keep, Run(Photo with { Sharpness = 5 }, 100, ("travel", .8)).Bucket);
    }

    [Fact]
    public void Faces_protect_blurry_photo()
    {
        var v = Run(Photo with { Sharpness = 3, Faces = 1 }, 100, ("blurry", .9));
        Assert.Equal((Bucket.Keep, Category.People), (v.Bucket, v.Category));
    }

    [Fact]
    public void Blurry_pet_is_not_junk() => Assert.NotEqual(Bucket.Junk, Run(Photo with { Sharpness = 3 }, 100, ("blurry", .6), ("pet", .3)).Bucket);

    [Fact]
    public void Blank_black_and_white()
    {
        Assert.Equal(Category.Blank, Run(Photo with { Brightness = 2, Contrast = 1 }).Category);
        Assert.Equal(Category.Blank, Run(Photo with { Brightness = 253, Contrast = 1 }).Category);
        Assert.NotEqual(Category.Blank, Run(Photo with { Brightness = 9, Contrast = 14 }, 100, ("travel", .9)).Category);
    }

    [Theory]
    [InlineData("accident", Bucket.Junk, Category.Accident)]
    [InlineData("parking", Bucket.Expired, Category.Parking)]
    [InlineData("screen", Bucket.Expired, Category.ScreenPhoto)]
    [InlineData("document", Bucket.Keep, Category.Document)]
    [InlineData("handwriting", Bucket.Keep, Category.Document)]
    [InlineData("pet", Bucket.Keep, Category.Pet)]
    [InlineData("child", Bucket.Keep, Category.People)]
    [InlineData("travel", Bucket.Keep, Category.Travel)]
    [InlineData("food", Bucket.Keep, Category.Ordinary)]
    public void Camera_photos(string label, Bucket b, Category c)
    {
        var v = Run(Photo, 100, (label, .9));
        Assert.Equal((b, c), (v.Bucket, v.Category));
    }

    [Fact]
    public void Memes_only_without_camera()
    {
        Assert.Equal(Category.Meme, Run(Photo with { HasCamera = false }, 100, ("meme", .9)).Category);
        Assert.Equal(Category.WebImage, Run(Photo with { HasCamera = false }, 100, ("webimage", .9)).Category);
        Assert.Equal(Bucket.Keep, Run(Photo, 100, ("webimage", .9)).Bucket);
    }

    [Fact]
    public void Large_video_threshold()
    {
        var f = new DeviceFile("a.mov", 1, Today);
        Assert.Equal(Category.LargeVideo, Classifier.ForVideo(f, 200L << 20).Category);
        Assert.Equal(Bucket.Keep, Classifier.ForVideo(f, (200L << 20) - 1).Bucket);
    }

    [Fact]
    public void Blurry_photo_never_beats_sharp_one_because_of_an_extra_face()
    {
        static AnalyzedPhoto P(string n, double sharp, int faces) => new()
        {
            Asset = new PhotoAsset(new DeviceFile(n, 1, Today), [new DeviceFile(n, 1, Today)], AssetKind.Photo),
            Hashes = [n], PrimaryHash = n, TakenAt = Today, Verdict = new Verdict(Bucket.Keep, Category.People, Confidence.High, ""),
            Features = Photo with { Sharpness = sharp, Faces = faces, Embedding = [1f, 0f] }
        };
        var blurry = P("a.jpg", 50, 1);
        var sharp = P("b.jpg", 300, 0);
        DuplicateFinder.Apply([blurry, sharp]);
        Assert.True(sharp.IsBest);
        Assert.Equal(Category.Similar, blurry.Verdict.Category);
    }
}
