// AuraEdge - Hardware-Accelerated Ambient Edge Glow Shader (HLSL SM 5.0)
// Renders a premultiplied-alpha SDF glow radiating inward from all 4 screen edges.

cbuffer FrameConstants : register(b0)
{
    float2 Resolution;
    float Time;
    float Brightness;

    float Thickness;
    float CornerRadius;
    int ColorMode;      // 0=Ambilight, 1=Solid, 2=Gradient, 3=Spectrum
    int ReactiveMode;   // 0=Pulse, 1=SpectrumWave, 2=AmbientBreathing

    float4 Audio;       // x=bass, y=mid, z=high, w=beatPulse
    float4 AudioState;  // x=energy, y=audioActiveBlend, z=idleGlow, w=glowStyle
    float4 AnimParams;  // x=orbitPhase, y=beatWavePos, z=beatBurst, w=spectrumPhase
    float4 Flags;       // x=edgeSpectrumBars, y=audioSync, z=roundedCorners, w=unused

    float4 PrimaryColor;
    float4 SecondaryColor;
    float4 TertiaryColor;

    float4 Spectrum[8]; // 32 FFT bands packed as 8 x float4

    float4 EdgeTop[16];
    float4 EdgeBottom[16];
    float4 EdgeLeft[16];
    float4 EdgeRight[16];
};

struct VSOutput
{
    float4 Position : SV_POSITION;
    float2 UV       : TEXCOORD0;
};

VSOutput VSMain(uint vertexId : SV_VertexID)
{
    // Full-screen triangle (clockwise winding in D3D11 NDC space, origin top-left)
    VSOutput o;
    float2 uv = float2((vertexId << 1) & 2, vertexId & 2);
    o.UV = uv;
    o.Position = float4(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, 0.0, 1.0);
    return o;
}

float GetSpectrumBand(float t)
{
    float pos = saturate(t) * 31.0;
    int i0 = (int)floor(pos);
    int i1 = min(i0 + 1, 31);
    float f = pos - floor(pos);

    float v0 = Spectrum[i0 / 4][i0 % 4];
    float v1 = Spectrum[i1 / 4][i1 % 4];
    return lerp(v0, v1, f);
}

// Seamless cyclic 3-stop conic gradient (Primary -> Secondary -> Tertiary -> Primary).
float3 SampleOrbitGradient(float t)
{
    float p = frac(t) * 3.0;
    if (p < 1.0)
        return lerp(PrimaryColor.rgb, SecondaryColor.rgb, smoothstep(0.0, 1.0, p));
    if (p < 2.0)
        return lerp(SecondaryColor.rgb, TertiaryColor.rgb, smoothstep(0.0, 1.0, p - 1.0));
    return lerp(TertiaryColor.rgb, PrimaryColor.rgb, smoothstep(0.0, 1.0, p - 2.0));
}

