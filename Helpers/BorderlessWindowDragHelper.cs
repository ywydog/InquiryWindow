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
    private const double TouchDragThreshold = 12.0;

    private readonly Window _window;
    private bool _pressed;
    private bool _dragging;
    private IPointer? _pointer;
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
        if (!IsPrimaryContact(e) || IsInteractiveSource(e.Source, e.Pointer.Type))
        {
            return;
        }

        _pressed = true;
        _dragging = false;
        _pointer = e.Pointer;
        var scaling = _window.RenderScaling > 0 ? _window.RenderScaling : 1.0;
        _startScreenPoint = _window.Position + ToPixelPoint(e.GetPosition(_window), scaling);
        _startWindowPosition = _window.Position;
        // 刻意不捕获指针：短按仍要完整交给按钮 / 文本控件处理。
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_pressed || !ReferenceEquals(e.Pointer, _pointer))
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
        if (!ReferenceEquals(e.Pointer, _pointer))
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
        if (ReferenceEquals(e.Pointer, _pointer))
        {
            Reset();
        }
    }

    private void Reset()
    {
        _pressed = false;
        _dragging = false;
        _pointer = null;
    }

    private bool IsPrimaryContact(PointerPressedEventArgs e)
    {
        return e.Pointer.Type is PointerType.Touch or PointerType.Pen
               || e.GetCurrentPoint(_window).Properties.IsLeftButtonPressed;
    }

    /// <summary>
    /// 按钮、输入框、滚动条等控件自己需要处理指针，不允许它们成为拖窗起点。
    /// 鼠标 / 手写笔允许从文字区域拖动窗口；触摸保留 ScrollViewer 的滑动滚动。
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

            if (pointerType == PointerType.Touch && current is ScrollViewer)
            {
                return true;
            }

            current = current.GetVisualParent();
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
