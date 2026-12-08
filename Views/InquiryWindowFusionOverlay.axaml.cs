using System;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ClassIsland.Core;
using InquiryWindow.Actions;
using InquiryWindow.Models;
using InquiryWindow.Services;
using InquiryWindow.ViewModels;
using Microsoft.Extensions.Logging;

namespace InquiryWindow.Views;

/// <summary>
/// 「交互融合」覆盖窗口（桌面版专用）。
///
/// <para>
/// 参考 SystemTools 语音对话覆盖层的思路：无边框、透明背景、置顶、不显示任务栏图标，
/// 显示期间临时隐藏 ClassIsland 主界面，并把询问内容（询问窗 / 多按钮询问）贴合到
/// 主界面所在区域显示，而不是打开独立弹窗窗口。由「交互融合」开关（默认关闭）控制启用。
/// </para>
/// </summary>
public partial class InquiryWindowFusionOverlay : Window
{
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private static readonly IntPtr HwndTopmost = new(-1);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    private Window? _host;

    /// <summary>覆盖层显示期间临时隐藏主界面的守卫；关闭时恢复可见性。</summary>
    private MainWindowVisibilityGuard? _mainWindowVisibility;

    /// <summary>窗口已进入关闭流程，忽略宿主后续的尺寸 / 位置通知。</summary>
    private bool _isClosed;

    /// <summary>
    /// 正在写入宿主主界面可见性。ClassIsland 会因此折叠主界面内容并触发
    /// SizeChanged / IsVisibleChanged，此时不能把覆盖层当成“宿主已关闭”或重新贴合。
    /// </summary>
    private bool _isApplyingHostVisibility;

    /// <summary>
    /// 仅允许覆盖层内部主动关闭（弹窗按钮 / 自动执行 / 宿主生命周期）。
    /// 用户无法通过 Alt+F4 等快捷键关闭。
    /// </summary>
    private bool _allowClose;

    /// <summary>
    /// 主界面本身可能因「窗口置顶」设置不断重新声明置顶（ClassIsland 有前台/重排/定时巡检）。
    /// 覆盖层以较低频率重新声明自己的置顶层级，避免被主界面压住；只在窗口可见期间运行。
    /// </summary>
    private readonly DispatcherTimer _topmostReassertTimer;

