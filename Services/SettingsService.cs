using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using AuraEdge.Models;

namespace AuraEdge.Services;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _settingsPath;
    private readonly object _lock = new();
    private CancellationTokenSource? _saveCts;

    public SettingsService()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var dir = Path.Combine(appData, "AuraEdge");
        _settingsPath = Path.Combine(dir, "settings.json");
    }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                var json = File.ReadAllText(_settingsPath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                {
                    Clamp(loaded);
                    return loaded;
                }
            }
        }
        catch
        {
            // Fall back to defaults if the file is unreadable or corrupted.
        }

        return new AppSettings();
    }

    public void SaveDebounced(AppSettings settings, int delayMs = 250)
    {
        var snapshot = settings.Clone();
        Clamp(snapshot);

        CancellationTokenSource cts;
        lock (_lock)
        {
            _saveCts?.Cancel();
            _saveCts?.Dispose();
            cts = new CancellationTokenSource();
            _saveCts = cts;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delayMs, cts.Token).ConfigureAwait(false);
                WriteNow(snapshot);
            }
            catch (OperationCanceledException)
            {
                // Superseded by a newer change.
            }
            catch
            {
                // Ignore transient I/O errors during background saves.
            }
        });
    }

    public void SaveImmediate(AppSettings settings)
    {
        lock (_lock)
        {
            _saveCts?.Cancel();
            _saveCts?.Dispose();
            _saveCts = null;
        }

        var snapshot = settings.Clone();
        Clamp(snapshot);
        WriteNow(snapshot);
    }

    private void WriteNow(AppSettings snapshot)
    {
        var dir = Path.GetDirectoryName(_settingsPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var json = JsonSerializer.Serialize(snapshot, JsonOptions);
        var tmpPath = _settingsPath + ".tmp";
        File.WriteAllText(tmpPath, json);
        File.Move(tmpPath, _settingsPath, overwrite: true);
    }

    private static void Clamp(AppSettings s)
    {
        s.Brightness = Math.Clamp(s.Brightness, 0.10, 1.00);
        s.Thickness = Math.Clamp(s.Thickness, 12.0, 180.0);
        s.Sensitivity = Math.Clamp(s.Sensitivity, 0.20, 3.00);
        s.SpectrumSpeed = Math.Clamp(s.SpectrumSpeed, 0.20, 3.00);
        s.CornerRadius = Math.Clamp(s.CornerRadius, 0.0, 32.0);
        s.IdleGlow = Math.Clamp(s.IdleGlow, 0.0, 1.0);
        s.CustomPalette ??= [];
        if (s.CustomPalette.Count > 12)
            s.CustomPalette = s.CustomPalette.Take(12).ToList();
    }
}
