using System.Diagnostics;
using NAudio.Dsp;
using NAudio.Wave;

namespace AuraEdge.Services;

public readonly record struct AudioMetrics(
    float Bass,
    float Mid,
    float High,
    float Energy,
    float BeatPulse,
    bool IsAudioActive,
    float[] Spectrum);

/// <summary>
/// Real-time WASAPI loopback audio analyzer using a Hann-windowed 1024-pt FFT
/// with exponential attack/decay smoothing and automatic device recovery.
/// </summary>
public sealed class AudioAnalyzerService : IDisposable
{
    private const int FftSize = 1024;
    private const int FftLog2 = 10;
    public const int SpectrumBands = 32;

    private readonly object _sampleLock = new();
    private readonly float[] _ringBuffer = new float[FftSize];
    private readonly float[] _window = new float[FftSize];
    private readonly Complex[] _fftBuffer = new Complex[FftSize];
    private readonly float[] _rawBands = new float[SpectrumBands];
    private readonly float[] _smoothBands = new float[SpectrumBands];
    private readonly float[] _exportedBands = new float[SpectrumBands];

    private WasapiLoopbackCapture? _capture;
    private int _writePos;
    private int _sampleRate = 48000;
    private long _lastSignalTicks;
    private volatile bool _disposed;
    private long _nextRetryTicks;

    private float _smoothBass;
    private float _smoothMid;
    private float _smoothHigh;
    private float _smoothEnergy;
    private float _avgEnergy = 0.05f;
    private float _beatPulse;

    private float _rawBass;
    private float _rawMid;
    private float _rawHigh;
    private float _rawEnergy;

    public AudioAnalyzerService()
    {
        for (int i = 0; i < FftSize; i++)
        {
            // Hann window to reduce spectral leakage.
            _window[i] = 0.5f * (1f - MathF.Cos(2f * MathF.PI * i / (FftSize - 1)));
        }

        TryStartCapture();
    }

    private void TryStartCapture()
    {
        if (_disposed) return;

        try
        {
            StopCapture();

            var capture = new WasapiLoopbackCapture();
            _sampleRate = Math.Max(8000, capture.WaveFormat.SampleRate);
            capture.DataAvailable += OnDataAvailable;
            capture.RecordingStopped += OnRecordingStopped;
            capture.StartRecording();
            _capture = capture;
        }
        catch
        {
            _nextRetryTicks = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 2;
        }
    }

    private void StopCapture()
    {
        if (_capture is null) return;
        try
        {
            _capture.DataAvailable -= OnDataAvailable;
            _capture.RecordingStopped -= OnRecordingStopped;
            _capture.StopRecording();
        }
        catch { }
        try
        {
            _capture.Dispose();
        }
        catch { }
        _capture = null;
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (!_disposed)
        {
            _nextRetryTicks = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 2;
        }
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (_disposed || e.BytesRecorded == 0 || _capture is null)
            return;

        var format = _capture.WaveFormat;
        int channels = Math.Max(1, format.Channels);
        bool isFloat = format.Encoding == WaveFormatEncoding.IeeeFloat ||
                       (format.Encoding == WaveFormatEncoding.Extensible && format.BitsPerSample == 32);

        float peak = 0f;

        lock (_sampleLock)
        {
            if (isFloat && format.BitsPerSample == 32)
            {
                int frameBytes = 4 * channels;
                int frames = e.BytesRecorded / frameBytes;
                for (int f = 0; f < frames; f++)
                {
                    int offset = f * frameBytes;
                    float sum = 0f;
                    for (int ch = 0; ch < channels; ch++)
                    {
                        sum += BitConverter.ToSingle(e.Buffer, offset + ch * 4);
                    }
                    float mono = sum / channels;
                    if (MathF.Abs(mono) > peak) peak = MathF.Abs(mono);
                    _ringBuffer[_writePos] = mono;
                    _writePos = (_writePos + 1) & (FftSize - 1);
                }
            }
            else if (format.BitsPerSample == 16)
            {
                int frameBytes = 2 * channels;
                int frames = e.BytesRecorded / frameBytes;
                for (int f = 0; f < frames; f++)
                {
                    int offset = f * frameBytes;
                    float sum = 0f;
                    for (int ch = 0; ch < channels; ch++)
                    {
                        sum += BitConverter.ToInt16(e.Buffer, offset + ch * 2) / 32768f;
                    }
                    float mono = sum / channels;
                    if (MathF.Abs(mono) > peak) peak = MathF.Abs(mono);
                    _ringBuffer[_writePos] = mono;
                    _writePos = (_writePos + 1) & (FftSize - 1);
                }
            }

            if (peak > 0.0005f)
            {
                _lastSignalTicks = Stopwatch.GetTimestamp();
            }

            RunFftLocked();
        }
    }

