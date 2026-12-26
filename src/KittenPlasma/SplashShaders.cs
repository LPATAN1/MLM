namespace KittenPlasma;

/// <summary>
/// The hot staging (12-23, fifth version; user: 'parecen PNGs ... algo profesional, que la gente se quede flipando'). The gas is SIMULATED now
/// (tools/hotstage/sim.py: flow equations on a grid, once, offline) and played back as volume textures (HotStageVolume), lit here:
/// 1 the ship's engines chilling: cold gas out of the ring in uneven jets that swell and curl, lit by the Sun through its own thickness, the
///   stack's shadow through it;
/// 2 the ship lights: a flash, the blast sweeps the cloud away into a torn ring;
/// 3 fire: sheets of flame that roll up and tear, their light on the gas around and on the steel (ship, booster, grid fins);
/// 4 the ship leaves: the fire dies with its jets, the cloud drifts off and thins out. Ice shaken loose flies out all along.
/// Between two frames of the simulation the gas is carried along its own stored speed (no double images); below the grid's cells a tiling
/// noise that travels with the gas eats into the edges. Premultiplied over the scene, in the half-size pass (PadHalf).
/// </summary>
internal static class SplashShaders
{
    public const int Slices = 6;

    public const string Vert = @"
layout(location = 0) out vec3 vWorld;
layout(location = 1) out flat vec3 vC;
layout(location = 2) out flat vec3 vE1;
layout(location = 3) out flat vec3 vE2;
layout(location = 4) out flat vec3 vUp;
layout(location = 5) out flat float vShip;
layout(location = 6) out flat int vSlice;
layout(location = 7) out vec2 vClipZW;
layout(location = 8) out flat vec2 vEyeZW;

const vec3 BOX = vec3(160.0, 160.0, 80.0);   // half extents: across, across, along
const float OFF = 0.0;

void main()
{
    int scount = int(fx.scorch.x + 0.5);
    int sbase = int(fx.scorch.y + 0.5);
    int first = -1;
    float shipH = 1e9;
    for (int j = 0; j < scount; j++)
    {
        FxAnchor s1 = fxa.a[sbase + j * 2 + 1];
        if (s1.posVehicle.w > 0.02) { if (first < 0) first = j; }
    }
    // (the phases' record, HotStageScorch.Phase: the cold gas before the ship lights and what is still flying off after)
    vec4 ph = fxa.a[sbase + 46].normalKey;
    if (first < 0 && scount > 0 && ph.x > 0.01) first = 0;
    if (first < 0) { gl_Position = vec4(0.0, 0.0, -2.0, 1.0); return; }
    FxAnchor f0 = fxa.a[sbase + first * 2];
    FxAnchor f1 = fxa.a[sbase + first * 2 + 1];
    vec3 up = normalize(fx.boosterUp.xyz);
    vec3 e1 = normalize(f1.posVehicle.xyz - up * dot(f1.posVehicle.xyz, up));
    vec3 e2 = cross(up, e1);
    float apex = f1.normalKey.w;
    vec3 apexP = f1.normalKey.xyz + up * apex;
    if (shipH > 1e8) shipH = 1.0;
    // the ship's aft end: just above its lowest burning exit
    for (int j = 0; j < scount; j++)
    {
        FxAnchor s0 = fxa.a[sbase + j * 2];
        FxAnchor s1 = fxa.a[sbase + j * 2 + 1];
        if (s1.posVehicle.w <= 0.02) continue;
        shipH = min(shipH, dot(s0.posVehicle.xyz - apexP, up));
    }
    vec3 C = apexP + up * OFF;
    const int idx[36] = int[36](0,1,3, 0,3,2, 4,6,7, 4,7,5, 0,4,5, 0,5,1, 2,3,7, 2,7,6, 0,2,6, 0,6,4, 1,5,7, 1,7,3);
    int k = idx[gl_VertexIndex];
    vec3 c = vec3((k & 1) != 0 ? 1.0 : -1.0, (k & 2) != 0 ? 1.0 : -1.0, (k & 4) != 0 ? 1.0 : -1.0) * BOX;
    vec3 p = C + e1 * c.x + e2 * c.y + up * c.z;
    vWorld = p;
    vC = C; vE1 = e1; vE2 = e2; vUp = up;
    // (the plumes' records stay where they first burned, for the marks: the ship's real height comes apart)
    vShip = fx.boosterUp.w > 0.0 ? fx.boosterUp.w - 0.25 : shipH - 0.25;
    vSlice = gl_InstanceIndex;
    // (the eye is at the origin: KSA's own shaders say cameraPosition = vec3(0))
    gl_Position = global.camera.viewProjection * vec4(p, 1.0);
    vClipZW = gl_Position.zw;
    vEyeZW = (global.camera.viewProjection * vec4(0.0, 0.0, 0.0, 1.0)).zw;
}
";

