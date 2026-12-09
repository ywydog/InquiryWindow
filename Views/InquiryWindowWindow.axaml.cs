using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using InquiryWindow.Actions;
using InquiryWindow.Helpers;
using InquiryWindow.Models;
using InquiryWindow.Services;

namespace InquiryWindow.Views;

public partial class InquiryWindowWindow : Window
{
    private readonly ViewModel _vm = new();
    private readonly BorderlessWindowDragHelper _windowDrag;
    private bool _allowClose;
    private bool _acrylicApplied;
    private SmoothCountdown? _autoExecuteCountdown;
    private DispatcherTimer? _topmostReassertTimer;

    public InquiryWindowWindow()
    {
        InitializeComponent();
        _windowDrag = new BorderlessWindowDragHelper(this);
        DataContext = _vm;
        DialogContent.ResultChosen += OnResultChosen;

        // 窗口守卫：必须通过弹窗按钮才能关闭；不允许 Esc / Alt+F4 等快捷键关闭。
        Closing += (_, e) =>
        {
            if (_allowClose ||
                e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown)
            {
                return;
            }

            e.Cancel = true;
        };

        // 窗口被系统关闭 / 主窗口退出时停止计时，避免计时器继续持有已关闭窗口的 ViewModel。
        Closed += (_, _) =>
        {
            StopTopmostReassertTimer();
            CancelAutoExecuteCountdown();
        };

        // 拦截最小化：自动还原
        this.GetObservable(WindowStateProperty).Subscribe(s =>
        {
            if (s == WindowState.Minimized)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    WindowState = WindowState.Normal;
                    Activate();
                }, DispatcherPriority.MaxValue);
            }
        });
    }

    /// <summary>
    /// OS 窗口标题。无标题栏时主要供系统识别窗口；顶部小标题见 <see cref="WindowCaption"/>。
    /// </summary>
    public string WindowTitle
    {
        get => Title ?? "";
        set
        {
            Title = value;
            _vm.WindowCaption = value;
        }
    }

    public string WindowCaption
    {
        get => _vm.WindowCaption;
        set => _vm.WindowCaption = value;
    }

    public string DialogTitle
    {
        get => _vm.DialogTitle;
        set => _vm.DialogTitle = value;
    }

    public string DialogBody
    {
        get => _vm.DialogBody;
        set => _vm.DialogBody = value;
    }

    public string PathText
    {
        get => _vm.PathText;
        set => _vm.PathText = value;
    }

    public bool IsPathVisible
    {
        get => _vm.IsPathVisible;
        set => _vm.IsPathVisible = value;
    }

    public new Bitmap? Icon
    {
        get => _vm.Icon;
        set => _vm.Icon = value;
    }

    public bool CanExecute
    {
        get => _vm.CanExecute;
        set => _vm.CanExecute = value;
    }

    /// <summary>
    /// 预览模式：仅供设置页调试外观用。
    /// 打开时隐藏「取消 / 执行」按钮，只显示「看完了」按钮（点击只关闭弹窗，
    /// 不会触发任何后续动作，也不会启动自动执行倒计时）。
    /// </summary>
    public bool IsPreviewMode
    {
        get => _vm.IsPreviewMode;
        set => _vm.IsPreviewMode = value;
    }

    /// <summary>
    /// 弹窗结果。默认 <see cref="InquiryWindowResult.Cancel"/>；
    /// 用户点"执行"后被改写为 <see cref="InquiryWindowResult.Execute"/>。
    /// </summary>
    public InquiryWindowResult Result { get; private set; } = InquiryWindowResult.Cancel;

    /// <summary>
    /// 启用 / 关闭询问窗的亚克力模糊背景。
    /// 启用时把窗口设为 <c>AcrylicBlur</c> 透明 + 内部 Border 改用半透明系统画刷。
    /// tint 透明度由 <see cref="AcrylicTintOpacity"/> 控制（0~1）。
    /// </summary>
    public bool UseAcrylicBackground
    {
        get => _vm.IsAcrylicActive;
        set
        {
            if (_vm.IsAcrylicActive == value) return;
            _vm.IsAcrylicActive = value;
            ApplyAcrylicState();
        }
    }

    /// <summary>
    /// 亚克力背景色调不透明度（0~1）。值越小背景越透明，桌面越清晰。
    /// 仅在 <see cref="UseAcrylicBackground"/> 为 true 时生效。
    /// </summary>
    public double AcrylicTintOpacity
    {
        get => _vm.AcrylicTintOpacity;
        set
        {
            var clamped = Math.Clamp(value, 0.0, 1.0);
            if (Math.Abs(_vm.AcrylicTintOpacity - clamped) < 0.0001) return;
            _vm.AcrylicTintOpacity = clamped;
            ApplyAcrylicState();
        }
    }

    /// <summary>
    /// 显示确认弹窗并等待用户选择。
    /// 复刻 v1 的语义：通过 <see cref="Result"/> 统一返回结果，
    /// 并在关闭前用 <see cref="_allowClose"/> 拦截非按钮关闭。
    /// 参数改成 <see cref="TopLevel"/> 是因为 Misha 起 <c>AppBase.GetRootWindow()</c>
    /// 返回的是 <see cref="TopLevel"/>（不再保证是 <see cref="Window"/>）。
    /// </summary>
    public async Task<InquiryWindowResult> ShowDialog(TopLevel? owner = null)
    {
        _allowClose = false;

        if (owner is Window windowOwner)
        {
            // 宿主窗口先关闭时主动结束模态弹窗，避免关闭守卫把弹窗留成孤立窗口。
            void OnOwnerClosed(object? s, EventArgs e) => CloseProgrammatically();
            windowOwner.Closed += OnOwnerClosed;
            try
            {
                return await base.ShowDialog<InquiryWindowResult>(windowOwner);
            }
            finally
            {
                windowOwner.Closed -= OnOwnerClosed;
            }
        }

        Show();
        Activate();
        var tcs = new TaskCompletionSource<InquiryWindowResult>();
        Closed += (_, _) => tcs.TrySetResult(Result);
        return await tcs.Task;
    }

    /// <summary>
    /// 把当前的 <see cref="UseAcrylicBackground"/> + <see cref="AcrylicTintOpacity"/>
    /// 实际应用到窗口和内容 Border 上。
    /// 默认状态是纯色风格（沿用原版），打开亚克力时改用 AcrylicBlur 透明 + 半透明系统画刷。
    /// </summary>
    private void ApplyAcrylicState()
    {
        if (_vm.IsAcrylicActive)
        {
            // 打开亚克力：窗口透到桌面 + AcrylicBlur 模糊，
            // 内容 Border 用系统 ChromeMediumLow 画刷并按用户设定的 tint 调整不透明度。
            TransparencyLevelHint = new[] { WindowTransparencyLevel.AcrylicBlur };
            Background = Brushes.Transparent;

            DialogContent.SetContentBackground(
                new SolidColorBrush(GetAcrylicTintColor(_vm.AcrylicTintOpacity)));
            _acrylicApplied = true;
        }
        else if (_acrylicApplied)
        {
            // 只调整透明度而亚克力本就未开启时，不能动背景，
            // 否则会把 XAML 里 DynamicResource 的常态底色清掉，弹窗变成透明/黑底。
            // 无标题栏窗口始终需要透明宿主，才能露出卡片的圆角。
            TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
            Background = Brushes.Transparent;

            DialogContent.ResetContentBackground();
            _acrylicApplied = false;
        }
    }

    /// <summary>
    /// 按不透明度算出一组用于亚克力 tint 的颜色（深色/浅色主题各一套）。
    /// 直接用 alpha 比对会偏暗，这里用 FluentAvalonia 自带的 ChromeMediumLow 颜色为基础，
    /// 按用户值在 0（完全透明）~1（接近纯色）之间插值。
    /// </summary>
    private static Color GetAcrylicTintColor(double opacity)
    {
        // RequestedThemeVariant 在「跟随系统」模式下恒为 Default，不能直接用来判断亮/暗；
        // 为 Default 时改用平台实际主题（FluentAvalonia 的 PreferSystemTheme 也走这里）。
        var requested = Application.Current?.RequestedThemeVariant ?? ThemeVariant.Light;
        bool isDark;
        if (requested == ThemeVariant.Default)
        {
            isDark = Application.Current?.PlatformSettings?.GetColorValues().ThemeVariant
                     == PlatformThemeVariant.Dark;
        }
        else
        {
            isDark = requested == ThemeVariant.Dark;
        }

        // 参考 ConvenientText 的视觉：深色模式用 #2D2D2D 半透、浅色模式用 #F3F3F3 半透。
        var baseColor = isDark
            ? Color.FromRgb(0x2D, 0x2D, 0x2D)
            : Color.FromRgb(0xF3, 0xF3, 0xF3);
        // opacity 0.5 → 半透；1 → 全不透明；0 → 完全透明（交给 AcrylicBlur 看桌面）。
        var alpha = (byte)Math.Clamp(opacity * 255, 0, 255);
        return Color.FromArgb(alpha, baseColor.R, baseColor.G, baseColor.B);
    }

    /// <summary>
    /// 内容控件（取消 / 执行 / 看完了）的统一点击入口。
    /// </summary>
    private void OnResultChosen(InquiryWindowResult result)
    {
        CancelAutoExecuteCountdown();
        Result = result;
        CloseProgrammatically();
    }

    private void CloseProgrammatically()
    {
        _allowClose = true;
        if (!IsVisible)
        {
            // 窗口可能尚未显示（例如极短的倒计时在 ShowDialog 前归零），Close 会抛异常。
            return;
        }

        try
        {
            base.Close(Result);
        }
        catch (InvalidOperationException)
        {
            // 宿主正在关闭等情况下忽略重复关闭。
        }
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        ClampToWorkingArea();
        // 弹窗可能从后台行动触发。主动激活窗口，避免第一次触摸只用于激活窗口，
        // 表现为「第一下点按钮没反应，第二下才行」。
        Activate();

        // 其它插件的置顶悬浮窗（如值日表）可能在本窗口之后重新声明置顶。
        // 弹窗存活期间定期把本窗口提到置顶组最上层，保证询问窗始终可见。
        StartTopmostReassertTimer();
        WindowTopmostHelper.Reassert(this);
    }

    private void StartTopmostReassertTimer()
    {
        if (_topmostReassertTimer is not null)
        {
            return;
        }

        _topmostReassertTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _topmostReassertTimer.Tick += OnTopmostReassertTick;
        _topmostReassertTimer.Start();
    }

    private void StopTopmostReassertTimer()
    {
        if (_topmostReassertTimer is null)
        {
            return;
        }

        _topmostReassertTimer.Stop();
        _topmostReassertTimer.Tick -= OnTopmostReassertTick;
        _topmostReassertTimer = null;
    }

    private void OnTopmostReassertTick(object? sender, EventArgs e) =>
        WindowTopmostHelper.Reassert(this);

    /// <summary>小屏 / 高缩放下按工作区收缩默认 500×240，避免窗口超出屏幕。</summary>
    private void ClampToWorkingArea()
    {
        try
        {
            var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
            if (screen is null)
            {
                return;
            }

            var scaling = RenderScaling > 0 ? RenderScaling : 1.0;
            var maxWidth = screen.WorkingArea.Width / scaling;
            var maxHeight = screen.WorkingArea.Height / scaling;

            MinHeight = Math.Min(MinHeight, maxHeight);
            if (Width > maxWidth) Width = maxWidth;
            if (Height > maxHeight) Height = maxHeight;
        }
        catch (Exception)
        {
            // 屏幕信息不可用时保持默认尺寸。
        }
    }

    /// <summary>
    /// 启动自动执行倒计时。倒计时归零时按"执行"关闭弹窗。
    /// 必须在 ShowDialog 之前调用。调用后用户点取消/执行会自动停止计时。
    /// </summary>
    /// <param name="seconds">倒计时秒数（&lt;=0 时不会启动）。</param>
    /// <param name="countdownBarStyleIndex">进度条样式索引（0=线性条，1=环形，2=隐藏）。</param>
    public void StartAutoExecuteCountdown(int seconds, int countdownBarStyleIndex)
    {
        if (seconds <= 0) return;
        CancelAutoExecuteCountdown();
        _vm.CountdownBarStyleIndex = countdownBarStyleIndex;
        _vm.AutoExecuteMaxSeconds = seconds;
        _vm.AutoExecuteRemainingSeconds = seconds;
        _vm.IsAutoExecuteActive = true;
        _vm.CountdownText = CountdownTextFormatter.Format(seconds);

        var countdown = new SmoothCountdown(seconds);
        countdown.FrameChanged += remaining => _vm.AutoExecuteRemainingSeconds = remaining;
        countdown.SecondChanged += remaining => _vm.CountdownText = CountdownTextFormatter.Format(remaining);
        countdown.Completed += () =>
        {
            // 倒计时归零：等同于按"执行"
            CancelAutoExecuteCountdown();
            Result = InquiryWindowResult.Execute;
            CloseProgrammatically();
        };
        _autoExecuteCountdown = countdown;
        countdown.Start();
    }

    /// <summary>
    /// 停止自动执行倒计时（用户已主动选择或窗口被销毁时调用）。
    /// </summary>
    public void CancelAutoExecuteCountdown()
    {
        var countdown = _autoExecuteCountdown;
        _autoExecuteCountdown = null;
        countdown?.Stop();
        _vm.IsAutoExecuteActive = false;
        _vm.AutoExecuteRemainingSeconds = 0;
        _vm.CountdownText = string.Empty;
    }

    public partial class ViewModel : CountdownPresentation
    {
        [ObservableProperty] private string _windowCaption = "";
        [ObservableProperty] private string _dialogTitle = "";
        [ObservableProperty] private string _dialogBody = "";
        [ObservableProperty] private string _pathText = "";
        [ObservableProperty] private bool _isPathVisible;
        [ObservableProperty] private Bitmap? _icon;
        [ObservableProperty] private bool _isIconVisible;

        partial void OnIconChanged(Bitmap? value)
        {
            IsIconVisible = value is not null;
        }
        [ObservableProperty] private bool _canExecute = true;
        [ObservableProperty] private bool _isAutoExecuteActive;
        [ObservableProperty] private string _countdownText = string.Empty;
        [ObservableProperty] private double _autoExecuteMaxSeconds;
        [ObservableProperty] private double _autoExecuteRemainingSeconds;

        // 亚克力背景：仅用于本窗口内 UI 与初始化时同步；最终值由外部属性驱动。
        [ObservableProperty] private bool _isAcrylicActive;
        [ObservableProperty] private double _acrylicTintOpacity = 0.5;

        // 预览模式：仅显示「看完了」按钮，隐藏「取消 / 执行」。
        [ObservableProperty] private bool _isPreviewMode;
    }
}
