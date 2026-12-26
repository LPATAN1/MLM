namespace KittenPlasma;

/// <summary>
/// The re-entry gas (12-23, from SpaceX's own pictures: Flight 16 at 86.3 km / 26 834 km/h, the flap views of the V3 flights): one smooth band of
/// glowing gas lying on the side that meets the air - almost white on the wall, then salmon, pink, magenta and a faint violet several metres off -
/// that wraps round the flaps and the nose, leaves the hull at its edges and trails away behind. Raymarched as a volume in the half-size pass
/// (PadHalf), every ray ended by the scene's own depth. It replaces the part meshes drawn again and stretched downstream: those dragged the tanks,
/// COPVs and stringers INSIDE the ship out through its skin (user 12-23).
/// The vehicle is known by a map seen along the flow (ReentryMap): for each cell across it, the height of the first and the last wall, the distance
/// to the silhouette's edge (negative inside) and how squarely the wall meets the air. Only what the air can see is in it.
/// Anchors a vehicle: 4 of header, then the map, 4 cells an anchor (4 halves a cell).
/// </summary>
internal static class ReentryShaders
{
    public const string Vert = @"
layout(location = 0) out vec3 vWorld;
layout(location = 1) out flat int vBase;
layout(location = 2) out flat vec3 vN;
layout(location = 3) out vec2 vClipZW;
layout(location = 4) out flat vec2 vEyeZW;

void main()
{
    int b = int(fx.ribbon.x + 0.5) + gl_InstanceIndex * int(fx.ribbon.y + 0.5);
    vBase = b;
    vec4 O = fxa.a[b].posVehicle, U = fxa.a[b].normalKey, V = fxa.a[b + 1].posVehicle, F = fxa.a[b + 1].normalKey, Z = fxa.a[b + 2].posVehicle;
    const int idx[36] = int[36](0,1,3, 0,3,2, 4,6,7, 4,7,5, 0,4,5, 0,5,1, 2,3,7, 2,7,6, 0,2,6, 0,6,4, 1,5,7, 1,7,3);
    int k = idx[gl_VertexIndex], f = gl_VertexIndex / 6;
    vN = f == 0 ? -F.xyz : f == 1 ? F.xyz : f == 2 ? -V.xyz : f == 3 ? V.xyz : f == 4 ? -U.xyz : U.xyz;
    vec3 p = O.xyz + U.xyz * ((k & 1) != 0 ? U.w : -U.w) + V.xyz * ((k & 2) != 0 ? V.w : -V.w) + F.xyz * ((k & 4) != 0 ? Z.y : Z.x);
    vWorld = p;
    gl_Position = global.camera.viewProjection * vec4(p, 1.0);
    vClipZW = gl_Position.zw;
    vEyeZW = (global.camera.viewProjection * vec4(0.0, 0.0, 0.0, 1.0)).zw;
}
";

