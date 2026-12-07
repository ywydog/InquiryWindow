using CommunityToolkit.Mvvm.ComponentModel;

namespace InquiryWindow.Models;

/// <summary>
/// 自动执行倒计时的「进度条样式」状态。
/// 询问窗与多按钮询问的 ViewModel 共同继承，避免两处重复维护样式索引到布尔值的映射。
/// </summary>
public partial class CountdownPresentation : ObservableObject
{
    /// <summary>线性进度条样式的索引。</summary>
    public const int LineStyleIndex = 0;

    /// <summary>环形进度样式的索引。</summary>
    public const int RingStyleIndex = 1;

    /// <summary>隐藏进度指示（仅显示文字）的索引。</summary>
    public const int NoneStyleIndex = 2;

    /// <summary>进度条样式索引：0=线性条，1=环形，2=隐藏。</summary>
    [ObservableProperty]
    private int _countdownBarStyleIndex;

    /// <summary>是否使用线性进度条样式。</summary>
    public bool IsLineProgressStyle => CountdownBarStyleIndex == LineStyleIndex;

    /// <summary>是否使用环形（圆环）进度样式。</summary>
    public bool IsRingProgressStyle => CountdownBarStyleIndex == RingStyleIndex;

    /// <summary>是否隐藏进度指示（仅显示倒计时文字）。未知索引也按隐藏处理，保证文案仍可见。</summary>
    public bool IsNoneProgressStyle =>
        CountdownBarStyleIndex != LineStyleIndex && CountdownBarStyleIndex != RingStyleIndex;

    partial void OnCountdownBarStyleIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsLineProgressStyle));
        OnPropertyChanged(nameof(IsRingProgressStyle));
        OnPropertyChanged(nameof(IsNoneProgressStyle));
    }
}