// Renders a sleek transparent center circular visualizer ring with 64 radiating FFT spectrum bars.
// Returns (alphaMask, tipHighlight) in float2.
float2 ComputeCenterVisualizerRing(float2 px, float2 size, float activeBlend, float bass, float beat, float mid, float time, out float ringAngle)
{
    float2 centered = px - size * 0.5;
    float rPx = length(centered);
    float baseR = min(size.x, size.y) * 0.245;
    float pulseR = baseR * (1.0 + activeBlend * (bass * 0.055 + beat * 0.045));
    float maxBarLen = min(size.x, size.y) * 0.145;

    ringAngle = frac(atan2(centered.y, centered.x) / 6.28318530 + 1.0);

    // Fast radial early-out (keeps inside center crystal clear & skips outer background).
    if (rPx < pulseR - 42.0 || rPx > pulseR + maxBarLen + 36.0)
        return float2(0.0, 0.0);

    // Crisp luminous base circular ring with gentle inward/outward neon halo.
    float ringDist = abs(rPx - pulseR);
    float ringCore = exp(-pow(ringDist / (2.2 + beat * 1.4 * activeBlend), 2.1));
    float ringGlow = exp(-ringDist / (14.0 + bass * 16.0 * activeBlend)) * (0.48 + beat * 0.35 * activeBlend);

    // 64 symmetrical radiating rounded spectrum bars extending outward from pulseR.
    const float barCount = 64.0;
    float cellF = ringAngle * barCount;
    float cellIdx = floor(cellF);
    float cellLocal = frac(cellF) - 0.5; // -0.5..0.5

    // Symmetrical left/right mirror mapping around the circle.
    float symAngle = abs(frac(ringAngle + 0.25) - 0.5) * 2.0; // 0 top .. 1 bottom
    float bandVal = GetSpectrumBand(symAngle * 0.94);

    float idleWave = 0.08 + 0.05 * (0.5 + 0.5 * sin(cellIdx * 0.55 + time * 2.0));
    float barLevel = lerp(idleWave, saturate(bandVal * (1.05 + bass * 0.35 + beat * 0.25)), activeBlend);
    float barLen = max(4.0, barLevel * maxBarLen);

    // Convert angular slot offset to pixel distance at current radius.
    float arcCellPx = (6.28318530 * pulseR) / barCount;
    float halfBarW = max(1.6, arcCellPx * 0.22);
    float dx = abs(cellLocal * arcCellPx);

    float radialStart = pulseR + 5.0;
    float radialEnd = radialStart + barLen;
    float dy = 0.0;
    if (rPx < radialStart) dy = radialStart - rPx;
    else if (rPx > radialEnd) dy = rPx - radialEnd;

    float barDist = length(float2(max(dx - halfBarW, 0.0), dy));
    float barCore = exp(-pow(barDist / 1.45, 2.2));
    float barGlow = exp(-barDist / (6.0 + barLevel * 7.5)) * (0.34 + barLevel * 0.42);
    float tipGlow = exp(-pow(abs(rPx - radialEnd) / 3.5, 2.0)) * step(dx, halfBarW + 1.5) * (barLevel * activeBlend * 0.55);

    float combined = saturate(ringCore * (0.78 + activeBlend * (mid * 0.2 + beat * 0.35)) + ringGlow + barCore * (0.58 + barLevel * 0.55) + barGlow + tipGlow);
    float hotTip = saturate(ringCore * 0.35 + tipGlow);
    return float2(combined, hotTip);
}

// Renders sleek rounded glowing equalizer bars rising inward from the top neon border.
float ComputeTopSpectrumBars(float2 px, float2 uv, float2 size, float maxBarH, float activeBlend, float bass, float beat, float time)
{
    // Leave subtle rounded corner margins so bars stay nicely framed along the top edge.
    float marginFrac = 0.035;
    if (uv.x < marginFrac || uv.x > (1.0 - marginFrac))
        return 0.0;

    float barMaxZone = maxBarH + 26.0;
    if (px.y > barMaxZone)
        return 0.0;

    const float barCount = 64.0;
    float spanX = (uv.x - marginFrac) / (1.0 - 2.0 * marginFrac);
    float cellF = spanX * barCount;
    float cellIdx = floor(cellF);
    float cellLocal = frac(cellF) - 0.5; // -0.5..0.5

    // Symmetrical mirrored frequency mapping: bass strongest near center, mids/highs fan to sides.
    float mirrorT = abs((cellIdx + 0.5) / barCount - 0.5) * 2.0; // 0 center .. 1 edges
    float bandVal = GetSpectrumBand(mirrorT * 0.94);

    // Subtle organic wave idle shimmer when audio is silent so bars feel alive.
    float idleTick = 0.06 + 0.04 * (0.5 + 0.5 * sin(cellIdx * 0.65 + time * 1.9));
    float barLevel = lerp(idleTick, saturate(bandVal * (0.95 + bass * 0.35 + beat * 0.30)), activeBlend);
    float barH = max(3.5, barLevel * maxBarH);

    // Crisp pill geometry (42% bar width, 58% clean dark gap).
    float cellPxW = (size.x * (1.0 - 2.0 * marginFrac)) / barCount;
    float halfBarW = max(1.4, cellPxW * 0.22);
    float dx = abs(cellLocal * cellPxW);

    // Distance from rounded bar segment stretching from y=0 down to y=barH.
    float dy = max(px.y - barH, 0.0);
    float barEdgeDist = length(float2(max(dx - halfBarW, 0.0), dy));

    float barCore = exp(-pow(barEdgeDist / 1.4, 2.2));
    float barGlow = exp(-barEdgeDist / (6.5 + barLevel * 7.0)) * (0.38 + barLevel * 0.45);
    float tipSpark = exp(-pow(abs(px.y - barH) / 3.2, 2.0)) * step(dx, halfBarW + 1.5) * (0.45 * activeBlend * bandVal);

    return saturate(barCore * (0.65 + barLevel * 0.55) + barGlow + tipSpark);
}

