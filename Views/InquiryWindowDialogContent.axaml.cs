using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using InquiryWindow.Actions;

namespace InquiryWindow.Views;

/// <summary>
/// 「询问窗」弹窗内容（独立窗口与桌面版「交互融合」覆盖窗口共用）。
/// 用户点按钮时通过 <see cref="ResultChosen"/> 通知宿主关闭并返回结果。
/// </summary>
public partial class InquiryWindowDialogContent : UserControl
{
    /// <summary>
    /// 用户做出选择时触发。宿主（独立窗口 / 交互融合覆盖窗口）订阅它来关闭弹窗并返回结果。
    /// </summary>
    public event Action<InquiryWindowResult>? ResultChosen;

    public InquiryWindowDialogContent()
    {
        InitializeComponent();
    }

    /// <summary>设置内容根背景（亚克力模式下由宿主写入半透明画刷）。</summary>
    public void SetContentBackground(IBrush brush)
    {
        if (Content is Border root)
        {
            root.Background = brush;
        }
    }

    /// <summary>把内容根背景恢复为主题默认的 SolidBackgroundFillColorBaseBrush。</summary>
    public void ResetContentBackground()
    {
        if (Content is Border root)
        {
            root.Bind(Border.BackgroundProperty, root.GetResourceObservable("SolidBackgroundFillColorBaseBrush"));
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        ResultChosen?.Invoke(InquiryWindowResult.Cancel);
    }

    private void OnExecuteClick(object? sender, RoutedEventArgs e)
    {
        ResultChosen?.Invoke(InquiryWindowResult.Execute);
    }

    private void OnAcknowledgeClick(object? sender, RoutedEventArgs e)
    {
        ResultChosen?.Invoke(InquiryWindowResult.Acknowledged);
    }
}