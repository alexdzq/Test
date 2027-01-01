using System.Numerics.Tensors;
using System.Text;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace PhotoCleaner.Core.Analysis;

/// <summary>画面里是什么。标签向量由 tools/build_models.py 生成。</summary>
public sealed class LabelSet
{
    private readonly (string Key, float[] Vec)[] _labels;

    public LabelSet(string path) => _labels = JsonSerializer
        .Deserialize<Dictionary<string, float[]>>(File.ReadAllText(path))!.Select(p => (p.Key, p.Value)).ToArray();

    public Dictionary<string, double> Score(float[] embedding)
    {
        var s = _labels.Select(l => Math.Exp(100.0 * TensorPrimitives.Dot<float>(l.Vec, embedding) - 25)).ToArray();
        var sum = s.Sum();
        return _labels.Select((l, i) => (l.Key, P: s[i] / sum)).ToDictionary(p => p.Key, p => p.P);
    }
}

/// <summary>三个本机模型的封装；ONNX 会话可以被多个线程同时使用。</summary>
public sealed class Recognizer : IDisposable
{
    private readonly InferenceSession _clip, _face, _det, _rec;
    private readonly string[] _chars;
    public LabelSet Labels { get; }

    public Recognizer(string modelDir, int threadsPerCall = 1)
    {
        var o = new SessionOptions
        {
            IntraOpNumThreads = threadsPerCall, InterOpNumThreads = 1,
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR
        };
        InferenceSession Open(string n) => new(Path.Combine(modelDir, n), o);
        _clip = Open("clip_visual.onnx");
        _face = Open("face.onnx");
        _det = Open("ocr_det.onnx");
        _rec = Open("ocr_rec.onnx");
        // 第 0 类是 CTC 空白，最后一类是空格。
        _chars = ["", .. _rec.ModelMetadata.CustomMetadataMap["character"].Split('\n').Select(s => s.TrimEnd('\r')), " "];
        Labels = new LabelSet(Path.Combine(modelDir, "labels.json"));
    }

    private static DenseTensor<float> Tensor(RgbImage img, float[] mean, float[] std, bool bgr = false)
    {
        var t = new DenseTensor<float>([1, 3, img.Height, img.Width]);
        var dst = t.Buffer.Span;
        var n = img.Width * img.Height;
        for (var c = 0; c < 3; c++)
        {
            var src = bgr ? 2 - c : c;
            for (var i = 0; i < n; i++) dst[c * n + i] = (img.Data[i * 3 + src] / 255f - mean[c]) / std[c];
        }
        return t;
    }

    public float[] Embed(RgbImage img224)
    {
        var t = Tensor(img224, [.48145466f, .4578275f, .40821073f], [.26862954f, .26130258f, .27577711f]);
        using var r = _clip.Run([NamedOnnxValue.CreateFromTensor("pixel_values", t)]);
        var v = r[0].AsEnumerable<float>().ToArray();
        TensorPrimitives.Divide(v, TensorPrimitives.Norm<float>(v), v);
        return v;
    }

    /// <summary>返回明显的人脸个数（忽略远处极小的脸）。</summary>
    public int CountFaces(RgbImage img320X240)
    {
        var half = 127f / 255f;
        var scale = 128f / 255f;
        var t = Tensor(img320X240, [half, half, half], [scale, scale, scale]);
        using var r = _face.Run([NamedOnnxValue.CreateFromTensor("input", t)]);
        var scores = r.First(x => x.Name == "scores").AsTensor<float>();
        var boxes = r.First(x => x.Name == "boxes").AsTensor<float>();
        var found = new List<(float S, float X0, float Y0, float X1, float Y1)>();
        for (var i = 0; i < scores.Dimensions[1]; i++)
            if (scores[0, i, 1] > 0.8f)
                found.Add((scores[0, i, 1], boxes[0, i, 0], boxes[0, i, 1], boxes[0, i, 2], boxes[0, i, 3]));
        var kept = new List<(float S, float X0, float Y0, float X1, float Y1)>();
        foreach (var b in found.OrderByDescending(b => b.S))
        {
            if ((b.X1 - b.X0) * (b.Y1 - b.Y0) < 0.002f) continue;
            if (kept.All(k => Iou(k, b) < 0.3f)) kept.Add(b);
        }
        return kept.Count;
    }