float3 SampleEdgeArrayTop(float u)
{
    float pos = saturate(u) * 15.0;
    int i0 = (int)floor(pos);
    int i1 = min(i0 + 1, 15);
    return lerp(EdgeTop[i0].rgb, EdgeTop[i1].rgb, pos - i0);
}

float3 SampleEdgeArrayBottom(float u)
{
    float pos = saturate(u) * 15.0;
    int i0 = (int)floor(pos);
    int i1 = min(i0 + 1, 15);
    return lerp(EdgeBottom[i0].rgb, EdgeBottom[i1].rgb, pos - i0);
}

float3 SampleEdgeArrayLeft(float v)
{
    float pos = saturate(v) * 15.0;
    int i0 = (int)floor(pos);
    int i1 = min(i0 + 1, 15);
    return lerp(EdgeLeft[i0].rgb, EdgeLeft[i1].rgb, pos - i0);
}

float3 SampleEdgeArrayRight(float v)
{
    float pos = saturate(v) * 15.0;
    int i0 = (int)floor(pos);
    int i1 = min(i0 + 1, 15);
    return lerp(EdgeRight[i0].rgb, EdgeRight[i1].rgb, pos - i0);
}

float3 SampleAmbilightColor(float2 uv, float2 px)
{
    float dTop = px.y;
    float dBottom = Resolution.y - px.y;
    float dLeft = px.x;
    float dRight = Resolution.x - px.x;

    // Smooth inverse-distance weighting so corners melt seamlessly together.
    float wTop = 1.0 / pow(max(dTop, 8.0), 1.85);
    float wBottom = 1.0 / pow(max(dBottom, 8.0), 1.85);
    float wLeft = 1.0 / pow(max(dLeft, 8.0), 1.85);
    float wRight = 1.0 / pow(max(dRight, 8.0), 1.85);

    float wSum = wTop + wBottom + wLeft + wRight;
    float3 col =
        SampleEdgeArrayTop(uv.x) * wTop +
        SampleEdgeArrayBottom(uv.x) * wBottom +
        SampleEdgeArrayLeft(uv.y) * wLeft +
        SampleEdgeArrayRight(uv.y) * wRight;

    return col / wSum;
}

float3 HsvToRgb(float h, float s, float v)
{
    float4 K = float4(1.0, 2.0 / 3.0, 1.0 / 3.0, 3.0);
    float3 p = abs(frac(h.xxx + K.xyz) * 6.0 - K.www);
    return v * lerp(K.xxx, saturate(p - K.xxx), s);
}

// Normalized position around screen perimeter [0..1) starting top-left clockwise.
float GetPerimeterParam(float2 uv)
{
    float2 centered = uv - 0.5;
    float angle = atan2(centered.y, centered.x); // -pi..pi
    return frac((angle + 3.14159265) / 6.28318530);
}

// Shortest wrapped distance along closed perimeter [0..0.5].
float WrapDist(float a, float b)
{
    return abs(frac(a - b + 0.5) - 0.5);
}

