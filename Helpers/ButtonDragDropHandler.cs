using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using InquiryWindow.Models;

namespace InquiryWindow.Helpers;

/// <summary>
/// 多按钮列表拖拽排序的共享实现（设置面板与详细设置窗口共用）。
///
/// <para>
/// 拖拽手柄按下时捕获指针；移动超过阈值后以字符串负载（源索引）启动拖放；
/// 目标列表 / 列表项在 DragOver / Drop 中计算插入位置。
/// 负载只传索引，不跨控件传递对象引用。
/// </para>
/// </summary>
internal sealed class ButtonDragDropHandler
{
    private static readonly DataFormat<string> ButtonDragIndexFormat =
        DataFormat.CreateStringApplicationFormat("InquiryWindow.MultiButtonPromptButtonIndex");

    private const double ButtonDragThreshold = 4.0;

    private readonly Func<ObservableCollection<MultiButtonPromptButton>> _getButtons;
    private readonly Action<Exception>? _logError;

    private Point? _dragStartPoint;
    private Border? _dragSourceHandle;
    private PointerPressedEventArgs? _dragPressedArgs;

    public ButtonDragDropHandler(
        Func<ObservableCollection<MultiButtonPromptButton>> getButtons,
        Action<Exception>? logError = null)
    {
        _getButtons = getButtons;
        _logError = logError;
    }

    public void OnHandlePressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Border handle) return;
        if (!IsPrimaryPointer(e, handle)) return;

        _dragSourceHandle = handle;
        _dragStartPoint = e.GetPosition(handle);
        _dragPressedArgs = e;
        // 捕获指针，保证拖动期间 PointerMoved/Released 都能回到把手。
        e.Pointer.Capture(handle);
        e.Handled = e.Pointer.Type is PointerType.Touch or PointerType.Pen;
    }

    public void OnHandleReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Pointer.Captured == sender)
        {
            e.Pointer.Capture(null);
        }

        ResetDragState();
    }

    /// <summary>
    /// 指针移动事件入口。内部是 async void，异常必须在这里兜底，
    /// 否则拖放过程中的错误会直接冒到 UI 线程导致应用崩溃。
    /// </summary>
    public async void OnHandleMoved(object? sender, PointerEventArgs e)
    {
        try
        {
            await HandleMovedAsync(sender, e);
        }
        catch (Exception ex)
        {
            if (sender is InputElement)
            {
                e.Pointer.Capture(null);
            }
            ResetDragState();
            _logError?.Invoke(ex);
        }
    }

    private async Task HandleMovedAsync(object? sender, PointerEventArgs e)
    {
        if (sender is not Border handle) return;
        if (_dragSourceHandle != handle || _dragStartPoint is null) return;
        if (!IsPrimaryPointer(e, handle)) return;

        var now = e.GetPosition(handle);
        if (Math.Abs(now.X - _dragStartPoint.Value.X) + Math.Abs(now.Y - _dragStartPoint.Value.Y) <
            ButtonDragThreshold)
        {
            return;
        }

        if (handle.DataContext is not MultiButtonPromptButton source) return;
        var buttons = _getButtons();
        var sourceIndex = buttons.IndexOf(source);
        if (sourceIndex < 0) return;

        var pressedArgs = _dragPressedArgs;
        if (pressedArgs is null) return;

        var dataTransfer = new DataTransfer();
        dataTransfer.Add(DataTransferItem.Create(
            ButtonDragIndexFormat, sourceIndex.ToString(CultureInfo.InvariantCulture)));

        _dragSourceHandle = null;
        _dragStartPoint = null;
        var isTouchOrPen = e.Pointer.Type is PointerType.Touch or PointerType.Pen;
        await DragDrop.DoDragDropAsync(pressedArgs, dataTransfer, DragDropEffects.Move);
        _dragPressedArgs = null;
        e.Handled = isTouchOrPen;
    }

    public void OnListDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = TryGetButtonDragIndex(e, out _) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    public void OnListDrop(object? sender, DragEventArgs e)
    {
        if (!TryGetButtonDragIndex(e, out var sourceIndex)) return;
        // 拖到列表空白区：移到末尾
        MoveButton(sourceIndex, _getButtons().Count);
        e.Handled = true;
    }

    public void OnItemDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = TryGetButtonDragIndex(e, out _) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    public void OnItemDrop(object? sender, DragEventArgs e)
    {
        if (!TryGetButtonDragIndex(e, out var sourceIndex)) return;
        if (sender is not Control targetControl) return;
        if (targetControl.DataContext is not MultiButtonPromptButton target) return;

        var buttons = _getButtons();
        var targetIndex = buttons.IndexOf(target);
        if (targetIndex < 0) return;

        // 纵向列表：越过目标中线下方则插到目标之后
        if (e.GetPosition(targetControl).Y > targetControl.Bounds.Height / 2)
        {
            targetIndex += 1;
        }

        MoveButton(sourceIndex, targetIndex);
        e.Handled = true;
    }

    private static bool TryGetButtonDragIndex(DragEventArgs e, out int sourceIndex)
    {
        var raw = e.DataTransfer.TryGetValue(ButtonDragIndexFormat);
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out sourceIndex);
    }

    private void MoveButton(int oldIndex, int insertIndex)
    {
        var list = _getButtons();
        if (oldIndex < 0 || oldIndex >= list.Count) return;

        // 向后移动时目标索引要减一（先移除再插入）
        var normalized = insertIndex > oldIndex ? insertIndex - 1 : insertIndex;
        if (normalized == oldIndex) return;

        list.Move(oldIndex, Math.Clamp(normalized, 0, list.Count - 1));
    }

    private void ResetDragState()
    {
        _dragSourceHandle = null;
        _dragStartPoint = null;
        _dragPressedArgs = null;
    }

    /// <summary>鼠标左键、触摸或手写笔都视为有效拖动起点。</summary>
    private static bool IsPrimaryPointer(PointerEventArgs e, Control reference) =>
        e.Pointer.Type is PointerType.Touch or PointerType.Pen
        || e.GetCurrentPoint(reference).Properties.IsLeftButtonPressed;
}
