using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace InquiryWindow.Helpers;

/// <summary>
/// 无标题栏窗口的「无把手拖动」。
///
/// <para>
/// 参考 SecRandom 悬浮窗的交互：按下任意空白区域后移动超过阈值即可拖动窗口，
/// 不额外绘制拖拽把手；按在按钮、输入框、滚动条等交互控件上时只交给控件处理，
/// 因此按钮点击不会被拖动吞掉。触摸 / 手写笔使用更大的死区，避免点按被误判为拖动。
/// </para>
/// </summary>
internal sealed class BorderlessWindowDragHelper
{
    private const double MouseDragThreshold = 4.0;
    private const double TouchDragThreshold = 8.0;

    /// <summary>判断 ScrollViewer 是否真的可滚动时允许的布局误差（DIP）。</summary>
    private const double ScrollableEpsilon = 1.0;

    private readonly Window _window;
    private bool _pressed;
    private bool _dragging;
    private int _pointerId = -1;
    private PixelPoint _startScreenPoint;
    private PixelPoint _startWindowPosition;

    public BorderlessWindowDragHelper(Window window)
    {
        _window = window;

        _window.AddHandler(
            InputElement.PointerPressedEvent, OnPointerPressed,
            Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        _window.AddHandler(
            InputElement.PointerMovedEvent, OnPointerMoved,
            Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        _window.AddHandler(
            InputElement.PointerReleasedEvent, OnPointerReleased,
            Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        _window.AddHandler(
            InputElement.PointerCaptureLostEvent, OnPointerCaptureLost,
            Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!IsPrimaryContact(e))
        {
            return;
        }

        // 按在按钮 / 可滚动区域上：先结束可能残留的跟踪状态，再把本次手势完整交给控件。
        // 触摸在窗口外松手时可能收不到 PointerReleased，若不在这里清理，下一次点按钮
        // 就会被残留状态当成拖窗起点，表现为「按钮很难点」。
        if (IsInteractiveSource(e.Source, e.Pointer.Type))
        {
            Reset();
            return;
        }

        // 每次新的按下都从零开始跟踪，避免上一次手势的残留状态影响本次拖动。
        Reset();
        _pressed = true;
        _pointerId = e.Pointer.Id;
        var scaling = _window.RenderScaling > 0 ? _window.RenderScaling : 1.0;
        _startScreenPoint = _window.Position + ToPixelPoint(e.GetPosition(_window), scaling);
        _startWindowPosition = _window.Position;
        // 刻意不捕获指针：短按仍要完整交给按钮 / 文本控件处理。
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_pressed || e.Pointer.Id != _pointerId)
        {
            return;
        }

        if (e.Pointer.Type == PointerType.Mouse &&
            !e.GetCurrentPoint(_window).Properties.IsLeftButtonPressed)
        {
            Reset();
            return;
        }

        var current = e.GetPosition(_window);
        var scaling = _window.RenderScaling > 0 ? _window.RenderScaling : 1.0;
        // 用「窗口位置 + 窗口内坐标」换算成屏幕坐标：窗口拖动后窗口内坐标会跟着变，
        // 只用窗口内坐标做差会让拖动在中途“停住”。
        var currentScreen = _window.Position + ToPixelPoint(current, scaling);
        var deltaX = currentScreen.X - _startScreenPoint.X;
        var deltaY = currentScreen.Y - _startScreenPoint.Y;
        var threshold = e.Pointer.Type is PointerType.Touch or PointerType.Pen
            ? TouchDragThreshold
            : MouseDragThreshold;
        if (!_dragging &&
            Math.Abs(deltaX) < threshold * scaling &&
            Math.Abs(deltaY) < threshold * scaling)
        {
            return;
        }

        if (!_dragging)
        {
            _dragging = true;
            e.Pointer.Capture(_window);
        }

        var target = new PixelPoint(
            _startWindowPosition.X + deltaX,
            _startWindowPosition.Y + deltaY);
        _window.Position = ClampToWorkingArea(target);
        e.Handled = true;
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Pointer.Id != _pointerId)
        {
            return;
        }

        var wasDragging = _dragging;
        e.Pointer.Capture(null);
        Reset();
        if (wasDragging)
        {
            // 拖动已经发生过，阻止同一次松手再触发按钮 Click。
            e.Handled = true;
        }
    }

    private void OnPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        // 只有窗口自己失去指针捕获时才结束拖动。
        // 开始拖动时会把指针从 ScrollViewer 抢到窗口上，ScrollViewer 随后冒泡的
        // CaptureLost 不能把刚开始的拖动重置掉（否则窗口只挪动几像素就停住）。
        if (e.Pointer.Id == _pointerId && ReferenceEquals(e.Source, _window))
        {
            Reset();
        }
    }

