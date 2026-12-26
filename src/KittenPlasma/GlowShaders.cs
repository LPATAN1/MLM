namespace KittenPlasma;

/// <summary>
/// The Raptors' heat glow and pad frost (EngineGlow) and the hot-staging marks on boosters (HotStageScorch): every part model in view near a
/// nozzle or a mark drawn again; a fragment lights only where it lies on a hot / cold zone of its engine (axial place from the exit and distance
/// from the axis, measured on our meshes) or inside a ship plume's cone on a booster. Layer 0: light (additive); layer 1: frost and marks
/// (premultiplied, sun-lit).
/// Nozzles: from anchor fx.glow.y on, two anchors each (exit+kind, up+heat; frost+seed).
/// Marks: from anchor fx.scorch.y on, two anchors each (exit+kind, exhaust direction+dose; live+seed).
/// 12-23 user, with SpaceX's photos: the glow is the powerhead's top under the thrust structure - separate pieces (hot-gas manifolds, turbine
/// housings) bright red-orange, the throat and bells dark; the frost is lower, on the feed lines and the chamber.
/// </summary>
internal static class GlowShaders
{
    public const string Vert = @"
layout(location = 0) in vec3 inPos;
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inUV;

struct FxInstance
{
    mat4 WorldMatrix;
    int a;
    uint b;
    float c;
    float d;
};

layout(set = 3, binding = 0) readonly buffer InstanceStorageBlock
{
    FxInstance Data[];
} InstanceStorage;

layout(location = 0) out vec3 vWorld;
layout(location = 1) out vec3 vNormal;
layout(location = 2) out flat int vNear;
layout(location = 3) out flat int vMarks;

void main()
{
    mat4 M = InstanceStorage.Data[gl_InstanceIndex].WorldMatrix;
    vec3 origin = M[3].xyz;
    int count = int(fx.glow.x + 0.5);
    int base = int(fx.glow.y + 0.5);
    int scount = int(fx.scorch.x + 0.5);
    int sbase = int(fx.scorch.y + 0.5);
    // only the part models near a nozzle that glows or is frosted (an engine part's origin is within a few metres of its exit;
    // the booster cluster's centre within 4.7 m of its outer bells)
    int near = 0;
    if (distance(origin, fx.glowSphere.xyz) > fx.glowSphere.w || FX_LAYER == 2) count = 0;
    for (int i = 0; i < count; i++)
    {
        FxAnchor a = fxa.a[base + i * 2];
        float want = FX_LAYER == 0 ? a.normalKey.w : fxa.a[base + i * 2 + 1].posVehicle.x;
        if (want > 0.003 && distance(origin, a.posVehicle.xyz) < 8.0) { near = 1; break; }
    }
    // and the booster's parts near a hot-staging mark (its body's and cluster's origins lie tens of metres from the dome)
    int marks = 0;
    for (int j = 0; j < scount; j++)
    {
        FxAnchor s0 = fxa.a[sbase + j * 2];
        float hot = floor(s0.normalKey.w * 0.5) / 255.0;
        float want = FX_LAYER == 0 ? max(fxa.a[sbase + j * 2 + 1].posVehicle.w, hot) : s0.normalKey.w - floor(s0.normalKey.w * 0.5) * 2.0;
        if (want > 0.003 && distance(origin, s0.posVehicle.xyz) < 90.0) { marks = 1; break; }
    }
    vNear = 0;
    vMarks = marks;
    vWorld = vec3(0.0);
    vNormal = vec3(0.0, 0.0, 1.0);
    if (near == 0 && marks == 0) { gl_Position = vec4(0.0, 0.0, -2.0, 1.0); return; }
    vec3 wn = normalize(mat3(M) * inNormal);
    // a hair off the surface, so the depth test keeps it on the wall it lights
    vec3 wp = (M * vec4(inPos, 1.0)).xyz + wn * (FX_LAYER == 0 ? 0.004 : 0.008);
    // the one nozzle this vertex belongs to (the closest axis whose cylinder holds it): the fragments then look at that one only -
    // every pixel of the booster's 33 looking at all 39 nozzles cost 4 ms a frame close up (12-22 A/B)
    int best = -1;
    float bestR = 1e9;
    for (int i = 0; i < count && near == 1; i++)
    {
        FxAnchor a = fxa.a[base + i * 2];
        float want = FX_LAYER == 0 ? a.normalKey.w : fxa.a[base + i * 2 + 1].posVehicle.x;
        if (want <= 0.003) continue;
        vec3 rel = wp - a.posVehicle.xyz;
        float t = dot(rel, a.normalKey.xyz);
        if (t < -0.1 || t > 4.6) continue;
        float r = length(rel - a.normalKey.xyz * t);
        if (r < 1.4 && r < bestR) { bestR = r; best = i; }
    }
    vNear = best + 1;
    vWorld = wp;
    vNormal = wn;
    gl_Position = global.camera.viewProjection * vec4(wp, 1.0);
}
";

