using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using ClassIsland.Core;
using InquiryWindow.Helpers;
using InquiryWindow.ViewModels;

namespace InquiryWindow.Views;

public partial class MultiButtonPromptWindow : Window
{
    private MultiButtonPromptViewModel? _subscribedVm;
    private readonly BorderlessWindowDragHelper _windowDrag;
    private bool _allowClose;
    private DispatcherTimer? _topmostReassertTimer;

    public MultiButtonPromptWindow()
    {
        InitializeComponent();
        _windowDrag = new BorderlessWindowDragHelper(this);
        DataContextChanged += OnDataContextChanged;

        // 窗口守卫：不允许 Esc / Alt+F4 等快捷键关闭。
        // 只有弹窗内部按钮或自动执行通过 RequestClose 走 _allowClose 才能真正关闭。
        Closing += (_, e) =>
        {
            if (_allowClose ||
                e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown)
            {
                return;
            }

            // 预览窗口没有运行时按钮可点（例如配置损坏导致按钮为空）时，
            // 允许快捷键关闭，避免把用户困在预览里；正式弹窗仍然必须点按钮。
            if (DataContext is MultiButtonPromptViewModel { IsPreviewMode: true })
            {
                return;
            }

            e.Cancel = true;
        };

        // 拦截最小化：自动还原（与 v1 InquiryWindowWindow 一致）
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
    /// OS 窗口标题。无标题栏时主要供系统识别窗口；内容区顶部小标题由弹窗自行绘制。
    /// </summary>
    public string WindowTitle
    {
        get => Title ?? "";
        set => Title = value;
    }

    private void OnDataContextChanged(object? sender, System.EventArgs e)
    {
        // 先拆旧 VM 的订阅，避免泄漏。
        if (_subscribedVm is not null)
        {
            _subscribedVm.RequestClose -= CloseWindow;
            _subscribedVm.OwnerWindow = null;
            _subscribedVm.Cleanup();
            _subscribedVm = null;
        }
        if (DataContext is MultiButtonPromptViewModel vm)
        {
            vm.RequestClose += CloseWindow;
            vm.OwnerWindow = this;
            _subscribedVm = vm;
            ApplyCustomSize(vm);
        }
    }

    /// <summary>
    /// 「详细设置 → 窗口大小」开启时，用配置的宽高覆盖 XAML 默认的 500×280。
    /// 宽高下限仍受窗口的 MinWidth / MinHeight 约束。
    /// </summary>
    private void ApplyCustomSize(MultiButtonPromptViewModel vm)
    {
        if (!vm.UseCustomWindowSize)
        {
            return;
        }

        Width = Math.Max(MinWidth,
            double.IsFinite(vm.CustomWindowWidth) ? vm.CustomWindowWidth : 500);
        Height = Math.Max(MinHeight,
            double.IsFinite(vm.CustomWindowHeight) ? vm.CustomWindowHeight : 280);
    }

    /// <summary>
    /// 自定义尺寸可能大于屏幕工作区（例如四块大屏拼起来的配置换到笔记本上），
    /// 显示后按工作区收缩，避免弹窗超出屏幕、按钮看不到。
    /// </summary>
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        ClampToWorkingArea();
        // 弹窗可能从后台行动触发。主动激活窗口，避免第一次触摸只用于激活窗口，
        // 表现为「第一下点按钮没反应，第二下才行」。
        Activate();

        // 其它插件的置顶悬浮窗（如值日表）可能在本窗口之后重新声明置顶。
        // 本窗口启用置顶时，定期把它提到置顶组最上层，保证询问窗始终可见。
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

            // 最小尺寸也不能超过工作区，否则窗口无法完整显示。
            MinWidth = Math.Min(MinWidth, maxWidth);
            MinHeight = Math.Min(MinHeight, maxHeight);
            if (Width > maxWidth)
            {
                Width = maxWidth;
            }
            if (Height > maxHeight)
            {
                Height = maxHeight;
            }
        }
        catch (Exception)
        {
            // 屏幕信息不可用时保持原尺寸。
        }
    }

    private void CloseWindow()
    {
        _allowClose = true;
        try
        {
            Close();
        }
        catch (InvalidOperationException)
        {
            // 宿主正在关闭等情况下忽略重复关闭。
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        StopTopmostReassertTimer();
        if (_subscribedVm is not null)
        {
            _subscribedVm.RequestClose -= CloseWindow;
            _subscribedVm.OwnerWindow = null;
            _subscribedVm.Cleanup();
            _subscribedVm = null;
        }
        base.OnClosed(e);
    }

    /// <summary>
    /// 弹窗显示，兼容 root window 不存在的情况。返回 Task 等弹窗关闭。
    /// <paramref name="owner"/> 为空时回退到宿主根窗口（预览时可显式传入详细设置窗口）。
    /// </summary>
    public async Task ShowDialogCompat(Window? owner = null)
    {
        owner ??= AppBase.Current.GetRootWindow() as Window;
        if (owner is Window windowOwner)
        {
            // 宿主窗口先关闭时主动结束模态弹窗，避免关闭守卫把弹窗留成孤立窗口。
            void OnOwnerClosed(object? s, EventArgs e) => CloseWindow();
            windowOwner.Closed += OnOwnerClosed;
            try
            {
                await ShowDialog<object?>(windowOwner);
            }
            finally
            {
                windowOwner.Closed -= OnOwnerClosed;
            }
        }
        else
        {
            // 先订阅 Closed，再 Show()：避免窗口在订阅前被同步关闭导致 Task 永远不 complete。
            var tcs = new TaskCompletionSource<object?>();
            void OnClosed(object? s, System.EventArgs e)
            {
                Closed -= OnClosed;
                tcs.TrySetResult(null);
            }
            Closed += OnClosed;
            Show();
            Activate();
            await tcs.Task;
        }
    }
}
