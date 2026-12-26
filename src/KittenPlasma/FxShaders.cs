namespace KittenPlasma;

internal static class FxShaders
{
    /// <summary>Common declarations; the vertex shader gets KSA's Shared.glsl and Camera.glsl inlined before it.</summary>
    public const string Ubo = @"
struct FxVehicle
{
    vec4 centerRadius;   // xyz centre (camera relative, KSA's world axes), w radius it covers
    vec4 flowIntensity;  // xyz direction of travel through the air, w glow 0..
    vec4 shape;          // x size (m), y trail length (m), z flow scroll speed, w seed
};

layout(set = 8, binding = 0) uniform FxBlock
{
    vec4 header;         // x time (s), y vehicle count, z wrap thickness (m), w streak scale
    vec4 colors[6];      // glow, hot glow, trail primary, trail secondary, wrap layer, trail tail (rgb * intensity)
    vec4 ribbon;         // streaks: x length (share of the trail), y width (m), z segments, w brightness
    vec4 flame;          // ground fire tongues (GroundFire): x length (m), y width (m), z segments, w brightness
    vec4 flameUp;        // xyz local up at the fire (KSA's world axes)
    vec4 vapor;          // vapour: x brightness, y opacity, z vehicle count, w shell thickness (m)
    vec4 vapSun;         // xyz sun direction (KSA's world axes)
    vec4 vapVeh[16];     // 4 vapour vehicles x 4: centre+cover radius, flow+intensity, collar stations (3)+count, collar lengths (3)+seed
    FxVehicle veh[8];
    vec4 glow;           // engine glow / frost (EngineGlow): x nozzle count, y first anchor, z glow brightness, w frost opacity
    vec4 glowSphere;     // a sphere holding every nozzle drawn (+8 m): xyz centre (camera relative), w radius
    vec4 scorch;         // hot-staging marks (HotStageScorch): x mark count, y first anchor, z opacity
    vec4 padUp;          // pad water and steam (PadFx): xyz local up, w steam brightness
    vec4 padSun;         // sunlight there (rgb, dimmed and warmed near the horizon), w first puff anchor
    vec4 padSky;         // skylight there (rgb), w first water anchor
    vec4 padLight[4];    // the fire's light: xyz place (camera relative), w strength
    vec4 padQ;           // x steam quality 0..1 (fewer looks and less fine detail when the game runs slowly), y steam pixels per screen pixel
    vec4 boosterUp;      // xyz the marked booster's own axis, up (the plumes lean with the ship: they are not it)
} fx;

// streak anchors: points on the band where the flow leaves the hull (camera-relative, KSA's world axes)
struct FxAnchor
{
    vec4 posVehicle;     // xyz position, w vehicle index
    vec4 normalKey;      // xyz wall normal, w fixed random key
};

layout(set = 8, binding = 1) readonly buffer FxAnchorBlock
{
    FxAnchor a[];
} fxa;

layout(constant_id = 0) const int FX_LAYER = 0;

float fxHash(vec3 p)
{
    p = fract(p * 0.3183099 + 0.1);
    p *= 17.0;
    return fract(p.x * p.y * p.z * (p.x + p.y + p.z));
}

float fxNoise(vec3 x)
{
    vec3 i = floor(x);
    vec3 f = fract(x);
    f = f * f * (3.0 - 2.0 * f);
    return mix(mix(mix(fxHash(i + vec3(0, 0, 0)), fxHash(i + vec3(1, 0, 0)), f.x),
                   mix(fxHash(i + vec3(0, 1, 0)), fxHash(i + vec3(1, 1, 0)), f.x), f.y),
               mix(mix(fxHash(i + vec3(0, 0, 1)), fxHash(i + vec3(1, 0, 1)), f.x),
                   mix(fxHash(i + vec3(0, 1, 1)), fxHash(i + vec3(1, 1, 1)), f.x), f.y), f.z);
}

float fxFbm(vec3 p)
{
    float s = 0.0, a = 0.5;
    for (int i = 0; i < 4; i++) { s += a * fxNoise(p); p = p * 2.07 + vec3(11.3, 5.1, 7.7); a *= 0.5; }
    return s / 0.9375;
}
";

