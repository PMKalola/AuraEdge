namespace AuraEdge.Models;

public enum ColorMode
{
    Ambilight = 0,
    Solid = 1,
    Gradient = 2,
    Spectrum = 3
}

public enum ReactiveMode
{
    Pulse = 0,
    SpectrumWave = 1,
    AmbientBreathing = 2,
    Orbit = 3,
    Equalizer = 4,
    BeatRipple = 5
}

public enum MonitorSelectionMode
{
    Primary = 0,
    Secondary = 1,
    AllDisplays = 2
}

public enum GlowStyle
{
    EdgeHalo = 0,
    SoftWash = 1,
    VideoGlow = 2
}

public enum EffectStyle
{
    SolidGlow = 0,
    CircularOrbit = 1,
    CircularRing = 2
}

public sealed class AppSettings
{
    public bool Enabled { get; set; } = true;
    public EffectStyle EffectStyle { get; set; } = EffectStyle.CircularOrbit;
    public ColorMode ColorMode { get; set; } = ColorMode.Solid;
    public ReactiveMode ReactiveMode { get; set; } = ReactiveMode.Pulse;
    public GlowStyle GlowStyle { get; set; } = GlowStyle.VideoGlow;
    public MonitorSelectionMode MonitorMode { get; set; } = MonitorSelectionMode.AllDisplays;

    /// <summary>Primary solid / orbiting gradient stop 1 (#RRGGBB).</summary>
    public string PrimaryColorHex { get; set; } = "#FF2E93";

    /// <summary>Orbiting gradient stop 2 (#RRGGBB).</summary>
    public string SecondaryColorHex { get; set; } = "#A855F7";

    /// <summary>Orbiting gradient stop 3 (#RRGGBB).</summary>
    public string TertiaryColorHex { get; set; } = "#00D4FF";

    /// <summary>User-saved favorite hex color presets.</summary>
    public List<string> CustomPalette { get; set; } =
    [
        "#FFF3DF",
        "#FF9E2C",
        "#FF2E93",
        "#A855F7",
        "#00D4FF",
        "#10B981"
    ];

    /// <summary>Overall glow brightness from 0.10 to 1.00.</summary>
    public double Brightness { get; set; } = 1.00;

    /// <summary>Base glow halo spread in physical pixels (12 to 180).</summary>
    public double Thickness { get; set; } = 38.0;

    /// <summary>Audio reactivity sensitivity multiplier (0.20 to 3.00).</summary>
    public double Sensitivity { get; set; } = 1.45;

    /// <summary>Orbit / spectrum flow speed multiplier (0.20 to 3.00).</summary>
    public double SpectrumSpeed { get; set; } = 1.00;

    /// <summary>Enable live WASAPI loopback audio reactivity.</summary>
    public bool AudioSync { get; set; } = true;

    /// <summary>Render integrated glowing FFT spectrum bars along the top edge.</summary>
    public bool EdgeSpectrumBars { get; set; } = true;

    /// <summary>Fit the glowing border smoothly to rounded monitor corners.</summary>
    public bool RoundedCornersFit { get; set; } = true;

    /// <summary>Keep the overlay above all windows including borderless fullscreen apps.</summary>
    public bool AlwaysOnTop { get; set; } = true;

    /// <summary>Whether AuraEdge launches automatically when Windows starts.</summary>
    public bool RunAtStartup { get; set; } = false;

    /// <summary>Rounded screen corner radius for the glow border (Windows 11 style).</summary>
    public double CornerRadius { get; set; } = 12.0;

    /// <summary>Subtle idle glow level when audio is silent/paused (0.0 to 1.0).</summary>
    public double IdleGlow { get; set; } = 0.48;

    public AppSettings Clone()
    {
        var copy = (AppSettings)MemberwiseClone();
        copy.CustomPalette = CustomPalette is not null ? [.. CustomPalette] : [];
        return copy;
    }
}
