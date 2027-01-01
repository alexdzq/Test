using System.Text.RegularExpressions;

namespace PhotoCleaner.Core;

public enum AssetKind { Photo, LivePhoto, Video }

/// <summary>用户眼里的“一张照片”：主文件加上实况视频、编辑版、附属文件。</summary>
public sealed record PhotoAsset(DeviceFile Primary, IReadOnlyList<DeviceFile> Files, AssetKind Kind)
{
    public string Key => Primary.Path;
    public long Size => Files.Sum(f => f.Size);
}

public static partial class AssetGrouper
{
    // iOS 把编辑后的版本命名为 IMG_E1234，原片是 IMG_1234。
    [GeneratedRegex(@"^([A-Za-z]{3}_)E(\d{4,}.*)$")]
    private static partial Regex EditedName();

    private static bool IsEdited(DeviceFile f) => EditedName().IsMatch(f.Stem);

    /// <summary>同一文件夹内同编号的文件返回相同的键。</summary>
    public static string NumberKey(DeviceFile f) =>
        (f.Folder + "\\" + EditedName().Replace(f.Stem, "$1$2")).ToUpperInvariant();

    public static List<PhotoAsset> Group(IEnumerable<DeviceFile> files)
    {
        var result = new List<PhotoAsset>();
        foreach (var g in files.GroupBy(NumberKey))
        {
            var all = g.OrderBy(f => f.Path, StringComparer.Ordinal).ToList();
            var originals = all.Where(f => f.IsImage && !IsEdited(f)).ToList();
            // RAW 与同编号的 HEIC/JPG 是同一次拍摄；其他同编号的多张图不能确定，分开处理。
            var raws = originals.Where(f => f.Ext == ".dng").ToList();
            var normals = originals.Where(f => f.Ext != ".dng").ToList();
            if (normals.Count > 1)
            {
                // 有歧义：每张图单独成项，其余文件归第一张拍摄格式的图。
                var main = normals.FirstOrDefault(f => f.Ext is ".heic" or ".heif" or ".jpg" or ".jpeg") ?? normals[0];
                foreach (var n in normals.Where(n => n != main))
                    result.Add(new PhotoAsset(n, [n], AssetKind.Photo));
                all = all.Except(normals.Where(n => n != main)).ToList();
                normals = [main];
            }

            var editedImage = all.FirstOrDefault(f => f.IsImage && IsEdited(f));
            var video = all.FirstOrDefault(f => f.IsVideo && !IsEdited(f));
            var editedVideo = all.FirstOrDefault(f => f.IsVideo && IsEdited(f));
            // 用户在手机上看到的是编辑后的版本，所以优先分析它。
            var primary = editedImage ?? normals.FirstOrDefault() ?? raws.FirstOrDefault();
            if (primary != null)
                result.Add(new PhotoAsset(primary, all, video != null ? AssetKind.LivePhoto : AssetKind.Photo));
            else if ((editedVideo ?? video) is { } v)
                result.Add(new PhotoAsset(v, all, AssetKind.Video));
            // 只剩附属文件：没有可分析的内容，备份但不列出。
        }
        return result.OrderBy(a => a.Primary.Created).ThenBy(a => a.Key, StringComparer.Ordinal).ToList();
    }
}
