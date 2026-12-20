// ── The filmic tone curve ─────────────────────────────────────────────────────────────────────
// Spliced in ahead of the Kerr kernel by MetalKerrRenderer.KernelSource (Task 8a fix round 1, Ruling DQ). Kerr.metal
// itself is not edited (Ruling AT). KernelSource only reroutes its tone line: a frame that asks for this curve
// (Uniforms.grade bit 1, from IRenderScene.Tone) gets filmicTone. Every other frame keeps the kernel's own per-channel
// fit (Narkowicz's ACES), bit for bit.
//
// The curve is AgX, Troy Sobotka's display rendering (github.com/sobotka/AgX, 2022; Blender's default view transform
// since 4.0), in Benjamin Wrensch's minimal fit ("Minimal AgX implementation", iolite-engine.com/blog_posts/
// minimal_agx_implementation, 2023: the default look, its 6th-order polynomial sigmoid, mean squared error 3.7e-6).
// It runs in four steps:
//   1. The inset matrix pulls each colour toward the achromatic axis.
//   2. The colour is log2-encoded over [−12.47393, 4.026069] EV: middle grey 0.18 sits 10 stops above the floor, and
//      the range ends 6.5 stops above it.
//   3. The sigmoid maps that to display code values.
//   4. The outset matrix (the inset's inverse) and the 2.2 exponent bring it back to display-linear sRGB, which the
//      kernel's own 1/2.2 then encodes.
// The channels are compressed together toward the axis before the curve. A bright saturated colour therefore rolls
// off and desaturates toward white instead of clipping one channel at a time, which is what flattened Task 8a's
// star-rise sky to (255, 255, 0) under Narkowicz's fit. Middle grey 0.18 shows at 0.2145 display-linear.

/// Wrensch's polynomial fit of AgX's default sigmoid, on the log encoding's 0–1.
static float3 agxSigmoid(float3 x) {
    float3 x2 = x * x, x4 = x2 * x2;
    return 15.5f * x4 * x2 - 40.14f * x4 * x + 31.96f * x4 - 6.868f * x2 * x + .4298f * x2 + .1191f * x - .00232f;
}

/// Linear sRGB, exposed, to display-linear sRGB (the kernel's gamma and clamp follow).
static float3 filmicTone(float3 c) {
    const float lo = -12.47393f, hi = 4.026069f;
    float3 a = float3(dot(c, float3(.842479062253094f, .0784335999999992f, .0792237451477643f)),    // the inset
                      dot(c, float3(.0423282422610123f, .878468636469772f, .0791661274605434f)),
                      dot(c, float3(.0423756549057051f, .0784336f, .879142973793104f)));
    a = (clamp(log2(max(a, 1e-10f)), lo, hi) - lo) / (hi - lo);
    a = agxSigmoid(a);
    a = float3(dot(a, float3(1.19687900512017f, -.0980208811401368f, -.0990297440797205f)),         // the outset
               dot(a, float3(-.0528968517574562f, 1.15190312990417f, -.0989611768448433f)),
               dot(a, float3(-.0529716355144438f, -.0980434501171241f, 1.15107367264116f)));
    return pow(max(a, 0.f), 2.2f);
}

/// The curve on its own, for the tests: n colours in, the curve's display-linear output (before gamma or clamp) out.
kernel void tone_probe(constant int& n [[buffer(0)]], device const float4* in [[buffer(1)]], device float4* out [[buffer(2)]],
    uint i [[thread_position_in_grid]]) {
    if (int(i) >= n) return;
    out[i] = float4(filmicTone(in[i].xyz), 0.f);
}

