using System;
using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace InquiryWindow.Helpers;

/// <summary>
/// 把无标题栏弹窗重新声明到「置顶组」的最上层。
///
/// <para>
/// Avalonia 的 <see cref="Window.Topmost"/> 只保证窗口处于置顶组，但其它置顶窗口
/// （例如其它插件的悬浮窗）在自己激活 / 重声明置顶后仍可能排到本窗口上方。
/// 弹窗存活期间定期调用本方法，可以保证询问窗始终是用户看到的最上层窗口。
/// 只操作本窗口，不修改其它窗口的置顶状态。
/// </para>
/// </summary>
internal static class WindowTopmostHelper
{
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;

    private static readonly IntPtr HwndTopmost = new(-1);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    /// <summary>
    /// 将窗口重新声明为置顶组最上层。窗口未置顶、未显示或非 Windows 平台时不做任何事。
    /// </summary>
    public static void Reassert(Window window)
    {
        if (!OperatingSystem.IsWindows() || !window.IsVisible || !window.Topmost)
        {
            return;
        }

        try
        {
            var handle = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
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
}