    public const string Vert = @"
layout(location = 0) in vec3 inPos;
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inUV;

// static and dynamic part models both have an 80-byte instance record starting with the world matrix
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
layout(location = 2) out flat int vVehicle;
layout(location = 3) out float vTrail;      // 0 on the wall, 1 at the end of the trail
layout(location = 4) out vec3 vAcross;      // position across the flow, for the streaks
layout(location = 5) out float vEdge;       // 1 where the flow leaves the body (silhouette edge), 0 deep in the lee

void main()
{
    mat4 M = InstanceStorage.Data[gl_InstanceIndex].WorldMatrix;
    vec3 origin = M[3].xyz;
    int k = -1;
    float best = 1e30;
    int count = int(fx.header.y + 0.5);
    for (int i = 0; i < count; i++)
    {
        float d = distance(origin, fx.veh[i].centerRadius.xyz);
        if (d < fx.veh[i].centerRadius.w && d < best) { best = d; k = i; }
    }
    vVehicle = k;
    vTrail = 0.0;
    vWorld = vec3(0.0);
    vNormal = vec3(0.0, 0.0, 1.0);
    vAcross = vec3(0.0);
    vEdge = 0.0;
    if (k < 0)
    {
        // not on a vehicle with plasma: nothing drawn (outside the clip volume)
        gl_Position = vec4(0.0, 0.0, -2.0, 1.0);
        return;
    }
    FxVehicle veh = fx.veh[k];
    vec3 wp = (M * vec4(inPos, 1.0)).xyz;
    vec3 wn = normalize(mat3(M) * inNormal);
    vec3 v = normalize(veh.flowIntensity.xyz);
    float I = veh.flowIntensity.w;
    float time = fx.header.x;
    vec3 rel = wp - veh.centerRadius.xyz;
    vec3 across = rel - v * dot(rel, v);
    vAcross = across;
    float facing = dot(wn, v);
    vec3 offset;
    if (FX_LAYER == 0)
    {
        // the glowing layer hugging the wall (a little proud of it), thicker where it faces the flow
        offset = wn * (fx.header.z * (0.3 + 0.7 * max(facing, 0.0)) * (0.5 + 0.5 * I));
    }
    else
    {
        // the trails: walls on the sides and the back are pulled downstream; noisy lengths make streamers
        // only walls really facing downstream stretch: streamers leave the back and spill round the edges
        float back = clamp(0.1 - facing * 1.6, 0.0, 1.0);
        float lenMul = FX_LAYER == 1 ? 0.45 : 1.0;
        float n = fxFbm(across * 0.22 + vec3(veh.shape.w, veh.shape.w * 1.7, -time * 0.35 * float(FX_LAYER)));
        float len = veh.shape.y * lenMul * (0.25 + 1.15 * n * n) * (0.4 + 0.6 * I);
        float spread = FX_LAYER == 1 ? 0.06 : 0.16;
        vec3 outward = length(across) > 1e-3 ? normalize(across) : wn;
        offset = (-v * len + outward * len * spread) * back + wn * 0.15;
        vTrail = back;
        // the glowing gas leaves the body where the flow separates (the silhouette edges); straight behind it is the
        // dark recirculation zone
        float e = (facing + 0.12) / 0.32;
        vEdge = exp(-e * e);
    }
    vec3 p = wp + offset;
    vWorld = p;
    vNormal = wn;
    gl_Position = global.camera.viewProjection * vec4(p, 1.0);
}
";

    public const string Frag = @"
layout(location = 0) in vec3 vWorld;
layout(location = 1) in vec3 vNormal;
layout(location = 2) in flat int vVehicle;
layout(location = 3) in float vTrail;
layout(location = 4) in vec3 vAcross;
layout(location = 5) in float vEdge;

layout(location = 0) out vec4 outColor;

void main()
{
    if (vVehicle < 0) discard;
    FxVehicle veh = fx.veh[vVehicle];
    vec3 v = normalize(veh.flowIntensity.xyz);
    float I = veh.flowIntensity.w;
    float time = fx.header.x;
    vec3 n = normalize(vNormal);
    vec3 viewDir = normalize(-vWorld);
    float facing = dot(n, v);
    float along = dot(vWorld - veh.centerRadius.xyz, v);
    // streaks: thin lines across the flow, their pattern racing downstream
    float sc = abs(fx.header.w);
    vec3 sp = vAcross * (1.6 * sc) + v * (along * 0.05 * sc + time * veh.shape.z);
    float streak = fxNoise(sp) * 0.65 + fxNoise(sp * vec3(3.1, 3.1, 1.3) + 7.0) * 0.35;
    float flicker = 0.85 + 0.15 * sin(time * 23.0 + veh.shape.w * 10.0) * sin(time * 7.3);
    vec3 col;
    if (FX_LAYER == 0)
    {
        float hot = max(facing, 0.0);
        float rim = pow(1.0 - abs(dot(viewDir, n)), 2.0);
        vec3 glow = mix(fx.colors[0].rgb, fx.colors[1].rgb, hot * hot);
        float patches = fxFbm(vAcross * 0.35 + v * (along * 0.02 - time * 0.6));
        col = glow * (0.15 + 0.85 * hot) * (0.4 + 0.6 * streak) * (0.6 + 0.8 * patches) + fx.colors[4].rgb * rim * 0.35 * hot * hot * (0.5 + streak);
        col *= smoothstep(-0.25, 0.15, facing);
    }
    else
    {
        // the unstretched wall itself is not part of the trail
        float t = clamp(vTrail, 0.0, 1.0);
        // clear next to the hull (the steel shows), then filaments only: the streak noise cuts the sheet into lines
        float show = smoothstep(0.05, 0.3, t);
        float fade = pow(1.0 - t, FX_LAYER == 1 ? 1.4 : 2.2);
        vec3 c = FX_LAYER == 1 ? mix(fx.colors[2].rgb, fx.colors[3].rgb, t) : mix(fx.colors[3].rgb, fx.colors[5].rgb, t);
        float lines = smoothstep(0.4, 0.85, streak);
        lines = 0.15 + 0.85 * lines * lines;
        // looking along the flow every sheet piles up: let them go faint
        float edgeOn = 1.0 - 0.5 * pow(abs(dot(viewDir, v)), 3.0);
        col = c * show * fade * lines * edgeOn * (FX_LAYER == 1 ? 0.8 : 0.35) * (0.08 + 0.92 * clamp(vEdge, 0.0, 1.0));
    }
    // the layers come in one after the other as the heating grows: a faint glow where the air hits first, then the
    // whole sheath, then the short trails, at full heat the long ones (and leave in the reverse order)
    float stage = FX_LAYER == 0 ? smoothstep(0.0, 0.35, I) : (FX_LAYER == 1 ? smoothstep(0.15, 0.6, I) : smoothstep(0.4, 0.95, I));
    col *= I * flicker * stage;
    // never hand the target an invalid value (NaN / Inf turn the pixel black)
    if (any(isnan(col)) || any(isinf(col))) col = vec3(0.0);
    // diagnosis (header.w < 0): the left half of the screen gets a flat faint tint, no maths at all
    if (fx.header.w < 0.0 && gl_FragCoord.x < 1280.0) col = vec3(0.03, 0.0, 0.03);
    outColor = vec4(max(col, vec3(0.0)), 0.0);
}
";

