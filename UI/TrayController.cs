using System.Drawing;
using System.Drawing.Drawing2D;
using AuraEdge.Native;
using Forms = System.Windows.Forms;

namespace AuraEdge.UI;

/// <summary>
/// Manages the Windows notification area (system tray) icon and context menu.
/// Draws crisp glowing icons procedurally so no external .ico asset is required.
/// </summary>
public sealed class TrayController : IDisposable
{
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Forms.ToolStripMenuItem _toggleItem;
    private readonly Icon _activeIcon;
    private readonly Icon _pausedIcon;
    private bool _disposed;

    public TrayController(
        bool initialEnabled,
        Action onToggleFlyout,
        Action onToggleEnabled,
        Action onExit)
    {
        _activeIcon = CreateTrayIcon(enabled: true);
        _pausedIcon = CreateTrayIcon(enabled: false);

        var menu = new Forms.ContextMenuStrip
        {
            BackColor = Color.FromArgb(22, 25, 34),
            ForeColor = Color.FromArgb(240, 243, 248),
            ShowImageMargin = false,
            Renderer = new DarkMenuRenderer()
        };

        var openItem = new Forms.ToolStripMenuItem("Open AuraEdge Controls");
        openItem.Click += (_, _) => onToggleFlyout();

        _toggleItem = new Forms.ToolStripMenuItem(initialEnabled ? "Pause Glow (Ctrl+Alt+L)" : "Resume Glow (Ctrl+Alt+L)");
        _toggleItem.Click += (_, _) => onToggleEnabled();

        var exitItem = new Forms.ToolStripMenuItem("Exit");
        exitItem.Click += (_, _) => onExit();

        menu.Items.Add(openItem);
        menu.Items.Add(_toggleItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(exitItem);

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = initialEnabled ? _activeIcon : _pausedIcon,
            Text = initialEnabled ? "AuraEdge — Active" : "AuraEdge — Paused",
            Visible = true,
            ContextMenuStrip = menu
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
                onToggleFlyout();
        };
    }

    public void UpdateState(bool enabled)
    {
        if (_disposed) return;
        _notifyIcon.Icon = enabled ? _activeIcon : _pausedIcon;
        _notifyIcon.Text = enabled ? "AuraEdge — Active (Ctrl+Alt+L)" : "AuraEdge — Paused (Ctrl+Alt+L)";
        _toggleItem.Text = enabled ? "Pause Glow (Ctrl+Alt+L)" : "Resume Glow (Ctrl+Alt+L)";
    }

    private static Icon CreateTrayIcon(bool enabled)
    {
        const int size = 32;
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            var rect = new RectangleF(4, 4, size - 8, size - 8);
            if (enabled)
            {
                using var glowPen = new Pen(Color.FromArgb(95, 0, 212, 255), 5.5f);
                g.DrawRoundedRectangle(glowPen, rect, 7f);

                using var brush = new LinearGradientBrush(
                    new PointF(0, 0),
                    new PointF(size, size),
                    Color.FromArgb(0, 212, 255),
                    Color.FromArgb(168, 85, 247));
                using var ringPen = new Pen(brush, 3.2f);
                g.DrawRoundedRectangle(ringPen, rect, 7f);
            }
            else
            {
                using var dimPen = new Pen(Color.FromArgb(180, 120, 130, 150), 2.8f);
                g.DrawRoundedRectangle(dimPen, rect, 7f);
            }
        }

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            Win32.DestroyIcon(hIcon);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _activeIcon.Dispose();
        _pausedIcon.Dispose();
    }
}

internal static class GraphicsExtensions
{
    public static void DrawRoundedRectangle(this Graphics g, Pen pen, RectangleF bounds, float radius)
    {
        float d = radius * 2f;
        using var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        g.DrawPath(pen, path);
    }
}

internal sealed class DarkMenuRenderer : Forms.ToolStripProfessionalRenderer
{
    public DarkMenuRenderer() : base(new DarkColorTable()) { }

    protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Selected ? Color.White : Color.FromArgb(228, 232, 240);
        base.OnRenderItemText(e);
    }

    protected override void OnRenderMenuItemBackground(Forms.ToolStripItemRenderEventArgs e)
    {
        if (e.Item.Selected)
        {
            using var brush = new SolidBrush(Color.FromArgb(46, 52, 72));
            var rect = new Rectangle(4, 2, e.Item.Width - 8, e.Item.Height - 4);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = new GraphicsPath();
            int r = 6;
            path.AddArc(rect.X, rect.Y, r, r, 180, 90);
            path.AddArc(rect.Right - r, rect.Y, r, r, 270, 90);
            path.AddArc(rect.Right - r, rect.Bottom - r, r, r, 0, 90);
            path.AddArc(rect.X, rect.Bottom - r, r, r, 90, 90);
            path.CloseFigure();
            e.Graphics.FillPath(brush, path);
        }
        else
        {
            base.OnRenderMenuItemBackground(e);
        }
    }

    private sealed class DarkColorTable : Forms.ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Color.FromArgb(22, 25, 34);
        public override Color MenuBorder => Color.FromArgb(55, 62, 82);
        public override Color SeparatorDark => Color.FromArgb(44, 50, 68);
        public override Color SeparatorLight => Color.Transparent;
        public override Color MenuItemSelected => Color.FromArgb(46, 52, 72);
        public override Color MenuItemBorder => Color.Transparent;
    }
}