    public const string Frag = @"
layout(location = 0) in vec3 vWorld;
layout(location = 1) in vec3 vNormal;
layout(location = 2) in flat int vNear;
layout(location = 3) in flat int vMarks;

layout(location = 0) out vec4 outColor;

// depth tested before the shader runs (it writes no depth and never discards): the hidden insides of the booster's 33 cost nothing
layout(early_fragment_tests) in;

// hot metal's colour (blackbody, roughly): deep red at 900 K, orange at 1300 K, orange-yellow at 1800 K
vec3 hotColor(float T)
{
    float g = pow(clamp((T - 600.0) / 1900.0, 0.0, 1.0), 1.2) * 0.85;
    float b = pow(clamp((T - 1200.0) / 2600.0, 0.0, 1.0), 1.5) * 0.6;
    return vec3(1.0, g, b);
}

// stainless steel's heat tint as a multiplier of the steel's own colour (the oxide film's interference colour by its thickness: the heat
// it took) - straw, gold, copper, magenta, blue, light blue, the second order's gold. Multiplied, the steel keeps its shine and
// reflections: an opaque colour laid over it read as mud (12-23 user: 'ese marrón es muy feo y no es nada realista')
vec3 heatTint(float b)
{
    const vec3 c0 = vec3(1.00, 0.94, 0.78), c1 = vec3(1.00, 0.78, 0.42), c2 = vec3(0.96, 0.56, 0.36), c3 = vec3(0.80, 0.46, 0.86);
    const vec3 c4 = vec3(0.42, 0.56, 1.00), c5 = vec3(0.62, 0.84, 1.00), c6 = vec3(0.98, 0.90, 0.62);
    if (b < 0.20) return mix(c0, c1, smoothstep(0.04, 0.20, b));
    if (b < 0.35) return mix(c1, c2, smoothstep(0.20, 0.35, b));
    if (b < 0.48) return mix(c2, c3, smoothstep(0.35, 0.48, b));
    if (b < 0.60) return mix(c3, c4, smoothstep(0.48, 0.60, b));
    if (b < 0.72) return mix(c4, c5, smoothstep(0.60, 0.72, b));
    return mix(c5, c6, smoothstep(0.72, 0.90, b));
}

// a ship plume on a booster: where this point lies in its cone. x along the jet (m), y off its axis (m), z the cone's radius there, w facing
vec4 plumeAt(FxAnchor s0, vec3 p, vec3 n)
{
    vec3 d = s0.normalKey.xyz;
    vec3 rel = p - s0.posVehicle.xyz;
    float a = dot(rel, d);
    float rad = length(rel - d * a);
    float r0 = int(floor(s0.posVehicle.w)) == 1 ? 1.148 : 0.641;
    // (near vacuum at staging: the jet opens wide, ~23 degrees half angle)
    float R = r0 + max(a, 0.0) * 0.42;
    return vec4(a, rad, R, dot(n, -d));
}

void main()
{
    // (the tint layer multiplies the scene: 1 leaves it as it is)
    outColor = FX_LAYER == 2 ? vec4(1.0) : vec4(0.0);
    if (vNear == 0 && vMarks == 0) return;
    int count = int(fx.glow.x + 0.5);
    int base = int(fx.glow.y + 0.5);
    vec3 n = normalize(vNormal);
    vec3 glow = vec3(0.0);
    float frost = 0.0;
    // (only this triangle's own nozzle, chosen in the vertex shader)
    for (int i = vNear - 1; i < vNear && vNear > 0; i++)
    {
        FxAnchor a0 = fxa.a[base + i * 2];
        FxAnchor a1 = fxa.a[base + i * 2 + 1];
        int kind = int(a0.posVehicle.w + 0.5);
        vec3 up = a0.normalKey.xyz;
        vec3 rel = vWorld - a0.posVehicle.xyz;
        float t = dot(rel, up);
        float r = length(rel - up * t);
        if (t < -0.08 || t > 4.6 || r > 1.4) continue;
        float seed = a1.posVehicle.y;
        // the point in the engine's own frame (fixed to it, gimbal included): its patterns stay on the metal whatever the camera does
        // (12-23 user: 'cuando giro la cámara gira conmigo como si no estuviera fijo' - the noise read camera-relative positions)
        vec3 sx = a1.normalKey.xyz;
        vec3 lp = vec3(dot(rel, sx), dot(rel, cross(up, sx)), t);
        if (FX_LAYER == 0)
        {
            float heat = a0.normalKey.w;
            if (heat <= 0.003) continue;
            // the powerhead's top, under the thrust structure: [bottom of the hot zone, top of the engine, the engine's footprint,
            // top temperature, light]
            float h0, t1, rmax, Tmax, light;
            if (kind == 1) { h0 = 3.40; t1 = 4.40; rmax = 0.95; Tmax = 1150.0; light = 1.9; }
            else if (kind == 2) { h0 = 1.85; t1 = 2.85; rmax = 0.72; Tmax = 1120.0; light = 1.8; }
            else { h0 = 1.95; t1 = 2.95; rmax = 0.80; Tmax = 1150.0; light = 2.0; }
            float g = 0.0;
            if (t > h0 - 0.15 && t < t1 && r < rmax)
            {
                // separate pieces lit, not the whole engine: a crisp, steady pattern picks the hot housings and manifolds
                float piece = smoothstep(0.44, 0.58, fxFbm(lp * 1.8 + vec3(seed * 17.0)));
                float zone = smoothstep(h0 - 0.15, h0 + 0.20, t) * (1.0 - smoothstep(t1 - 0.12, t1, t));
                // only the turbopumps and hot-gas manifolds round the axis: the gimbal actuators (r 0.40-0.63 m, at 37 and 127 degrees)
                // and the controller box (r 0.40-0.65 m, at -80 degrees) stay cold (12-23 user: 'los brazos del gimbaling no se ponen
                // al rojo ni la caja'; measured on KJ_R3V2_M0, the same powerhead on all three Raptors)
                float inner = 1.0 - smoothstep(0.34, 0.40, r);
                g = zone * (0.12 + 0.88 * piece) * inner;
            }
            // (the vacuum engine's bell extension no longer glows: 12-23 user, 'la campana no se pone al rojo vivo, es mas arriba')
            if (g <= 0.0) continue;
            float uneven = 0.88 + 0.12 * fxNoise(vec3(lp * 4.0 + vec3(seed * 13.0)));
            float e = clamp(heat * g * uneven, 0.0, 1.0);
            float T = 650.0 + (Tmax - 650.0) * e;
            glow += hotColor(T) * light * pow(e, 2.0) * fx.glow.z;
        }
        else
        {
            float f = a1.posVehicle.x;
            if (f <= 0.003) continue;
            // the cold middle of the engine: feed lines and the chamber, from the bell's top up to below the powerhead
            float t0, t1, rmax;
            if (kind == 1) { t0 = 2.50; t1 = 3.70; rmax = 0.95; }
            else if (kind == 2) { t0 = 0.90; t1 = 2.15; rmax = 0.72; }
            else { t0 = 0.90; t1 = 2.25; rmax = 0.80; }
            // (inside the actuators and the controller box, which carry no propellant)
            rmax = min(rmax, 0.56);
            if (t < t0 || t > t1 || r > rmax) continue;
            float edge = smoothstep(t0, t0 + 0.20, t) * (1.0 - smoothstep(t1 - 0.30, t1, t)) * (1.0 - smoothstep(rmax - 0.08, rmax, r));
            // patchy, thicker on the upper faces, grainy
            float p = fxFbm(lp * 3.2 + vec3(seed * 17.0));
            float grain = fxNoise(lp * 28.0 + vec3(seed * 5.0));
            float cover = smoothstep(0.34, 0.60, p + 0.15 * f) * (0.70 + 0.30 * grain) * (0.75 + 0.25 * max(dot(n, up), 0.0));
            frost = max(frost, f * edge * cover);
        }
    }
    // the hot-staging marks
    float burn = 0.0, soot = 0.0, flameLight = 0.0;
    if (vMarks != 0)
    {
        int scount = int(fx.scorch.x + 0.5);
        int sbase = int(fx.scorch.y + 0.5);
        for (int j = 0; j < scount; j++)
        {
            FxAnchor s0 = fxa.a[sbase + j * 2];
            FxAnchor s1 = fxa.a[sbase + j * 2 + 1];
            float hot = floor(s0.normalKey.w * 0.5) / 255.0;
            float dose = s0.normalKey.w - floor(s0.normalKey.w * 0.5) * 2.0, live = s1.posVehicle.w, seed = fract(s0.posVehicle.w) * 2.04;
            vec4 pa = plumeAt(s0, vWorld, n);
            float a = pa.x, rad = pa.y, R = pa.z, facing = pa.w;
            // the point in the booster's own frame (across it: a side fixed to it; along the jet): the marks stay on the steel
            vec3 d = s0.normalKey.xyz;
            vec3 e1 = normalize(s1.posVehicle.xyz - d * dot(s1.posVehicle.xyz, d));
            vec3 e2 = cross(d, e1);
            vec3 rel = vWorld - s0.posVehicle.xyz;
            vec3 lp = vec3(dot(rel, e1), dot(rel, e2), a);
            float ang = atan(lp.y, lp.x);
            // only the dome's cap: inside the hot-staging ring (r < 4.25 m round the booster's axis), between its rim and its apex,
            // facing up (12-23: the chopsticks, the grid fins and the hull's top took the marks too). (the plume runs along the
            // booster, leaning with the ship: fx.boosterUp is the axis; s1.normalKey: a point on the axis, w the apex above it)
            vec3 toAxis = vWorld - s1.normalKey.xyz;
            vec3 bup = fx.boosterUp.xyz;
            float hb = dot(toAxis, bup);
            float rb = length(toAxis - bup * hb);
            float apex = s1.normalKey.w;
            if (FX_LAYER == 0 && live > 0.003)
            {
                // the burning gas escaping round the ring lights everything near it orange: the ship's aft end, the ring, the booster's
                // top, its grid fins (light only, nothing left on them)
                vec2 rel2 = vec2(rb - 4.6, hb - (apex - 0.7));
                float dr = length(rel2);
                vec3 toRing = normalize(-(toAxis - bup * hb) / max(rb, 0.1) * rel2.x - bup * rel2.y);
                float lightAmt = live * exp(-dr / 2.8) * (0.35 + 0.65 * max(dot(n, toRing), 0.0));
                flameLight = max(flameLight, lightAmt);
            }
            if (a < 0.3 || a > 30.0 || rad > 3.2 * R) continue;
            if (rb > 4.25 || hb < apex - 1.9 || hb > apex + 0.6) continue;
            float cap = (1.0 - smoothstep(3.95, 4.25, rb)) * smoothstep(0.25, 0.6, dot(n, bup));
            if (cap <= 0.0) continue;
            float core = 1.0 - smoothstep(0.25 * R, R, rad);
            float halo = 1.0 - smoothstep(R, 2.6 * R, rad);
            if (FX_LAYER == 0)
            {
                if (hot <= 0.003) continue;
                float att = 1.0 - smoothstep(6.0, 30.0, a);
                float face = smoothstep(-0.05, 0.5, facing);
                // the steel glowing where the jet hits it, and the flames' light on everything round it
                // (hottest in the middle and fading out unevenly, never a disc with an edge)
                float spread = rad / R * (0.80 + 0.55 * fxFbm(lp * 0.9 + vec3(seed * 5.0)));
                float heat = exp(-spread * spread * 2.2) * (1.0 - smoothstep(2.4, 3.2, rad / R));
                float e = clamp(hot * heat * att * face * cap * (0.8 + 0.2 * fxNoise(lp * 2.0 + vec3(seed * 9.0))), 0.0, 1.0);
                glow += hotColor(800.0 + 700.0 * e) * 2.6 * pow(e, 1.4);
            }
            else
            {
                if (dose <= 0.003) continue;
                float att = 1.0 - smoothstep(8.0, 20.0, a);
                float face = smoothstep(-0.10, 0.40, facing);
                // the tint: rings, hottest at each impact's centre; mottled (the film grows unevenly over welds and panels)
                float mott = fxFbm(lp * 1.3 + vec3(seed * 11.0));
                float local = dose * att * face * cap * (core + 0.55 * halo * (1.0 - core));
                // rings round each impact (the film's thickness steps where the jet's shock rings stood) and mottling
                float rings = 0.10 * sin(rad / max(R, 0.3) * 9.0 + mott * 3.0);
                burn = max(burn, clamp(local * (0.80 + 0.45 * mott) + rings * local, 0.0, 1.0));
                // soot: faint streaks spreading out from the impact along the dome
                float streak = smoothstep(0.52, 0.85, fxNoise(vec3(ang * 7.0 + seed * 30.0, rad * 0.35, seed * 3.0)));
                float ring = smoothstep(0.5 * R, 1.1 * R, rad) * (1.0 - smoothstep(1.6 * R, 3.2 * R, rad));
                // and thin dark rings where the jet's edge stood on the dome (the photo's circles round each engine)
                float line1 = 1.0 - smoothstep(0.0, 0.07 * R, abs(rad - 0.92 * R));
                float line2 = 1.0 - smoothstep(0.0, 0.05 * R, abs(rad - 1.55 * R));
                float lines = max(line1, line2 * 0.6) * (0.6 + 0.4 * fxNoise(vec3(ang * 5.0 + seed * 7.0, seed, 0.0)));
                soot = max(soot, dose * att * face * cap * (ring * streak * 0.5 + core * 0.08 + lines * 0.9));
            }
        }
    }
    vec3 col;
    float alpha = 0.0;
    if (FX_LAYER == 0)
    {
        col = glow + vec3(1.0, 0.50, 0.18) * 0.9 * flameLight * fx.scorch.w;
    }
    else if (FX_LAYER == 2)
    {
        // the heat tint and the soot, as a multiplier of the steel
        float op = clamp(fx.scorch.z, 0.0, 2.0);
        float ta = clamp(smoothstep(0.03, 0.20, burn) * 0.9 * op, 0.0, 1.0);
        col = mix(vec3(1.0), heatTint(burn), ta);
        col *= 1.0 - clamp(soot * 0.75 * op, 0.0, 0.85);
        if (any(isnan(col)) || any(isinf(col))) col = vec3(1.0);
        outColor = vec4(clamp(col, vec3(0.0), vec3(1.0)), 1.0);
        return;
    }
    else
    {
        vec3 sun = fx.vapSun.xyz;
        float lit = 0.22 + 0.78 * max(dot(n, sun), 0.0);
        float fa = clamp(frost * 0.92 * fx.glow.w, 0.0, 0.92);
        col = vec3(0.86, 0.9, 0.95) * lit * fa;
        alpha = fa;
        if (alpha <= 0.002) return;
    }
    if (any(isnan(col)) || any(isinf(col))) col = vec3(0.0);
    outColor = vec4(max(col, vec3(0.0)), alpha);
}
";
}
