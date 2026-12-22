using Microsoft.Win32;
using AuraEdge.Models;
using AuraEdge.Rendering;
using AuraEdge.Services;
using AuraEdge.UI;

namespace AuraEdge;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;
    private SettingsService? _settingsService;
    private AppSettings? _settings;
    private AudioAnalyzerService? _audioService;
    private OverlayManager? _overlayManager;
    private HotkeyService? _hotkeyService;
    private FlyoutWindow? _flyout;
    private TrayController? _tray;

    protected override void OnStartup(System.Windows.StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(initiallyOwned: true, "Global\\AuraEdge_SingleInstance_Mutex", out bool createdNew);
        if (!createdNew)
        {
            Shutdown();
            return;
        }

        _settingsService = new SettingsService();
        _settings = _settingsService.Load();

        // Sync startup toggle state with actual Windows Registry entry.
        _settings.RunAtStartup = StartupService.IsEnabled();

        _audioService = new AudioAnalyzerService();
        _overlayManager = new OverlayManager(Dispatcher, _audioService, _settings);

        _flyout = new FlyoutWindow(
            _settings,
            () => _overlayManager?.LatestMetrics ?? default,
            OnSettingsChanged,
            enable => StartupService.SetEnabled(enable),
            ShutdownApp);

        _tray = new TrayController(
            _settings.Enabled,
            onToggleFlyout: () => Dispatcher.Invoke(() => _flyout?.TogglePopupNearTray()),
            onToggleEnabled: () => Dispatcher.Invoke(ToggleEnabled),
            onExit: () => Dispatcher.Invoke(ShutdownApp));

        _hotkeyService = new HotkeyService();
        _hotkeyService.ToggleRequested += () => Dispatcher.Invoke(ToggleEnabled);
        _hotkeyService.Register();

        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    private void OnSettingsChanged(AppSettings updated)
    {
        _overlayManager?.UpdateSettings(updated);
        _tray?.UpdateState(updated.Enabled);
        _settingsService?.SaveDebounced(updated);
    }

    private void ToggleEnabled()
    {
        if (_settings is null) return;
        _settings.Enabled = !_settings.Enabled;
        OnSettingsChanged(_settings);
        _flyout?.SyncFromSettings();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        _overlayManager?.HandleDisplaySettingsChanged();
    }

    private void ShutdownApp()
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;

        if (_settings is not null && _settingsService is not null)
            _settingsService.SaveImmediate(_settings);

        _hotkeyService?.Dispose();
        _tray?.Dispose();
        _flyout?.Close();
        _overlayManager?.Dispose();
        _audioService?.Dispose();

        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        _singleInstanceMutex = null;

        Shutdown();
    }

    protected override void OnExit(System.Windows.ExitEventArgs e)
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        base.OnExit(e);
    }
}
