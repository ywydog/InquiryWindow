namespace InquiryWindow.Services;

/// <summary>
/// 倒计时文案的唯一格式化入口，避免窗口 / ViewModel / 融合覆盖层各写一套导致文案不一致。
/// </summary>
internal static class CountdownTextFormatter
{
    /// <summary>
    /// 把剩余秒数格式化为 <c>将X分Y秒后执行......</c>；
    /// 指定 <paramref name="targetName"/> 时追加目标名称：<c>将X分Y秒后执行「名称」......</c>。
    /// </summary>
    public static string Format(int remainingSeconds, string? targetName = null)
    {
        var minutes = remainingSeconds / 60;
        var secs = remainingSeconds % 60;
        var time = $"{minutes}分{secs}秒";
        return string.IsNullOrEmpty(targetName)
            ? $"将{time}后执行......"
            : $"将{time}后执行「{targetName}」......";
    }
}
