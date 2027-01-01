using PhotoCleaner.Core.Data;

namespace PhotoCleaner.Core.Analysis;

public sealed record AnalysisProgress(int Done, int Total);

public sealed class AnalysisService(Library library, Recognizer recognizer, string deviceId)
{
    /// <summary>只分析已完整备份的照片；没备份好的不会出现在结果里。</summary>
    public async Task<List<AnalyzedPhoto>> RunAsync(IReadOnlyList<PhotoAsset> assets, DateTime today,
        IProgress<AnalysisProgress>? progress, CancellationToken ct)
    {
        var backups = library.Backups(deviceId);
        var extractor = new FeatureExtractor(recognizer);
        var ready = assets.Where(a => a.Files.All(f =>
            backups.TryGetValue(f.Path, out var b) && Library.SameFile(b.File, f))).ToList();
        var result = new AnalyzedPhoto[ready.Count];
        var done = 0;
        await Parallel.ForEachAsync(Enumerable.Range(0, ready.Count),
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1), CancellationToken = ct },
            (i, _) =>
            {
                result[i] = Analyze(ready[i], backups, extractor, today);
                progress?.Report(new AnalysisProgress(Interlocked.Increment(ref done), ready.Count));
                return ValueTask.CompletedTask;
            });
        var list = result.ToList();
        DuplicateFinder.Apply(list);
        return list;
    }

    private AnalyzedPhoto Analyze(PhotoAsset a, Dictionary<string, BackupRecord> backups, FeatureExtractor extractor, DateTime today)
    {
        var primary = backups[a.Primary.Path];
        AnalyzedPhoto Make(Verdict v, Features? f) => new()
        {
            Asset = a, Hashes = a.Files.Select(x => backups[x.Path].Sha256).ToList(), PrimaryHash = primary.Sha256,
            TakenAt = f?.TakenAt ?? a.Primary.Created, Features = f, Verdict = v
        };

        if (a.Kind == AssetKind.Video) return Make(Classifier.ForVideo(a.Primary, a.Size), null);
        if (a.Files.Any(f => !backups[f.Path].Decodable)) return Make(Classifier.Unreadable, null);

        Features features;
        try
        {
            var thumb = library.ThumbPath(primary.Sha256);
            if (library.GetFeatures(primary.Sha256, Features.Version) is { } json && File.Exists(thumb))
                features = Features.FromJson(json);
            else
            {
                (features, var jpeg) = extractor.Extract(library.FullPath(primary));
                var tmp = thumb + "." + Guid.NewGuid().ToString("N");
                File.WriteAllBytes(tmp, jpeg);
                File.Move(tmp, thumb, overwrite: true);
                library.SaveFeatures(primary.Sha256, Features.Version, features.ToJson());
            }
        }
        catch (Exception e) when (e is ImageMagick.MagickException or IOException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
        {
            return Make(Classifier.Unreadable, null);
        }
        var taken = features.TakenAt ?? a.Primary.Created;
        return Make(Classifier.Classify(features, recognizer.Labels.Score(features.Embedding), taken, today), features);
    }
}
