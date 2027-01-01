using System.Text.RegularExpressions;

namespace PhotoCleaner.Core.Analysis;

public enum Bucket { Junk, Expired, Trim, Unsure, Keep }

public enum Category
{
    ExactDuplicate, Blank, Accident, Blurry,
    PickupCode, PaymentCode, OrderOrRide, Parking, ScreenPhoto,
    Similar, Meme, WebImage, LargeVideo,
    Recent, OtherScreenshot, Unclear, Unreadable,
    People, Pet, Travel, Document, Ordinary, Video
}

public enum Confidence { Low, Medium, High }

/// <param name="Guarded">不受“全选”影响，只能逐张勾选。</param>
public sealed record Verdict(Bucket Bucket, Category Category, Confidence Confidence, string Reason, bool Guarded = false);

/// <summary>单张照片的判断规则。纯函数，不读文件。重复与相似由 <see cref="DuplicateFinder"/> 处理。</summary>
public static partial class Classifier
{
    public const int ExpireDays = 30;
    public const long LargeVideoBytes = 200L << 20;

    [GeneratedRegex("身份证|公民身份|护照|驾驶证|行驶证|户口|结婚证|毕业证|学位证|房产证|不动产权|出生医学|社会保障|营业执照|" +
                    "合同|甲方|乙方|协议书|借条|欠条|病历|诊断|处方|检验报告|检查报告|化验|门诊|住院|保单|" +
                    "发票代码|发票号码|电子发票|增值税|银行卡号|开户行|助记词|恢复密钥|准考证|录取通知")]
    private static partial Regex Important();

    [GeneratedRegex("密码|发票|证书|账号")]
    private static partial Regex MaybeImportant();

    [GeneratedRegex("取件码|取货码|提货码|取餐码|取餐号|取件通知|凭.{0,10}(取件|取货)|丰巢|菜鸟驿站")]
    private static partial Regex Pickup();

    [GeneratedRegex("验证码")]
    private static partial Regex VerifyCode();

    [GeneratedRegex("付款码|收款码|向商家付款|二维码收款|推荐使用微信支付|打开支付宝")]
    private static partial Regex Payment();

    [GeneratedRegex("骑手|配送|外卖|美团|饿了么|送达|商家已接单|司机|滴滴|行程|上车|打车|网约车|快车")]
    private static partial Regex OrderRide();

    [GeneratedRegex("停车|车位|车库")]
    private static partial Regex ParkingText();

    private static string Clean(string text) => WhiteSpace().Replace(text, "");

    [GeneratedRegex(@"[ \t]+")]
    private static partial Regex WhiteSpace();

    /// <summary>猫狗的脸有时会被人脸模型误认，画面明显是宠物时以画面为准。</summary>
    public static bool LooksLikePet(IReadOnlyDictionary<string, double> p) =>
        p["pet"] >= 0.5 && p["pet"] > 3 * (p["person"] + p["child"]);

    public static Verdict ForVideo(DeviceFile file, long size) =>
        size >= LargeVideoBytes
            ? new Verdict(Bucket.Trim, Category.LargeVideo, Confidence.High, $"视频 {size / 1048576.0:N0} MB，删除可省不少空间")
            : new Verdict(Bucket.Keep, Category.Video, Confidence.Medium, "普通视频");

    public static readonly Verdict Unreadable =
        new(Bucket.Unsure, Category.Unreadable, Confidence.Low, "图片无法读取，不能确认备份可用，因此不允许删除", true);

