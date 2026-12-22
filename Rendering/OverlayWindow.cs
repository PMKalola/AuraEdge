using System.Runtime.InteropServices;
using AuraEdge.Models;
using AuraEdge.Native;

namespace AuraEdge.Rendering;

/// <summary>
/// Frameless, topmost, click-through Win32 overlay window using WS_EX_NOREDIRECTIONBITMAP
/// for zero-overhead DirectComposition rendering. Hidden from Alt+Tab and taskbar,
/// never steals focus, and excluded from DXGI screen capture to prevent Ambilight feedback.
/// </summary>
public sealed class OverlayWindow : IDisposable
{
    private const string WindowClassName = "AuraEdgeOverlayWndClass";
    private static bool _classRegistered;
    private static readonly Win32.WndProcDelegate SharedWndProc = WndProc;

    public IntPtr Handle { get; private set; }
    public MonitorInfoModel Monitor { get; private set; }

    public OverlayWindow(MonitorInfoModel monitor)
    {
        Monitor = monitor;
        EnsureClassRegistered();

        var hInstance = Win32.GetModuleHandleW(null);
        uint exStyle =
            Win32.WS_EX_TOPMOST |
            Win32.WS_EX_LAYERED |
            Win32.WS_EX_TRANSPARENT |
            Win32.WS_EX_TOOLWINDOW |
            Win32.WS_EX_NOACTIVATE |
            Win32.WS_EX_NOREDIRECTIONBITMAP;

        Handle = Win32.CreateWindowExW(
            exStyle,
            WindowClassName,
            $"AuraEdge Overlay ({monitor.Index + 1})",
            Win32.WS_POPUP,
            monitor.Left,
            monitor.Top,
            monitor.Width,
            monitor.Height,
            IntPtr.Zero,
            IntPtr.Zero,
            hInstance,
            IntPtr.Zero);

        if (Handle == IntPtr.Zero)
        {
            throw new InvalidOperationException($"Failed to create overlay window (Win32 error {Marshal.GetLastWin32Error()}).");
        }

        // Required alongside WS_EX_LAYERED | WS_EX_TRANSPARENT so Windows passes all mouse clicks
        // through to other processes while keeping DirectComposition visuals at full opacity.
        Win32.SetLayeredWindowAttributes(Handle, 0, 255, Win32.LWA_ALPHA);

        // Prevent DXGI Desktop Duplication from capturing our own glow border (no feedback loop).
        Win32.SetWindowDisplayAffinity(Handle, Win32.WDA_EXCLUDEFROMCAPTURE);

        Win32.ShowWindow(Handle, Win32.SW_SHOWNOACTIVATE);
        KeepTopmost();
    }

    public void UpdateBounds(MonitorInfoModel monitor)
    {
        Monitor = monitor;
        if (Handle != IntPtr.Zero)
        {
            Win32.SetWindowPos(
                Handle,
                Win32.HWND_TOPMOST,
                monitor.Left,
                monitor.Top,
                monitor.Width,
                monitor.Height,
                Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
        }
    }

    public void SetVisible(bool visible, bool topmost = true)
    {
        if (Handle == IntPtr.Zero) return;
        Win32.ShowWindow(Handle, visible ? Win32.SW_SHOWNOACTIVATE : Win32.SW_HIDE);
        if (visible) SetTopmost(topmost);
    }

    public void SetTopmost(bool topmost)
    {
        if (Handle == IntPtr.Zero) return;
        Win32.SetWindowPos(
            Handle,
            topmost ? Win32.HWND_TOPMOST : Win32.HWND_NOTOPMOST,
            0, 0, 0, 0,
            Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
    }

    public void KeepTopmost() => SetTopmost(true);

    private static void EnsureClassRegistered()
    {
        if (_classRegistered) return;

        var wc = new Win32.WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<Win32.WNDCLASSEXW>(),
            style = Win32.CS_HREDRAW | Win32.CS_VREDRAW,
            lpfnWndProc = SharedWndProc,
            hInstance = Win32.GetModuleHandleW(null),
            lpszClassName = WindowClassName
        };

        ushort atom = Win32.RegisterClassExW(ref wc);
        if (atom == 0)
        {
            int err = Marshal.GetLastWin32Error();
            if (err != 1410) // ERROR_CLASS_ALREADY_EXISTS
                throw new InvalidOperationException($"Failed to register overlay window class (Win32 error {err}).");
        }

        _classRegistered = true;
    }

    private static IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        return msg switch
        {
            Win32.WM_NCHITTEST => Win32.HTTRANSPARENT,
            Win32.WM_MOUSEACTIVATE => Win32.MA_NOACTIVATE,
            _ => Win32.DefWindowProcW(hWnd, msg, wParam, lParam)
        };
    }

    public void Dispose()
    {
        if (Handle != IntPtr.Zero)
        {
            Win32.DestroyWindow(Handle);
            Handle = IntPtr.Zero;
        }
    }
}
