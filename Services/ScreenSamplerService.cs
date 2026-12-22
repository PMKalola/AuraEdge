using System.Diagnostics;
using System.Numerics;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using static Vortice.Direct3D11.D3D11;
using static Vortice.DXGI.DXGI;

namespace AuraEdge.Services;

/// <summary>
/// Per-monitor DXGI Desktop Duplication edge color sampler for Ambilight mode.
/// Captures thin inset strips along all 4 edges (never the entire framebuffer)
/// and computes 16 smoothly interpolated RGB segments per edge.
/// </summary>
public sealed class ScreenSamplerService : IDisposable
{
    public const int EdgeSegments = 16;
    private const int StripDepth = 56;
    private const int EdgeInset = 12;
    private const int SampleIntervalMs = 55; // ~18 Hz capture; smoothed to 60fps in render loop

    private readonly string _deviceName;
    private readonly object _colorLock = new();
    private readonly Vector4[] _targetColors = new Vector4[EdgeSegments * 4]; // Top, Bottom, Left, Right
    private readonly Vector4[] _smoothColors = new Vector4[EdgeSegments * 4];
    private readonly CancellationTokenSource _cts = new();
    private readonly Task? _worker;
    private volatile bool _active;

    public ScreenSamplerService(string deviceName)
    {
        _deviceName = deviceName;

        // Seed with a pleasant default gradient until first desktop frame arrives.
        var c1 = new Vector4(0.00f, 0.83f, 1.00f, 1.0f);
        var c2 = new Vector4(0.66f, 0.33f, 0.97f, 1.0f);
        for (int i = 0; i < EdgeSegments * 4; i++)
        {
            float t = (i % EdgeSegments) / (float)(EdgeSegments - 1);
            var col = Vector4.Lerp(c1, c2, t);
            _targetColors[i] = col;
            _smoothColors[i] = col;
        }

        _worker = Task.Run(CaptureLoop);
    }

    public void SetActive(bool active) => _active = active;

    public void GetSmoothedColors(float dt, Span<Vector4> destination)
    {
        float alpha = 1f - MathF.Exp(-8.5f * Math.Clamp(dt, 0.001f, 0.1f));
        lock (_colorLock)
        {
            for (int i = 0; i < _smoothColors.Length && i < destination.Length; i++)
            {
                _smoothColors[i] = Vector4.Lerp(_smoothColors[i], _targetColors[i], alpha);
                destination[i] = _smoothColors[i];
            }
        }
    }

