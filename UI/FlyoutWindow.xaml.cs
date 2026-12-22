using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using AuraEdge.Models;
using AuraEdge.Native;
using AuraEdge.Services;

namespace AuraEdge.UI;

public partial class FlyoutWindow : Window
{
    private readonly AppSettings _settings;
    private readonly Func<AudioMetrics> _metricsProvider;
    private readonly Action<AppSettings> _onSettingsChanged;
    private readonly Action<bool> _onStartupChanged;
    private readonly Action _onExitRequested;
    private readonly DispatcherTimer _meterTimer;
    private int _activeStopIndex; // 0 = Primary, 1 = Secondary, 2 = Tertiary
    private bool _isLoading;

    public FlyoutWindow(
        AppSettings settings,
        Func<AudioMetrics> metricsProvider,
        Action<AppSettings> onSettingsChanged,
        Action<bool> onStartupChanged,
        Action onExitRequested)
    {
        _settings = settings;
        _metricsProvider = metricsProvider;
        _onSettingsChanged = onSettingsChanged;
        _onStartupChanged = onStartupChanged;
        _onExitRequested = onExitRequested;

        _meterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _meterTimer.Tick += OnMeterTick;

        _isLoading = true;
        InitializeComponent();
        _isLoading = false;

        ColorWheel.ColorChanged += OnColorWheelChanged;
        SyncFromSettings();
    }

    public void SyncFromSettings()
    {
        _isLoading = true;
        try
        {
            EnableToggle.IsChecked = _settings.Enabled;
            StatusText.Text = _settings.Enabled ? "Active · Ctrl + Alt + L" : "Paused · Ctrl + Alt + L";

            EffectSolidRadio.IsChecked = _settings.EffectStyle == EffectStyle.SolidGlow;
            EffectOrbitRadio.IsChecked = _settings.EffectStyle == EffectStyle.CircularOrbit;
            EffectRingRadio.IsChecked = _settings.EffectStyle == EffectStyle.CircularRing;

            ColorAmbilightRadio.IsChecked = _settings.ColorMode == ColorMode.Ambilight;
            ColorSolidRadio.IsChecked = _settings.ColorMode == ColorMode.Solid;
            ColorGradientRadio.IsChecked = _settings.ColorMode == ColorMode.Gradient;
            ColorSpectrumRadio.IsChecked = _settings.ColorMode == ColorMode.Spectrum;

            UpdateStopDots();
            string activeHex = GetActiveStopHex();
            ColorWheel.SetColorHex(activeHex);
            UpdateColorPreview(activeHex);
            RebuildPaletteSwatches();

            StyleVideoGlowRadio.IsChecked = _settings.GlowStyle == GlowStyle.VideoGlow;
            StyleEdgeHaloRadio.IsChecked = _settings.GlowStyle == GlowStyle.EdgeHalo;
            StyleSoftWashRadio.IsChecked = _settings.GlowStyle == GlowStyle.SoftWash;

            ReactPulseRadio.IsChecked = _settings.ReactiveMode == ReactiveMode.Pulse;
            ReactWaveRadio.IsChecked = _settings.ReactiveMode == ReactiveMode.SpectrumWave;
            ReactBreathRadio.IsChecked = _settings.ReactiveMode == ReactiveMode.AmbientBreathing;
            ReactOrbitRadio.IsChecked = _settings.ReactiveMode == ReactiveMode.Orbit;
            ReactEqRadio.IsChecked = _settings.ReactiveMode == ReactiveMode.Equalizer;
            ReactRippleRadio.IsChecked = _settings.ReactiveMode == ReactiveMode.BeatRipple;

            BrightnessSlider.Value = _settings.Brightness;
            ThicknessSlider.Value = _settings.Thickness;
            SensitivitySlider.Value = _settings.Sensitivity;
            SpectrumSpeedSlider.Value = _settings.SpectrumSpeed;
            UpdateSliderLabels();

            AudioSyncToggle.IsChecked = _settings.AudioSync;
            EdgeBarsToggle.IsChecked = _settings.EdgeSpectrumBars;
            RoundedCornersToggle.IsChecked = _settings.RoundedCornersFit;
            AlwaysOnTopToggle.IsChecked = _settings.AlwaysOnTop;
            StartupToggle.IsChecked = _settings.RunAtStartup;

            int monitorCount = MonitorService.GetMonitors().Count;
            if (MonitorCombo.Items.Count >= 3)
            {
                ((ComboBoxItem)MonitorCombo.Items[0]).Content = "Primary Display";
                ((ComboBoxItem)MonitorCombo.Items[1]).Content = monitorCount > 1
                    ? "Secondary Display"
                    : "Secondary Display (None detected)";
                ((ComboBoxItem)MonitorCombo.Items[2]).Content = $"All Displays ({monitorCount})";
            }

            MonitorCombo.SelectedIndex = _settings.MonitorMode switch
            {
                MonitorSelectionMode.Primary => 0,
                MonitorSelectionMode.Secondary => 1,
                MonitorSelectionMode.AllDisplays => 2,
                _ => 0
            };
        }
        finally
        {
            _isLoading = false;
        }
    }

