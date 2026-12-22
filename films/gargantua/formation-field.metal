// RHI-2169: the toroidal magnetic bottle and the exotic matter it confines, drawn as a volume in the formation take.
// The craft hold the matter in the bottle until Params.release; then the field is off and the matter opens into the
// mouth (the wormhole layer's radius keys follow the same times). The centre, axis and radii are the mouth's own.
struct Params {
    float3 center;          // world units (floating origin: the kernel adds it back)
    float3 axis;            // the mouth's spin axis
    float major;            // the bottle's major radius, units
    float minor;            // its tube radius, units
    float release;          // film time the field switches off
    float open;             // film time the mouth is open
    float strength;
};

float4 volume(VolumeIn in, constant Params& p) {
    float3 d = in.x - p.center;
    float z = dot(d, p.axis);
    float3 radial = d - p.axis * z;
    float rho = length(radial);
    float phi = atan2(radial.y, radial.x);
    float2 q = float2(rho - p.major, z);
    float pol = atan2(q.y, q.x);
    float on = 1.f - smoothstep(p.release, p.release + .35f, in.time);
    // poloidal strands on the torus and a brighter outer coil, lit while the bottle is on
    float strand = pow(.5f + .5f * cos(32.f * pol + 8.f * phi), 6.f);
    float tube = exp(-pow((length(q) - p.minor * .55f) / (p.minor * .30f), 2.f)) * strand;
    float coil = exp(-pow((length(q) - p.minor) / (p.minor * .13f), 2.f)) * .5f;
    float field = on * (tube + coil) * p.strength;
    // the confined exotic matter: a bright thread inside the bottle; after the release it expands into the mouth
    float open = smoothstep(p.release, p.open, in.time);
    float mr = mix(p.minor * .45f, p.major * 1.15f, open);
    float matter = exp(-2.f * dot(d, d) / max(mr * mr, 1e-6f)) * (1.f - .75f * open);
    float3 col = float3(.42f, .55f, 1.f) * field * 2.f + float3(.62f, .42f, 1.f) * matter * 1.4f;
    return float4(col, clamp(field + matter * .6f, 0.f, 1.f) * .8f);
}