    /// <summary>Flow streaks: thin filaments leaving the hull where the flow separates, bending downstream.</summary>
    public const string RibbonVert = @"
layout(location = 0) out float vT;          // 0 at the hull, 1 at the end
layout(location = 1) out float vSide;       // -1..1 across the filament
layout(location = 2) out flat int vVehicle;
layout(location = 3) out flat float vKey;

vec3 ribbonPath(vec3 a, vec3 nPerp, vec3 w, vec3 v, float L, float t, float key, float time)
{
    // leaves the wall along it, bends downstream, and snakes a little
    float wave = sin(t * 7.0 - time * 4.0 + key * 40.0) * 0.025 + (fxNoise(vec3(t * 3.0 - time * 1.5, key * 11.0, 0.0)) - 0.5) * 0.05;
    return a + nPerp * (L * 0.07 * sqrt(t)) - v * (L * t) + w * (L * t * wave);
}

void main()
{
    FxAnchor an = fxa.a[gl_InstanceIndex];
    int k = int(an.posVehicle.w + 0.5);
    vVehicle = k;
    FxVehicle veh = fx.veh[k];
    vec3 v = normalize(veh.flowIntensity.xyz);
    float I = veh.flowIntensity.w;
    float time = fx.header.x;
    float key = an.normalKey.w;
    int segs = max(int(fx.ribbon.z + 0.5), 2);
    int s = gl_VertexIndex / 6;
    int c = gl_VertexIndex % 6;
    float tStep = (c == 1 || c == 2 || c == 4) ? 1.0 : 0.0;
    float side = (c == 2 || c == 4 || c == 5) ? 1.0 : -1.0;
    float t = (float(s) + tStep) / float(segs);
    vec3 n = normalize(an.normalKey.xyz);
    vec3 nPerp = n - v * dot(n, v);
    nPerp = length(nPerp) > 1e-4 ? normalize(nPerp) : n;
    vec3 w = normalize(cross(v, nPerp) + vec3(1e-5));
    // each filament has its own, flickering length
    float L = veh.shape.y * fx.ribbon.x * (0.45 + 0.9 * fxNoise(vec3(key * 37.0, time * 0.9, 0.0))) * (0.5 + 0.5 * I);
    vec3 p = ribbonPath(an.posVehicle.xyz, nPerp, w, v, L, t, key, time);
    vec3 p2 = ribbonPath(an.posVehicle.xyz, nPerp, w, v, L, min(t + 0.02, 1.0), key, time);
    vec3 tangent = p2 - p;
    if (length(tangent) < 1e-5) tangent = -v;
    vec3 viewDir = normalize(-p);
    vec3 across = cross(normalize(tangent), viewDir);
    across = length(across) > 1e-4 ? normalize(across) : w;
    float width = fx.ribbon.y * (0.35 + 0.65 * sqrt(t)) * (1.0 - 0.55 * t) * (0.6 + 0.4 * I);
    vT = t;
    vSide = side;
    vKey = key;
    gl_Position = global.camera.viewProjection * vec4(p + across * side * width, 1.0);
}
";

    public const string RibbonFrag = @"
layout(location = 0) in float vT;
layout(location = 1) in float vSide;
layout(location = 2) in flat int vVehicle;
layout(location = 3) in flat float vKey;

layout(location = 0) out vec4 outColor;

void main()
{
    FxVehicle veh = fx.veh[vVehicle];
    float I = veh.flowIntensity.w;
    float time = fx.header.x;
    // soft across, broken into pieces racing downstream, born at the hull and fading out
    float core = 1.0 - abs(vSide);
    core = core * core;
    float n = fxNoise(vec3(vT * 14.0 - time * veh.shape.z * 1.6, vKey * 13.0, 0.0));
    float breaks = smoothstep(0.3, 0.75, n);
    float fade = smoothstep(0.0, 0.05, vT) * pow(1.0 - vT, 1.6);
    vec3 c = mix(fx.colors[1].rgb, mix(fx.colors[2].rgb, fx.colors[5].rgb, vT), smoothstep(0.0, 0.35, vT));
    float stage = smoothstep(0.25, 0.7, I);
    float flicker = 0.75 + 0.25 * sin(time * 31.0 + vKey * 90.0);
    vec3 col = c * core * breaks * fade * I * stage * flicker * fx.ribbon.w;
    if (any(isnan(col)) || any(isinf(col))) col = vec3(0.0);
    outColor = vec4(max(col, vec3(0.0)), 0.0);
}
";