    public const string Frag = @"
layout(location = 0) in vec3 vWorld;
layout(location = 1) in flat int vBase;
layout(location = 2) in flat vec3 vN;
layout(location = 3) in vec2 vClipZW;
layout(location = 4) in flat vec2 vEyeZW;

layout(location = 0) out vec4 outColor;

const int NU = 128, NV = 64;

vec4 cell(int i, int j)
{
    int k = clamp(j, 0, NV - 1) * NU + clamp(i, 0, NU - 1);
    FxAnchor c = fxa.a[vBase + 4 + (k >> 2)];
    vec4 w = (k & 2) != 0 ? c.normalKey : c.posVehicle;
    uvec2 h = floatBitsToUint((k & 1) != 0 ? w.zw : w.xy);
    return vec4(unpackHalf2x16(h.x), unpackHalf2x16(h.y));
}

// x first wall the air meets (height along the flow), y last wall, z distance to the edge (< 0 inside), w how squarely the wall meets the air
vec4 hullMap(vec2 a, vec2 ext)
{
    vec2 g = (a / ext * 0.5 + 0.5) * vec2(NU, NV) - 0.5;
    ivec2 i = ivec2(floor(g));
    vec2 f = g - vec2(i);
    return mix(mix(cell(i.x, i.y), cell(i.x + 1, i.y), f.x), mix(cell(i.x, i.y + 1), cell(i.x + 1, i.y + 1), f.x), f.y);
}

void main()
{
    vec3 rd = normalize(vWorld);
    if (dot(vN, rd) <= 0.0) discard;                       // only the box's far faces: once a pixel, the eye inside it or not
    vec4 O = fxa.a[vBase].posVehicle, U = fxa.a[vBase].normalKey, V = fxa.a[vBase + 1].posVehicle, F = fxa.a[vBase + 1].normalKey;
    vec4 Z = fxa.a[vBase + 2].posVehicle, K = fxa.a[vBase + 2].normalKey;
    float I = O.w, rb = F.w, wake = Z.z, seed = Z.w, D = K.x, fast = K.y, soak = K.z;
    vec2 ext = vec2(U.w, V.w);
    // the ray in the flow's frame: across, across, against the flow
    vec3 o = vec3(dot(-O.xyz, U.xyz), dot(-O.xyz, V.xyz), dot(-O.xyz, F.xyz)), r = vec3(dot(rd, U.xyz), dot(rd, V.xyz), dot(rd, F.xyz));
    vec3 lo = vec3(-ext, Z.x), hi = vec3(ext, Z.y);
    vec3 ir = 1.0 / (r + vec3(equal(r, vec3(0.0))) * 1e-7), ta = (lo - o) * ir, tb = (hi - o) * ir;
    vec3 t0v = min(ta, tb), t1v = max(ta, tb);
    float t0 = max(max(t0v.x, t0v.y), max(t0v.z, 0.05)), t1 = min(t1v.x, min(t1v.y, t1v.z));
    float hit = 1e9;
#ifdef PAD_SCENE
    float zs = padScene(ivec2(gl_FragCoord.xy), fx.padQ.y);
    if (zs > 0.0)
    {
        vec2 dz = vClipZW - vEyeZW;
        float k = (zs * vEyeZW.y - vEyeZW.x) / (dz.x - zs * dz.y);
        if (k > 0.0) hit = k * length(vWorld);
    }
#endif
    bool solid = hit < t1 && hit > t0;
    t1 = min(t1, hit);
    if (t1 <= t0) discard;
    // colours: hot next to the wall, the layer, its outskirts. Slower than orbital speed the violet and the pink go and orange stays
    vec3 hot = fx.colors[1].rgb * mix(vec3(1.0, 0.72, 0.45), vec3(1.0), fast), mid = mix(vec3(1.0, 0.36, 0.10) * dot(fx.colors[0].rgb, vec3(0.4)), fx.colors[0].rgb, fast), far = mix(mid * 0.5, fx.colors[5].rgb, fast);
    float time = fx.header.x;
    float jit = fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715))));
    vec3 col = vec3(0.0);
    float t = t0, cover = 0.0;
    float dtNow = 0.0;
    float across = length(r.xy) + 0.16 * abs(r.z);         // how fast the ray crosses the sheet (which itself leans a little)
    for (int i = 0; i < 56 && t < t1; i++)
    {
        vec3 p = o + r * t;
        vec4 m = hullMap(p.xy, ext);
        float d = m.z, h = p.z - m.x, x = 0.0, q = 1.0, dist = 0.0, inBody = 1.0;
        if (d > 0.0)
        {
            if (h > 0.0) dist = length(vec2(d, h));
            else x = -h;
        }
        else if (p.z >= m.y)
        {
            // over the first wall - or between the walls, where a ray can only be in a hollow of the body: no gas in there (the engine
            // bay seen from behind was half full of it, cut straight across, user 12-23)
            dist = h > 0.0 ? h * mix(m.w, 1.0, 0.7) : min(-h, p.z - m.y);
            inBody = h < 0.0 ? exp(h / (0.12 * D)) : 1.0;
        }
        else x = m.y - p.z;
        bool behind = x > 0.0;
        float size = D, back = 0.0;
        if (behind)
        {
            // the sheet leaving the edge: straight back at first, a little outward, then closing in behind the body
            float s = x / rb, off = rb * (0.10 * (1.0 - exp(-1.5 * s)) - 0.16 * max(s - 1.6, 0.0));
            dist = abs(d - max(off, -0.93 * rb));
            back = d > 0.0 ? smoothstep(0.0, 0.55 + 1.2 * d / rb, s) : 1.0;        // the gas in front and the sheet are one: no step where the first wall ends
            size = D * mix(1.0, 0.80 + 0.22 * s, back);
            q = 0.58 * exp(-s * 1.15) + 0.05 * exp(-x / wake * 3.2);
            q = mix(0.92, q / (1.0 + 0.30 * s), back);
            // right behind the body the gas is thin and dark: the lee side stays steel (only the sheet off its edges glows)
            if (d < 0.0) q *= mix(0.05 + 0.95 * smoothstep(1.0, 3.5, s), 1.0, exp(d / (0.45 * D)));
        }
        else q = d > 0.0 ? 0.92 : 0.45 + 0.55 * m.w * m.w;                  // brightest where the wall meets the air squarely
        q *= inBody;
        q *= 1.0 + 0.45 * exp(-(abs(d) + max(h, 0.0)) / (0.16 * rb));                           // and round the edges (flaps, nose: small radius, more heating)
        float e = dist / size;
        float dt = clamp(0.40 * dist + 0.12 * size, 0.30 * D, 1.6 * rb);
        // along the sheet nothing changes for metres: long steps there, or a ray looking up the wake from behind spends them all before it
        // reaches the bright gas in front (a black halo round the ship, user 12-23). Shorter again as the first wall comes near
        if (behind) dt = max(dt, min((0.40 * dist + size * mix(0.35, 0.12, min(across, 1.0))) / across, 0.22 * rb + 0.30 * x));
        dt = max(dt, (t1 - t) / float(72 - i)) * (i == 0 ? jit + 0.02 : 1.0);
        dt = min(dt, t1 - t + 1e-4);
        if (e < 9.0)
        {
            // smooth on the hull (that is how it looks: no streaks); torn into long strands behind it
            float n = fxNoise(vec3(p.xy * (2.6 / rb), p.z * (0.30 / rb) + time * 5.0) + seed);
            float n2 = fxNoise(vec3(p.xy * (6.5 / rb), p.z * (0.55 / rb) + time * 9.0) + seed * 1.7);
            q *= mix(0.90 + 0.20 * n, 0.45 + 0.8 * n + 0.3 * n2, clamp(x / rb * 0.8, 0.0, 0.85));
            // nothing may end on the box: it fades out well before its walls
            vec2 w = 1.0 - smoothstep(vec2(0.80), vec2(0.99), abs(p.xy) / ext);
            q *= w.x * w.y * smoothstep(Z.x, Z.x + 0.30 * wake, p.z) * (1.0 - smoothstep(0.75, 1.0, (p.z - m.x) / max(Z.y - m.x, 1e-3)));
            q *= 1.0 - smoothstep(5.0, 9.0, e);
            vec3 c = hot * (0.62 * I * I * exp(-2.4 * e)) + mid * (0.26 * exp(-0.85 * e)) + far * (mix(0.10, 0.05, back) * exp(-0.48 * e));
            col += c * (q * dt / D);
            cover += q * dt / D * (0.35 * exp(-1.0 * e) + 0.05 * exp(-0.4 * e));
        }
        t += dt;
    }
    float gain = pow(I, 1.4) * fx.ribbon.w * (0.985 + 0.015 * sin(time * 17.0 + seed));
    col *= gain;
    if (solid)
    {
        // its light on the hull (the steel beside the gas turns pink in every picture), and the edges still red-hot after it
        vec3 p = o + r * hit;
        vec4 m = hullMap(p.xy, ext);
        float on = smoothstep(m.y - 1.2, m.y - 0.6, p.z) * (1.0 - smoothstep(m.x + 0.6, m.x + 1.2, p.z)) * (1.0 - smoothstep(0.3, 1.0, m.z));
        float lee = 1.0 - smoothstep(0.25, 0.75, (p.z - m.y) / max(m.x - m.y, 1e-3));
        float edge = exp(-abs(m.z) / (0.30 * rb));
        col += on * (mid * (0.8 * I) + hot * (0.5 * I * I)) * gain * mix(0.02 + 0.09 * edge, 0.12 * edge, lee);
        col += on * vec3(1.0, 0.20, 0.025) * (0.9 * soak * soak * exp(-abs(m.z) / (0.05 * rb)));
    }
    if (any(isnan(col)) || any(isinf(col))) discard;
    float a = 0.55 * (1.0 - exp(-cover * gain * 1.5));
    if (max(col.r, max(col.g, col.b)) < 0.0004) discard;
    outColor = vec4(col, max(a, 0.0025));
}
";
}
