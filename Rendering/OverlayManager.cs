using System.Diagnostics;
using System.Numerics;
using AuraEdge.Models;
using AuraEdge.Native;
using AuraEdge.Services;

namespace AuraEdge.Rendering;

/// <summary>
/// Manages per-monitor click-through overlays, DXGI Ambilight samplers, and the 60fps render loop.
/// </summary>
public sealed class OverlayManager : IDisposable
{
    private sealed class MonitorOverlayInstance : IDisposable
    {
        public required MonitorInfoModel Monitor { get; set; }
        public required OverlayWindow Window { get; init; }
        public required GlowRenderer Renderer { get; init; }
        public ScreenSamplerService? Sampler { get; set; }

        public void EnsureSampler(bool needed)
        {
            if (needed)
            {
                if (Sampler is null)
                {
                    Sampler = new ScreenSamplerService(Monitor.DeviceName);
                    Sampler.SetActive(true);
                }
                else
                {
                    Sampler.SetActive(true);
                }
            }
            else if (Sampler is not null)
            {
                Sampler.Dispose();
                Sampler = null;
            }
        }

        public void Dispose()
        {
            Sampler?.Dispose();
            Sampler = null;
            Renderer.Dispose();
            Window.Dispose();
        }
    }

    private readonly object _stateLock = new();
    private readonly AudioAnalyzerService _audio;
    private readonly List<MonitorOverlayInstance> _instances = [];
    private readonly System.Windows.Threading.Dispatcher _uiDispatcher;

    private AppSettings _settings;
    private AudioMetrics _latestMetrics;
    private bool _timerActive;
    private bool _disposed;
    private long _lastFrameTicks;
    private long _lastTopmostTicks;
    private float _elapsedTime;
    private float _audioActiveBlend;
    private float _orbitPhase;
    private float _orbitSpeed = 0.08f;
    private float _spectrumPhase;
    private float _beatBurst;
    private float _prevBeat;
    private float _beatWavePos;
    private bool _loggedRenderError;
    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;

    public AudioMetrics LatestMetrics => _latestMetrics;

    public OverlayManager(
        System.Windows.Threading.Dispatcher uiDispatcher,
        AudioAnalyzerService audio,
        AppSettings initialSettings)
    {
        _uiDispatcher = uiDispatcher;
        _audio = audio;
        _settings = initialSettings.Clone();

        RebuildOverlays();
        if (_settings.Enabled)
            StartLoop();
    }

    public void UpdateSettings(AppSettings newSettings)
    {
        bool monitorChanged;
        bool enabledChanged;
        bool topmostChanged;
        bool useAmbilight;

        lock (_stateLock)
        {
            monitorChanged = _settings.MonitorMode != newSettings.MonitorMode;
            enabledChanged = _settings.Enabled != newSettings.Enabled;
            topmostChanged = _settings.AlwaysOnTop != newSettings.AlwaysOnTop;
            useAmbilight = newSettings.Enabled && newSettings.ColorMode == ColorMode.Ambilight;
            _settings = newSettings.Clone();
        }

        if (monitorChanged)
        {
            _uiDispatcher.Invoke(RebuildOverlays);
        }

        foreach (var inst in GetInstancesSnapshot())
        {
            inst.EnsureSampler(useAmbilight);
            if (topmostChanged && !monitorChanged)
                _uiDispatcher.Invoke(() => inst.Window.SetTopmost(newSettings.AlwaysOnTop));
        }

        if (enabledChanged)
        {
            if (newSettings.Enabled)
            {
                _uiDispatcher.Invoke(() =>
                {
                    foreach (var inst in GetInstancesSnapshot())
                        inst.Window.SetVisible(true, newSettings.AlwaysOnTop);
                });
                StartLoop();
            }
            else
            {
                StopLoop();
                _uiDispatcher.Invoke(() =>
                {
                    foreach (var inst in GetInstancesSnapshot())
                        inst.Window.SetVisible(false);
                });
            }
        }
    }

    public void HandleDisplaySettingsChanged()
    {
        _uiDispatcher.Invoke(() =>
        {
            if (_disposed) return;
            RebuildOverlays();
        });
    }

    private void RebuildOverlays()
    {
        bool wasRunning = _loopTask is not null;
        if (wasRunning) StopLoop();

        List<MonitorOverlayInstance> old;
        AppSettings settingsCopy;
        lock (_stateLock)
        {
            old = [.. _instances];
            _instances.Clear();
            settingsCopy = _settings.Clone();
        }

        foreach (var inst in old)
            inst.Dispose();

        var monitors = MonitorService.GetMonitors();
        var targets = MonitorService.ResolveTargets(monitors, settingsCopy.MonitorMode);
        bool useAmbilight = settingsCopy.Enabled && settingsCopy.ColorMode == ColorMode.Ambilight;

        var created = new List<MonitorOverlayInstance>(targets.Count);
        foreach (var mon in targets)
        {
            var win = new OverlayWindow(mon);
            win.SetVisible(settingsCopy.Enabled, settingsCopy.AlwaysOnTop);
            var renderer = new GlowRenderer(win.Handle, mon.Width, mon.Height);
            ScreenSamplerService? sampler = null;
            if (useAmbilight)
            {
                sampler = new ScreenSamplerService(mon.DeviceName);
                sampler.SetActive(true);
            }

            created.Add(new MonitorOverlayInstance
            {
                Monitor = mon,
                Window = win,
                Renderer = renderer,
                Sampler = sampler
            });
        }

        lock (_stateLock)
        {
            _instances.AddRange(created);
        }

        if (settingsCopy.Enabled)
            StartLoop();
    }