    // ground fire (GroundFire.cs, fed by KittenJeb's pad effect): one tongue per instance, after the streaks in the
    // anchor buffer: a[2i] = mouth position (camera relative) + intensity, a[2i+1] = direction + random key
    public const string FlameVert = @"
layout(location = 0) out float vT;          // 0 at the mouth, 1 at the tip
layout(location = 1) out float vSide;       // -1..1 across the tongue
layout(location = 2) out flat float vKey;
layout(location = 3) out flat float vI;
layout(location = 4) out flat float vHidden;   // share of the tongue still inside the trench

vec3 flamePath(vec3 a, vec3 d, vec3 up, vec3 side, float L, float t, float key, float time)
{
    // leaves along its direction, hot gas rising a little, a turbulent wander that grows downstream
    // over-pressured jet: the wander races outward (fast), little at the mouth, growing downstream
    float wx = fxNoise(vec3(t * 3.0 - time * 5.0, key * 7.1, 1.0)) - 0.5;
    float wy = fxNoise(vec3(t * 3.0 - time * 4.6, key * 3.7, 5.0)) - 0.5;
    return a + d * (L * t) + up * (L * 0.03 * t * t) + side * (L * t * wx * 0.5) + up * (L * t * wy * 0.12);
}

void main()
{
    FxAnchor an = fxa.a[gl_InstanceIndex];
    vec3 a = an.posVehicle.xyz;
    float I = an.posVehicle.w;
    vec3 d = normalize(an.normalKey.xyz);
    float key = an.normalKey.w;
    float time = fx.header.x;
    vec3 up = normalize(fx.flameUp.xyz);
    vec3 side = cross(d, up);
    side = length(side) > 1e-4 ? normalize(side) : vec3(1.0, 0.0, 0.0);
    int segs = max(int(fx.flame.z + 0.5), 2);
    int s = gl_VertexIndex / 6;
    int c = gl_VertexIndex % 6;
    float tStep = (c == 1 || c == 2 || c == 4) ? 1.0 : 0.0;
    float sd = (c == 2 || c == 4 || c == 5) ? 1.0 : -1.0;
    float t = (float(s) + tStep) / float(segs);
    // every tongue flickers in length on its own
    float L = fx.flame.x * (0.6 + 0.5 * fxNoise(vec3(key * 37.0, time * 3.0, 0.0))) * (0.4 + 0.6 * I);
    vec3 p = flamePath(a, d, up, side, L, t, key, time);
    vec3 p2 = flamePath(a, d, up, side, L, min(t + 0.02, 1.0), key, time);
    vec3 tangent = p2 - p;
    if (length(tangent) < 1e-5) tangent = d;
    vec3 across = cross(normalize(tangent), normalize(-p));
    across = length(across) > 1e-4 ? normalize(across) : side;
    // a hard, narrow jet out of the mouth that flares open as it expands
    float width = fx.flame.y * (0.3 + 1.9 * pow(t, 0.6)) * (1.0 - 0.3 * t) * (0.6 + 0.4 * I);
    vT = t;
    vSide = sd;
    vKey = key;
    vI = I;
    vHidden = clamp(fx.flameUp.w / max(L, 1.0), 0.0, 0.95);
    // inside the trench the tongue stays thin: it must not stick out of the mount around it
    width *= mix(0.25, 1.0, smoothstep(vHidden * 0.8, vHidden + 0.05, t));
    gl_Position = global.camera.viewProjection * vec4(p + across * sd * width, 1.0);
}
";

    public const string FlameFrag = @"
layout(location = 0) in float vT;
layout(location = 1) in float vSide;
layout(location = 2) in flat float vKey;
layout(location = 3) in flat float vI;
layout(location = 4) in flat float vHidden;

layout(location = 0) out vec4 outColor;

void main()
{
    float time = fx.header.x;
    // dark until it leaves the trench mouth
    if (vT < vHidden - 0.01) discard;
    float core = 1.0 - abs(vSide);
    core = core * core * (3.0 - 2.0 * core);
    // turbulence racing out, breaking the tongue up more and more towards its tip
    // streaks stretched along the flow, racing out at high speed
    float n = fxNoise(vec3(vT * 5.0 - time * 9.0, vKey * 13.0, vSide * 1.5));
    float n2 = fxNoise(vec3(vT * 18.0 - time * 22.0, vKey * 5.0, vSide * 4.0));
    float turb = 0.55 + 0.45 * n + 0.3 * (n2 - 0.5);
    // pressure pulses: bright bands shooting down the jet, strongest near the mouth
    float pulse = 0.5 + 0.5 * sin(vT * 38.0 - time * 60.0 + vKey * 6.0);
    turb *= mix(1.0, 0.65 + 0.7 * pulse, 0.45 * (1.0 - vT));
    float breaks = smoothstep(0.15 + 0.55 * vT, 0.6 + 0.35 * vT, n * 0.7 + n2 * 0.3 + 0.15);
    float fade = smoothstep(vHidden, vHidden + 0.04, vT) * pow(1.0 - vT, 1.3);
    // temperature: white-yellow core at the mouth, yellow, orange, dull red at the edges and the tip
    float temp = clamp(core * (1.0 - 0.85 * vT) * turb * 1.25, 0.0, 1.2);
    vec3 red = vec3(0.6, 0.1, 0.02) * 0.8;
    vec3 orange = vec3(1.0, 0.32, 0.06) * 2.2;
    vec3 yellow = vec3(1.0, 0.58, 0.14) * 3.4;
    vec3 hot = vec3(1.0, 0.85, 0.55) * 4.2;
    vec3 col = mix(red, orange, smoothstep(0.1, 0.4, temp));
    col = mix(col, yellow, smoothstep(0.4, 0.75, temp));
    col = mix(col, hot, smoothstep(0.75, 1.05, temp));
    col *= core * fade * breaks * vI * fx.flame.w;
    if (any(isnan(col)) || any(isinf(col))) col = vec3(0.0);
    outColor = vec4(max(col, vec3(0.0)), 0.0);
}
";

