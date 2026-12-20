// ── The filmic tone curve ─────────────────────────────────────────────────────────────────────
// Spliced in ahead of the Kerr kernel by MetalKerrRenderer.KernelSource (Task 8a fix round 1, Ruling DQ). Kerr.metal
// itself is not edited (Ruling AT). KernelSource only reroutes its tone line: a frame that asks for this curve
// (Uniforms.grade bit 1, from IRenderScene.Tone) gets filmicTone. Every other frame keeps the kernel's own per-channel
// fit, bit for bit.
//
// The curve is Stephen Hill's fit of the ACES 1.0 reference rendering transform and sRGB output device transform
// (RRT + ODT), as MJP published it in BakingLab (github.com/TheRealMJP/BakingLab, BakingLab/ACES.hlsl, 2016). It runs in
// three steps:
//   1. Linear sRGB goes into ACES AP1, with the RRT's saturation step folded into the matrix.
//   2. A rational fit of the RRT + ODT tone scale curves each AP1 channel.
//   3. The result goes back to linear sRGB.
// The channels are curved in AP1 and then mixed back, so a bright saturated colour's channels all approach the
// shoulder together. Highlights therefore roll off and desaturate toward white, where Narkowicz's per-channel fit
// (Kerr.metal) clips each sRGB channel on its own and flattens the hue. Grey maps through the fit unchanged by the
// matrices: their rows sum to 1.

/// The RRT + ODT tone scale fitted by Hill: v (v + 0.0245786) − 0.000090537 over v (0.983729 v + 0.4329510) + 0.238081.
static float toneFit(float v) { return (v * (v + .0245786f) - .000090537f) / (v * (.983729f * v + .4329510f) + .238081f); }

/// Linear sRGB, exposed, to display-linear sRGB (the kernel's gamma and clamp follow).
static float3 filmicTone(float3 c) {
    float3 a = float3(dot(c, float3(.59719f, .35458f, .04823f)),      // sRGB → AP1, with the RRT's saturation (ACESInputMat)
                      dot(c, float3(.07600f, .90834f, .01566f)),
                      dot(c, float3(.02840f, .13383f, .83777f)));
    a = float3(toneFit(a.x), toneFit(a.y), toneFit(a.z));
    return float3(dot(a, float3(1.60475f, -.53108f, -.07367f)),        // ODT's AP1 → sRGB (ACESOutputMat)
                  dot(a, float3(-.10208f, 1.10813f, -.00605f)),
                  dot(a, float3(-.00327f, -.07276f, 1.07602f)));
}

/// The curve on its own, for the tests: n colours in, the curve's display-linear output (before gamma or clamp) out.
kernel void tone_probe(constant int& n [[buffer(0)]], device const float4* in [[buffer(1)]], device float4* out [[buffer(2)]],
    uint i [[thread_position_in_grid]]) {
    if (int(i) >= n) return;
    out[i] = float4(filmicTone(in[i].xyz), 0.f);
}