    private static float Iou((float S, float X0, float Y0, float X1, float Y1) a,
        (float S, float X0, float Y0, float X1, float Y1) b)
    {
        var iw = Math.Min(a.X1, b.X1) - Math.Max(a.X0, b.X0);
        var ih = Math.Min(a.Y1, b.Y1) - Math.Max(a.Y0, b.Y0);
        if (iw <= 0 || ih <= 0) return 0;
        var i = iw * ih;
        return i / ((a.X1 - a.X0) * (a.Y1 - a.Y0) + (b.X1 - b.X0) * (b.Y1 - b.Y0) - i);
    }

    /// <summary>读出图片里的文字，每个文本块一行。只处理横排文字。</summary>
    public string ReadText(RgbImage img, int maxLines = 60)
    {
        var sb = new StringBuilder();
        foreach (var (x, y, w, h) in DetectText(img).Take(maxLines))
        {
            var width = (int)Math.Clamp(Math.Ceiling(48.0 * w / h), 48, 1600);
            var line = Recognize(img.Resample(x, y, w, h, width, 48));
            if (line.Length > 0) sb.Append(line).Append('\n');
        }
        return sb.ToString();
    }

    private List<(double X, double Y, double W, double H)> DetectText(RgbImage img)
    {
        var s = Math.Min(1.0, 1280.0 / Math.Max(img.Width, img.Height));
        int w = Math.Max(32, (int)Math.Round(img.Width * s / 32) * 32), h = Math.Max(32, (int)Math.Round(img.Height * s / 32) * 32);
        var input = img.Resample(0, 0, img.Width, img.Height, w, h);
        var t = Tensor(input, [.485f, .456f, .406f], [.229f, .224f, .225f], bgr: true);
        using var r = _det.Run([NamedOnnxValue.CreateFromTensor(_det.InputNames[0], t)]);
        var map = r[0].AsEnumerable<float>().ToArray();

        var seen = new bool[w * h];
        var stack = new Stack<int>();
        var boxes = new List<(double X, double Y, double W, double H)>();
        for (var start = 0; start < map.Length; start++)
        {
            if (seen[start] || map[start] <= 0.3f) continue;
            int x0 = w, y0 = h, x1 = 0, y1 = 0, n = 0;
            double sum = 0;
            seen[start] = true;
            stack.Push(start);
            while (stack.Count > 0)
            {
                var p = stack.Pop();
                int px = p % w, py = p / w;
                x0 = Math.Min(x0, px); x1 = Math.Max(x1, px); y0 = Math.Min(y0, py); y1 = Math.Max(y1, py);
                n++; sum += map[p];
                if (px > 0) Visit(p - 1);
                if (px < w - 1) Visit(p + 1);
                if (py > 0) Visit(p - w);
                if (py < h - 1) Visit(p + w);
            }
            int bw = x1 - x0 + 1, bh = y1 - y0 + 1;
            if (n < 10 || bh < 3 || sum / n < 0.5) continue;
            // 检测结果是收缩过的文字区域，按 DB 算法的比例外扩。
            var pad = bw * (double)bh * 1.6 / (2.0 * (bw + bh));
            double fx = (double)img.Width / w, fy = (double)img.Height / h;
            boxes.Add(((x0 - pad) * fx, (y0 - pad) * fy, (bw + 2 * pad) * fx, (bh + 2 * pad) * fy));
        }
        return boxes.OrderBy(b => b.Y).ThenBy(b => b.X).ToList();

        void Visit(int p)
        {
            if (seen[p] || map[p] <= 0.3f) return;
            seen[p] = true;
            stack.Push(p);
        }
    }

    private string Recognize(RgbImage line)
    {
        var t = Tensor(line, [.5f, .5f, .5f], [.5f, .5f, .5f], bgr: true);
        using var r = _rec.Run([NamedOnnxValue.CreateFromTensor(_rec.InputNames[0], t)]);
        var o = (DenseTensor<float>)r[0].AsTensor<float>();
        int steps = o.Dimensions[1], classes = o.Dimensions[2];
        var span = o.Buffer.Span;
        var sb = new StringBuilder();
        double conf = 0; int n = 0, last = 0;
        for (var i = 0; i < steps; i++)
        {
            var row = span.Slice(i * classes, classes);
            var best = TensorPrimitives.IndexOfMax<float>(row);
            if (best != 0 && best != last && best < _chars.Length)
            {
                sb.Append(_chars[best]);
                conf += row[best];
                n++;
            }
            last = best;
        }
        return n > 0 && conf / n >= 0.5 ? sb.ToString().Trim() : "";
    }

    public void Dispose()
    {
        _clip.Dispose(); _face.Dispose(); _det.Dispose(); _rec.Dispose();
    }
}