    // vapour collars (Vapor.cs): the part meshes drawn again as VAPOR_SHELLS shells, each pushed a little further off
    // the surface along its normals (and trailing a little downstream): the vapour takes the real shape - hull, flaps,
    // fins - and the stacked translucent shells give it depth. Density: downstream of each shoulder (collar station),
    // not on faces meeting the flow, cut by flow-stretched noise racing aft; thinner on the outer shells (soft edge).
    /// <summary>Collar weight along the flow, shared by the vertex (shell offset) and fragment (density) shaders.</summary>
    public const string VaporCommon = @"
// how much vapour at downstream coordinate z (vehicle k): a soft leading edge just ahead of each shoulder, a long tail
float vaporCollar(int k, float z, out float uBest)
{
    vec4 C = fx.vapVeh[k * 4 + 2], D = fx.vapVeh[k * 4 + 3];
    int nc = int(C.w + 0.5);
    float w = 0.0;
    uBest = 0.0;
    for (int i = 0; i < 3; i++)
    {
        if (i >= nc) break;
        float L = max(D[i], 0.5) * (i == 0 ? 1.6 : 1.0);
        float u = (z - C[i]) / L;
        float b = smoothstep(-0.25, 0.12, u) * pow(clamp(1.0 - u / 1.4, 0.0, 1.0), 1.5);
        b *= i == 0 ? 1.0 : 0.2;
        if (b > w) { w = b; uBest = clamp(u, 0.0, 1.4); }
    }
    return w;
}
";

    public const string VaporShellVert = @"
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
layout(location = 2) out flat int vVehicle;
layout(location = 3) out float vWeight;     // vapour amount here (0..1, intensity included)
layout(location = 4) out vec3 vRel;         // position relative to the vehicle centre (for the noise)
layout(location = 5) out float vU;          // how far down the collar (0 shoulder .. 1 end)

const int VAPOR_SHELLS = 3;

void main()
{
    mat4 M = InstanceStorage.Data[gl_InstanceIndex].WorldMatrix;
    vec3 origin = M[3].xyz;
    int k = -1;
    float best = 1e30;
    int count = int(fx.vapor.z + 0.5);
    for (int i = 0; i < count; i++)
    {
        float d = distance(origin, fx.vapVeh[i * 4].xyz);
        if (d < fx.vapVeh[i * 4].w && d < best) { best = d; k = i; }
    }
    vVehicle = k;
    vWeight = 0.0;
    vU = 0.0;
    vWorld = vec3(0.0);
    vNormal = vec3(0.0, 0.0, 1.0);
    vRel = vec3(0.0);
    if (k < 0) { gl_Position = vec4(0.0, 0.0, -2.0, 1.0); return; }
    vec4 A = fx.vapVeh[k * 4], B = fx.vapVeh[k * 4 + 1], C = fx.vapVeh[k * 4 + 2], D = fx.vapVeh[k * 4 + 3];
    vec3 wp = (M * vec4(inPos, 1.0)).xyz;
    vec3 wn = normalize(mat3(M) * inNormal);
    vec3 v = normalize(B.xyz);
    float I = B.w;
    float time = fx.header.x;
    vec3 rel = wp - A.xyz;
    float z = dot(rel, -v);                  // downstream coordinate
    float uBest;
    float w = vaporCollar(k, z, uBest);
    // (the amount of vapour is worked out per pixel in the fragment shader: hull meshes have triangles 10 m long, and a
    // per-vertex amount made hard edges along their sides, user 10-15)
    vWeight = I;
    vU = uBest;
    float f = (float(FX_LAYER) + 0.5) / float(VAPOR_SHELLS);
    // the sheath stands off the wall and flares out downstream like a skirt; its outer surface billows (low
    // frequency noise, slowly racing aft) instead of copying the hull
    vec3 e1 = normalize(abs(v.z) < 0.9 ? cross(v, vec3(0.0, 0.0, 1.0)) : cross(v, vec3(1.0, 0.0, 0.0)));
    vec3 e2 = cross(v, e1);
    float bill = fxNoise(vec3(dot(rel, e1) * 0.18, dot(rel, e2) * 0.18, z * 0.10 - time * 2.2) + vec3(D.w));
    // little off the wall (pushed out along the normals a thin flap or fin swelled into a cotton ball, user 10-15), a lot
    // downstream: each layer is dragged aft with the flow, so every edge - flap, fin, ring - sheds a sheet that keeps
    // the piece's shape
    vec3 radial = rel - v * dot(rel, v);
    radial = length(radial) > 1e-3 ? normalize(radial) : wn;
    float Lc = max(D[0], 0.5) * 1.6;
    float th = fx.vapor.w * Lc * 0.38 * (0.2 + 1.8 * smoothstep(0.0, 1.0, uBest)) * (0.7 + 0.6 * bill) * (0.4 + 0.6 * w);
    vec3 offset = radial * (th * f) + wn * (0.25 * f) + (-v) * (th * 1.1 * f * (0.5 + 0.5 * f));
    vec3 p = wp + offset;
    vWorld = p;
    vNormal = wn;
    vRel = rel + offset;
    gl_Position = global.camera.viewProjection * vec4(p, 1.0);
}
";

