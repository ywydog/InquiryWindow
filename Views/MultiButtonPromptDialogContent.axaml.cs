using Avalonia.Controls;

namespace InquiryWindow.Views;

/// <summary>
/// 「多按钮询问」弹窗内容（独立窗口与桌面版「交互融合」覆盖窗口共用）。
/// DataContext 由宿主设为 <see cref="InquiryWindow.ViewModels.MultiButtonPromptViewModel"/>。
/// </summary>
public partial class MultiButtonPromptDialogContent : UserControl
{
    public MultiButtonPromptDialogContent()
    {
        InitializeComponent();
    }
}