    private void Reset()
    {
        _pressed = false;
        _dragging = false;
        _pointerId = -1;
    }

    private bool IsPrimaryContact(PointerPressedEventArgs e)
    {
        return e.Pointer.Type is PointerType.Touch or PointerType.Pen
               || e.GetCurrentPoint(_window).Properties.IsLeftButtonPressed;
    }

    /// <summary>
    /// 按钮、输入框、滚动条等控件自己需要处理指针，不允许它们成为拖窗起点。
    /// 鼠标 / 手写笔允许从文字区域拖动窗口；触摸时只有「内容真的可以滚动」的
    /// ScrollViewer 才保留滚动手势——内容未超出视口时（例如很短的副提示），
    /// 它只是普通布局容器，应当允许从这里拖动窗口。
    /// </summary>
    private static bool IsInteractiveSource(object? source, PointerType pointerType)
    {
        if (source is not Visual visual)
        {
            return false;
        }

        Visual? current = visual;
        while (current is not null)
        {
            if (current is Button or TextBox or ComboBox or Slider or ScrollBar or Thumb)
            {
                return true;
            }

            if (pointerType is PointerType.Touch or PointerType.Pen &&
                current is ScrollViewer scrollViewer &&
                IsScrollable(scrollViewer))
            {
                return true;
            }

            current = current.GetVisualParent();
        }

        return false;
    }

    /// <summary>
    /// ScrollViewer 只有在内容沿某个允许滚动的方向真正超出视口时才算可滚动。
    /// 副提示等内容很短时 Extent 与 Viewport 相等，不能把整块区域都当成滚动区。
    /// </summary>
    private static bool IsScrollable(ScrollViewer scrollViewer)
    {
        var extent = scrollViewer.Extent;
        var viewport = scrollViewer.Viewport;

        if (scrollViewer.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled &&
            extent.Height - viewport.Height > ScrollableEpsilon)
        {
            return true;
        }

        if (scrollViewer.HorizontalScrollBarVisibility != ScrollBarVisibility.Disabled &&
            extent.Width - viewport.Width > ScrollableEpsilon)
        {
            return true;
        }

        return false;
    }

    private static PixelPoint ToPixelPoint(Point point, double scaling)
    {
        return new PixelPoint(
            (int)Math.Round(point.X * scaling),
            (int)Math.Round(point.Y * scaling));
    }

    private PixelPoint ClampToWorkingArea(PixelPoint position)
    {
        var screen = _window.Screens.ScreenFromWindow(_window) ?? _window.Screens.Primary;
        if (screen is null)
        {
            return position;
        }

        var area = screen.WorkingArea;
        var scaling = _window.RenderScaling > 0 ? _window.RenderScaling : 1.0;
        var width = Math.Max(1, (int)Math.Ceiling(_window.Bounds.Width * scaling));
        var height = Math.Max(1, (int)Math.Ceiling(_window.Bounds.Height * scaling));
        var x = Math.Clamp(position.X, area.X, Math.Max(area.X, area.Right - width));
        var y = Math.Clamp(position.Y, area.Y, Math.Max(area.Y, area.Bottom - height));
        return new PixelPoint(x, y);
    }
}