    public void TogglePopupNearTray()
    {
        if (IsVisible)
        {
            _meterTimer.Stop();
            Hide();
            return;
        }

        SyncFromSettings();
        PositionNearTray();
        Show();
        Activate();
        _meterTimer.Start();

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
            Win32.SetForegroundWindow(hwnd);
    }

    private void PositionNearTray()
    {
        var workArea = SystemParameters.WorkArea;
        MaxHeight = Math.Max(380, workArea.Height - 16);
        RootScroll.MaxHeight = Math.Max(340, workArea.Height - 40);
        UpdateLayout();

        double w = ActualWidth > 0 ? ActualWidth : Width;
        double h = ActualHeight > 0 ? ActualHeight : Math.Min(680, workArea.Height - 20);

        Left = Math.Max(workArea.Left, workArea.Right - w - 8);
        Top = Math.Max(workArea.Top, workArea.Bottom - h - 6);
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            int dark = 1;
            Win32.DwmSetWindowAttribute(hwnd, Win32.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
            int round = Win32.DWMWCP_ROUND;
            Win32.DwmSetWindowAttribute(hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
        }
        PositionNearTray();
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        _meterTimer.Stop();
        Hide();
    }

    private void OnMeterTick(object? sender, EventArgs e)
    {
        var m = _metricsProvider();
        bool live = _settings.Enabled && _settings.AudioSync;
        double b = live ? Math.Clamp(m.Bass, 0, 1) : 0;
        double mid = live ? Math.Clamp(m.Mid, 0, 1) : 0;
        double h = live ? Math.Clamp(m.High, 0, 1) : 0;
        double eVal = live ? Math.Clamp(m.Energy, 0, 1) : 0;

        EqBar0.Height = 3 + h * 11;
        EqBar1.Height = 3 + mid * 12;
        EqBar2.Height = 3 + Math.Max(b, eVal) * 13;
        EqBar3.Height = 3 + mid * 12;
        EqBar4.Height = 3 + b * 11;
    }

    private string GetActiveStopHex() => _activeStopIndex switch
    {
        1 => _settings.SecondaryColorHex,
        2 => _settings.TertiaryColorHex,
        _ => _settings.PrimaryColorHex
    };

    private void SetActiveStopHex(string hex)
    {
        switch (_activeStopIndex)
        {
            case 1: _settings.SecondaryColorHex = hex; break;
            case 2: _settings.TertiaryColorHex = hex; break;
            default: _settings.PrimaryColorHex = hex; break;
        }
        UpdateStopDots();
    }

    private void UpdateStopDots()
    {
        if (TryParseMediaColor(_settings.PrimaryColorHex, out var c1))
            Stop1Dot.Fill = new SolidColorBrush(c1);
        if (TryParseMediaColor(_settings.SecondaryColorHex, out var c2))
            Stop2Dot.Fill = new SolidColorBrush(c2);
        if (TryParseMediaColor(_settings.TertiaryColorHex, out var c3))
            Stop3Dot.Fill = new SolidColorBrush(c3);
    }

    private void OnActiveStopChanged(object sender, RoutedEventArgs e)
    {
        if (_isLoading || ColorWheel is null || Stop2Radio is null || Stop3Radio is null) return;
        if (Stop2Radio.IsChecked == true) _activeStopIndex = 1;
        else if (Stop3Radio.IsChecked == true) _activeStopIndex = 2;
        else _activeStopIndex = 0;

        string hex = GetActiveStopHex();
        ColorWheel.SetColorHex(hex);
        UpdateColorPreview(hex);
        RebuildPaletteSwatches();
    }

    private void OnEffectStyleChanged(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;

        if (EffectRingRadio.IsChecked == true) _settings.EffectStyle = EffectStyle.CircularRing;
        else if (EffectOrbitRadio.IsChecked == true) _settings.EffectStyle = EffectStyle.CircularOrbit;
        else _settings.EffectStyle = EffectStyle.SolidGlow;

        EmitSettingsChanged();
    }

    private void OnColorWheelChanged(string hex)
    {
        if (_isLoading) return;

        // If picking from the wheel while in Ambilight or Spectrum, switch to Solid so the user sees it immediately.
        if (_settings.ColorMode is ColorMode.Ambilight or ColorMode.Spectrum)
        {
            _isLoading = true;
            _settings.ColorMode = ColorMode.Solid;
            ColorSolidRadio.IsChecked = true;
            _isLoading = false;
        }

        SetActiveStopHex(hex);
        UpdateColorPreview(hex);
        RebuildPaletteSwatches();
        EmitSettingsChanged();
    }

    private void UpdateColorPreview(string hex)
    {
        CurrentHexText.Text = hex.ToUpperInvariant();
        if (TryParseMediaColor(hex, out var col))
            CurrentColorPreview.Background = new SolidColorBrush(col);
    }

    private void RebuildPaletteSwatches()
    {
        PalettePanel.Children.Clear();
        _settings.CustomPalette ??= [];

        foreach (var hex in _settings.CustomPalette)
        {
            if (!TryParseMediaColor(hex, out var col))
                continue;

            bool isActive = string.Equals(hex, GetActiveStopHex(), StringComparison.OrdinalIgnoreCase);

            var border = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                Margin = new Thickness(0, 0, 5, 4),
                Padding = new Thickness(2),
                Cursor = System.Windows.Input.Cursors.Hand,
                BorderThickness = new Thickness(isActive ? 2 : 1),
                BorderBrush = isActive
                    ? System.Windows.Media.Brushes.White
                    : new SolidColorBrush(System.Windows.Media.Color.FromArgb(48, 255, 255, 255)),
                ToolTip = $"{hex.ToUpperInvariant()} (Right-click to remove)",
                Child = new Ellipse { Fill = new SolidColorBrush(col) },
                Tag = hex
            };

            border.MouseLeftButtonDown += (_, _) =>
            {
                if (_settings.ColorMode is ColorMode.Ambilight or ColorMode.Spectrum)
                {
                    _isLoading = true;
                    _settings.ColorMode = ColorMode.Solid;
                    ColorSolidRadio.IsChecked = true;
                    _isLoading = false;
                }

                SetActiveStopHex(hex);
                ColorWheel.SetColorHex(hex);
                UpdateColorPreview(hex);
                RebuildPaletteSwatches();
                EmitSettingsChanged();
            };

            border.MouseRightButtonDown += (_, e) =>
            {
                e.Handled = true;
                if (_settings.CustomPalette.Count > 1)
                {
                    _settings.CustomPalette.RemoveAll(c => string.Equals(c, hex, StringComparison.OrdinalIgnoreCase));
                    RebuildPaletteSwatches();
                    EmitSettingsChanged();
                }
            };

            PalettePanel.Children.Add(border);
        }
    }

