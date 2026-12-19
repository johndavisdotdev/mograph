// The prelude that lets Halogen.metal compile on its own, with its probe kernels, for the C# tests:
//   new MetalCompute("Mograph.Controls.HalogenProbe.metal", "Mograph.Controls.Halogen.metal")
// In the renderer Halogen.metal is spliced into Kerr.metal instead, which declares these structs itself. The two lines
// below must stay exactly Kerr.metal's (HalogenTerrainTests.ProbeStructs_AreKerrs_AndTheTurnIsLkTurn compares them);
// Halogen.metal's static_asserts check the sizes against GpuWorld.
#include <metal_stdlib>
using namespace metal;

struct Octave { int4 cell; float4 frac; };
struct World { float4 phys[5]; float4 kt[54]; float4 anchor; float4 camRel; int4 lake; Octave oct[24]; };
