using System.Net;
using System.Text;
using PhotoCleaner.Core.Analysis;
using PhotoCleaner.Core.Data;

namespace PhotoCleaner.Core;

/// <summary>把选中的照片导出成网页，方便对照着在手机上删除。</summary>
public static class DeletionListExporter
{
    public static void Write(string path, IEnumerable<AnalyzedPhoto> photos, Library library)
    {
        static string E(string s) => WebUtility.HtmlEncode(s);
        var list = photos.OrderByDescending(p => p.TakenAt).ToList();
        using var w = new StreamWriter(path, false, new UTF8Encoding(true));
        w.Write($$"""
            <!DOCTYPE html><html lang="zh-CN"><meta charset="utf-8"><title>待删照片清单</title>
            <style>body{font:15px/1.5 "Microsoft YaHei",sans-serif;margin:24px;color:#1d2733}
            h2{margin:28px 0 8px;font-size:18px}.g{display:flex;flex-wrap:wrap;gap:12px}
            .c{width:170px;font-size:13px}.c img,.c .v{width:170px;height:170px;object-fit:cover;background:#e8ecef;border-radius:6px;display:grid;place-items:center}
            .c b{display:block}</style>
            <h1>待删照片清单</h1>
            <p>共 {{list.Count}} 张，约 {{list.Sum(p => p.Asset.Size) / 1048576.0:N0}} MB。都已备份到 {{E(library.Root)}}。</p>
            <p>在手机“照片”里按日期找到对应照片后删除。开启 iCloud 照片时，删除会同步到你的所有设备；删除后 30 天内可以在“最近删除”里恢复。</p>
            """);
        foreach (var day in list.GroupBy(p => p.TakenAt.Date))
        {
            w.Write($"<h2>{day.Key:yyyy年M月d日}</h2><div class=g>");
            foreach (var p in day)
            {
                var thumb = library.ThumbPath(p.PrimaryHash);
                w.Write("<div class=c>");
                w.Write(File.Exists(thumb)
                    ? $"<img loading=lazy alt=\"\" src=\"data:image/jpeg;base64,{Convert.ToBase64String(File.ReadAllBytes(thumb))}\">"
                    : "<div class=v>视频</div>");
                w.Write($"<b>{p.TakenAt:HH:mm}　{E(p.Asset.Primary.Name)}</b>{E(p.Verdict.Reason)}</div>");
            }
            w.Write("</div>");
        }
        w.Write("</html>");
    }
}