    public const string VaporShellFrag = @"
layout(location = 0) in vec3 vWorld;
layout(location = 1) in vec3 vNormal;
layout(location = 2) in flat int vVehicle;
layout(location = 3) in float vWeight;
layout(location = 4) in vec3 vRel;
layout(location = 5) in float vU;

layout(location = 0) out vec4 outColor;

const int VAPOR_SHELLS = 3;

void main()
{
    if (vVehicle < 0 || vWeight < 0.002) discard;
    vec4 B = fx.vapVeh[vVehicle * 4 + 1], D = fx.vapVeh[vVehicle * 4 + 3];
    vec3 v = normalize(B.xyz);
    float uPix;
    float wPix = vaporCollar(vVehicle, dot(vRel, -v), uPix);
    // no condensation where the wall meets the flow head on (compression, not expansion)
    wPix *= smoothstep(0.6, -0.1, dot(normalize(vNormal), v));
    if (wPix < 0.002) discard;
    float seed = D.w;
    float time = fx.header.x;
    float f = (float(FX_LAYER) + 0.5) / float(VAPOR_SHELLS);
    vec3 e1 = normalize(abs(v.z) < 0.9 ? cross(v, vec3(0.0, 0.0, 1.0)) : cross(v, vec3(1.0, 0.0, 0.0)));
    vec3 e2 = cross(v, e1);
    float zz = dot(vRel, -v);
    // billows (big, slow) carrying wisps (small, fast), all moving aft with the air; mildly stretched along the flow
    // strongly stretched along the flow: fine striations racing aft rather than round lumps
    vec3 qb = vec3(dot(vRel, e1) * 0.22, dot(vRel, e2) * 0.22, zz * 0.06 - time * 2.5) + vec3(seed, seed * 0.7, 0.0);
    vec3 qw = vec3(dot(vRel, e1) * 0.90, dot(vRel, e2) * 0.90, zz * 0.16 - time * 7.0) + vec3(seed * 1.3, 2.0, 5.0);
    // (3 + 2 octaves: the full 4-octave fbm twice on 10 shells cost ~11 ms a frame, 45 -> 30 fps, 10-15 test)
    float billow = (fxNoise(qb) * 0.57 + fxNoise(qb * 2.07 + 11.3) * 0.29 + fxNoise(qb * 4.3 + 5.1) * 0.14);
    float wisp = fxNoise(qw) * 0.67 + fxNoise(qw * 2.1 + 3.7) * 0.33;
    float n = billow * 0.8 + wisp * 0.3;
    // outer shells and the trailing end break up first: a soft, ragged boundary, dense core near the wall and shoulder
    float lo = 0.18 + 0.30 * f + 0.25 * smoothstep(0.3, 1.2, uPix);
    // the noise also eats into the edges of the collar: no straight line where it starts or ends
    float edge = smoothstep(0.0, 0.55, wPix + (billow - 0.5) * 0.35);
    float dens = smoothstep(lo, lo + 0.45, n) * vWeight * edge * wPix;
    // fast flicker of the whole collar (the flow fluctuates around Mach 1)
    float flick = 0.82 + 0.18 * fxNoise(vec3(time * 6.0, seed, 3.0));
    dens *= flick;
    float alpha = clamp(dens * fx.vapor.y * 1.0 / float(VAPOR_SHELLS), 0.0, 0.3);
    if (alpha < 0.003) discard;
    // bright white droplets in the sun: strong sky ambient, the sun scattered forwards (Henyey-Greenstein g 0.55),
    // the inner shells a little shaded by the outer ones, the side away from the sun a little grey
    vec3 sun = normalize(fx.vapSun.xyz);
    vec3 viewDir = normalize(vWorld);
    // (forward scattering capped: unbounded, looking towards the sun it burnt to a white lamp, 10-15 booster test)
    float g = 0.4;
    float cosT = dot(viewDir, sun);
    float phase = min((1.0 - g * g) / pow(1.0 + g * g - 2.0 * g * cosT, 1.5), 2.5);
    float lit = clamp(dot(normalize(vNormal), sun) * 0.5 + 0.6, 0.0, 1.0);
    float shade = mix(0.78, 1.0, f);
    vec3 col = (vec3(0.80, 0.85, 0.92) * 0.75 + vec3(1.0, 0.97, 0.92) * (0.3 + 0.2 * phase) * lit) * shade * fx.vapor.x;
    if (any(isnan(col)) || isnan(alpha)) discard;
    outColor = vec4(col * alpha, alpha);
}
";

    // the transonic vapour cloud of one vehicle (Vapor.Field): a table of the condensed water's extinction (1/m) round the
    // vehicle's axis, computed from the flow over its real hull, raymarched inside a closed proxy cylinder.
    // Per volume, VOL_STRIDE anchors from fx.vapSun.w:
    // a[0].posVehicle = tip (camera relative, the end facing the flow) + x0; a[0].normalKey = downstream axis + x1
    // a[1].posVehicle = grid radius, hull radius (occluder), nose length (0 = blunt end), seed; a[1].normalKey = airspeed
    // then floats: hull radius per column (NX), extinction (NX x NR, column after column)
    // CONE_SLICES instances per volume: each marches one depth slice of the ray and writes the depth of its near end, so
    // whatever the scene has in front of a slice hides it
    public const string VaporConeVert = @"
layout(location = 0) out vec3 vWorld;
layout(location = 1) out vec3 vNormal;
layout(location = 2) out flat int vSlice;
// clip z, w of this vertex and of the camera's own position: along a ray from the camera both are linear in the distance,
// so the fragment shader gets any point's depth without the camera matrix
layout(location = 3) out vec2 vClipZW;
layout(location = 4) out flat vec2 vEyeZW;
layout(location = 5) out flat int vBase;

const int AROUND = 32;
const int RINGS = 4;
const int CONE_SLICES = 4;
const int VOL_STRIDE = 202;

void main()
{
    int local = gl_InstanceIndex;
    int base = int(fx.vapSun.w + 0.5) + VOL_STRIDE * (local / CONE_SLICES);
    vBase = base;
    vSlice = local % CONE_SLICES;
    FxAnchor a0 = fxa.a[base];
    FxAnchor a1 = fxa.a[base + 1];
    vec3 c = a0.posVehicle.xyz;
    vec3 down = normalize(a0.normalKey.xyz);
    float z0 = a0.posVehicle.w, z1 = a0.normalKey.w;
    float R = a1.posVehicle.x;
    vec3 e1 = normalize(abs(down.z) < 0.9 ? cross(down, vec3(0.0, 0.0, 1.0)) : cross(down, vec3(1.0, 0.0, 0.0)));
    vec3 e2 = cross(down, e1);
    int q = gl_VertexIndex / 6, k = gl_VertexIndex % 6;
    float du = (k == 1 || k == 2 || k == 4) ? 1.0 : 0.0;
    float dv = (k == 2 || k == 4 || k == 5) ? 1.0 : 0.0;
    vec3 p, n;
    if (q < AROUND * RINGS)
    {
        int ring = q / AROUND, seg = q % AROUND;
        float ang = (float(seg) + dv) / float(AROUND) * 6.2831853;
        vec3 radial = e1 * cos(ang) + e2 * sin(ang);
        p = c + down * mix(z0, z1, (float(ring) + du) / float(RINGS)) + radial * R;
        n = radial;
    }
    else
    {
        int qc = q - AROUND * RINGS;
        int cap = qc / AROUND, seg = qc % AROUND;
        n = cap == 0 ? -down : down;
        float a0r = float(seg) / float(AROUND) * 6.2831853, a1r = float(seg + 1) / float(AROUND) * 6.2831853;
        // one triangle per segment (the second three vertices collapse)
        int kk = k < 3 ? k : 0;
        vec3 rim0 = e1 * cos(a0r) + e2 * sin(a0r), rim1 = e1 * cos(a1r) + e2 * sin(a1r);
        p = c + down * (cap == 0 ? z0 : z1) + (kk == 0 ? vec3(0.0) : (kk == 1 ? rim0 : rim1) * R);
    }
    vWorld = p;
    vNormal = n;
    gl_Position = global.camera.viewProjection * vec4(p, 1.0);
    vClipZW = gl_Position.zw;
    vEyeZW = (global.camera.viewProjection * vec4(0.0, 0.0, 0.0, 1.0)).zw;
}
";