// Smooth arc-length coordinate [0..1) walking clockwise around the screen rectangle.
// Uses soft corner blending across 45-degree diagonals so there is zero visible corner seam.
float GetArcLengthPerim(float2 px, float2 size)
{
    float w = max(size.x, 1.0);
    float h = max(size.y, 1.0);
    float total = 2.0 * (w + h);

    float dTop = max(px.y, 0.0);
    float dRight = max(w - px.x, 0.0);
    float dBottom = max(h - px.y, 0.0);
    float dLeft = max(px.x, 0.0);

    float aTop = clamp(px.x, 0.0, w) / total;
    float aRight = (w + clamp(px.y, 0.0, h)) / total;
    float aBottom = (w + h + clamp(w - px.x, 0.0, w)) / total;
    float aLeft = (2.0 * w + h + clamp(h - px.y, 0.0, h)) / total;

    // Circular vector blending avoids wraparound discontinuity at 0.0 / 1.0 and across corners.
    const float TWO_PI = 6.28318530;
    float wTop = 1.0 / pow(dTop + 14.0, 2.6);
    float wRight = 1.0 / pow(dRight + 14.0, 2.6);
    float wBottom = 1.0 / pow(dBottom + 14.0, 2.6);
    float wLeft = 1.0 / pow(dLeft + 14.0, 2.6);

    float2 dir =
        float2(cos(aTop * TWO_PI), sin(aTop * TWO_PI)) * wTop +
        float2(cos(aRight * TWO_PI), sin(aRight * TWO_PI)) * wRight +
        float2(cos(aBottom * TWO_PI), sin(aBottom * TWO_PI)) * wBottom +
        float2(cos(aLeft * TWO_PI), sin(aLeft * TWO_PI)) * wLeft;

    return frac(atan2(dir.y, dir.x) / TWO_PI + 1.0);
}

// Velvety Gaussian-ribbon comet trail along closed arc-length perimeter [0..1).
float SmoothRibbon(float arcPerim, float head, float tailLen)
{
    float behind = frac(head - arcPerim); // 0 at crest, grows clockwise behind
    float ahead = frac(arcPerim - head);  // 0 at crest, grows ahead
    // Ultra-soft leading bow + long silky fading ribbon tail (zero hard edges)
    float bow = exp(-pow(ahead / 0.075, 1.8));
    float tail = exp(-pow(behind / max(tailLen, 0.08), 1.35));
    return behind < ahead ? tail : bow;
}

// Symmetric distance [0..1] from center of whichever edge is closest to uv.
float EdgeCenterSym(float2 uv, float2 px)
{
    float dH = min(px.y, Resolution.y - px.y);
    float dV = min(px.x, Resolution.x - px.x);
    if (dH <= dV)
        return abs(uv.x - 0.5) * 2.0; // 0 at top/bottom center, 1 at corners
    return abs(uv.y - 0.5) * 2.0;     // 0 at left/right center, 1 at corners
}

// Distance inward from the rounded viewport rectangle.
float InwardRoundedBoxDist(float2 px, float2 size, float radius)
{
    float r = min(radius, min(size.x, size.y) * 0.25);
    float2 halfSize = size * 0.5;
    float2 q = abs(px - halfSize) - (halfSize - r);
    // For points inside the box, signed distance to outer edge is positive inward:
    float outside = length(max(q, 0.0));
    float inside = min(max(q.x, q.y), 0.0);
    float sdf = outside + inside - r;
    return -sdf; // >0 inside the screen, ~0 at border edge
}

// Cheap hash dither to eliminate 8-bit gradient banding.
float InterleavedGradientNoise(float2 pos)
{
    return frac(52.9829189 * frac(dot(pos, float2(0.06711056, 0.00583715))));
}