    private void CaptureLoop()
    {
        ID3D11Device? device = null;
        ID3D11DeviceContext? context = null;
        IDXGIOutputDuplication? duplication = null;
        ID3D11Texture2D? topStrip = null;
        ID3D11Texture2D? bottomStrip = null;
        ID3D11Texture2D? leftStrip = null;
        ID3D11Texture2D? rightStrip = null;
        int texW = 0, texH = 0;
        var sampled = new Vector4[EdgeSegments * 4];
        var token = _cts.Token;

        while (!token.IsCancellationRequested)
        {
            if (!_active)
            {
                Thread.Sleep(120);
                continue;
            }

            long tickStart = Stopwatch.GetTimestamp();

            try
            {
                if (duplication is null)
                {
                    ReleaseCaptureResources(ref device, ref context, ref duplication,
                        ref topStrip, ref bottomStrip, ref leftStrip, ref rightStrip);
                    texW = 0;
                    texH = 0;

                    if (!TryInitializeDuplication(_deviceName, out device, out context, out duplication) || duplication is null)
                    {
                        Thread.Sleep(1200);
                        continue;
                    }
                }

                var result = duplication.AcquireNextFrame(16, out _, out IDXGIResource? desktopResource);
                if (result == Vortice.DXGI.ResultCode.WaitTimeout)
                {
                    SleepRemaining(tickStart);
                    continue;
                }

                if (result == Vortice.DXGI.ResultCode.AccessLost ||
                    result == Vortice.DXGI.ResultCode.InvalidCall ||
                    result.Failure)
                {
                    ReleaseCaptureResources(ref device, ref context, ref duplication,
                        ref topStrip, ref bottomStrip, ref leftStrip, ref rightStrip);
                    Thread.Sleep(400);
                    continue;
                }

                try
                {
                    using var frameTex = desktopResource!.QueryInterface<ID3D11Texture2D>();
                    desktopResource.Dispose();

                    var desc = frameTex.Description;
                    if (desc.Width != texW || desc.Height != texH)
                    {
                        topStrip?.Dispose();
                        bottomStrip?.Dispose();
                        leftStrip?.Dispose();
                        rightStrip?.Dispose();

                        texW = (int)desc.Width;
                        texH = (int)desc.Height;

                        int stripH = Math.Clamp(StripDepth, 8, Math.Max(8, texH / 8));
                        int stripW = Math.Clamp(StripDepth, 8, Math.Max(8, texW / 8));

                        topStrip = CreateStagingStrip(device!, texW, stripH, desc.Format);
                        bottomStrip = CreateStagingStrip(device!, texW, stripH, desc.Format);
                        leftStrip = CreateStagingStrip(device!, stripW, texH, desc.Format);
                        rightStrip = CreateStagingStrip(device!, stripW, texH, desc.Format);
                    }

                    int sH = (int)topStrip!.Description.Height;
                    int sW = (int)leftStrip!.Description.Width;
                    int insetY = Math.Min(EdgeInset, Math.Max(0, texH - sH));
                    int insetX = Math.Min(EdgeInset, Math.Max(0, texW - sW));

                    // Copy only thin edge strips to CPU-readable staging textures.
                    context!.CopySubresourceRegion(topStrip, 0, 0, 0, 0, frameTex, 0,
                        new Vortice.Mathematics.Box(0, insetY, 0, texW, insetY + sH, 1));
                    context.CopySubresourceRegion(bottomStrip!, 0, 0, 0, 0, frameTex, 0,
                        new Vortice.Mathematics.Box(0, texH - insetY - sH, 0, texW, texH - insetY, 1));
                    context.CopySubresourceRegion(leftStrip, 0, 0, 0, 0, frameTex, 0,
                        new Vortice.Mathematics.Box(insetX, 0, 0, insetX + sW, texH, 1));
                    context.CopySubresourceRegion(rightStrip!, 0, 0, 0, 0, frameTex, 0,
                        new Vortice.Mathematics.Box(texW - insetX - sW, 0, 0, texW - insetX, texH, 1));

                    bool isRgba = desc.Format == Format.R8G8B8A8_UNorm || desc.Format == Format.R8G8B8A8_UNorm_SRgb;

                    SampleHorizontalStrip(context, topStrip, texW, sH, isRgba, sampled.AsSpan(0, EdgeSegments));
                    SampleHorizontalStrip(context, bottomStrip!, texW, sH, isRgba, sampled.AsSpan(EdgeSegments, EdgeSegments));
                    SampleVerticalStrip(context, leftStrip, sW, texH, isRgba, sampled.AsSpan(EdgeSegments * 2, EdgeSegments));
                    SampleVerticalStrip(context, rightStrip!, sW, texH, isRgba, sampled.AsSpan(EdgeSegments * 3, EdgeSegments));

                    lock (_colorLock)
                    {
                        sampled.AsSpan().CopyTo(_targetColors);
                    }
                }
                finally
                {
                    try { duplication.ReleaseFrame(); } catch { }
                }
            }
            catch
            {
                ReleaseCaptureResources(ref device, ref context, ref duplication,
                    ref topStrip, ref bottomStrip, ref leftStrip, ref rightStrip);
                Thread.Sleep(600);
                continue;
            }

            SleepRemaining(tickStart);
        }

        ReleaseCaptureResources(ref device, ref context, ref duplication,
            ref topStrip, ref bottomStrip, ref leftStrip, ref rightStrip);
    }

    private static void SleepRemaining(long tickStart)
    {
        double elapsedMs = (Stopwatch.GetTimestamp() - tickStart) * 1000.0 / Stopwatch.Frequency;
        int sleepMs = SampleIntervalMs - (int)elapsedMs;
        if (sleepMs > 2)
            Thread.Sleep(sleepMs);
    }

