using System.Runtime.InteropServices;
using AuraEdge.Models;
using AuraEdge.Native;

namespace AuraEdge.Services;

public static class MonitorService
{
    public static IReadOnlyList<MonitorInfoModel> GetMonitors()
    {
        var raw = new List<(string Device, Win32.RECT Rect, bool IsPrimary)>();

        Win32.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr _, ref Win32.RECT _, IntPtr _) =>
        {
            var info = new Win32.MONITORINFOEXW { cbSize = Marshal.SizeOf<Win32.MONITORINFOEXW>() };
            if (Win32.GetMonitorInfoW(hMon, ref info))
            {
                bool isPrimary = (info.dwFlags & Win32.MONITORINFOF_PRIMARY) != 0;
                raw.Add((info.szDevice, info.rcMonitor, isPrimary));
            }
            return true;
        }, IntPtr.Zero);

        // Sort primary first, then left-to-right, top-to-bottom.
        raw.Sort((a, b) =>
        {
            if (a.IsPrimary != b.IsPrimary) return a.IsPrimary ? -1 : 1;
            int cmpX = a.Rect.Left.CompareTo(b.Rect.Left);
            return cmpX != 0 ? cmpX : a.Rect.Top.CompareTo(b.Rect.Top);
        });

        var result = new List<MonitorInfoModel>(raw.Count);
        for (int i = 0; i < raw.Count; i++)
        {
            var (device, rect, isPrimary) = raw[i];
            int width = Math.Max(1, rect.Right - rect.Left);
            int height = Math.Max(1, rect.Bottom - rect.Top);
            result.Add(new MonitorInfoModel(i, device, rect.Left, rect.Top, width, height, isPrimary));
        }

        return result;
    }

    public static IReadOnlyList<MonitorInfoModel> ResolveTargets(
        IReadOnlyList<MonitorInfoModel> monitors,
        MonitorSelectionMode mode)
    {
        if (monitors.Count == 0)
            return monitors;

        return mode switch
        {
            MonitorSelectionMode.Primary => [monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0]],
            MonitorSelectionMode.Secondary => monitors.Count > 1
                ? [monitors.FirstOrDefault(m => !m.IsPrimary) ?? monitors[1]]
                : [monitors[0]],
            MonitorSelectionMode.AllDisplays => monitors,
            _ => [monitors[0]]
        };
    }
}
