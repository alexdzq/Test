using PhotoCleaner.Core.Analysis;

namespace PhotoCleaner.App.ViewModels;

public static class Names
{
    public static string Of(Bucket b) => b switch
    {
        Bucket.Junk => "基本没意义",
        Bucket.Expired => "多半已过期",
        Bucket.Trim => "可以精简",
        Bucket.Unsure => "不确定",
        _ => "建议保留"
    };

    public static string Of(Category c) => c switch
    {
        Category.ExactDuplicate => "完全重复",
        Category.Blank => "全黑或全白",
        Category.Accident => "误拍",
        Category.Blurry => "严重模糊",
        Category.PickupCode => "取件码、验证码",
        Category.PaymentCode => "付款码",
        Category.OrderOrRide => "外卖、打车截图",
        Category.Parking => "停车位置",
        Category.ScreenPhoto => "拍的屏幕",
        Category.Similar => "相似照片",
        Category.Meme => "表情包",
        Category.WebImage => "网图、海报",
        Category.LargeVideo => "超大视频",
        Category.Recent => "最近 30 天",
        Category.OtherScreenshot => "其他截图",
        Category.Unclear => "把握不大",
        Category.Unreadable => "无法读取",
        Category.People => "人物",
        Category.Pet => "宠物",
        Category.Travel => "风景与活动",
        Category.Document => "文件与证件",
        Category.Video => "视频",
        _ => "其他照片"
    };

    public static string Of(Confidence c) => c switch
    {
        Confidence.High => "把握高",
        Confidence.Medium => "把握中等",
        _ => "把握低"
    };

    public static string Bytes(long b) => b switch
    {
        >= 1L << 30 => $"{b / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{b / (double)(1L << 20):0} MB",
        _ => $"{Math.Max(1, b >> 10)} KB"
    };
}
