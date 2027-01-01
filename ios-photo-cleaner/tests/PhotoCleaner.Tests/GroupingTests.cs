using PhotoCleaner.Core;

namespace PhotoCleaner.Tests;

public class GroupingTests
{
    private static readonly DateTime T = new(2026, 1, 1);
    private static List<PhotoAsset> G(params string[] p) => AssetGrouper.Group(p.Select(x => new DeviceFile(x, 10, T)));

    [Fact]
    public void Live_photo_is_one_asset()
    {
        var a = Assert.Single(G(@"D\A\IMG_0001.HEIC", @"D\A\IMG_0001.MOV"));
        Assert.Equal(AssetKind.LivePhoto, a.Kind);
        Assert.Equal(20, a.Size);
    }

    [Fact]
    public void Edited_version_is_primary_and_keeps_all_files()
    {
        var a = Assert.Single(G(@"D\A\IMG_0001.HEIC", @"D\A\IMG_E0001.HEIC", @"D\A\IMG_0001.AAE", @"D\A\IMG_0001.MOV"));
        Assert.Equal("IMG_E0001.HEIC", a.Primary.Name);
        Assert.Equal(4, a.Files.Count);
    }

    [Fact]
    public void Same_number_in_other_folder_is_separate() =>
        Assert.Equal(2, G(@"D\100APPLE\IMG_0001.JPG", @"D\101APPLE\IMG_0001.JPG").Count);

    [Fact]
    public void Two_different_images_with_same_number_stay_separate()
    {
        var g = G(@"D\A\IMG_0001.PNG", @"D\A\IMG_0001.HEIC", @"D\A\IMG_0001.MOV");
        Assert.Equal(2, g.Count);
        Assert.Equal(AssetKind.LivePhoto, g.Single(a => a.Primary.Ext == ".heic").Kind);
        Assert.Single(g.Single(a => a.Primary.Ext == ".png").Files);
    }

    [Fact]
    public void Raw_plus_heic_is_one() => Assert.Single(G(@"D\A\IMG_0001.DNG", @"D\A\IMG_0001.HEIC"));

    [Fact]
    public void Plain_and_edited_video()
    {
        Assert.Equal(AssetKind.Video, Assert.Single(G(@"D\A\IMG_0002.MOV")).Kind);
        Assert.Equal("IMG_E0002.MOV", Assert.Single(G(@"D\A\IMG_0002.MOV", @"D\A\IMG_E0002.MOV")).Primary.Name);
    }

    [Fact]
    public void Lone_sidecar_is_not_listed() => Assert.Empty(G(@"D\A\IMG_0001.AAE"));
}
