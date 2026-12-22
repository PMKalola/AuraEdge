using System.Windows.Interop;
using AuraEdge.Native;

namespace AuraEdge.Services;

/// <summary>
/// Registers a global Windows hotkey (Ctrl + Alt + L) using a hidden message-only window.
/// </summary>
public sealed class HotkeyService : IDisposable
{
    private const int HotkeyId = 0xA101;
    private HwndSource? _source;
    private bool _registered;

    public event Action? ToggleRequested;

    public bool IsRegistered => _registered;

    public void Register()
    {
        if (_source is not null)
            return;

        var parameters = new HwndSourceParameters("AuraEdgeHotkeyHost")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0,
            ExtendedWindowStyle = 0,
            ParentWindow = new IntPtr(-3) // HWND_MESSAGE
        };

        _source = new HwndSource(parameters);
        _source.AddHook(WndProc);

        _registered = Win32.RegisterHotKey(
            _source.Handle,
            HotkeyId,
            Win32.MOD_CONTROL | Win32.MOD_ALT | Win32.MOD_NOREPEAT,
            Win32.VK_L);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            handled = true;
            ToggleRequested?.Invoke();
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_source is not null)
        {
            if (_registered)
            {
                Win32.UnregisterHotKey(_source.Handle, HotkeyId);
                _registered = false;
            }
            _source.RemoveHook(WndProc);
            _source.Dispose();
            _source = null;
        }
    }
}