    private void RunFftLocked()
    {
        for (int i = 0; i < FftSize; i++)
        {
            int idx = (_writePos + i) & (FftSize - 1);
            _fftBuffer[i].X = _ringBuffer[idx] * _window[i];
            _fftBuffer[i].Y = 0f;
        }

        FastFourierTransform.FFT(true, FftLog2, _fftBuffer);

        int half = FftSize / 2;
        float binHz = (float)_sampleRate / FftSize;

        // Weighted band RMS using Parseval's energy (not diluted by wide band bin counts).
        // NAudio's forward FFT already divides by FftSize, and the Hann window has 0.5 gain,
        // so multiplying bin magnitude by 4.0 restores true single-sided amplitude.
        _rawBass = ComputeBandEnergy(25f, 160f, binHz, half) * 1.15f;
        _rawMid = ComputeBandEnergy(160f, 1800f, binHz, half) * 1.35f;
        _rawHigh = ComputeBandEnergy(1800f, 12000f, binHz, half) * 1.90f;
        _rawEnergy = _rawBass * 0.55f + _rawMid * 0.30f + _rawHigh * 0.15f;

        // Log-spaced 32-band spectrum for crisp integrated edge equalizer bars & Spectrum Wave
        const float minFreq = 32f;
        const float maxFreq = 12000f;
        float logRatio = MathF.Log(maxFreq / minFreq);

        for (int b = 0; b < SpectrumBands; b++)
        {
            float f0 = minFreq * MathF.Exp(logRatio * b / SpectrumBands);
            float f1 = minFreq * MathF.Exp(logRatio * (b + 1) / SpectrumBands);
            float boost = 1.05f + (b / (float)SpectrumBands) * 1.85f; // compensate natural pink-noise tilt
            _rawBands[b] = ComputeBandEnergy(f0, f1, binHz, half) * boost;
        }
    }

    private float ComputeBandEnergy(float fLow, float fHigh, float binHz, int maxBin)
    {
        int start = Math.Clamp((int)MathF.Floor(fLow / binHz), 1, maxBin - 1);
        int end = Math.Clamp((int)MathF.Ceiling(fHigh / binHz), start, maxBin - 1);

        float sumSq = 0f;
        for (int i = start; i <= end; i++)
        {
            float re = _fftBuffer[i].X;
            float im = _fftBuffer[i].Y;
            // NAudio FFT(forward: true) already scales by 1/N; Hann coherent gain is 0.5.
            float mag = MathF.Sqrt(re * re + im * im) * 4.0f;
            sumSq += mag * mag;
        }

        // Total RMS amplitude in this frequency band (independent of bin count).
        float rms = MathF.Sqrt(sumSq);

        // Mild perceptual compression so both quiet and loud tracks react vividly.
        return MathF.Pow(Math.Clamp(rms * 1.35f, 0f, 1.6f), 0.70f);
    }

    /// <summary>
    /// Advances attack/decay interpolation for the current frame and returns smoothed audio metrics.
    /// </summary>
    public AudioMetrics Step(float dt, float sensitivity)
    {
        long now = Stopwatch.GetTimestamp();

        // Retry capture periodically if audio device was unplugged or restarted.
        if (_capture is null && now >= _nextRetryTicks)
        {
            TryStartCapture();
        }

        bool isActive = (now - _lastSignalTicks) < (long)(Stopwatch.Frequency * 0.85);

        float tBass, tMid, tHigh, tEnergy;
        Span<float> targetBands = stackalloc float[SpectrumBands];

        lock (_sampleLock)
        {
            if (isActive)
            {
                tBass = Math.Clamp(_rawBass * sensitivity, 0f, 1f);
                tMid = Math.Clamp(_rawMid * sensitivity, 0f, 1f);
                tHigh = Math.Clamp(_rawHigh * sensitivity, 0f, 1f);
                tEnergy = Math.Clamp(_rawEnergy * sensitivity, 0f, 1f);
                for (int i = 0; i < SpectrumBands; i++)
                    targetBands[i] = Math.Clamp(_rawBands[i] * sensitivity, 0f, 1f);
            }
            else
            {
                tBass = 0f;
                tMid = 0f;
                tHigh = 0f;
                tEnergy = 0f;
                targetBands.Clear();
            }
        }

        // Fast attack, smooth exponential decay for liquid-smooth visual response.
        _smoothBass = Smooth(_smoothBass, tBass, dt, attack: 26f, decay: 6.5f);
        _smoothMid = Smooth(_smoothMid, tMid, dt, attack: 18f, decay: 5.5f);
        _smoothHigh = Smooth(_smoothHigh, tHigh, dt, attack: 22f, decay: 8.5f);
        _smoothEnergy = Smooth(_smoothEnergy, tEnergy, dt, attack: 20f, decay: 5.0f);

        // Beat transient detector: spike above rolling average energy.
        _avgEnergy = Lerp(_avgEnergy, Math.Max(0.02f, _smoothBass * 0.85f), 1f - MathF.Exp(-2.2f * dt));
        float ratio = _smoothBass - _avgEnergy;
        float targetBeat = (isActive && ratio > 0.05f) ? Math.Clamp(ratio * 3.6f, 0f, 1f) : 0f;
        _beatPulse = Smooth(_beatPulse, targetBeat, dt, attack: 38f, decay: 7.5f);

        for (int i = 0; i < SpectrumBands; i++)
        {
            _smoothBands[i] = Smooth(_smoothBands[i], targetBands[i], dt, attack: 22f, decay: 7.5f);
            _exportedBands[i] = _smoothBands[i];
        }

        return new AudioMetrics(
            _smoothBass,
            _smoothMid,
            _smoothHigh,
            _smoothEnergy,
            _beatPulse,
            isActive,
            _exportedBands);
    }

    private static float Smooth(float current, float target, float dt, float attack, float decay)
    {
        float speed = target > current ? attack : decay;
        float alpha = 1f - MathF.Exp(-speed * Math.Clamp(dt, 0.001f, 0.1f));
        return current + (target - current) * alpha;
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * Math.Clamp(t, 0f, 1f);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopCapture();
    }
}
