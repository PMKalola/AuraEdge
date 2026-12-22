# AuraEdge

Lightweight, modern Windows 10/11 (x64) desktop application that creates a crisp, hardware-accelerated glowing border around your screen edges — synced in real time to system audio playback via **WASAPI Loopback**.

## Features

- **Hardware-Accelerated Click-Through Overlay:**
  - Direct3D 11 + DirectComposition premultiplied-alpha swap chain with custom HLSL SM 5.0 SDF shader.
  - Strictly click-through (`WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_NOREDIRECTIONBITMAP` + `LWA_ALPHA`), hidden from Alt+Tab and taskbar, never steals focus, and excluded from capture (`WDA_EXCLUDEFROMCAPTURE`) to prevent Ambilight feedback loops.
  - VSync-paced 60fps+ rendering with interior early-out for minimal CPU/GPU usage.
- **Effect Styles:**
  - **Solid Glow:** Clean single-color or standard edge glow.
  - **Circular Orbit:** Seamless 3-stop conic gradient (`Primary → Secondary → Tertiary → Primary`) continuously orbiting around all four rounded screen edges, smoothly accelerating and pulsing on bass/beats.
  - **Circular Ring:** Sleek transparent center circular visualizer ring with 64 radiating FFT spectrum bars synced to the orbiting border palette.
- **Glow Styles & Audio Reactions:**
  - **Video Glow** (razor-thin HDR OLED bezel tube + rich saturated inner bloom), **Edge Halo**, and **Soft Wash**.
  - **Pulse**, **Spectrum Wave**, **Breathing**, **Orbit**, **Equalizer**, and **Beat Ripple**.
- **Integrated Top-Edge Spectrum Bars:**
  - Toggleable 64 symmetrical rounded glowing frequency bars rising inward from the top neon border, driven by a Hann-windowed 1024-pt **32-band FFT** with smooth attack/decay physics.
- **Color Modes & Interactive Color Wheel:**
  - **Solid**, **Ambilight** (DXGI Desktop Duplication thin-strip edge sampling), **Gradient**, and **Spectrum**.
  - Compact dark-mode tray popover featuring an **interactive circular HSV color wheel**, **3-stop gradient editor**, live hex badge, and **saved custom palette** (`+ Add to Palette`, right-click swatch to remove).
- **System Tray Controls:**
  - Master On/Off toggle + global hotkey **`Ctrl + Alt + L`**
  - Sliders: **Glow Brightness**, **Border Thickness**, **Spectrum Sensitivity**, **Orbit / Spectrum Speed**
  - Toggles: **Audio Sync**, **Edge Spectrum Bars**, **Rounded Corners Fit**, **Always on Top / Fullscreen**, **Run at Windows Startup**
  - Multi-monitor support (**Primary**, **Secondary**, or **All Displays**)
  - Debounced JSON persistence at `%AppData%\AuraEdge\settings.json`

## Project Structure

```text
AuraEdge/
├── AuraEdge.csproj                 # .NET 10 Windows x64 (WPF + WinForms tray + D3D11/DComp + NAudio)
├── app.manifest                    # Windows 10/11 compatibility manifest
├── App.xaml / App.xaml.cs          # Single-instance tray lifecycle & wiring
├── Native/Win32.cs                 # P/Invoke declarations (user32, dwmapi, winmm)
├── Models/
│   ├── AppSettings.cs              # Settings model, palettes & enums
│   └── MonitorInfoModel.cs         # Display metadata
├── Services/
│   ├── AudioAnalyzerService.cs     # WASAPI Loopback + Hann FFT (32-band) + beat detection
│   ├── ScreenSamplerService.cs     # DXGI Desktop Duplication thin-strip edge sampler
│   ├── MonitorService.cs           # EnumDisplayMonitors & target resolution
│   ├── HotkeyService.cs            # Global Ctrl + Alt + L hotkey
│   ├── SettingsService.cs          # Debounced JSON persistence
│   └── StartupService.cs           # Windows startup registry toggle
├── Rendering/
│   ├── GlowShader.hlsl             # HLSL SM 5.0 SDF glow, conic orbit, edge bars & center ring
│   ├── OverlayWindow.cs            # Click-through Win32 DirectComposition overlay HWND
│   ├── GlowRenderer.cs             # D3D11 + DirectComposition renderer
│   └── OverlayManager.cs           # Multi-monitor VSync render loop coordinator
└── UI/
    ├── ColorWheelControl.cs        # Cached interactive circular HSV color wheel
    ├── FlyoutWindow.xaml / .cs     # Translucent dark-mode system tray popover
    └── TrayController.cs           # Procedural glowing NotifyIcon + dark context menu
```

## Prerequisites

- Windows 10 (2004+ recommended) or Windows 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/download) *(or change `<TargetFramework>` in `AuraEdge.csproj` to `net8.0-windows` to build with .NET 8)*

## Build & Run Locally

```powershell
dotnet restore AuraEdge.csproj
dotnet build AuraEdge.csproj
dotnet run --project AuraEdge.csproj
```

Look for the glowing ring icon in the **Windows system tray** (click `^` if hidden):
- **Left-click** to open the dark-mode flyout controls.
- **Right-click** for quick Pause/Resume & Exit.
- Press **`Ctrl + Alt + L`** anywhere to toggle the overlay.

## Publish Standalone `.exe`

```powershell
dotnet publish AuraEdge.csproj `
  -c Release `
  -r win-x64 `
  --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -o .\publish
```

Outputs a single self-contained executable at `.\publish\AuraEdge.exe` (no .NET runtime required on the target PC).