    private static bool TryInitializeDuplication(
        string deviceName,
        out ID3D11Device? device,
        out ID3D11DeviceContext? context,
        out IDXGIOutputDuplication? duplication)
    {
        device = null;
        context = null;
        duplication = null;

        using var factory = CreateDXGIFactory1<IDXGIFactory1>();

        IDXGIAdapter1? targetAdapter = null;
        IDXGIOutput? targetOutput = null;

        for (uint ai = 0; factory.EnumAdapters1(ai, out var adapter).Success; ai++)
        {
            for (uint oi = 0; adapter.EnumOutputs(oi, out var output).Success; oi++)
            {
                if (string.Equals(output.Description.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
                {
                    targetAdapter = adapter;
                    targetOutput = output;
                    break;
                }
                output.Dispose();
            }

            if (targetOutput is not null)
                break;

            adapter.Dispose();
        }

        if (targetAdapter is null || targetOutput is null)
            return false;

        try
        {
            var featureLevels = new[]
            {
                FeatureLevel.Level_11_1,
                FeatureLevel.Level_11_0,
                FeatureLevel.Level_10_1,
                FeatureLevel.Level_10_0
            };

            var createResult = D3D11CreateDevice(
                targetAdapter,
                DriverType.Unknown,
                DeviceCreationFlags.BgraSupport,
                featureLevels,
                out device,
                out context);

            if (createResult.Failure || device is null)
                return false;

            using var output1 = targetOutput.QueryInterface<IDXGIOutput1>();
            duplication = output1.DuplicateOutput(device);
            return duplication is not null;
        }
        finally
        {
            targetOutput.Dispose();
            targetAdapter.Dispose();
        }
    }

    private static ID3D11Texture2D CreateStagingStrip(ID3D11Device device, int width, int height, Format format)
    {
        var stagingDesc = new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = format,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read
        };
        return device.CreateTexture2D(stagingDesc);
    }

    private static unsafe void SampleHorizontalStrip(
        ID3D11DeviceContext context,
        ID3D11Texture2D strip,
        int width,
        int height,
        bool isRgba,
        Span<Vector4> output)
    {
        var mapped = context.Map(strip, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            byte* basePtr = (byte*)mapped.DataPointer;
            int rowPitch = (int)mapped.RowPitch;
            float segWidth = width / (float)EdgeSegments;
            int yStep = Math.Max(2, height / 6);

            for (int seg = 0; seg < EdgeSegments; seg++)
            {
                int x0 = (int)(seg * segWidth);
                int x1 = Math.Min(width, (int)((seg + 1) * segWidth));
                int xStep = Math.Max(4, (x1 - x0) / 10);

                float r = 0, g = 0, b = 0;
                int count = 0;

                for (int y = 0; y < height; y += yStep)
                {
                    byte* row = basePtr + y * rowPitch;
                    for (int x = x0; x < x1; x += xStep)
                    {
                        int p = x * 4;
                        if (isRgba)
                        {
                            r += row[p];
                            g += row[p + 1];
                            b += row[p + 2];
                        }
                        else
                        {
                            b += row[p];
                            g += row[p + 1];
                            r += row[p + 2];
                        }
                        count++;
                    }
                }

                output[seg] = count > 0
                    ? EnhanceVibrance(r / (count * 255f), g / (count * 255f), b / (count * 255f))
                    : new Vector4(0.05f, 0.05f, 0.08f, 1f);
            }
        }
        finally
        {
            context.Unmap(strip, 0);
        }
    }

    private static unsafe void SampleVerticalStrip(
        ID3D11DeviceContext context,
        ID3D11Texture2D strip,
        int width,
        int height,
        bool isRgba,
        Span<Vector4> output)
    {
        var mapped = context.Map(strip, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            byte* basePtr = (byte*)mapped.DataPointer;
            int rowPitch = (int)mapped.RowPitch;
            float segHeight = height / (float)EdgeSegments;
            int xStep = Math.Max(2, width / 6);

            for (int seg = 0; seg < EdgeSegments; seg++)
            {
                int y0 = (int)(seg * segHeight);
                int y1 = Math.Min(height, (int)((seg + 1) * segHeight));
                int yStep = Math.Max(4, (y1 - y0) / 10);

                float r = 0, g = 0, b = 0;
                int count = 0;

                for (int y = y0; y < y1; y += yStep)
                {
                    byte* row = basePtr + y * rowPitch;
                    for (int x = 0; x < width; x += xStep)
                    {
                        int p = x * 4;
                        if (isRgba)
                        {
                            r += row[p];
                            g += row[p + 1];
                            b += row[p + 2];
                        }
                        else
                        {
                            b += row[p];
                            g += row[p + 1];
                            r += row[p + 2];
                        }
                        count++;
                    }
                }

                output[seg] = count > 0
                    ? EnhanceVibrance(r / (count * 255f), g / (count * 255f), b / (count * 255f))
                    : new Vector4(0.05f, 0.05f, 0.08f, 1f);
            }
        }
        finally
        {
            context.Unmap(strip, 0);
        }
    }

    /// <summary>
    /// Mildly boosts saturation so ambient edge lighting looks lush instead of muddy gray.
    /// </summary>
    private static Vector4 EnhanceVibrance(float r, float g, float b)
    {
        float max = MathF.Max(r, MathF.Max(g, b));
        float min = MathF.Min(r, MathF.Min(g, b));
        float luma = 0.2126f * r + 0.7152f * g + 0.0722f * b;

        const float boost = 1.42f;
        r = luma + (r - luma) * boost;
        g = luma + (g - luma) * boost;
        b = luma + (b - luma) * boost;

        // Slight floor lift on dark-but-colorful scenes.
        float sat = max > 0.001f ? (max - min) / max : 0f;
        float lift = sat * 0.08f;
        r = Math.Clamp(r + lift, 0f, 1f);
        g = Math.Clamp(g + lift, 0f, 1f);
        b = Math.Clamp(b + lift, 0f, 1f);

        return new Vector4(r, g, b, 1f);
    }

    private static void ReleaseCaptureResources(
        ref ID3D11Device? device,
        ref ID3D11DeviceContext? context,
        ref IDXGIOutputDuplication? duplication,
        ref ID3D11Texture2D? topStrip,
        ref ID3D11Texture2D? bottomStrip,
        ref ID3D11Texture2D? leftStrip,
        ref ID3D11Texture2D? rightStrip)
    {
        topStrip?.Dispose(); topStrip = null;
        bottomStrip?.Dispose(); bottomStrip = null;
        leftStrip?.Dispose(); leftStrip = null;
        rightStrip?.Dispose(); rightStrip = null;
        duplication?.Dispose(); duplication = null;
        context?.Dispose(); context = null;
        device?.Dispose(); device = null;
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _worker?.Wait(500); } catch { }
        _cts.Dispose();
    }
}
