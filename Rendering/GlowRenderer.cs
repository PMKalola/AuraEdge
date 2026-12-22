using System.IO;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;
using Vortice.Mathematics;
using static Vortice.Direct3D11.D3D11;
using static Vortice.DirectComposition.DComp;
using static Vortice.DXGI.DXGI;

namespace AuraEdge.Rendering;

/// <summary>
/// Direct3D 11 + DirectComposition GPU renderer for the ambient edge glow shader.
/// Uses a premultiplied-alpha swap chain bound directly to the overlay HWND visual tree.
/// </summary>
public sealed unsafe class GlowRenderer : IDisposable
{
    [StructLayout(LayoutKind.Sequential, Pack = 16)]
    public struct FrameConstants
    {
        public Vector2 Resolution;
        public float Time;
        public float Brightness;

        public float Thickness;
        public float CornerRadius;
        public int ColorMode;
        public int ReactiveMode;

        public Vector4 Audio;       // x=bass, y=mid, z=high, w=beatPulse
        public Vector4 AudioState;  // x=energy, y=audioActiveBlend, z=idleGlow, w=glowStyle
        public Vector4 AnimParams;  // x=orbitPhase, y=wavePhase, z=beatBurst, w=spectrumPhase
        public Vector4 Flags;       // x=edgeSpectrumBars, y=audioSync, z=roundedCorners, w=unused

        public Vector4 PrimaryColor;
        public Vector4 SecondaryColor;
        public Vector4 TertiaryColor;

        public fixed float Spectrum[32];     // 8 x float4 (32 FFT bands)
        public fixed float EdgeTop[64];      // 16 x float4
        public fixed float EdgeBottom[64];   // 16 x float4
        public fixed float EdgeLeft[64];     // 16 x float4
        public fixed float EdgeRight[64];    // 16 x float4
    }

    private static ReadOnlyMemory<byte> _cachedVsBytecode;
    private static ReadOnlyMemory<byte> _cachedPsBytecode;
    private static readonly object _shaderLock = new();

    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly IDCompositionDevice _dcompDevice;
    private readonly IDCompositionTarget _dcompTarget;
    private readonly IDCompositionVisual _dcompVisual;
    private readonly IDXGISwapChain1 _swapChain;
    private ID3D11RenderTargetView _rtv;
    private readonly ID3D11VertexShader _vertexShader;
    private readonly ID3D11PixelShader _pixelShader;
    private readonly ID3D11Buffer _constantBuffer;
    private readonly ID3D11BlendState _opaqueBlendState;
    private readonly ID3D11RasterizerState _rasterizerState;

    private int _width;
    private int _height;
    private bool _disposed;

    public GlowRenderer(IntPtr hwnd, int width, int height)
    {
        _width = Math.Max(1, width);
        _height = Math.Max(1, height);

        EnsureShadersCompiled();

        var featureLevels = new[]
        {
            FeatureLevel.Level_11_1,
            FeatureLevel.Level_11_0,
            FeatureLevel.Level_10_1,
            FeatureLevel.Level_10_0
        };

        var hr = D3D11CreateDevice(
            null,
            DriverType.Hardware,
            DeviceCreationFlags.BgraSupport,
            featureLevels,
            out _device!,
            out _context!);

        if (hr.Failure)
        {
            // Software WARP fallback if no hardware adapter is available (e.g., headless VM).
            D3D11CreateDevice(
                null,
                DriverType.Warp,
                DeviceCreationFlags.BgraSupport,
                featureLevels,
                out _device!,
                out _context!).CheckError();
        }

        using var dxgiDevice = _device.QueryInterface<IDXGIDevice>();
        using var adapter = dxgiDevice.GetAdapter();
        using var factory = adapter.GetParent<IDXGIFactory2>();

        var swapDesc = new SwapChainDescription1
        {
            Width = (uint)_width,
            Height = (uint)_height,
            Format = Format.B8G8R8A8_UNorm,
            Stereo = false,
            SampleDescription = new SampleDescription(1, 0),
            BufferUsage = Usage.RenderTargetOutput,
            BufferCount = 2,
            Scaling = Scaling.Stretch,
            SwapEffect = SwapEffect.FlipSequential,
            AlphaMode = AlphaMode.Premultiplied,
            Flags = SwapChainFlags.None
        };

        _swapChain = factory.CreateSwapChainForComposition(_device, swapDesc);

        _dcompDevice = DCompositionCreateDevice<IDCompositionDevice>(dxgiDevice);
        _dcompDevice.CreateTargetForHwnd(hwnd, true, out _dcompTarget!).CheckError();
        _dcompDevice.CreateVisual(out _dcompVisual!).CheckError();
        _dcompVisual.SetContent(_swapChain).CheckError();
        _dcompTarget.SetRoot(_dcompVisual).CheckError();
        _dcompDevice.Commit().CheckError();

        _rtv = CreateRenderTargetView();

        _vertexShader = _device.CreateVertexShader(_cachedVsBytecode.Span);
        _pixelShader = _device.CreatePixelShader(_cachedPsBytecode.Span);

        var cbDesc = new BufferDescription
        {
            ByteWidth = (uint)Marshal.SizeOf<FrameConstants>(),
            Usage = ResourceUsage.Dynamic,
            BindFlags = BindFlags.ConstantBuffer,
            CPUAccessFlags = CpuAccessFlags.Write
        };
        _constantBuffer = _device.CreateBuffer(cbDesc);

        // We overwrite the entire transparent swap chain each frame, so disable blending.
        var blendDesc = new BlendDescription
        {
            AlphaToCoverageEnable = false,
            IndependentBlendEnable = false
        };
        blendDesc.RenderTarget[0] = new RenderTargetBlendDescription
        {
            BlendEnable = false,
            RenderTargetWriteMask = ColorWriteEnable.All
        };
        _opaqueBlendState = _device.CreateBlendState(blendDesc);

        var rastDesc = new RasterizerDescription
        {
            FillMode = FillMode.Solid,
            CullMode = CullMode.None,
            DepthClipEnable = true
        };
        _rasterizerState = _device.CreateRasterizerState(rastDesc);
    }

