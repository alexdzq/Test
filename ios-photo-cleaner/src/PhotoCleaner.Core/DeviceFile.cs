namespace PhotoCleaner.Core;

/// <summary>手机上的一个文件。Path 在同一台设备内唯一。</summary>
public sealed record DeviceFile(string Path, long Size, DateTime Created)
{
    public string Name => Path[(Path.LastIndexOfAny(['\\', '/']) + 1)..];
    public string Folder => Path[..Math.Max(0, Path.LastIndexOfAny(['\\', '/']))];
    public string Stem => System.IO.Path.GetFileNameWithoutExtension(Name);
    public string Ext => System.IO.Path.GetExtension(Name).ToLowerInvariant();
    public bool IsImage => MediaTypes.Images.Contains(Ext);
    public bool IsVideo => MediaTypes.Videos.Contains(Ext);
}

public static class MediaTypes
{
    public static readonly HashSet<string> Images =
        [".heic", ".heif", ".jpg", ".jpeg", ".png", ".gif", ".dng", ".webp", ".tif", ".tiff", ".bmp"];
    public static readonly HashSet<string> Videos = [".mov", ".mp4", ".m4v", ".avi", ".3gp"];

    /// <summary>附属文件（编辑信息等）只备份，不单独分析。</summary>
    public static readonly HashSet<string> Sidecars = [".aae", ".xmp"];

    public static bool IsMedia(string ext) =>
        Images.Contains(ext) || Videos.Contains(ext) || Sidecars.Contains(ext);
}
