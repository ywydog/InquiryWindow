using Avalonia.Controls;

namespace InquiryWindow.Controls;

/// <summary>
/// 自动执行倒计时的进度指示（线性 / 环形 / 仅文字），
/// 供询问窗与多按钮询问的独立窗口、融合覆盖层共用。
/// </summary>
public partial class CountdownIndicator : UserControl
{
    public CountdownIndicator()
    {
        InitializeComponent();
    }
}