    public const string VaporConeFrag = @"
layout(location = 0) in vec3 vWorld;
layout(location = 1) in vec3 vNormal;
layout(location = 2) in flat int vSlice;
layout(location = 3) in vec2 vClipZW;
layout(location = 4) in flat vec2 vEyeZW;
layout(location = 5) in flat int vBase;

layout(location = 0) out vec4 outColor;

const int CONE_SLICES = 4;
const int NX = 64;
const int NR = 24;

// float k of the volume's data (after its two header anchors)
float volGet(int base, int k)
{
    FxAnchor a = fxa.a[base + 2 + k / 8];
    int j = k % 8;
    vec4 v = j < 4 ? a.posVehicle : a.normalKey;
    return v[j % 4];
}

float hullAt(int base, float fx_)
{
    int i = clamp(int(floor(fx_)), 0, NX - 2);
    return mix(volGet(base, i), volGet(base, i + 1), clamp(fx_ - float(i), 0.0, 1.0));
}

// the computed extinction (1/m) at column fx_, row fr (bilinear)
float gridAt(int base, float fx_, float fr)
{
    int i = clamp(int(floor(fx_)), 0, NX - 2);
    int j = clamp(int(floor(fr)), 0, NR - 2);
    float tx = clamp(fx_ - float(i), 0.0, 1.0), ty = clamp(fr - float(j), 0.0, 1.0);
    float s00 = volGet(base, NX + i * NR + j), s01 = volGet(base, NX + i * NR + j + 1);
    float s10 = volGet(base, NX + (i + 1) * NR + j), s11 = volGet(base, NX + (i + 1) * NR + j + 1);
    return mix(mix(s00, s01, ty), mix(s10, s11, ty), tx);
}

// extinction at a point: the physics table, with turbulent detail carried aft by the flow (the noise only modulates
// what the flow computation put there - it never adds vapour where the air is not cold enough)
float vaporAt(int base, vec3 x, vec3 c, vec3 D, vec3 e1, vec3 e2, float z0, float z1, float R, float seed, float scroll, bool detail)
{
    vec3 rel = x - c;
    float z = dot(rel, D);
    if (z <= z0 || z >= z1) return 0.0;
    vec3 rv = rel - D * z;
    float r = length(rv);
    if (r >= R) return 0.0;
    float fxc = (z - z0) / (z1 - z0) * float(NX - 1);
    if (r < hullAt(base, fxc) * 0.98) return 0.0;
    float s = gridAt(base, fxc, r / R * float(NR - 1));
    if (s <= 1e-5 || !detail) return s;
    vec3 q = vec3(dot(rv, e1), dot(rv, e2), z - scroll);
    float n = fxNoise(q * vec3(0.35, 0.35, 0.18) + vec3(seed)) * 0.6 + fxNoise(q * vec3(1.1, 1.1, 0.5) + vec3(seed * 1.7, 3.0, 1.0)) * 0.4;
    return s * (0.35 + 1.3 * n);
}

void main()
{
    float time = fx.header.x;
    int base = vBase;
    FxAnchor a0 = fxa.a[base];
    FxAnchor a1 = fxa.a[base + 1];
    vec3 c = a0.posVehicle.xyz;
    vec3 D = normalize(a0.normalKey.xyz);
    float z0 = a0.posVehicle.w, z1 = a0.normalKey.w;
    float R = a1.posVehicle.x, r0 = a1.posVehicle.y, Ln = a1.posVehicle.z, seed = a1.posVehicle.w;
    float airspeed = a1.normalKey.x;
    vec3 S = normalize(fx.vapSun.xyz);
    // turbulent lumps carried aft at a share of the airspeed
    float scroll = time * airspeed * 0.35;
    vec3 e1 = normalize(abs(D.z) < 0.9 ? cross(D, vec3(0.0, 0.0, 1.0)) : cross(D, vec3(1.0, 0.0, 0.0)));
    vec3 e2 = cross(D, e1);
    vec3 rd = normalize(vWorld);
    vec3 oc = -c;
    vec3 oL = vec3(dot(oc, e1), dot(oc, e2), dot(oc, D));
    vec3 dL = vec3(dot(rd, e1), dot(rd, e2), dot(rd, D));
    bool inside = (oL.x * oL.x + oL.y * oL.y < R * R) && oL.z > z0 && oL.z < z1;
    // always from the far side of the proxy (it exists whether the camera is inside or out)
    if (dot(vNormal, -rd) > 0.0) discard;
    float tFrag = length(vWorld);
    if (fx.header.w < 0.0) { outColor = vec4(0.25, 0.0, 0.25, 0.25); return; }
    float tOut = tFrag;
    float tIn = 0.0;
    float a2 = dL.x * dL.x + dL.y * dL.y;
    float b2 = 2.0 * (oL.x * dL.x + oL.y * dL.y);
    if (!inside)
    {
        float cc = oL.x * oL.x + oL.y * oL.y - R * R;
        float disc = b2 * b2 - 4.0 * a2 * cc;
        float tc = (a2 > 1e-8 && disc > 0.0) ? (-b2 - sqrt(disc)) / (2.0 * a2) : (cc < 0.0 ? 0.0 : 1e9);
        float ts = abs(dL.z) > 1e-6 ? min((z0 - oL.z) / dL.z, (z1 - oL.z) / dL.z) : ((oL.z > z0 && oL.z < z1) ? 0.0 : 1e9);
        tIn = max(max(tc, ts), 0.0);
    }
    // the hull hides what is behind it: the ray walked against the computed hull radius per column (a fixed cylinder
    // of the widest radius hid fog that should show and drew arcs, user 10-24); flaps, fins and anything else in front
    // are the depth test's job
    float tHull = 1e9;
    {
        float dh = max(0.3, (tOut - tIn) / 96.0);
        for (int i = 0; i < 96; i++)
        {
            float t = tIn + (float(i) + 0.5) * dh;
            if (t > tOut) break;
            vec3 x = rd * t;
            float z = dot(x - c, D);
            vec3 rv = (x - c) - D * z;
            if (z > z0 && z < z1 && length(rv) < hullAt(base, (z - z0) / (z1 - z0) * float(NX - 1)) * 0.98) { tHull = t; break; }
        }
    }
    tOut = min(tOut, tHull);
    if (tOut <= tIn) discard;
    // fixed steps in metres on a grid along the ray (the same in every slice)
    const int MAXSTEPS = 40;
    float dt = max(0.4, (tOut - tIn) / float(MAXSTEPS * CONE_SLICES - 4));
    float jitter = fract(52.9829189 * fract(dot(gl_FragCoord.xy + vec2(fract(time * 13.0) * 64.0), vec2(0.06711056, 0.00583715))));
    float sigmaScale = fx.vapor.y;
    float g = 0.4;
    float phase = min((1.0 - g * g) / pow(1.0 + g * g - 2.0 * g * dot(rd, S), 1.5), 2.5);
    vec3 sunPerp = S - D * dot(S, D);
    sunPerp = length(sunPerp) > 1e-4 ? normalize(sunPerp) : e1;
    vec3 col = vec3(0.0);
    float T = 1.0;
    // this instance's depth slice of [tIn, tOut] (slice 0 = the far one, drawn first)
    int sk = CONE_SLICES - 1 - vSlice;
    float sA = tIn + (tOut - tIn) * float(sk) / float(CONE_SLICES);
    float sB = tIn + (tOut - tIn) * float(sk + 1) / float(CONE_SLICES);
    vec2 zwA = vEyeZW + (vClipZW - vEyeZW) * (max(sA, 0.3) / tFrag);
    gl_FragDepth = clamp(zwA.x / zwA.y, 0.0, 1.0);
    float t0 = (floor(sA / dt) + jitter) * dt;
    float shadowLen = 3.0;
    for (int i = 0; i < MAXSTEPS; i++)
    {
        float t = t0 + float(i) * dt;
        if (t < sA) continue;
        if (t >= sB) break;
        vec3 x = rd * t;
        float sig = vaporAt(base, x, c, D, e1, e2, z0, z1, R, seed, scroll, true) * sigmaScale;
        if (sig <= 1e-5) continue;
        vec3 rv = (x - c) - D * dot(x - c, D);
        vec3 rh = length(rv) > 1e-4 ? normalize(rv) : e1;
        // self-shadowing: the fog between this point and the sun (one look towards it); the hull's shadow away from it
        float sigSun = vaporAt(base, x + S * shadowLen, c, D, e1, e2, z0, z1, R, seed, scroll, false) * sigmaScale;
        float sunT = exp(-sigSun * shadowLen * 1.5);
        float lit = smoothstep(-0.5, 0.3, dot(rh, sunPerp)) * sunT;
        // cloud-like white at the luminance of KSA's cloud deck: sky light plus the sun on the lit side
        vec3 light = vec3(0.74, 0.80, 0.88) * (0.32 + 0.12 * sunT) + vec3(1.0, 0.97, 0.93) * (0.52 + 0.08 * min(phase, 2.0)) * lit;
        float a = 1.0 - exp(-sig * dt);
        col += T * a * light;
        T *= 1.0 - a;
        if (T < 0.03) break;
    }
    if (T > 0.999) discard;
    float alpha = clamp(1.0 - T, 0.0, 0.95);
    col *= fx.vapor.x;
    if (any(isnan(col)) || isnan(alpha)) discard;
    outColor = vec4(col, alpha);
}
";
}