    public const string Frag = @"
layout(set = 8, binding = 2) uniform sampler3D coldVol;     // the simulated cold gas: frames one after another in z (r sqrt density, g speed)
layout(set = 8, binding = 3) uniform sampler3D fireVol;     // the simulated fire (r heat, g speed)
layout(set = 8, binding = 4) uniform sampler3D fineVol;     // tiling noise (r billows, g clouds)

layout(location = 0) in vec3 vWorld;
layout(location = 1) in flat vec3 vC;
layout(location = 2) in flat vec3 vE1;
layout(location = 3) in flat vec3 vE2;
layout(location = 4) in flat vec3 vUp;
layout(location = 5) in flat float vShip;
layout(location = 6) in flat int vSlice;
layout(location = 7) in vec2 vClipZW;
layout(location = 8) in flat vec2 vEyeZW;

layout(location = 0) out vec4 outColor;

const vec3 BOX = vec3(160.0, 160.0, 80.0);
#ifdef PAD_SCENE
const int SLICES = 1;        // the scene's own depth ends each ray: one go
const int STEPS = 112;
#else
const int SLICES = 6;
const int STEPS = 30;        // at most, per slice
#endif
const int MAXJ = 12;
const float RING = 4.45;     // the hot-staging ring's radius (the dome's rim inside it)

// the simulation's grids (tools/hotstage: half extents, frames, seconds a frame; x = half * sinh(WARP u) / sinh(WARP))
const float WARP = 2.6, SWARP = 6.6947, FASTEST = 180.0;
const vec3 COLDH = vec3(116.0, 116.0, 50.0), FIREH = vec3(52.0, 52.0, 28.0);
const float COLDN = 32.0, COLDS = 0.075, COLDZ = 64.0, FIREN = 42.0, FIRES = 0.03125, FIREZ = 48.0, LOOP0 = 14.0;
const float FIRERATE = 0.80;  // played a little slower than it was: at 45 pictures a second the real speed only jumps

vec2 frameAt(sampler3D v, vec3 p, vec3 H, float N, float NZ, float i)
{
    vec3 u = asinh(p / H * SWARP) * (0.5 / WARP) + 0.5;
    if (any(greaterThan(abs(u - 0.5), vec3(0.5)))) return vec2(0.0);
    u.z = (i + clamp(u.z, 0.5 / NZ, 1.0 - 0.5 / NZ)) / N;
    return textureLod(v, u, 0.0).rg;
}

// between two frames the gas flies on at its own speed
float played(sampler3D v, vec3 p, vec3 H, float N, float NZ, float i, float j, float f, float dtf)
{
    vec3 dir = p / max(length(p), 0.5);
    float sp = mix(frameAt(v, p, H, N, NZ, i).g, frameAt(v, p, H, N, NZ, j).g, f) * FASTEST * dtf;
    return mix(frameAt(v, p - dir * sp * f, H, N, NZ, i).r, frameAt(v, p + dir * sp * (1.0 - f), H, N, NZ, j).r, f);
}

// where the cold gas at p was before the blast pushed it (xyz) and how much denser it is now (w)
vec4 swept(vec3 p, float shellR, float grow)
{
    float ds = length(p), gain = 1.0;
    vec3 q = p;
    if (shellR > 0.0)
    {
        float x = ds / shellR;
        if (x < 1.0) { q = p * pow(max(x, 1e-3), 1.7); gain = (1.0 + 1.3 * smoothstep(0.55, 0.97, x)) * smoothstep(0.10, 0.62, x); }
    }
    return vec4(q / grow, gain);
}

// burning methalox: ONE golden light, added up along the ray (the eye, not the gas, turns the thick of it white); a little paler where it is
// hottest, and the thin gas far out in the Raptor plume's own violet blue (KJ_Methalox_Med)
const vec3 GOLD = vec3(1.0, 0.40, 0.095), HOT = vec3(1.0, 0.68, 0.36), VIOLET = vec3(0.50, 0.42, 1.0);

float domeH(float rr) { return -0.11 * min(rr, 4.4) * min(rr, 4.4); }

// detail that swells with the cloud: every parcel flies straight on, so all of it grows at the same rate (no combing in any direction)
// (foot: the size of one look, metres: finer detail than that is taken from the noise's averaged copies, or it would sparkle)
float billows(vec3 p, float unit, float foot)
{
    vec3 q = p / unit;
    float l = log2(max(foot * 64.0 / unit, 0.01));
    return textureLod(fineVol, q, l).r * 0.46 + textureLod(fineVol, q.yzx * 2.3 + 0.37, l + 1.2).r * 0.33 + textureLod(fineVol, q.zxy * 5.3 + 0.71, l + 2.4).r * 0.21;
}

// the same for the steady fire: two such swelling patterns, each reborn while the other shows
float licks(vec3 p, float tt, float foot)
{
    float s = 0.0, unit0 = 1.45 * pow(length(p), 0.75);                      // (drawn out along the flight, four to one, as a shutter would: this gas does 150 m/s)
    for (int k = 0; k < 2; k++)
    {
        float ph = tt * 2.8 + 0.5 * float(k), c = fract(ph), unit = unit0 * (0.86 + 0.32 * c), l = log2(max(foot * 64.0 / unit, 0.01));
        vec3 q = p / unit + fract(floor(ph) * vec3(0.37, 0.61, 0.83) + 0.5 * float(k));
        // (bent by its own large eddies: tongues, not grains)
        vec2 b = textureLod(fineVol, q * 0.5, l - 1.0).gr - 0.5;
        q += vec3(b, b.x - b.y) * 0.32;
        float n = textureLod(fineVol, q, l).r * 0.50 + textureLod(fineVol, q.yzx * 1.7 + 0.3, l + 0.8).g * 0.28 + textureLod(fineVol, q.zxy * 4.1 + 0.1, l + 2.0).r * 0.22;
        s += n * (1.0 - abs(2.0 * c - 1.0));
    }
    return s;
}

#ifdef PAD_SCENE
#ifndef RAW_Z
#define RAW_Z(q) texelFetch(sceneDepth, q, 0).r
#endif
#endif

void main()
{
    outColor = vec4(0.0);
#ifndef PAD_SCENE
    gl_FragDepth = 0.0;
#endif
    int scount = int(fx.scorch.x + 0.5);
    int sbase = int(fx.scorch.y + 0.5);
    float time = mod(fx.header.x, 512.0);
    // (the ray through this pixel, one long along the view, and how it changes to the next: before any branch)
    vec3 vd = vWorld / max(vClipZW.y - vEyeZW.y, 1e-6), vdx = dFdx(vd), vdy = dFdy(vd);
    float px = 0.75 * length(vdx) / length(vd);
    // the ray from the eye in the box's frame (x, y across, z along, up towards the ship; 0 at the dome's apex)
    float tFrag = length(vWorld);
    vec3 rdW = vWorld / tFrag;
    vec3 ro = vec3(dot(-vC, vE1), dot(-vC, vE2), dot(-vC, vUp));
    vec3 rd = vec3(dot(rdW, vE1), dot(rdW, vE2), dot(rdW, vUp));
    vec3 inv = 1.0 / (abs(rd) + vec3(1e-6)) * sign(rd + vec3(1e-9));
    vec3 q0 = (-BOX - ro) * inv, q1 = (BOX - ro) * inv;
    vec3 tmin = min(q0, q1), tmax = max(q0, q1);
    float ta = max(max(max(tmin.x, tmin.y), tmin.z), 0.0);
    float tb = min(min(tmax.x, tmax.y), tmax.z);
    // one fragment a pixel: the far faces (they exist whether the eye is inside or out)
    if (tb <= ta || abs(tFrag - tb) > 0.004 * tb + 0.02) discard;
    // the jets in that frame: hit point, live strength, radius there
    vec4 jet[MAXJ];
    int nj = 0;
    float liveSum = 0.0, seed = 0.0;
    for (int j = 0; j < scount && nj < MAXJ; j++)
    {
        FxAnchor s0 = fxa.a[sbase + j * 2];
        float live = fxa.a[sbase + j * 2 + 1].posVehicle.w;
        if (live <= 0.02) continue;
        vec3 ex = s0.posVehicle.xyz - vC;
        vec2 xy = vec2(dot(ex, vE1), dot(ex, vE2));
        float gap = max(dot(ex, vUp) - domeH(length(xy)), 0.3);
        float r0 = int(floor(s0.posVehicle.w)) == 1 ? 1.148 : 0.641;
        jet[nj] = vec4(xy, live, r0 + gap * 0.42);
        if (nj == 0) seed = fract(s0.posVehicle.w) * 20.4;
        liveSum += live;
        nj++;
    }
    vec4 sunP = fxa.a[sbase + 46].posVehicle, ph = fxa.a[sbase + 46].normalKey;   // x cold gas 0..1, y its age, z since it stopped (< 0: still on), w since the ship lit (< 0: not yet)
    float sinceLit = ph.w;
    float power = clamp(liveSum / 2.0, 0.0, 1.0);
    bool cold = ph.x > 0.01, fire = power > 0.01;
    float flash = sinceLit >= 0.0 ? exp(-sinceLit * 7.0) * power : 0.0;
    if (!fire && !cold) discard;
    vec3 sun = vec3(dot(sunP.xyz, vE1), dot(sunP.xyz, vE2), dot(sunP.xyz, vUp));
    float sunXY = max(length(sun.xy), 1e-3);
    // the gas leaves through the ring's openings, then through the whole gap once the ship pulls away
    float ventTop = clamp(vShip, 0.75, 9.0), ventH = (ventTop - 1.9) * 0.5;
    // the blast
    float shellR = cold && sinceLit >= 0.0 ? 3.0 + 165.0 * (1.0 - exp(-sinceLit * 1.15)) : -1.0;
    float age = max(ph.y, 0.002), F = age / COLDS - 1.0, grow = 1.0, thin = 1.0;
    if (F < 0.0) { grow = max(age / COLDS, 0.05); F = 0.0; }
    if (F > COLDN - 1.001) { grow = 1.0 + (F - COLDN + 1.0) * COLDS * 0.30; thin = 1.0 / (grow * grow); F = COLDN - 1.001; }
    float ci = floor(F), cf = F - ci;
    if (ph.z >= 0.0) thin *= 1.0 - smoothstep(1.5, 5.0, ph.z);
    if (sinceLit >= 0.0) thin *= exp(-sinceLit * 1.05);
    // the fire's frames: from the ignition on, then round and round
    float ft = (sinceLit >= 0.0 ? min(sinceLit, 0.15) + max(sinceLit - 0.15, 0.0) * FIRERATE : time + 1.0) / FIRES - 1.0, fgrow = 1.0;
    if (ft < 0.0) { fgrow = max(ft + 1.0, 0.15); ft = 0.0; }
    if (ft >= LOOP0) ft = LOOP0 + mod(ft - LOOP0, FIREN - LOOP0);
    float fi = floor(ft), ff = ft - fi, fj = fi + 1.0 >= FIREN ? LOOP0 : fi + 1.0;
    // the sphere that holds all of it: nothing to march outside
    float RMAX = max(fire ? 50.0 : 0.0, cold ? min(max(12.0 + age * 150.0, shellR + 6.0), 158.0) : 0.0);
    float B = dot(ro, rd), D = B * B - (dot(ro, ro) - RMAX * RMAX);
    if (D <= 0.0) discard;
    float sD = sqrt(D);
    float t0 = ta;
    ta = max(ta, -B - sD);
    float tEnd = tb;
    tb = min(tb, -B + sD);
    bool solid = false;
    vec3 nrm = vec3(0.0);
#ifdef PAD_SCENE
    // whatever really stands there ends the ray: hull, ship, struts, grid fins
    float zs = padScene(ivec2(gl_FragCoord.xy), fx.padQ.y);
    if (zs > 0.0)
    {
        vec2 dz = vClipZW - vEyeZW;
        float k = (zs * vEyeZW.y - vEyeZW.x) / (dz.x - zs * dz.y);
        if (k > 0.0)
        {
            float hit = k * tFrag;
            solid = hit < tEnd;
            tEnd = min(tEnd, hit);
            if (solid && (power > 0.02))
            {
                // the wall's own slope, from the depth around it
                ivec2 m = textureSize(sceneDepth, 0) - 1, q = clamp(ivec2(gl_FragCoord.xy / fx.padQ.y), ivec2(1), m - 1), X = ivec2(1, 0), Y = ivec2(0, 1);
                vec3 ax = vdx * fx.padQ.y, ay = vdy * fx.padQ.y;
                float n0 = vEyeZW.x, zc = max(RAW_Z(q), 1e-9), xl = max(RAW_Z(q - X), 1e-9), xr = max(RAW_Z(q + X), 1e-9), yl = max(RAW_Z(q - Y), 1e-9), yr = max(RAW_Z(q + Y), 1e-9);
                vec3 P = vd * (n0 / zc);
                vec3 dX = abs(xl - zc) < abs(xr - zc) ? P - (vd - ax) * (n0 / xl) : (vd + ax) * (n0 / xr) - P;
                vec3 dY = abs(yl - zc) < abs(yr - zc) ? P - (vd - ay) * (n0 / yl) : (vd + ay) * (n0 / yr) - P;
                vec3 nw = cross(dX, dY);
                nrm = vec3(dot(nw, vE1), dot(nw, vE2), dot(nw, vUp));
                nrm = normalize(nrm / max(length(nrm), 1e-12) + vec3(1e-9));
                if (dot(nrm, rd) > 0.0) nrm = -nrm;
            }
        }
    }
#else
    // the solids that end the ray, met exactly: the booster's hull, the ship's
    float A2 = dot(rd.xy, rd.xy), B2 = dot(ro.xy, rd.xy), rHull = 4.55, DH = B2 * B2 - A2 * (dot(ro.xy, ro.xy) - rHull * rHull);
    if (DH > 0.0)
    {
        float th = (-B2 - sqrt(DH)) / max(A2, 1e-6);
        if (th > 0.0) { float hz = ro.z + rd.z * th; if (hz < -1.9 || (vShip < 1.2 && hz > max(vShip, 0.75))) tEnd = min(tEnd, th); }
    }
    if (abs(rd.z) > 1e-5)
    {
        float ts = (max(vShip, 0.75) - ro.z) / rd.z;                      // the ship's aft end, a disc
        if (ts > 0.0 && ts < tEnd && length(ro.xy + rd.xy * ts) < 4.5 && rd.z > 0.0 && vShip < 3.0) tEnd = ts;
    }
#endif
    tb = min(tb, tEnd);
    vec3 col = vec3(0.0);
    float trans = 1.0;
    int sk = SLICES - 1 - vSlice;                                               // slice 0 is the far one, drawn first
    float sA = mix(ta, tb, float(sk) / float(SLICES)), sB = mix(ta, tb, float(sk + 1) / float(SLICES));
#ifndef PAD_SCENE
    if (tb <= ta) discard;
    vec2 zw = vEyeZW + (vClipZW - vEyeZW) * (max(sA, 0.3) / tFrag);
    gl_FragDepth = clamp(zw.x / zw.y, 0.0, 1.0);
#endif
    float jit = fract(52.9829189 * fract(dot(gl_FragCoord.xy + vec2(fract(time * 13.0) * 64.0), vec2(0.06711056, 0.00583715))));
    vec3 FIRELIGHT = vec3(1.0, 0.44, 0.115);
    float flick = 0.86 + 0.22 * (textureLod(fineVol, vec3(time * 1.7, 0.3, 0.6), 0.0).g - 0.5) + 0.04 * sin(time * 41.0);
    float glow = power * flick * (1.0 + 2.6 * flash), thinGas = 0.0;
    if (tb > ta)
    {
        float t = sA;
        for (int i = 0; i < STEPS; i++)
        {
            // fine steps at the ring, longer in proportion to the distance from it (as the gas's own structure grows)
            vec3 p0 = ro + rd * t;
            float near = length(vec2(max(abs(length(p0.xy) - 5.2) - 1.6, 0.0), max(abs(p0.z - ventH) - 1.6, 0.0)));
            float dt = max(0.29 + 0.066 * near, (sB - sA) / float(STEPS) * 0.45);
            if (i > STEPS - 6) dt = max(dt, (sB - t) / float(STEPS - i));
            vec3 p = p0 + rd * dt * jit;
            t += dt;
            if (t - dt >= sB) break;
            bool empty = true;
            float rr = length(p.xy), hz = p.z;
            if (rr < 4.4 && hz < domeH(rr)) break;
            vec3 g = vec3(p.xy, hz - ventH);
            float ds = length(g), foot = max(dt * 0.40, t * px * 1.2);
            // ---- the cold gas
            if (cold && rr > RING - 0.2)
            {
                vec4 sw = swept(g, shellR, grow);
                float edge = (1.0 - smoothstep(78.0, 113.0, length(sw.xyz))) * (1.0 - smoothstep(34.0, 48.0, abs(sw.z)));
                float r0 = edge > 0.0 ? played(coldVol, sw.xyz, COLDH, COLDN, COLDZ, ci, ci + 1.0, cf, COLDS) * edge : 0.0;
                if (r0 > 0.03)
                {
                    empty = false;
                    float unit = 15.0 * (age + 0.25) / (1.0 + 0.22 * age);          // (in the metres of now: the blast would draw it out)
                    float n = billows(g, unit, foot), e = 0.60 * smoothstep(0.0, 9.0, ds - 4.5) + 0.20;
                    float x = clamp((r0 * 1.48 - e * (1.0 - n) * (1.36 - 0.60 * r0)) / (1.0 - 0.55 * e), 0.0, 1.0);
                    float dens = (x * x * 1.5 + r0 * r0 * 0.085 * smoothstep(0.25, 0.75, n) * exp(-ds * 0.030)) * sw.w * thin;              // (the torn billows, and a thin veil that joins them)
                    if (dens > 0.001)
                    {
                        // sunlight through its own thickness, five looks towards the Sun, longer and longer
                        float od = 0.0, l0 = 0.0;
                        for (int k = 0; k < 5; k++)
                        {
                            float l1 = 1.1 * pow(2.15, float(k)) * (0.7 + 0.02 * ds), lm = mix(l0, l1, 0.5);
                            vec4 s2 = swept(g + sun * lm, shellR, grow);
                            float r2 = frameAt(coldVol, s2.xyz, COLDH, COLDN, COLDZ, floor(F + 0.5)).r;
                            if (k < 2) r2 = clamp((r2 * 1.48 - e * (1.36 - 0.60 * r2) * (1.0 - (textureLod(fineVol, (g + sun * lm) / unit, log2(max(max(foot, l1 - l0) * 64.0 / unit, 0.01))).r * 0.62 + 0.19))) / (1.0 - 0.55 * e), 0.0, 1.0);
                            od += r2 * r2 * s2.w * thin * (l1 - l0);
                            l0 = l1;
                        }
                        od *= 0.80;
                        // (behind the stack: its shadow)
                        float ahead = -dot(p.xy, sun.xy) / sunXY, miss = abs(p.x * sun.y - p.y * sun.x) / sunXY;
                        float lit = ahead > 0.0 ? mix(0.30, 1.0, smoothstep(3.2, 5.6 + 0.10 * ds, miss)) : 1.0;
                        // light scattered once, and the soft light that has gone round inside many times
                        float mu = dot(rd, sun), ph1 = 0.62 + 0.38 * mu * mu + 1.7 * pow(max(mu, 0.0), 9.0);
                        float s1 = exp(-od) * ph1 + 0.38 * exp(-od * 0.30) + 0.13 * exp(-od * 0.08);
                        vec3 light = sunP.w * lit * s1 * vec3(1.00, 0.965, 0.91) * 1.02 + mix(vec3(0.012, 0.016, 0.026), vec3(0.25, 0.27, 0.31), sunP.w) * (0.72 + 0.28 * n) * (0.60 + 0.40 * exp(-od * 0.25));      // (sky, and the white Earth below)
                        // the fire's light, through the gas between
                        light += FIRELIGHT * glow * 26.0 / (14.0 + ds * ds * 0.35) * (0.35 + 0.65 * exp(-dens * 3.0)) + vec3(1.0, 0.80, 0.55) * flash * 30.0 / (30.0 + ds * ds * 0.25);
                        float a = 1.0 - exp(-dens * dt);
                        col += trans * a * light;
                        trans *= 1.0 - a;
                    }
                }
            }
            // ---- the fire
            if (fire)
            {
                float T = 0.0, emit = 0.0;
                if (rr < RING + 0.15)
                {
                    // under the ship: the jets' own hot spots on the dome and the sheets of gas racing out from them
                    float hd = hz - domeH(rr);
                    float n = textureLod(fineVol, vec3(p.xy / max(rr, 0.3) * 0.5, log(1.0 + rr) * 0.8 - time * 2.2 + hd * 0.2), 0.0).g;
                    for (int k = 0; k < nj; k++)
                    {
                        float rho = length(p.xy - jet[k].xy), R = jet[k].w, live = jet[k].z;
                        float core = exp(-pow(rho / (0.55 * R), 2.0)) * exp(-pow(hd / 0.55, 2.0));
                        float delta = 0.16 + 0.12 * rho + 0.6 * smoothstep(3.0, RING, rr);
                        float sheet = exp(-pow(hd / delta, 2.0)) * exp(-rho / 4.5) * (0.35 + 1.2 * n);
                        emit += live * (core * 4.0 + sheet * 2.0);
                        T = max(T, live * max(core, sheet * 0.98));
                    }
                }
                else if (ds < 50.0)
                {
                    float h = played(fireVol, g / fgrow, FIREH, FIREN, FIREZ, fi, fj, ff, FIRES) * (1.0 - smoothstep(20.0, 50.0, ds)) * (1.0 - smoothstep(16.0, 27.0, abs(g.z)));
                    if (h > 0.015)
                    {
                        empty = false;
                        float far = smoothstep(0.0, 16.0, rr - RING), seen = h * h * exp(-max(ds - 9.0, 0.0) * 0.050), n = seen > 0.005 ? licks(g, time, foot) : 0.5, k = smoothstep(0.20 + 0.20 * far, 0.88, n);
                        // threads of flame in a thinner gas that glows by itself: nothing has an edge
                        float gas = h * h * power * (1.0 + 0.06 * max(ds - 6.0, 0.0)) * exp(-max(ds - 9.0, 0.0) * 0.050);        // (it thins with the distance; the eye's own range is kinder)
                        T = clamp(h * 1.25 - 0.42 * far, 0.0, 1.0);
                        emit = gas * mix(1.0, 0.025 + 4.4 * k * k * k * smoothstep(0.005, 0.022, seen), 0.45 + 0.55 * far) * (0.55 + 3.6 * T) * (1.0 + 0.8 * flash);
                        thinGas += trans * gas * (0.5 + 0.8 * mix(0.5, n, smoothstep(0.005, 0.022, seen))) * dt;
                    }
                }
                if (emit > 0.002)
                {
                    // light added to what is behind; only the thick of it hides a little
                    col += trans * emit * dt * mix(GOLD, HOT, T * T) * (1.55 + 1.5 * T * T);
                    trans *= exp(-emit * dt * 0.60);
                }
            }
            if (trans < 0.02) break;
            if (empty && near > 1.0) t += dt * 0.7;                              // (nothing here: a longer stride)
        }
    }
#ifdef PAD_SCENE
    if (power > 0.01)
    {
        // the glow in the thin gas all round it: light falling off with the square of the distance, summed along the ray
        vec3 c0 = vec3(0.0, 0.0, ventH);
        float tc = dot(c0 - ro, rd), dd = sqrt(dot(ro + rd * tc - c0, ro + rd * tc - c0) + 9.0);
        float sum = (atan((tEnd - tc) / dd) - atan((t0 - tc) / dd)) / dd;
        col += (0.35 + 0.65 * trans) * FIRELIGHT * glow * sum * 0.34 * exp(-dd * 0.075) + vec3(1.0, 0.86, 0.66) * flash * sum * 1.9 * exp(-dd * 0.050);
        // the exhaust itself, far out and thin: the same violet as the engines' own plumes
        col += VIOLET * power * (0.055 * thinGas + trans * sum * 0.34 * exp(-dd * 0.028));
        if (solid)
        {
            // its light on the steel: from the fire's nearest side, and round it
            vec3 P = ro + rd * tEnd;
            float r = length(P.xy);
            vec3 src = vec3(P.xy / max(r, 0.1) * clamp(r, 5.5, 13.0), ventH), L = src - P;
            float d2 = dot(L, L), wrap = max((dot(nrm, L) / sqrt(d2 + 0.01) + 0.25) / 1.25, 0.0);
            vec3 H = normalize(L / sqrt(d2 + 0.01) - rd);
            float spec = pow(max(dot(nrm, H), 0.0), 24.0);
            col += trans * FIRELIGHT * glow * (0.34 * wrap + 1.1 * spec) * 34.0 / (16.0 + d2) * exp(-sqrt(d2) * 0.012);
        }
    }
    // ice shaken off the tanks and the ring, thrown out with the gas: small bright pieces drawn as long as they move in a frame
    float iceT = sinceLit >= 0.0 ? sinceLit : age;
    if ((cold || sinceLit >= 0.0) && iceT < 4.0)
    {
        for (int k = 0; k < 44; k++)
        {
            vec3 h = fract(vec3(float(k) * 0.7548777, float(k) * 0.5698403, float(k) * 0.3819660) + 0.31);
            float a = h.x * 6.2831853, v = (sinceLit >= 0.0 ? 16.0 : 9.0) + 46.0 * h.y * h.y, tt = iceT - 0.10 * h.z;
            if (tt <= 0.0) continue;
            vec3 dir = normalize(vec3(cos(a), sin(a), (h.z - 0.5) * 1.1));
            vec3 at = vec3(dir.xy * (RING + 0.3), ventH) + dir * v * tt - ro, was = at - dir * v * min(0.012, tt);
            float along = dot(at, rd);
            if (along <= 0.5 || along > tEnd) continue;
            vec3 u0 = at / along - rd, u1 = was / max(dot(was, rd), 0.5) - rd, seg = u1 - u0;
            float s = clamp(-dot(u0, seg) / max(dot(seg, seg), 1e-12), 0.0, 1.0), off = length(u0 + seg * s);
            float size = (0.05 + 0.13 * h.z * h.z) / along;
            float w = max(size, px), hitp = exp(-off * off / (w * w)) * min(size * size / (w * w) * 2.2, 1.0);
            float twinkle = 0.45 + 0.55 * sin(time * (9.0 + 25.0 * h.y) + a * 9.0);
            float r2 = dot(at + ro, at + ro);
            col += trans * hitp * (vec3(1.0, 0.97, 0.92) * sunP.w * (0.6 + 1.6 * twinkle) + FIRELIGHT * glow * 60.0 / (20.0 + r2)) * (1.0 - smoothstep(2.5, 4.0, iceT));
        }
    }
#endif
    col *= fx.scorch.w;
    if (any(isnan(col)) || any(isinf(col))) discard;
    float alpha = clamp((1.0 - trans) * min(fx.scorch.w, 1.0), 0.0, 1.0);
    if (alpha < 0.0005 && max(col.r, max(col.g, col.b)) < 0.0005) discard;
    outColor = vec4(max(col, vec3(0.0)), max(alpha, 0.0025));
}
";
}
