using CommunityToolkit.Mvvm.ComponentModel;

namespace InquiryWindow.Models;

public partial class InquiryWindowActionSettings : ObservableObject
{
    /// <summary>
    /// 窗口标题：显示在弹窗顶部的小标题，同时作为 OS 窗口标题。
    /// 不支持变量替换。
    /// </summary>
    [ObservableProperty]
    private string _windowTitle = "ClassIsland - 询问窗";

    /// <summary>
    /// 弹窗主标题。支持变量替换。
    /// </summary>
    [ObservableProperty]
    private string _dialogTitle = "是否执行以下操作？";

    /// <summary>
    /// 弹窗正文（多行）。支持变量替换。
    /// </summary>
    [ObservableProperty]
    private string _dialogBody = "";

    /// <summary>
    /// 启动目标路径（.exe / 任意文件 / 文件夹）。不支持变量替换。
    /// </summary>
    [ObservableProperty]
    private string _targetPath = "";

    /// <summary>
    /// 是否在弹窗中显示目标路径。默认 false。
    /// </summary>
    [ObservableProperty]
    private bool _showPath;

    /// <summary>
    /// 是否在弹窗中显示目标 .exe 的关联图标。默认 false。
    /// </summary>
    [ObservableProperty]
    private bool _showIcon;

    /// <summary>
    /// 是否启用自动执行（到时间后自动按下"执行"按钮）。默认 false。
    /// </summary>
    [ObservableProperty]
    private bool _isAutoExecuteEnabled;

    /// <summary>
    /// 自动执行等待秒数。需与 <see cref="IsAutoExecuteEnabled"/> 配合使用。
    /// </summary>
    [ObservableProperty]
    private double _autoExecuteSeconds = 5;

    /// <summary>
    /// 自动执行倒计时的进度条样式（0=线性条，1=环形，2=隐藏）。默认 0（线性条）。
    /// 与设置页进度条样式下拉框的 SelectedIndex 直接绑定。
    /// </summary>
    [ObservableProperty]
    private int _countdownBarStyleIndex;

    /// <summary>
    /// 是否启用「交互融合」显示模式：开启后把询问内容融合到 ClassIsland 主界面
    /// 覆盖层显示（而非打开独立窗口）。默认 false。
    /// </summary>
    [ObservableProperty]
    private bool _isInteractiveFusion;
}
