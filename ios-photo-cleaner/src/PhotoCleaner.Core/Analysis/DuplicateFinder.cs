using System.Numerics;
using System.Numerics.Tensors;

namespace PhotoCleaner.Core.Analysis;

public sealed class AnalyzedPhoto
{
    public required PhotoAsset Asset { get; init; }
    /// <summary>与 Asset.Files 一一对应的哈希。</summary>
    public required IReadOnlyList<string> Hashes { get; init; }
    public required string PrimaryHash { get; init; }
    public required DateTime TakenAt { get; init; }
    public Features? Features { get; init; }
    public required Verdict Verdict { get; set; }
    /// <summary>重复或相似组编号；0 表示不在任何组。</summary>
    public int Group { get; set; }
    /// <summary>组里推荐保留的那张。</summary>
    public bool IsBest { get; set; }
    public bool Preselected => Verdict.Category == Category.ExactDuplicate && !IsBest;
}

public static class DuplicateFinder
{
    public static readonly TimeSpan BurstWindow = TimeSpan.FromSeconds(90);

    public static void Apply(IReadOnlyList<AnalyzedPhoto> photos)
    {
        var next = 1;
        // 完全重复：每个文件（含实况视频和编辑信息）都一模一样。
        foreach (var g in photos.Where(p => p.Verdict.Category != Category.Unreadable)
                     .GroupBy(p => string.Join("|", p.Hashes.Order(StringComparer.Ordinal))).Where(g => g.Count() > 1))
        {
            var id = next++;
            var list = g.OrderBy(p => p.Asset.Primary.Created).ThenBy(p => p.Asset.Key, StringComparer.Ordinal).ToList();
            foreach (var p in list)
            {
                p.Group = id;
                p.IsBest = p == list[0];
                // 保留的那张维持原有判断，只有多出来的才算重复。
                if (!p.IsBest)
                    p.Verdict = new Verdict(Bucket.Junk, Category.ExactDuplicate, Confidence.High, $"与 {list[0].Asset.Primary.Name} 完全相同");
            }
        }

        var rest = photos.Where(p => p.Features != null && p.Group == 0 && Groupable(p))
            .OrderBy(p => p.TakenAt).ThenBy(p => p.Asset.Key, StringComparer.Ordinal).ToList();
        var groups = new List<List<AnalyzedPhoto>>();
        var of = new List<AnalyzedPhoto>?[rest.Count];
        for (var i = 0; i < rest.Count; i++)
        {
            for (var j = i - 1; j >= 0 && of[i] == null; j--)
            {
                var near = rest[i].TakenAt - rest[j].TakenAt <= BurstWindow;
                if (!Alike(rest[j], rest[i], near)) continue;
                // 必须也像组里的第一张，避免一路串下去把不同画面并到一起。
                if (of[j] is { } g)
                {
                    if (!Alike(g[0], rest[i], near)) continue;
                    g.Add(rest[i]);
                    of[i] = g;
                }
                else
                {
                    of[i] = of[j] = [rest[j], rest[i]];
                    groups.Add(of[i]!);
                }
            }
        }

        foreach (var g in groups)
        {
            var id = next++;
            var maxSharp = Math.Max(1, g.Max(p => p.Features!.Sharpness));
            var maxFaces = g.Max(p => p.Features!.Faces);
            // 先排除明显不如同组清晰的，再比较人脸和分辨率；误认的人脸不能让模糊照片胜出。
            var best = g.Where(p => p.Features!.Sharpness >= maxSharp * 0.6).DefaultIfEmpty(g.MaxBy(p => p.Features!.Sharpness)!)
                .OrderByDescending(p => Score(p, maxSharp, maxFaces)).ThenByDescending(p => p.Asset.Size).First();
            foreach (var p in g)
            {
                p.Group = id;
                p.IsBest = p == best;
                p.Verdict = p == best
                    ? new Verdict(Bucket.Keep, p.Verdict.Category, Confidence.Medium, "这组里最好的一张", true)
                    : new Verdict(Bucket.Trim, Category.Similar, Confidence.Medium, Why(p, best), p.Features!.Faces > 0);
            }
        }
    }

    /// <summary>文件、截图内容看着像但字不同，不能当作相似照片。</summary>
    private static bool Groupable(AnalyzedPhoto p) =>
        !p.Features!.IsScreenshot && p.Features.Text.Length < 20 &&
        p.Verdict.Category is not (Category.Document or Category.Blank or Category.OtherScreenshot);

    private static bool Alike(AnalyzedPhoto a, AnalyzedPhoto b, bool near)
    {
        Features x = a.Features!, y = b.Features!;
        var dist = BitOperations.PopCount(x.Hash ^ y.Hash);
        if (dist > (near ? 20 : 3)) return false;
        var cos = TensorPrimitives.Dot<float>(x.Embedding, y.Embedding);
        return near ? cos >= 0.92f : cos >= 0.97f && SameShape(x, y);
    }

    private static bool SameShape(Features x, Features y) =>
        Math.Abs((double)x.Width / x.Height - (double)y.Width / y.Height) < 0.02;

    private static double Score(AnalyzedPhoto p, double maxSharp, int maxFaces)
    {
        var f = p.Features!;
        var exposure = f.Brightness is < 40 or > 220 ? 0.2 : 0;
        return f.Sharpness / maxSharp
               + (maxFaces > 0 ? (double)f.Faces / maxFaces : 0)
               + Math.Min(1, f.Width * (double)f.Height / 12e6) * 0.5
               + (p.Asset.Files.Any(x => x.Ext == ".aae") ? 0.5 : 0) // 编辑过说明用户在意
               - exposure;
    }

    private static string Why(AnalyzedPhoto p, AnalyzedPhoto best)
    {
        Features a = p.Features!, b = best.Features!;
        if (a.Sharpness < b.Sharpness * 0.7) return "与同组照片相似，且没有推荐的那张清晰";
        if (a.Width * (long)a.Height < b.Width * (long)b.Height * 0.8) return "与同组照片相似，且分辨率较低";
        if (a.Faces < b.Faces) return "与同组照片相似，拍到的人脸较少";
        return "与同组照片几乎一样";
    }
}
