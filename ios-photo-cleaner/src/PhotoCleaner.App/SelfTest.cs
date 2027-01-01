using PhotoCleaner.Core.Analysis;
using PhotoCleaner.Core.Data;

namespace PhotoCleaner.App;

/// <summary>--self-test：检查打包后的程序能否加载模型、数据库和设备接口。结果写到 self-test.txt。</summary>
public static class SelfTest
{
    public static int Run()
    {
        var log = new List<string>();
        var ok = true;
        void Step(string name, Action a)
        {
            try { a(); log.Add($"OK   {name}"); }
            catch (Exception e) { ok = false; log.Add($"FAIL {name}: {e}"); }
        }

        var tmp = Directory.CreateTempSubdirectory("pc-selftest-").FullName;
        Step("database", () => { using var l = new Library(tmp); l.DeletionCount(); });
        Step("models", () =>
        {
            using var r = new Recognizer(App.ModelDir);
            var black = new RgbImage(224, 224, new byte[224 * 224 * 3]);
            if (r.Labels.Score(r.Embed(black)).Count < 10) throw new InvalidDataException("labels");
            r.CountFaces(new RgbImage(320, 240, new byte[320 * 240 * 3]));
            r.ReadText(black);
        });
        Step("image", () =>
        {
            using var img = new ImageMagick.MagickImage(ImageMagick.MagickColors.Red, 64, 64);
            var p = Path.Combine(tmp, "a.jpg");
            img.Write(p);
            ImageLoader.Load(p);
        });
        Step("devices", () => App.Finder.FindAsync().GetAwaiter().GetResult());
        try { Directory.Delete(tmp, true); } catch (IOException) { }
        File.WriteAllLines(Path.Combine(Environment.CurrentDirectory, "self-test.txt"), log);
        return ok ? 0 : 1;
    }
}