    private void OnAddToPaletteClicked(object sender, RoutedEventArgs e)
    {
        var hex = GetActiveStopHex().ToUpperInvariant();
        _settings.CustomPalette ??= [];

        if (!_settings.CustomPalette.Any(c => string.Equals(c, hex, StringComparison.OrdinalIgnoreCase)))
        {
            if (_settings.CustomPalette.Count >= 12)
                _settings.CustomPalette.RemoveAt(0);
            _settings.CustomPalette.Add(hex);
            RebuildPaletteSwatches();
            EmitSettingsChanged();
        }
    }

    private static bool TryParseMediaColor(string hex, out System.Windows.Media.Color color)
    {
        try
        {
            var s = hex.Trim().TrimStart('#');
            if (s.Length == 6)
            {
                byte r = Convert.ToByte(s.Substring(0, 2), 16);
                byte g = Convert.ToByte(s.Substring(2, 2), 16);
                byte b = Convert.ToByte(s.Substring(4, 2), 16);
                color = System.Windows.Media.Color.FromRgb(r, g, b);
                return true;
            }
        }
        catch { }

        color = System.Windows.Media.Color.FromRgb(255, 46, 147);
        return false;
    }

    private void UpdateSliderLabels()
    {
        BrightnessValue.Text = $"{Math.Round(_settings.Brightness * 100)}%";
        ThicknessValue.Text = $"{Math.Round(_settings.Thickness)} px";
        SensitivityValue.Text = $"{_settings.Sensitivity:0.00}×";
        SpectrumSpeedValue.Text = $"{_settings.SpectrumSpeed:0.00}×";
    }

