// The halogen (chlorine) world's shader code, spliced into Kerr.metal at // @@HALOGEN@@ (before Bodies.metal). The structs
// (World, Octave) and the buffers (23: worlds, 24: lakes) are in Kerr.metal; later tasks add the terrain, geometry, lakes
// and air here. For now: the helpers that read a world block.

static_assert(sizeof(World) == 1760, "World must match GpuWorld in HalogenPack.cs");
static_assert(sizeof(Octave) == 32, "Octave must match GpuOctave in HalogenPack.cs");

/// Whether a planet is anchored for the frame (anchor.w is a number): the geometry fills the anchor in; until then
/// anchor.w = NaN. Tested on the bits, since the kernel is built with fast math, which is free to assume no NaNs.
static bool worldAnchored(constant World& w) {
    uint b = as_type<uint>(w.anchor.w);
    return (b & 0x7f800000u) != 0x7f800000u;
}