    private static void EnsureShadersCompiled()
    {
        if (!_cachedVsBytecode.IsEmpty && !_cachedPsBytecode.IsEmpty)
            return;

        lock (_shaderLock)
        {
            if (!_cachedVsBytecode.IsEmpty && !_cachedPsBytecode.IsEmpty)
                return;

            var asm = Assembly.GetExecutingAssembly();
            using var stream = asm.GetManifestResourceStream("AuraEdge.Rendering.GlowShader.hlsl")
                ?? throw new InvalidOperationException("Embedded shader resource AuraEdge.Rendering.GlowShader.hlsl was not found.");
            using var reader = new StreamReader(stream);
            string source = reader.ReadToEnd();

            _cachedVsBytecode = Compiler.Compile(source, "VSMain", "GlowShader.hlsl", "vs_5_0");
            _cachedPsBytecode = Compiler.Compile(source, "PSMain", "GlowShader.hlsl", "ps_5_0");
        }
    }

    private ID3D11RenderTargetView CreateRenderTargetView()
    {
        using var backBuffer = _swapChain.GetBuffer<ID3D11Texture2D>(0);
        return _device.CreateRenderTargetView(backBuffer);
    }

    public void Resize(int width, int height)
    {
        if (_disposed) return;
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        if (width == _width && height == _height) return;

        _width = width;
        _height = height;

        _context.ClearState();
        _rtv.Dispose();
        _swapChain.ResizeBuffers(2, (uint)_width, (uint)_height, Format.B8G8R8A8_UNorm, SwapChainFlags.None).CheckError();
        _rtv = CreateRenderTargetView();
    }

    public void Render(ref FrameConstants constants, uint syncInterval = 0)
    {
        if (_disposed) return;

        constants.Resolution = new Vector2(_width, _height);

        var mapped = _context.Map(_constantBuffer, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        try
        {
            Buffer.MemoryCopy(
                System.Runtime.CompilerServices.Unsafe.AsPointer(ref constants),
                mapped.DataPointer.ToPointer(),
                sizeof(FrameConstants),
                sizeof(FrameConstants));
        }
        finally
        {
            _context.Unmap(_constantBuffer, 0);
        }

        _context.OMSetRenderTargets(_rtv);
        _context.OMSetBlendState(_opaqueBlendState);
        _context.RSSetState(_rasterizerState);
        _context.RSSetViewport(new Viewport(0, 0, _width, _height));

        _context.ClearRenderTargetView(_rtv, new Color4(0f, 0f, 0f, 0f));

        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _context.IASetInputLayout(null);

        _context.VSSetShader(_vertexShader);
        _context.PSSetShader(_pixelShader);
        _context.PSSetConstantBuffer(0, _constantBuffer);

        _context.Draw(3, 0);

        _swapChain.Present(syncInterval, PresentFlags.None);
        _dcompDevice.Commit();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _rasterizerState.Dispose();
        _opaqueBlendState.Dispose();
        _constantBuffer.Dispose();
        _pixelShader.Dispose();
        _vertexShader.Dispose();
        _rtv.Dispose();
        _dcompVisual.Dispose();
        _dcompTarget.Dispose();
        _swapChain.Dispose();
        _dcompDevice.Dispose();
        _context.Dispose();
        _device.Dispose();
    }
}
