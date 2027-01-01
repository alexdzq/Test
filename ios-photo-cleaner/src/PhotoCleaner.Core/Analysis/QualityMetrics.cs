namespace PhotoCleaner.Core.Analysis;

public readonly record struct Quality(double Sharpness, double Brightness, double Contrast, ulong Hash);

public static class QualityMetrics
{
    public static Quality Measure(RgbImage img)
    {
        int w = img.Width, h = img.Height;
        var g = new float[w * h];
        for (var i = 0; i < g.Length; i++)
            g[i] = 0.299f * img.Data[i * 3] + 0.587f * img.Data[i * 3 + 1] + 0.114f * img.Data[i * 3 + 2];
        double mean = g.Average(v => (double)v);
        var std = Math.Sqrt(g.Average(v => (v - mean) * (v - mean)));
        return new Quality(Sharpness(g, w, h), mean, std, DHash(img));
    }

    /// <summary>
    /// 分 8×8 块计算拉普拉斯方差，取较清晰的前 10%。
    /// 这样背景虚化但主体清晰的照片不会被当成模糊。
    /// </summary>
    private static double Sharpness(float[] g, int w, int h)
    {
        if (w < 24 || h < 24) return 0;
        var blocks = new List<double>(64);
        for (var by = 0; by < 8; by++)
        for (var bx = 0; bx < 8; bx++)
        {
            double sum = 0, sq = 0; var n = 0;
            for (var y = Math.Max(1, by * h / 8); y < Math.Min(h - 1, (by + 1) * h / 8); y++)
            for (var x = Math.Max(1, bx * w / 8); x < Math.Min(w - 1, (bx + 1) * w / 8); x++)
            {
                var i = y * w + x;
                double l = 4 * g[i] - g[i - 1] - g[i + 1] - g[i - w] - g[i + w];
                sum += l; sq += l * l; n++;
            }
            if (n > 0) blocks.Add(sq / n - sum / n * (sum / n));
        }
        blocks.Sort();
        return blocks[(int)(blocks.Count * 0.9)];
    }

    private static ulong DHash(RgbImage img)
    {
        var s = img.Resample(0, 0, img.Width, img.Height, 72, 64);
        var cells = new double[8, 9];
        for (var y = 0; y < 64; y++)
        for (var x = 0; x < 72; x++)
        {
            var i = (y * 72 + x) * 3;
            cells[y / 8, x / 8] += s.Data[i] + 2 * s.Data[i + 1] + s.Data[i + 2];
        }
        ulong hash = 0;
        for (var y = 0; y < 8; y++)
        for (var x = 0; x < 8; x++)
            hash = hash << 1 | (cells[y, x] > cells[y, x + 1] ? 1UL : 0UL);
        return hash;
    }
}
