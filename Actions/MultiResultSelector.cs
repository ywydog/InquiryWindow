namespace InquiryWindow.Actions;

/// <summary>
/// 多结果行动的纯选择逻辑，便于单元测试且避免索引计算散落在 Action 内。
/// </summary>
internal static class MultiResultSelector
{
    /// <summary>
    /// 顺序模式：返回 <paramref name="lastIndex"/> 的下一个索引，并归一化到 <c>[0, count)</c>。
    /// 对任意整数 <paramref name="lastIndex"/>（含小于 -1 的历史脏值）都安全。
    /// </summary>
    public static int NextSequential(int lastIndex, int count)
    {
        if (count <= 0) return -1;

        var next = ((long)lastIndex + 1) % count;
        return (int)((next + count) % count);
    }
}
