using System.Globalization;
using ImageMagick;

namespace PhotoCleaner.Core.Analysis;

/// <summary>紧密排列的 RGB 像素。</summary>
public sealed class RgbImage(int width, int height, byte[] data)
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public byte[] Data { get; } = data;

    /// <summary>裁剪并双线性缩放，越界部分按边缘取值。</summary>
    public RgbImage Resample(double x0, double y0, double w, double h, int outW, int outH)
    {
        var dst = new byte[outW * outH * 3];
        for (var y = 0; y < outH; y++)
        {
            var sy = Math.Clamp(y0 + (y + 0.5) * h / outH - 0.5, 0, Height - 1);
            var iy = (int)sy; var fy = sy - iy; var iy1 = Math.Min(iy + 1, Height - 1);
            for (var x = 0; x < outW; x++)
            {
                var sx = Math.Clamp(x0 + (x + 0.5) * w / outW - 0.5, 0, Width - 1);
                var ix = (int)sx; var fx = sx - ix; var ix1 = Math.Min(ix + 1, Width - 1);
                for (var c = 0; c < 3; c++)
                {
                    double a = Data[(iy * Width + ix) * 3 + c], b = Data[(iy * Width + ix1) * 3 + c];
                    double d = Data[(iy1 * Width + ix) * 3 + c], e = Data[(iy1 * Width + ix1) * 3 + c];
                    dst[(y * outW + x) * 3 + c] = (byte)((a + (b - a) * fx) * (1 - fy) + (d + (e - d) * fx) * fy + 0.5);
                }
            }
        }
        return new RgbImage(outW, outH, dst);
    }
}

public sealed record LoadedImage(
    int OriginalWidth, int OriginalHeight, DateTime? TakenAt, bool HasCamera, bool MarkedScreenshot,
    RgbImage Medium, RgbImage Clip, RgbImage Face, RgbImage Gray512, byte[] ThumbnailJpeg);

public static class ImageLoader
{
    public const int MediumSide = 1280;

    static ImageLoader()
    {
        // 分析本身已经并行，避免每张图再各自开满线程。
        ResourceLimits.Thread = 1;
    }

    private static MagickReadSettings Settings(uint hint)
    {
        var s = new MagickReadSettings { FrameIndex = 0, FrameCount = 1 };
        if (hint > 0) s.SetDefine(MagickFormat.Jpeg, "size", $"{hint}x{hint}");
        return s;
    }

    public static bool CanDecode(string path)
    {
        try
        {
            using var img = new MagickImage(path, Settings(512));
            return img is { Width: > 0, Height: > 0 };
        }
        catch (MagickException) { return false; }
    }

    private static MagickImage Open(string path, uint hint)
    {
        var img = new MagickImage(path, Settings(hint));
        img.AutoOrient();
        img.ColorSpace = ColorSpace.sRGB;
        if (img.HasAlpha) { img.BackgroundColor = MagickColors.White; img.Alpha(AlphaAction.Remove); }
        return img;
    }

    private static RgbImage Pixels(IMagickImage<byte> img)
    {
        using var px = img.GetPixels();
        return new RgbImage((int)img.Width, (int)img.Height, px.ToByteArray("RGB")!);
    }

    private static RgbImage Exact(MagickImage src, uint w, uint h)
    {
        using var c = src.Clone();
        c.Resize(new MagickGeometry(w, h) { IgnoreAspectRatio = true });
        return Pixels(c);
    }

    public static LoadedImage Load(string path)
    {
        var info = new MagickImageInfo(path);
        using var img = Open(path, MediumSide * 2);
        var exif = img.GetExifProfile();
        var (date, camera, shot) = ReadExif(exif);

        if (Math.Max(img.Width, img.Height) > MediumSide)
        {
            img.FilterType = FilterType.Triangle; // 缩小时比默认滤镜快，效果足够
            img.Resize(new MagickGeometry(MediumSide, MediumSide));
        }
        var medium = Pixels(img);

        RgbImage clip;
        using (var c = img.Clone())
        {
            c.Resize(new MagickGeometry(224, 224) { FillArea = true });
            c.Extent(224, 224, Gravity.Center);
            clip = Pixels(c);
        }

        RgbImage small;
        byte[] thumb;
        using (var c = img.Clone())
        {
            c.Resize(new MagickGeometry(512, 512));
            small = Pixels(c);
            c.Resize(new MagickGeometry(320, 320));
            c.Strip();
            c.Quality = 80;
            thumb = c.ToByteArray(MagickFormat.Jpeg);
        }
        return new LoadedImage((int)info.Width, (int)info.Height, date, camera, shot,
            medium, clip, Exact(img, 320, 240), small, thumb);
    }

    /// <summary>界面预览用，返回 JPEG。</summary>
    public static byte[] Preview(string path, uint side)
    {
        using var img = Open(path, side);
        if (Math.Max(img.Width, img.Height) > side) img.Resize(new MagickGeometry(side, side));
        img.Strip();
        img.Quality = 88;
        return img.ToByteArray(MagickFormat.Jpeg);
    }

    private static (DateTime?, bool, bool) ReadExif(IExifProfile? exif)
    {
        if (exif == null) return (null, false, false);
        var s = exif.GetValue(ExifTag.DateTimeOriginal)?.Value;
        DateTime? date = DateTime.TryParseExact(s, "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var d) ? d : null;
        var camera = !string.IsNullOrWhiteSpace(exif.GetValue(ExifTag.Make)?.Value);
        var comment = exif.GetValue(ExifTag.UserComment)?.Value;
        var shot = comment != null && System.Text.Encoding.ASCII.GetString(comment)
            .Replace("\0", "").Contains("Screenshot", StringComparison.OrdinalIgnoreCase);
        return (date, camera, shot);
    }
}