float4 PSMain(VSOutput input) : SV_TARGET
{
    float2 px = input.Position.xy;
    float2 uv = input.UV;

    float bass = Audio.x;
    float mid = Audio.y;
    float high = Audio.z;
    float beat = Audio.w;
    float activeBlend = AudioState.y;
    float idleGlow = AudioState.z;
    float glowStyle = AudioState.w; // 0 = Edge Halo, 1 = Soft Wash, 2 = Video Glow (exact OLED bezel tube)
    float orbitPhase = AnimParams.x;
    float beatWavePos = AnimParams.y;
    float beatBurst = AnimParams.z;
    float spectrumPhase = AnimParams.w;

    float breathe = 0.5 + 0.5 * sin(Time * 1.45);
    float perim = GetPerimeterParam(uv);

    // Compute dynamic inward spread and intensity based on reactive mode & audio energy.
    float spread = Thickness;
    float intensity = 1.0;
    float rimIntensity = 0.85;
    float orbitHeadBoost = 0.0;

    if (ReactiveMode == 0) // Pulse (beat-reactive halo + bright crisp rim)
    {
        float idleScale = lerp(0.75 + 0.12 * breathe, 1.0, activeBlend);
        float audioPump = bass * 1.25 + beat * 0.95;
        spread = Thickness * idleScale * (0.68 + audioPump * 0.95);
        intensity = saturate(idleGlow * (0.82 + 0.18 * breathe) + activeBlend * (0.22 + bass * 0.85 + mid * 0.35 + beat * 0.70));
        rimIntensity = saturate(lerp(0.62 + 0.15 * breathe, 0.70, activeBlend) + activeBlend * (bass * 0.45 + mid * 0.25 + beat * 0.55));
    }
    else if (ReactiveMode == 1) // Spectrum Wave
    {
        float waveCoord = frac(perim * 2.0 + spectrumPhase * 0.14);
        float mirrorCoord = waveCoord < 0.5 ? waveCoord * 2.0 : (1.0 - waveCoord) * 2.0;
        float band = GetSpectrumBand(mirrorCoord);
        float shimmer = 0.5 + 0.5 * sin(perim * 18.0 - spectrumPhase * 3.2);
        float idleScale = lerp(0.72 + 0.14 * breathe, 1.0, activeBlend);
        spread = Thickness * idleScale * (0.60 + band * 1.35 + bass * 0.45);
        intensity = saturate(idleGlow * (0.72 + 0.22 * shimmer) + activeBlend * (0.18 + band * 1.05 + shimmer * high * 0.40 + beat * 0.40));
        rimIntensity = saturate(0.62 + activeBlend * (band * 0.60 + beat * 0.40));
    }
    else if (ReactiveMode == 2) // Ambient Breathing
    {
        float gentle = 0.55 + 0.45 * sin(Time * 1.1 + perim * 6.2831853 * 0.5);
        float subtleAudio = activeBlend * (bass * 0.55 + mid * 0.25 + beat * 0.35);
        spread = Thickness * (0.72 + 0.28 * gentle + subtleAudio * 0.70);
        intensity = saturate(lerp(0.42, 0.88, idleGlow) * (0.72 + 0.28 * gentle) + subtleAudio * 0.65);
        rimIntensity = saturate(0.68 + 0.18 * gentle + subtleAudio * 0.40);
    }
    else if (ReactiveMode == 3) // Orbit (steady constant-speed arc-length loop; audio drives glow & pulse only)
    {
        float arcP = GetArcLengthPerim(px, Resolution);

        // Constant velvety ribbon shape gliding smoothly at steady speed
        const float tailLen = 0.22;
        float ribbonA = SmoothRibbon(arcP, orbitPhase, tailLen);
        float ribbonB = SmoothRibbon(arcP, frac(orbitPhase + 0.5), tailLen * 0.92);
        float liquid = 0.5 + 0.5 * cos((arcP - orbitPhase) * 12.56637);
        float trail = saturate(max(ribbonA, ribbonB) * 0.85 + liquid * 0.26);
        orbitHeadBoost = saturate(pow(max(ribbonA, ribbonB), 2.2) * (0.55 + activeBlend * (bass * 0.35 + beat * 0.35)));

        // Audio controls only brightness, rim flare, and inward halo swell
        float baseRing = lerp(0.32, 0.56, idleGlow);
        float soundPulse = activeBlend * (bass * 0.95 + mid * 0.25 + beat * 0.90);
        spread = Thickness * (0.58 + trail * 0.72 + soundPulse * 0.70);
        intensity = saturate(baseRing + trail * (0.48 + activeBlend * (0.38 + bass * 0.28 + beat * 0.45)));
        rimIntensity = saturate(baseRing * 0.92 + trail * (0.68 + activeBlend * (0.30 + beat * 0.55)));
    }
    else if (ReactiveMode == 4) // Equalizer (center-outward symmetrical 4-edge bars)
    {
        float sym = EdgeCenterSym(uv, px); // 0 at center, 1 at corners
        float band = GetSpectrumBand(sym * 0.92);
        float waveFill = smoothstep(0.0, 0.16, band - sym * 0.55 + 0.24);
        float idleLine = idleGlow * (0.48 + 0.12 * breathe);
        float barEnergy = activeBlend * (band * 1.15 + waveFill * 0.45 + beat * 0.35);
        spread = Thickness * (0.48 + barEnergy * 1.15 + (1.0 - sym) * bass * 0.55 * activeBlend);
        intensity = saturate(idleLine + barEnergy);
        rimIntensity = saturate(0.45 + idleLine * 0.55 + barEnergy * 0.85);
    }
    else // Beat Ripple (sweeping shockwave launching from top/bottom centers on every kick)
    {
        float sym = EdgeCenterSym(uv, px); // 0 at center, 1 at corners
        float distFromWave = abs(sym - beatWavePos);
        float ring = exp(-pow(distFromWave / 0.14, 2.0)) * beatBurst;
        float idleScale = lerp(0.68 + 0.10 * breathe, 0.82, activeBlend);
        float baseGlow = idleGlow * (0.68 + 0.18 * breathe);
        spread = Thickness * (idleScale * 0.72 + ring * 1.45 + bass * 0.45 * activeBlend);
        intensity = saturate(baseGlow + ring * 1.05 + activeBlend * (bass * 0.42 + high * 0.18));
        rimIntensity = saturate(0.55 + baseGlow * 0.35 + ring * 0.90 + beat * 0.35 * activeBlend);
        orbitHeadBoost = ring;
    }

    float maxSpread = glowStyle > 1.5
        ? max(spread * 2.8, 48.0)
        : (glowStyle < 0.5 ? max(spread * 2.6, 36.0) : max(spread * 1.2, 24.0));
    float dist = InwardRoundedBoxDist(px, Resolution, CornerRadius);

    float edgeBarsEnabled = Flags.x;
    float effectStyle = Flags.w; // 0 = Solid Glow, 1 = Circular Orbit, 2 = Circular Ring
    bool isOrbitEffect = effectStyle >= 0.5;
    bool isCenterRing = effectStyle > 1.5;

    float barMaxHeight = clamp(Thickness * 1.35 + 14.0, 28.0, 92.0);
    bool inTopBarZone = (edgeBarsEnabled > 0.5) && (px.y <= barMaxHeight + 28.0);

    // Check center ring bounds early so interior pixels outside the ring still early-out.
    float ringMask = 0.0;
    float ringHotTip = 0.0;
    float ringAngle = 0.0;
    if (isCenterRing)
    {
        float2 ringResult = ComputeCenterVisualizerRing(px, Resolution, activeBlend, bass, beat, mid, Time, ringAngle);
        ringMask = ringResult.x;
        ringHotTip = ringResult.y;
    }

    // Fast early-out for interior pixels (massive GPU savings on 1440p/4K).
    if (dist > maxSpread && !inTopBarZone && ringMask <= 0.001)
    {
        return float4(0.0, 0.0, 0.0, 0.0);
    }

    float clampedDist = max(dist, 0.0);

    float shape = 0.0;
    float coreMask = 0.0;
    float barMask = 0.0;
    bool isVideoGlow = glowStyle > 1.5;

    if (inTopBarZone)
    {
        barMask = ComputeTopSpectrumBars(px, uv, Resolution, barMaxHeight, activeBlend, bass, beat, Time);
    }

    if (isVideoGlow) // Exact Video Lighting: razor-thin HDR fiber-optic bezel tube + tight saturated inner bloom
    {
        // Soft corner radiance matching the rounded display corners in all 3 reference videos
        float2 edgeProx = 1.0 - saturate(min(px, Resolution - px) / (min(Resolution.x, Resolution.y) * 0.26));
        float cornerGlow = pow(edgeProx.x * edgeProx.y, 1.15) * (0.26 + beat * 0.44 * activeBlend);

        // Ultra-crisp OLED bezel light tube hugging pixels 0..~3px with soft anti-aliased edge
        float tubeWidth = clamp(2.0 + bass * 1.4 * activeBlend + beat * 1.8 * activeBlend, 1.8, 5.0);
        float corePrimary = exp(-pow(clampedDist / tubeWidth, 2.1));
        float coreSheen = exp(-pow(clampedDist / (tubeWidth * 1.9), 1.45)) * 0.32;
        coreMask = saturate(corePrimary + coreSheen);

        // Pure, rich, deeply saturated inner halo painted smoothly inward
        float innerFalloff = max(spread * 0.36, 7.5);
        float innerHalo = exp(-clampedDist / innerFalloff) * (0.68 + cornerGlow * 0.30);

        // Whisper-soft outer screen bleed that breathes on kicks while keeping the center crystal clear
        float outerFalloff = max(spread * 0.92, 18.0);
        float outerBleed = exp(-clampedDist / outerFalloff) * (0.12 + beat * 0.26 * activeBlend + cornerGlow * 0.14);

        // Continuous thin luminous rim stays clean at idle; swells smoothly along beats/wave
        float rimFloor = saturate(max(rimIntensity, 0.50 + idleGlow * 0.24));
        shape = saturate(corePrimary * rimFloor + coreSheen * intensity + (innerHalo + outerBleed) * intensity);
    }
    else if (glowStyle < 0.5) // Edge Halo: crisp glowing bezel line + silky inward beat halo
    {
        // Subtle traveling light pulse around the perimeter synced to music mids/highs
        float travelA = 0.5 + 0.5 * sin(perim * 12.56637 - Time * (2.2 + high * 3.8));
        float travelB = 0.5 + 0.5 * sin(perim * 18.84956 + Time * (1.5 + mid * 2.8));
        float waveMod = lerp(1.0, 0.72 + 0.34 * travelA + 0.18 * travelB, saturate(activeBlend * 0.85));

        // Gentle corner accent radiance like reference video
        float2 edgeProx = 1.0 - saturate(min(px, Resolution - px) / (min(Resolution.x, Resolution.y) * 0.22));
        float cornerGlow = edgeProx.x * edgeProx.y * (0.28 + beat * 0.55 * activeBlend);

        // Tight luminous bezel core (~2.6-7.8px crisp white-hot rim right along all 4 edges)
        float coreWidth = clamp(2.6 + bass * 2.6 * activeBlend + beat * 3.0 * activeBlend, 2.4, 8.0);
        coreMask = exp(-pow(clampedDist / coreWidth, 1.65));

        // Feathered inner halo blooming softly inward on beats
        float haloFalloff = max(spread * (0.48 + 0.16 * waveMod), 8.0);
        float halo = exp(-clampedDist / haloFalloff) * (0.58 + cornerGlow * 0.45);

        // Secondary wide ultra-soft atmospheric aura on strong beats
        float wideAura = exp(-clampedDist / max(spread * 1.15, 20.0)) * (0.12 + beat * 0.28 * activeBlend + cornerGlow * 0.16);

        shape = saturate(coreMask * rimIntensity * waveMod + (halo + wideAura) * intensity * waveMod);
    }
    else // Soft Wash: wide atmospheric ambient backlight
    {
        float norm = saturate(1.0 - clampedDist / max(spread, 1.0));
        float softWash = pow(norm, 2.35);
        float innerRim = exp(-clampedDist / max(Thickness * 0.16, 4.5));
        coreMask = innerRim * 0.35;
        float ripple = 1.0 + sin(perim * 25.1327 + Time * (1.8 + mid * 2.2)) * (0.04 + high * 0.10) * activeBlend;
        shape = saturate((softWash * 0.78 + innerRim * 0.48) * ripple * intensity);
    }

    // Determine edge color according to selected Color Mode & Effect Style.
    float3 color = PrimaryColor.rgb;
    float arcPerim = GetArcLengthPerim(px, Resolution);
    if (isOrbitEffect && ColorMode != 0 && ColorMode != 3)
    {
        // Seamless continuous 3-stop orbiting conic gradient around the entire screen perimeter.
        color = SampleOrbitGradient(arcPerim - orbitPhase);
        color = saturate(color * (1.0 + beat * 0.22 * activeBlend));
    }
    else if (ColorMode == 0) // Ambilight (DXGI screen edge sampling)
    {
        color = SampleAmbilightColor(uv, px);
        // Subtle warmth/luma boost on high frequencies and beats.
        color = saturate(color * (1.0 + beat * 0.24 + high * 0.12));
        color = lerp(color, float3(1.0, 0.98, 0.95), coreMask * 0.28);
    }
    else if (ColorMode == 1) // Solid (default Warm White studio rim)
    {
        float hot = coreMask * (0.48 + beat * 0.28 * activeBlend);
        color = lerp(PrimaryColor.rgb, float3(1.0, 0.99, 0.96), saturate(hot));
    }
    else if (ColorMode == 2) // Dual Gradient
    {
        float gradT = 0.5 + 0.5 * sin(perim * 6.2831853 + spectrumPhase * 0.65);
        color = lerp(PrimaryColor.rgb, SecondaryColor.rgb, gradT);
        color = lerp(color, float3(1.0, 0.99, 0.97), coreMask * 0.36);
        color = saturate(color * (1.0 + beat * 0.20));
    }
    else // Spectrum
    {
        float hue = frac(perim + spectrumPhase * 0.10);
        color = HsvToRgb(hue, 0.88, 1.0);
        color = lerp(color, float3(1.0, 1.0, 1.0), coreMask * (0.35 + 0.20 * beat));
    }

    // In Spectrum Wave mode, lightly tint hue flow if not in Ambilight mode.
    if (ReactiveMode == 1 && ColorMode != 0 && ColorMode != 3)
    {
        float flow = 0.5 + 0.5 * sin(perim * 12.56637 - spectrumPhase * 2.1);
        color = lerp(color, SecondaryColor.rgb, flow * 0.30 * activeBlend);
    }

    // White-hot HDR core inside the razor tube for Video Glow (pure saturated hue in halo).
    if (isVideoGlow)
    {
        float luma = dot(color, float3(0.2126, 0.7152, 0.0722));
        float3 richColor = saturate(lerp(luma.xxx, color, 1.22));
        float coreHot = coreMask * (0.58 + beat * 0.28 * activeBlend);
        color = lerp(richColor, float3(1.0, 0.99, 0.96), saturate(coreHot));
    }

    // White-hot sparkle on comet heads (Orbit), shockwave crests (Beat Ripple), and equalizer bar tips.
    color = lerp(color, float3(1.0, 0.99, 0.96), saturate(orbitHeadBoost * (isVideoGlow ? 0.34 : 0.48) + barMask * 0.22));

    // Combine border glow + top-edge integrated spectrum bars cleanly.
    float edgeShape = saturate(max(shape, barMask * 0.96) + shape * barMask * 0.22);

    // Sub-pixel crisp rounded bezel clipping.
    float cornerClip = smoothstep(-0.75, 0.65, dist);
    float edgeAlpha = saturate(edgeShape * Brightness * cornerClip);

    // Blend optional Center Circular Visualizer Ring seamlessly with the orbiting 3-stop conic palette.
    float3 ringColor = (ColorMode == 3)
        ? HsvToRgb(frac(ringAngle - orbitPhase), 0.88, 1.0)
        : SampleOrbitGradient(ringAngle - orbitPhase);
    ringColor = lerp(ringColor, float3(1.0, 0.99, 0.96), saturate(ringHotTip * 0.52));
    float ringAlpha = saturate(ringMask * Brightness);

    // Composite border + center ring cleanly (keeps inside center 100% transparent).
    float alpha = saturate(edgeAlpha + ringAlpha * (1.0 - edgeAlpha));
    float3 finalColor = alpha > 0.0001
        ? (color * edgeAlpha + ringColor * ringAlpha * (1.0 - edgeAlpha)) / alpha
        : float3(0.0, 0.0, 0.0);

    // Subtle anti-banding dither.
    float dither = (InterleavedGradientNoise(px) - 0.5) * (1.5 / 255.0);
    alpha = saturate(alpha + dither * alpha);

    // Premultiplied alpha output required by DirectComposition swap chain.
    return float4(finalColor * alpha, alpha);
}