    private void EmitSettingsChanged()
    {
        if (_isLoading) return;
        _onSettingsChanged(_settings);
    }

    private void OnEnableToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        _settings.Enabled = EnableToggle.IsChecked == true;
        StatusText.Text = _settings.Enabled ? "Active · Ctrl + Alt + L" : "Paused · Ctrl + Alt + L";
        EmitSettingsChanged();
    }

    private void OnColorModeChanged(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;

        if (ColorAmbilightRadio.IsChecked == true) _settings.ColorMode = ColorMode.Ambilight;
        else if (ColorSolidRadio.IsChecked == true) _settings.ColorMode = ColorMode.Solid;
        else if (ColorGradientRadio.IsChecked == true) _settings.ColorMode = ColorMode.Gradient;
        else if (ColorSpectrumRadio.IsChecked == true) _settings.ColorMode = ColorMode.Spectrum;

        RebuildPaletteSwatches();
        EmitSettingsChanged();
    }

    private void OnGlowStyleChanged(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;

        if (StyleVideoGlowRadio.IsChecked == true) _settings.GlowStyle = GlowStyle.VideoGlow;
        else if (StyleSoftWashRadio.IsChecked == true) _settings.GlowStyle = GlowStyle.SoftWash;
        else _settings.GlowStyle = GlowStyle.EdgeHalo;

        EmitSettingsChanged();
    }

    private void OnReactiveModeChanged(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;

        if (ReactPulseRadio.IsChecked == true) _settings.ReactiveMode = ReactiveMode.Pulse;
        else if (ReactWaveRadio.IsChecked == true) _settings.ReactiveMode = ReactiveMode.SpectrumWave;
        else if (ReactBreathRadio.IsChecked == true) _settings.ReactiveMode = ReactiveMode.AmbientBreathing;
        else if (ReactOrbitRadio.IsChecked == true) _settings.ReactiveMode = ReactiveMode.Orbit;
        else if (ReactEqRadio.IsChecked == true) _settings.ReactiveMode = ReactiveMode.Equalizer;
        else if (ReactRippleRadio.IsChecked == true) _settings.ReactiveMode = ReactiveMode.BeatRipple;

        EmitSettingsChanged();
    }

    private void OnSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isLoading || !IsLoaded) return;

        _settings.Brightness = BrightnessSlider.Value;
        _settings.Thickness = ThicknessSlider.Value;
        _settings.Sensitivity = SensitivitySlider.Value;
        _settings.SpectrumSpeed = SpectrumSpeedSlider.Value;
        UpdateSliderLabels();
        EmitSettingsChanged();
    }

    private void OnFeatureToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;

        _settings.AudioSync = AudioSyncToggle.IsChecked == true;
        _settings.EdgeSpectrumBars = EdgeBarsToggle.IsChecked == true;
        _settings.RoundedCornersFit = RoundedCornersToggle.IsChecked == true;
        _settings.AlwaysOnTop = AlwaysOnTopToggle.IsChecked == true;
        EmitSettingsChanged();
    }

    private void OnMonitorSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || !IsLoaded) return;

        _settings.MonitorMode = MonitorCombo.SelectedIndex switch
        {
            0 => MonitorSelectionMode.Primary,
            1 => MonitorSelectionMode.Secondary,
            2 => MonitorSelectionMode.AllDisplays,
            _ => MonitorSelectionMode.Primary
        };
        EmitSettingsChanged();
    }

    private void OnStartupToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        bool enable = StartupToggle.IsChecked == true;
        _settings.RunAtStartup = enable;
        _onStartupChanged(enable);
        EmitSettingsChanged();
    }

    private void OnExitClicked(object sender, RoutedEventArgs e)
    {
        _meterTimer.Stop();
        _onExitRequested();
    }
}