    private MonitorOverlayInstance[] GetInstancesSnapshot()
    {
        lock (_stateLock)
            return [.. _instances];
    }

    private void StartLoop()
    {
        if (_disposed || _loopTask is not null) return;

        Win32.timeBeginPeriod(1);
        _timerActive = true;
        _lastFrameTicks = Stopwatch.GetTimestamp();
        _loopCts = new CancellationTokenSource();
        var token = _loopCts.Token;
        _loopTask = Task.Run(() => RenderLoop(token));
    }

    private void StopLoop()
    {
        if (_loopCts is null) return;
        _loopCts.Cancel();
        try { _loopTask?.Wait(600); } catch { }
        _loopCts.Dispose();
        _loopCts = null;
        _loopTask = null;

        if (_timerActive)
        {
            Win32.timeEndPeriod(1);
            _timerActive = false;
        }
    }

    private unsafe void RenderLoop(CancellationToken token)
    {
        const double targetFrameMs = 1000.0 / 60.0;
        var edgeBuffer = new Vector4[ScreenSamplerService.EdgeSegments * 4];
        var sw = new Stopwatch();

        while (!token.IsCancellationRequested)
        {
            sw.Restart();
            long now = Stopwatch.GetTimestamp();
            float dt = (float)((now - _lastFrameTicks) / (double)Stopwatch.Frequency);
            _lastFrameTicks = now;
            dt = Math.Clamp(dt, 0.001f, 0.08f);
            _elapsedTime += dt;

            AppSettings cfg;
            MonitorOverlayInstance[] instances;
            lock (_stateLock)
            {
                cfg = _settings.Clone();
                instances = [.. _instances];
            }

            if (!cfg.Enabled || instances.Length == 0)
            {
                Thread.Sleep(50);
                continue;
            }

            var metrics = _audio.Step(dt, (float)cfg.Sensitivity);
            _latestMetrics = metrics;

            // Smooth cross-fade between idle breathing and active audio reaction (respects AudioSync toggle).
            float effBass = cfg.AudioSync ? metrics.Bass : 0f;
            float effMid = cfg.AudioSync ? metrics.Mid : 0f;
            float effHigh = cfg.AudioSync ? metrics.High : 0f;
            float effEnergy = cfg.AudioSync ? metrics.Energy : 0f;
            float effBeat = cfg.AudioSync ? metrics.BeatPulse : 0f;

            float targetActive = (cfg.AudioSync && metrics.IsAudioActive) ? 1f : 0f;
            float activeRate = targetActive > _audioActiveBlend ? 5.5f : 1.6f;
            _audioActiveBlend += (targetActive - _audioActiveBlend) * (1f - MathF.Exp(-activeRate * dt));

            // Smooth flywheel orbit phase: relaxing ambient rotation when quiet,
            // smoothly boosts rotation speed on bass hits/beats when AudioSync is active.
            float speedScale = (float)Math.Clamp(cfg.SpectrumSpeed, 0.20, 3.00);
            float baseOrbit = 0.08f * speedScale;
            float bassBoost = cfg.AudioSync
                ? _audioActiveBlend * (MathF.Pow(effBass, 1.15f) * 0.36f + effBeat * 0.44f + effMid * 0.08f) * speedScale
                : 0f;
            float targetOrbitSpeed = baseOrbit + bassBoost;
            float orbitRate = targetOrbitSpeed > _orbitSpeed ? 11.0f : 3.2f;
            _orbitSpeed += (targetOrbitSpeed - _orbitSpeed) * (1f - MathF.Exp(-orbitRate * dt));
            _orbitPhase = (_orbitPhase + dt * _orbitSpeed) % 1.0f;

            // Monotonic phase for Spectrum / Spectrum Wave / Gradient so slider moves smoothly with zero jumps.
            _spectrumPhase = (_spectrumPhase + dt * speedScale) % 1000.0f;

            // Beat-triggered outward shockwave ring for Beat Ripple mode.
            if (effBeat > 0.32f && _prevBeat <= 0.32f)
            {
                _beatBurst = 1.0f;
                _beatWavePos = 0.0f;
            }
            _prevBeat = effBeat;
            _beatBurst *= MathF.Exp(-2.2f * dt);
            _beatWavePos = MathF.Min(1.25f, _beatWavePos + dt * (1.35f + effBass * 0.65f));

            // Periodically re-assert HWND_TOPMOST (helps over borderless fullscreen windows).
            if (cfg.AlwaysOnTop && now - _lastTopmostTicks > Stopwatch.Frequency * 2)
            {
                _lastTopmostTicks = now;
                foreach (var inst in instances)
                    inst.Window.KeepTopmost();
            }

            var primary = ParseHexColor(cfg.PrimaryColorHex, new Vector4(1.0f, 0.18f, 0.58f, 1.0f));
            var secondary = ParseHexColor(cfg.SecondaryColorHex, new Vector4(0.66f, 0.33f, 0.97f, 1.0f));
            var tertiary = ParseHexColor(cfg.TertiaryColorHex, new Vector4(0.0f, 0.83f, 1.0f, 1.0f));

            for (int m = 0; m < instances.Length; m++)
            {
                var inst = instances[m];
                var cb = new GlowRenderer.FrameConstants
                {
                    Time = _elapsedTime,
                    Brightness = (float)cfg.Brightness,
                    Thickness = (float)cfg.Thickness,
                    CornerRadius = cfg.RoundedCornersFit ? (float)cfg.CornerRadius : 0f,
                    ColorMode = (int)cfg.ColorMode,
                    ReactiveMode = (int)cfg.ReactiveMode,
                    Audio = new Vector4(effBass, effMid, effHigh, effBeat),
                    AudioState = new Vector4(effEnergy, _audioActiveBlend, (float)cfg.IdleGlow, (float)cfg.GlowStyle),
                    AnimParams = new Vector4(_orbitPhase, _beatWavePos, _beatBurst, _spectrumPhase),
                    Flags = new Vector4(
                        cfg.EdgeSpectrumBars ? 1f : 0f,
                        cfg.AudioSync ? 1f : 0f,
                        cfg.RoundedCornersFit ? 1f : 0f,
                        (float)cfg.EffectStyle),
                    PrimaryColor = primary,
                    SecondaryColor = secondary,
                    TertiaryColor = tertiary
                };

                if (cfg.AudioSync)
                {
                    for (int i = 0; i < AudioAnalyzerService.SpectrumBands; i++)
                        cb.Spectrum[i] = metrics.Spectrum[i];
                }

                if (cfg.ColorMode == ColorMode.Ambilight && inst.Sampler is not null)
                {
                    inst.Sampler.GetSmoothedColors(dt, edgeBuffer);
                    for (int i = 0; i < ScreenSamplerService.EdgeSegments; i++)
                    {
                        WriteVec4(cb.EdgeTop, i, edgeBuffer[i]);
                        WriteVec4(cb.EdgeBottom, i, edgeBuffer[ScreenSamplerService.EdgeSegments + i]);
                        WriteVec4(cb.EdgeLeft, i, edgeBuffer[ScreenSamplerService.EdgeSegments * 2 + i]);
                        WriteVec4(cb.EdgeRight, i, edgeBuffer[ScreenSamplerService.EdgeSegments * 3 + i]);
                    }
                }

                try
                {
                    // VSync-pace the first monitor for glass-smooth tear-free motion; avoid double-blocking on multi-monitor.
                    inst.Renderer.Render(ref cb, syncInterval: m == 0 ? 1u : 0u);
                }
                catch (Exception ex)
                {
                    if (!_loggedRenderError)
                    {
                        _loggedRenderError = true;
                        LogError("Render error", ex);
                    }
                }
            }

            double elapsedMs = sw.Elapsed.TotalMilliseconds;
            // Fallback sleep only if Present(1) didn't block (e.g., occluded display)
            if (elapsedMs < 6.0)
            {
                double remainingMs = targetFrameMs - elapsedMs;
                if (remainingMs > 1.5)
                    Thread.Sleep((int)remainingMs);
            }
        }
    }

    private static unsafe void WriteVec4(float* dst, int index, Vector4 v)
    {
        int offset = index * 4;
        dst[offset] = v.X;
        dst[offset + 1] = v.Y;
        dst[offset + 2] = v.Z;
        dst[offset + 3] = v.W;
    }

    private static void LogError(string context, Exception ex)
    {
        try
        {
            var dir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "AuraEdge");
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.AppendAllText(
                System.IO.Path.Combine(dir, "debug.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {context}: {ex}\n");
        }
        catch { }
    }

    public static Vector4 ParseHexColor(string hex, Vector4 fallback)
    {
        try
        {
            var s = hex.Trim().TrimStart('#');
            if (s.Length == 6)
            {
                byte r = Convert.ToByte(s.Substring(0, 2), 16);
                byte g = Convert.ToByte(s.Substring(2, 2), 16);
                byte b = Convert.ToByte(s.Substring(4, 2), 16);
                return new Vector4(r / 255f, g / 255f, b / 255f, 1f);
            }
        }
        catch { }
        return fallback;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopLoop();

        List<MonitorOverlayInstance> old;
        lock (_stateLock)
        {
            old = [.. _instances];
            _instances.Clear();
        }

        foreach (var inst in old)
            inst.Dispose();
    }
}
