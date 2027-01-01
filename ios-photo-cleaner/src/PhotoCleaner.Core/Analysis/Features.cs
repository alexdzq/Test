using System.Text.Json;

namespace PhotoCleaner.Core.Analysis;

/// <summary>一张图片的分析特征；与日期、规则无关，可以长期缓存。</summary>
public sealed record Features
{
    /// <summary>提取方式变化时加一，旧缓存自动失效。</summary>
    public const int Version = 1;

    public int Width { get; init; }
    public int Height { get; init; }
    public DateTime? TakenAt { get; init; }
    public bool HasCamera { get; init; }
    public bool IsScreenshot { get; init; }
    public double Sharpness { get; init; }
    public double Brightness { get; init; }
    public double Contrast { get; init; }
    public ulong Hash { get; init; }
    public int Faces { get; init; }
    public string Text { get; init; } = "";
    public byte[] EmbeddingBytes { get; init; } = [];

    private float[]? _embedding;

    [System.Text.Json.Serialization.JsonIgnore]
    public float[] Embedding
    {
        get
        {
            if (_embedding == null)
            {
                var v = new float[EmbeddingBytes.Length / 4];
                Buffer.BlockCopy(EmbeddingBytes, 0, v, 0, EmbeddingBytes.Length);
                _embedding = v;
            }
            return _embedding;
        }
        init
        {
            EmbeddingBytes = new byte[value.Length * 4];
            Buffer.BlockCopy(value, 0, EmbeddingBytes, 0, EmbeddingBytes.Length);
        }
    }

    public string ToJson() => JsonSerializer.Serialize(this);
    public static Features FromJson(string s) => JsonSerializer.Deserialize<Features>(s)!;
}

public sealed class FeatureExtractor(Recognizer recognizer)
{
    private static readonly HashSet<int> PhoneWidths =
        [640, 750, 828, 1080, 1125, 1170, 1179, 1206, 1242, 1260, 1284, 1290, 1320];

    private static readonly string[] Texty =
        ["document", "idcard", "receipt", "screen", "screenshot", "webimage", "meme", "handwriting", "parking"];

    public (Features, byte[] Thumbnail) Extract(string path)
    {
        var img = ImageLoader.Load(path);
        var q = QualityMetrics.Measure(img.Gray512);
        var emb = recognizer.Embed(img.Clip);
        var labels = recognizer.Labels.Score(emb);

        int shortSide = Math.Min(img.OriginalWidth, img.OriginalHeight), longSide = Math.Max(img.OriginalWidth, img.OriginalHeight);
        var png = Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase);
        var screenshot = img.MarkedScreenshot ||
                         !img.HasCamera && png && PhoneWidths.Contains(shortSide) && longSide >= shortSide * 1.7;
        var needText = screenshot || Texty.Sum(k => labels[k]) >= 0.25;
        return (new Features
        {
            Width = img.OriginalWidth, Height = img.OriginalHeight, TakenAt = img.TakenAt,
            HasCamera = img.HasCamera, IsScreenshot = screenshot,
            Sharpness = q.Sharpness, Brightness = q.Brightness, Contrast = q.Contrast, Hash = q.Hash,
            Faces = Classifier.LooksLikePet(labels) ? 0 : recognizer.CountFaces(img.Face), Embedding = emb,
            Text = needText ? recognizer.ReadText(img.Medium) : ""
        }, img.ThumbnailJpeg);
    }
}