    public static Verdict Classify(Features f, IReadOnlyDictionary<string, double> p, DateTime takenAt, DateTime today)
    {
        var text = Clean(f.Text);
        var hit = Important().Match(text);
        if (hit.Success)
            return Keep(Category.Document, $"含“{hit.Value}”字样，可能是重要资料", Confidence.High);

        var docs = p["document"] + p["idcard"] + p["handwriting"];
        var screenshot = f.IsScreenshot || !f.HasCamera && p["screenshot"] >= 0.5;

        if (Expiring(f, p, text, screenshot) is { } exp)
        {
            var days = (int)(today - takenAt).TotalDays;
            return days < ExpireDays
                ? new Verdict(Bucket.Unsure, Category.Recent, exp.Confidence, $"{exp.Reason}，但只过了 {Math.Max(days, 0)} 天，可能还有用", true)
                : exp with { Reason = $"{exp.Reason}，已过 {days} 天" };
        }

        if (screenshot)
            return MaybeImportant().Match(text) is { Success: true } m
                ? Keep(Category.Document, $"截图含“{m.Value}”字样", Confidence.Medium)
                : new Verdict(Bucket.Unsure, Category.OtherScreenshot, Confidence.Low, "截图，看不出是否还有用");

        if (docs >= 0.5)
            return Keep(Category.Document, "像是文件、证件或手写笔记", docs >= 0.8 ? Confidence.High : Confidence.Medium);

        if (LooksLikePet(p))
            return Keep(Category.Pet, "照片里有宠物", Confidence.High);

        var meme = p["meme"] + p["webimage"];
        if (f.Faces > 0)
            return !f.HasCamera && meme >= 0.7
                ? new Verdict(Bucket.Unsure, Category.Unclear, Confidence.Low, "像网图或表情包，但里面有人脸", true)
                : Keep(Category.People, f.Faces == 1 ? "照片里有人" : $"照片里有 {f.Faces} 个人", Confidence.High);

        // 全黑或全白；夜景和雾景会有明暗变化，不会落在这里。
        if (f.Brightness < 10 && f.Contrast < 5)
            return new Verdict(Bucket.Junk, Category.Blank, Confidence.High, "几乎全黑");
        if (f.Brightness > 245 && f.Contrast < 5)
            return new Verdict(Bucket.Junk, Category.Blank, Confidence.High, "几乎全白");

        var alive = p["person"] + p["child"] + p["pet"];
        var bad = p["accident"] + p["blurry"];
        if (alive < 0.25)
        {
            if (f.Sharpness < 12 && bad >= 0.3)
                return new Verdict(Bucket.Junk, Category.Blurry, bad >= 0.6 ? Confidence.High : Confidence.Medium, "整张都很模糊，看不清内容");
            if (p["accident"] >= 0.6)
                return new Verdict(Bucket.Junk, Category.Accident, Confidence.Medium, "像是误拍（口袋、地面或手指遮挡）");
            if (bad >= 0.5 || f.Sharpness < 4)
                return new Verdict(Bucket.Unsure, Category.Unclear, Confidence.Low, "可能模糊或误拍，把握不大");
        }

        // 相机拍的照片不会是网图，拍到海报或涂鸦也算自己的照片。
        if (!f.HasCamera && meme >= 0.6)
        {
            var conf = meme >= 0.85 ? Confidence.High : Confidence.Medium;
            return p["meme"] > p["webimage"]
                ? new Verdict(Bucket.Trim, Category.Meme, conf, "像是表情包")
                : new Verdict(Bucket.Trim, Category.WebImage, conf, "像是保存下来的网图或海报");
        }

        if (p["person"] + p["child"] >= 0.5) return Keep(Category.People, "照片里可能有人", Confidence.Medium);
        if (p["pet"] >= 0.5) return Keep(Category.Pet, "照片里有宠物", Confidence.High);
        if (p["travel"] + p["event"] + p["art"] >= 0.5) return Keep(Category.Travel, "风景、旅行或活动照片", Confidence.Medium);
        return Keep(Category.Ordinary, "普通照片", Confidence.Low);
    }

    private static Verdict Keep(Category c, string reason, Confidence conf) => new(Bucket.Keep, c, conf, reason, true);

    private static Verdict? Expiring(Features f, IReadOnlyDictionary<string, double> p, string text, bool screenshot)
    {
        Verdict V(Category c, Confidence conf, string why) => new(Bucket.Expired, c, conf, why);

        if (Pickup().Match(text) is { Success: true } a) return V(Category.PickupCode, Confidence.High, $"含“{a.Value}”字样");
        if (screenshot)
        {
            if (VerifyCode().IsMatch(text)) return V(Category.PickupCode, Confidence.Medium, "含“验证码”字样");
            if (Payment().Match(text) is { Success: true } b) return V(Category.PaymentCode, Confidence.Medium, $"含“{b.Value}”字样");
            var words = OrderRide().Matches(text).Select(m => m.Value).Distinct().Take(3).ToList();
            if (words.Count >= 2) return V(Category.OrderOrRide, words.Count >= 3 ? Confidence.High : Confidence.Medium,
                $"外卖或打车截图（{string.Join("、", words)}）");
            return null;
        }
        if (f.Faces > 0) return null;
        if (p["parking"] >= 0.6 || p["parking"] >= 0.25 && ParkingText().IsMatch(text))
            return V(Category.Parking, Confidence.Medium, "像是停车位置");
        if (f.HasCamera && p["screen"] >= 0.6)
            return V(Category.ScreenPhoto, p["screen"] >= 0.85 ? Confidence.High : Confidence.Medium, "拍的是电脑或电视屏幕");
        return null;
    }
}