    public InquiryWindowFusionOverlay()
    {
        InitializeComponent();
        // 无边框在 XAML 中通过 WindowDecorations="None" 设置。
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        Background = Brushes.Transparent;

        _topmostReassertTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _topmostReassertTimer.Tick += (_, _) => EnsureTopmost();

        // 窗口守卫：不允许快捷键（Alt+F4 等）关闭，只允许内部按钮 / 自动执行关闭。
        Closing += (_, e) =>
        {
            if (_allowClose ||
                e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown)
            {
                return;
            }

            e.Cancel = true;
        };

        // 禁止最小化：窗口被系统最小化时立即还原。
        this.GetObservable(WindowStateProperty).Subscribe(state =>
        {
            if (state == WindowState.Minimized)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    WindowState = WindowState.Normal;
                    Activate();
                }, DispatcherPriority.MaxValue);
            }
        });
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        // 原生句柄在 Open 后才可用；再次声明置顶，避免被同样置顶的主界面压住。
        EnsureTopmost();
        // 主界面在覆盖层显示前被临时隐藏，系统焦点可能落到其它窗口。
        // 主动激活覆盖层，避免第一次触摸只用于激活窗口、点不到按钮。
        Activate();
        if (OperatingSystem.IsWindows())
        {
            _topmostReassertTimer.Start();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _isClosed = true;
        _topmostReassertTimer.Stop();
        RestoreMainWindowVisibility();
        DetachHost();
        base.OnClosed(e);
    }

    /// <summary>
    /// 恢复 ClassIsland 主界面可见性。可在关闭窗口、显示失败等多个收尾路径重复调用。
    /// </summary>
    public void RestoreMainWindowVisibility()
    {
        _mainWindowVisibility?.Dispose();
        _mainWindowVisibility = null;
    }

    /// <summary>
    /// 取得 ClassIsland 主界面宿主窗口（用于覆盖定位）。
    /// 不能用 <see cref="AppBase.GetRootWindow"/>：它会优先返回当前激活的窗口
    /// （例如 ClassIsland 设置窗口），导致覆盖层贴合到错误的窗口上。
    /// </summary>
    private static Window? GetHostWindow()
    {
        return AppBase.Current.MainWindow is { IsVisible: true } mainWindow &&
               mainWindow.WindowState != WindowState.Minimized
            ? mainWindow
            : null;
    }

    /// <summary>
    /// 把覆盖窗口贴合到宿主窗口的位置与尺寸，使询问内容"融合"在主界面上。
    /// 与 SystemTools 覆盖层一致：优先取主界面实际可见区域（PART_GridWrapper 的并集），
    /// 并考虑 DPI 缩放；宿主不可用时回退到屏幕居中。
    /// </summary>
    private void AttachToHost(Window? host, ILogger? logger)
    {
        if (host is null)
        {
            // 没有可用的主界面：退化为居中的独立弹窗尺寸（高度随内容自适应）。
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Width = 500;
            Height = double.NaN;
            SizeToContent = SizeToContent.Height;
            MaxHeight = 800;
            try
            {
                var screen = Screens.Primary;
                if (screen is not null)
                {
                    var scaling = RenderScaling > 0 ? RenderScaling : 1.0;
                    Width = Math.Min(500, Math.Max(160, screen.WorkingArea.Width / scaling - 32));
                    MaxHeight = Math.Min(800, Math.Max(160, screen.WorkingArea.Height / scaling - 32));
                }
            }
            catch (Exception)
            {
                // 屏幕信息不可用时保留 800 上限。
            }
            UpdateContentHostSize();
            return;
        }

        _host = host;

        // 不设置 Owner：与 SystemTools 覆盖层一致，用「手动定位 + 置顶」贴合主界面，
        // 避免 owned window 在宿主置顶 / 最小化时被连带处理。
        ApplyHostTheme(host);
        UpdateHostBounds();
        UpdateContentHostSize();

        // 主界面被拖动 / 缩放 / 跨屏 DPI 变化时，覆盖层跟随移动，避免弹窗脱节。
        host.PositionChanged += OnHostPositionChanged;
        host.SizeChanged += OnHostSizeChanged;
        host.ScalingChanged += OnHostScalingChanged;
        host.Activated += OnHostActivated;
        host.Closed += OnHostClosed;
        host.PropertyChanged += OnHostPropertyChanged;
        host.ActualThemeVariantChanged += OnHostThemeChanged;
    }

    /// <summary>
    /// 覆盖层显示并激活后再隐藏主界面。
    /// 若先隐藏主界面，系统焦点可能先落到其它窗口，导致覆盖层第一次触摸只用于激活窗口。
    /// </summary>
    private void HideMainWindow(ILogger? logger)
    {
        if (_isClosed || _host is null || _mainWindowVisibility is not null)
        {
            return;
        }

        _isApplyingHostVisibility = true;
        try
        {
            _mainWindowVisibility = MainWindowVisibilityGuard.Hide(logger);
        }
        finally
        {
            _isApplyingHostVisibility = false;
        }
    }

    private void DetachHost()
    {
        if (_host is not { } host)
        {
            return;
        }

        host.PositionChanged -= OnHostPositionChanged;
        host.SizeChanged -= OnHostSizeChanged;
        host.ScalingChanged -= OnHostScalingChanged;
        host.Activated -= OnHostActivated;
        host.Closed -= OnHostClosed;
        host.PropertyChanged -= OnHostPropertyChanged;
        host.ActualThemeVariantChanged -= OnHostThemeChanged;
        _host = null;
    }

    private void OnHostPositionChanged(object? sender, PixelPointEventArgs e) => UpdateHostBounds();

    private void OnHostSizeChanged(object? sender, SizeChangedEventArgs e) => UpdateHostBounds();

    private void OnHostScalingChanged(object? sender, EventArgs e) => UpdateHostBounds();

    /// <summary>
    /// 主界面被激活（例如用户点击主界面）时，同样置顶的覆盖层可能被压到下面。
    /// 这里用原生 SetWindowPos 重新声明置顶，且不抢焦点。
    /// </summary>
    private void OnHostActivated(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(EnsureTopmost, DispatcherPriority.Background);
    }

    /// <summary>
    /// 宿主主界面关闭后，未设置 Owner 的覆盖层必须主动关闭，否则行动会一直等待。
    /// </summary>
    private void OnHostClosed(object? sender, EventArgs e) => CloseFromHost();

    private void OnHostPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (_isApplyingHostVisibility)
        {
            // 隐藏主界面会主动折叠内容，这是预期变化，不能当成宿主退出。
            return;
        }

        if (e.Property == Window.WindowStateProperty && _host?.WindowState == WindowState.Minimized)
        {
            // 主界面最小化后覆盖层不应独立留在桌面上。
            CloseFromHost();
        }
        else if (e.Property == Visual.IsVisibleProperty && _host is { IsVisible: false } &&
                 _mainWindowVisibility is null)
        {
            // 由我们自己的可见性守卫导致的隐藏不关闭覆盖层；只有用户 / 宿主主动隐藏才关闭。
            CloseFromHost();
        }
    }

    private void OnHostThemeChanged(object? sender, EventArgs e)
    {
        if (_host is { } host)
        {
            ApplyHostTheme(host);
        }
    }

    /// <summary>让覆盖层跟随主界面的亮 / 暗主题，对话框内的主题资源才会正确取色。</summary>
    private void ApplyHostTheme(Window host)
    {
        try
        {
            RequestedThemeVariant = host.ActualThemeVariant;
        }
        catch (InvalidOperationException)
        {
            // 宿主正在关闭等情况下忽略。
        }
    }

    private void CloseFromHost()
    {
        CloseFromOwner();
    }

    /// <summary>
    /// 内部主动关闭覆盖层。会设置放行标记，绕过用户快捷键关闭守卫。
    /// </summary>
    public void CloseFromOwner()
    {
        if (_isClosed)
        {
            return;
        }

        _allowClose = true;
        try
        {
            Close();
        }
        catch (InvalidOperationException)
        {
            // 窗口未显示 / 已关闭。
        }
    }

    /// <summary>
    /// 用 Win32 SetWindowPos 重新声明置顶（SWP_NOACTIVATE，不改变当前焦点）。
    /// 非 Windows 平台只依赖 Avalonia 的 Topmost 属性。
    /// </summary>
    private void EnsureTopmost()
    {
        if (!OperatingSystem.IsWindows() || !IsVisible)
        {
            return;
        }

        try
        {
            var handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (handle == IntPtr.Zero)
            {
                return;
            }

            SetWindowPos(
                handle, HwndTopmost, 0, 0, 0, 0,
                SwpNoSize | SwpNoMove | SwpNoActivate);
        }
        catch (Exception)
        {
            // 层级调整失败不应影响弹窗本身。
        }
    }

    private void UpdateHostBounds()
    {
        // 关闭过程中 / 隐藏主界面期间，宿主可能因内容折叠触发尺寸变化，不能据此缩放覆盖层。
        if (_host is not { } host || _isClosed || _isApplyingHostVisibility ||
            _mainWindowVisibility is not null)
        {
            return;
        }

        try
        {
            var scaling = host.RenderScaling > 0 ? host.RenderScaling : 1.0;
            if (GetIslandScreenRect(host) is { } island)
            {
                Position = island.Position;
                Width = Math.Max(1, island.Width / scaling);
                Height = Math.Max(1, island.Height / scaling);
            }
            else
            {
                Position = host.Position;
                Width = Math.Max(1, host.Bounds.Width);
                Height = Math.Max(1, host.Bounds.Height);
            }

            // 尺寸变化后重新声明置顶，避免原生窗口在调整 bounds 时掉到主界面下方。
            if (IsVisible)
            {
                Dispatcher.UIThread.Post(EnsureTopmost, DispatcherPriority.Background);
            }
        }
        catch (Exception)
        {
            // 宿主正在关闭等情况下忽略定位失败，等待窗口自然关闭。
        }
    }

    /// <summary>
    /// 内容在融合覆盖层里不能沿用独立窗口的固定尺寸：给 ContentHost 一个明确宽度，
    /// 并在高度上留出边距，确保内容卡片过大时内部的 ScrollViewer 能正常滚动而不是被窗口裁掉。
    /// </summary>
    private void UpdateContentHostSize()
    {
        if (ContentHost is null)
        {
            return;
        }

        var width = double.IsFinite(Width) && Width > 0 ? Width : 500;
        var height = double.IsFinite(Height) && Height > 0
            ? Height
            : double.IsFinite(MaxHeight) && MaxHeight > 0
                ? MaxHeight
                : double.PositiveInfinity;

        ContentHost.Width = Math.Max(1, Math.Min(500, width));
        ContentHost.MaxHeight = double.IsInfinity(height)
            ? 800
            : Math.Max(1, height - 32);
    }

    private (PixelPoint Position, double Width, double Height)? _lastIslandRect;

    /// <summary>
    /// 计算主界面可见区域（PART_GridWrapper 各实例的屏幕矩形并集，单位为物理像素）。
    /// 与 SystemTools 的 MainWindowAreaService 一致：可见区域取不到时退回到布局区域，
    /// 仍取不到则沿用上一次成功结果，避免主界面隐藏 / 最小化瞬间弹窗跳到错误位置。
    /// </summary>
    private (PixelPoint Position, double Width, double Height)? GetIslandScreenRect(Window host)
    {
        try
        {
            var rects = GetGridScreenRects(host, visibleOnly: true);
            if (rects.Count == 0)
            {
                rects = GetGridScreenRects(host, visibleOnly: false);
            }

            if (rects.Count == 0)
            {
                return _lastIslandRect;
            }

            var left = rects.Min(rect => rect.X);
            var top = rects.Min(rect => rect.Y);
            var right = rects.Max(rect => rect.Right);
            var bottom = rects.Max(rect => rect.Bottom);
            var result = (new PixelPoint(left, top), right - left, bottom - top);
            _lastIslandRect = result;
            return result;
        }
        catch (InvalidOperationException)
        {
            return _lastIslandRect;
        }
    }

    private static List<PixelRect> GetGridScreenRects(Window host, bool visibleOnly)
    {
        return host.GetVisualDescendants()
            .OfType<Grid>()
            .Where(grid => grid.Name == "PART_GridWrapper" &&
                           (!visibleOnly || grid.IsEffectivelyVisible) &&
                           grid.Bounds.Width > 0 && grid.Bounds.Height > 0)
            .Select(GetScreenRect)
            .Where(rect => rect.Width > 0 && rect.Height > 0)
            .ToList();
    }

    private static PixelRect GetScreenRect(Control control)
    {
        var topLeft = control.PointToScreen(new Point(0, 0));
        var bottomRight = control.PointToScreen(new Point(control.Bounds.Width, control.Bounds.Height));
        var left = Math.Min(topLeft.X, bottomRight.X);
        var top = Math.Min(topLeft.Y, bottomRight.Y);
        var right = Math.Max(topLeft.X, bottomRight.X);
        var bottom = Math.Max(topLeft.Y, bottomRight.Y);
        return new PixelRect(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }

    /// <summary>
    /// 显示「询问窗」弹窗（是 / 否）并等待用户选择。
    /// 逻辑与 AndroidDialogService.ShowInquiryWindowAsync 一致，宿主由覆盖窗口替代。
    /// </summary>
    public static async Task<InquiryWindowResult> ShowInquiryWindowAsync(
        InquiryWindowActionSettings settings,
        ILogger logger,
        string titleResolved,
        string bodyResolved,
        bool hasPath,
        Bitmap? icon)
    {
        var overlay = new InquiryWindowFusionOverlay
        {
            Title = "询问窗"
        };

        var vm = new InquiryWindowWindow.ViewModel
        {
            WindowCaption = "询问窗",
            DialogTitle = titleResolved,
            DialogBody = bodyResolved,
            PathText = settings.TargetPath,
            IsPathVisible = settings.ShowPath && hasPath,
            Icon = icon,
            CanExecute = hasPath,
            CountdownBarStyleIndex = settings.CountdownBarStyleIndex,
        };

        var content = new InquiryWindowDialogContent { DataContext = vm };
        if (overlay.ContentHost is null)
        {
            logger.LogError("[交互融合] 询问窗覆盖层缺少 ContentHost，回退为取消。");
            return InquiryWindowResult.Cancel;
        }
        overlay.ContentHost.Content = content;

        try
        {
            // 内容就绪后再定位并隐藏主界面，避免中途提前返回导致主界面停留在隐藏状态。
            overlay.AttachToHost(GetHostWindow(), logger);

            var tcs = new TaskCompletionSource<InquiryWindowResult>();
            SmoothCountdown? countdown = null;

            // 覆盖窗口可能尚未显示就失败，Close() 需要容忍这种情况。
            void CloseOverlay()
            {
                overlay.CloseFromOwner();
            }

            // 统一结束流程：无论用户选择、倒计时归零还是窗口被外部关闭，
            // 都先停表并复位倒计时状态，再返回结果；需要时关闭覆盖层。
            void Finish(InquiryWindowResult result, bool closeOverlay)
            {
                if (tcs.Task.IsCompleted)
                {
                    return;
                }

                countdown?.Stop();
                countdown = null;
                vm.IsAutoExecuteActive = false;
                vm.AutoExecuteRemainingSeconds = 0;
                vm.CountdownText = string.Empty;
                tcs.TrySetResult(result);

                if (closeOverlay)
                {
                    CloseOverlay();
                }
            }

            // 只有真正允许关闭时才结束；用户快捷键关闭会被窗口守卫取消，不能抢先完成行动。
            overlay.Closing += (_, e) =>
            {
                if (!e.Cancel)
                {
                    Finish(InquiryWindowResult.Cancel, closeOverlay: false);
                }
            };

            Action<InquiryWindowResult> onResultChosen = result => Finish(result, closeOverlay: true);
            content.ResultChosen += onResultChosen;

            // 自动执行倒计时：归零时等效「执行」。
            if (settings.IsAutoExecuteEnabled && hasPath)
            {
                var seconds = Math.Max(1, (int)Math.Ceiling(settings.AutoExecuteSeconds));
                vm.IsAutoExecuteActive = true;
                vm.AutoExecuteMaxSeconds = seconds;
                vm.AutoExecuteRemainingSeconds = seconds;
                vm.CountdownText = CountdownTextFormatter.Format(seconds);

                countdown = new SmoothCountdown(seconds);
                countdown.FrameChanged += remaining => vm.AutoExecuteRemainingSeconds = remaining;
                countdown.SecondChanged += remaining => vm.CountdownText = CountdownTextFormatter.Format(remaining);
                countdown.Completed += () => Finish(InquiryWindowResult.Execute, closeOverlay: true);
                countdown.Start();
            }

            try
            {
                overlay.Show();
                overlay.Activate();
                overlay.HideMainWindow(logger);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "交互融合模式下显示「询问窗」弹窗失败，回退为取消。");
                Finish(InquiryWindowResult.Cancel, closeOverlay: true);
            }

            var result = await tcs.Task;
            content.ResultChosen -= onResultChosen;
            return result;
        }
        finally
        {
            overlay.CloseFromOwner();
            overlay.RestoreMainWindowVisibility();
            overlay.DetachHost();
        }
    }

    /// <summary>
    /// 显示「多按钮询问」弹窗（承载按钮列表 / 倒计时 / 背景）并等待关闭。
    /// 逻辑与 AndroidDialogService.ShowMultiButtonPromptAsync 一致，宿主由覆盖窗口替代。
    /// </summary>
    public static async Task ShowMultiButtonPromptAsync(MultiButtonPromptViewModel vm, ILogger logger)
    {
        logger.LogInformation("[交互融合] 显示「多按钮询问」覆盖窗口，按钮数={Count}。", vm.Buttons?.Count ?? 0);
        var overlay = new InquiryWindowFusionOverlay
        {
            Title = vm.Title
        };

        var content = new MultiButtonPromptDialogContent { DataContext = vm };
        logger.LogInformation("[交互融合] 准备注入多按钮询问内容，ContentHost={ContentHost}。",
            overlay.ContentHost is null ? "null" : "ok");
        if (overlay.ContentHost is null)
        {
            logger.LogError("[交互融合] 多按钮询问覆盖层缺少 ContentHost，已跳过本次弹窗。");
            vm.Cleanup();
            return;
        }
        overlay.ContentHost.Content = content;

        // ViewModel 通过 RequestClose 请求关闭（用户点了某个按钮）。
        void OnRequestClose() => overlay.CloseFromOwner();

        // 操作验证窗口以覆盖层为 owner，避免被置顶的覆盖层压住。
        vm.OwnerWindow = overlay;

        try
        {
            // 内容就绪后再定位并隐藏主界面，避免中途提前返回导致主界面停留在隐藏状态。
            overlay.AttachToHost(GetHostWindow(), logger);

            vm.RequestClose += OnRequestClose;

            var tcs = new TaskCompletionSource();
            overlay.Closed += (_, _) => tcs.TrySetResult();

            // 自动执行倒计时（与桌面版一致，由 ViewModel 驱动）。
            vm.StartAutoExecuteCountdown();
            // 弹窗打开即启动交互倒计时：为启用了「交互倒计时」的按钮锁定 N 秒。
            vm.StartInteractionCountdowns();

            try
            {
                overlay.Show();
                overlay.Activate();
                overlay.HideMainWindow(logger);
                logger.LogInformation("[交互融合] 多按钮询问覆盖窗口已成功显示。");
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "交互融合模式下显示「多按钮询问」弹窗失败。");
                // 显示失败时窗口不会触发 Closed，必须主动结束等待，否则行动会永久挂起。
                tcs.TrySetResult();
                overlay.CloseFromOwner();
            }

            await tcs.Task;
        }
        finally
        {
            vm.RequestClose -= OnRequestClose;
            vm.OwnerWindow = null;
            vm.Cleanup();
            overlay.CloseFromOwner();
            overlay.RestoreMainWindowVisibility();
            overlay.DetachHost();
        }
    }
}