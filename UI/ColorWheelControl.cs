using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AuraEdge.UI;

/// <summary>
/// Lightweight interactive circular HSV color wheel control with cached bitmap rendering.
/// Click or drag anywhere inside the ring to pick any hue and saturation live at 60fps.
/// </summary>
public sealed class ColorWheelControl : FrameworkElement
{
    private const int BitmapSize = 180;
    private static readonly WriteableBitmap WheelBitmap = CreateWheelBitmap(BitmapSize);

    private double _hue;        // 0..360
    private double _saturation; // 0..1
    private bool _isDragging;

    public event Action<string>? ColorChanged;

    public string SelectedHex => ColorToHex(HsvToColor(_hue, _saturation, 1.0));

    public ColorWheelControl()
    {
        Width = 104;
        Height = 104;
        Cursor = System.Windows.Input.Cursors.Hand;
        Focusable = false;
    }

    public void SetColorHex(string hex)
    {
        try
        {
            var s = hex.Trim().TrimStart('#');
            if (s.Length == 6)
            {
                byte r = Convert.ToByte(s.Substring(0, 2), 16);
                byte g = Convert.ToByte(s.Substring(2, 2), 16);
                byte b = Convert.ToByte(s.Substring(4, 2), 16);
                RgbToHsv(r, g, b, out _hue, out _saturation, out _);
                InvalidateVisual();
            }
        }
        catch { }
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        double w = ActualWidth > 0 ? ActualWidth : Width;
        double h = ActualHeight > 0 ? ActualHeight : Height;
        double size = Math.Min(w, h);
        double cx = w * 0.5;
        double cy = h * 0.5;
        double radius = size * 0.5 - 2.0;

        // Subtle outer border ring
        dc.DrawEllipse(null, new System.Windows.Media.Pen(new SolidColorBrush(System.Windows.Media.Color.FromArgb(65, 255, 255, 255)), 1.5),
            new System.Windows.Point(cx, cy), radius + 1.0, radius + 1.0);

        // Draw cached anti-aliased HSV wheel bitmap
        var rect = new Rect(cx - radius, cy - radius, radius * 2.0, radius * 2.0);
        dc.DrawImage(WheelBitmap, rect);

        // Draw draggable selector puck
        double rad = _hue * Math.PI / 180.0;
        double px = cx + Math.Cos(rad) * (_saturation * (radius - 4.0));
        double py = cy + Math.Sin(rad) * (_saturation * (radius - 4.0));

        var puckColor = HsvToColor(_hue, _saturation, 1.0);
        dc.DrawEllipse(
            new SolidColorBrush(puckColor),
            new System.Windows.Media.Pen(System.Windows.Media.Brushes.White, 2.2),
            new System.Windows.Point(px, py),
            6.5, 6.5);
        dc.DrawEllipse(
            null,
            new System.Windows.Media.Pen(new SolidColorBrush(System.Windows.Media.Color.FromArgb(140, 0, 0, 0)), 1.0),
            new System.Windows.Point(px, py),
            7.6, 7.6);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        _isDragging = true;
        CaptureMouse();
        UpdateFromPoint(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_isDragging)
        {
            UpdateFromPoint(e.GetPosition(this));
            e.Handled = true;
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_isDragging)
        {
            _isDragging = false;
            ReleaseMouseCapture();
            e.Handled = true;
        }
    }

    private void UpdateFromPoint(System.Windows.Point pt)
    {
        double w = ActualWidth > 0 ? ActualWidth : Width;
        double h = ActualHeight > 0 ? ActualHeight : Height;
        double cx = w * 0.5;
        double cy = h * 0.5;
        double radius = Math.Max(1.0, Math.Min(w, h) * 0.5 - 2.0);

        double dx = pt.X - cx;
        double dy = pt.Y - cy;
        double dist = Math.Sqrt(dx * dx + dy * dy);

        _saturation = Math.Clamp(dist / radius, 0.0, 1.0);
        double angle = Math.Atan2(dy, dx) * 180.0 / Math.PI;
        if (angle < 0) angle += 360.0;
        _hue = angle;

        InvalidateVisual();
        ColorChanged?.Invoke(SelectedHex);
    }

    private static WriteableBitmap CreateWheelBitmap(int size)
    {
        var bmp = new WriteableBitmap(size, size, 96, 96, PixelFormats.Pbgra32, null);
        var pixels = new byte[size * size * 4];
        double half = size * 0.5;
        double radius = half - 1.5;

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                double dx = x + 0.5 - half;
                double dy = y + 0.5 - half;
                double dist = Math.Sqrt(dx * dx + dy * dy);

                int idx = (y * size + x) * 4;
                if (dist > radius + 1.0)
                {
                    continue; // transparent outside circle
                }

                double sat = Math.Clamp(dist / radius, 0.0, 1.0);
                double hue = Math.Atan2(dy, dx) * 180.0 / Math.PI;
                if (hue < 0) hue += 360.0;

                // Soft anti-aliased edge
                double alpha = Math.Clamp((radius + 0.5 - dist) / 1.5, 0.0, 1.0);
                var c = HsvToColor(hue, sat, 1.0);

                // Premultiplied BGRA
                pixels[idx + 0] = (byte)(c.B * alpha);
                pixels[idx + 1] = (byte)(c.G * alpha);
                pixels[idx + 2] = (byte)(c.R * alpha);
                pixels[idx + 3] = (byte)(255 * alpha);
            }
        }

        bmp.WritePixels(new Int32Rect(0, 0, size, size), pixels, size * 4, 0);
        bmp.Freeze();
        return bmp;
    }

    private static System.Windows.Media.Color HsvToColor(double h, double s, double v)
    {
        h = (h % 360.0 + 360.0) % 360.0;
        int sector = (int)(h / 60.0) % 6;
        double f = (h / 60.0) - Math.Floor(h / 60.0);
        double p = v * (1.0 - s);
        double q = v * (1.0 - f * s);
        double t = v * (1.0 - (1.0 - f) * s);

        double r = 0, g = 0, b = 0;
        switch (sector)
        {
            case 0: r = v; g = t; b = p; break;
            case 1: r = q; g = v; b = p; break;
            case 2: r = p; g = v; b = t; break;
            case 3: r = p; g = q; b = v; break;
            case 4: r = t; g = p; b = v; break;
            case 5: r = v; g = p; b = q; break;
        }

        return System.Windows.Media.Color.FromRgb(
            (byte)Math.Round(Math.Clamp(r, 0, 1) * 255),
            (byte)Math.Round(Math.Clamp(g, 0, 1) * 255),
            (byte)Math.Round(Math.Clamp(b, 0, 1) * 255));
    }

    private static void RgbToHsv(byte rB, byte gB, byte bB, out double h, out double s, out double v)
    {
        double r = rB / 255.0;
        double g = gB / 255.0;
        double b = bB / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double d = max - min;

        v = max;
        s = max <= 0.0001 ? 0.0 : d / max;

        if (d <= 0.0001)
            h = 0.0;
        else if (max == r)
            h = 60.0 * (((g - b) / d) % 6.0);
        else if (max == g)
            h = 60.0 * (((b - r) / d) + 2.0);
        else
            h = 60.0 * (((r - g) / d) + 4.0);

        if (h < 0) h += 360.0;
    }

    private static string ColorToHex(System.Windows.Media.Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
}
