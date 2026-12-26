namespace KittenPlasma;

/// <summary>
/// The pad's steam and water (PadFx.cs feeds them; 12-23 user: water, clouds, everything more realistic and volumetric).
///
/// Steam (Puff*): every puff is its own small raymarched volume - a cauliflower ball: a sphere displaced by creased noise that rolls and grows
/// with it (thick and crisp when young, eaten away into wisps as the droplets evaporate, never just faded). Sun with self-shadowing inside
/// the puff, the shadow of the other puffs between it and the sun (worked out on the CPU), sky light from above, the fire's light from below
/// and the forward glow of thin steam against the sun. Drawn far to near; each pixel writes the depth where the steam gets thick, so the
/// rocket, the tower and the ground cut into it properly.
/// Two anchors a puff: (centre, radius) (erosion, density, seed, roll) | (sun reaching it, sky reaching it, height over the ground, stretch) (axis, heat).
///
/// Water (Jet*): every nozzle throws STRANDS strands of water; each is a ribbon along the real ballistic path of the water (speed, gravity, air
/// drag), and the pattern on it belongs to the water itself - it is indexed by the moment each drop left the nozzle, so lumps fly, stretch and
/// fall with it - solid and glassy at the nozzle, breaking into ropes, sheets and drops, white where it is full of air, landing and running
/// out along the ground. Turned on and off, the first and the last water really travel.
/// Two anchors a nozzle: (place, share 0..1) (direction, speed) | (drop to the ground, half width of the row, seconds since on, seconds since off) (row axis, kind + key).
/// </summary>
internal static class PadShaders
{
    public const int Strands = 14;
    public const int JetSegments = 26;

    /// <summary>Vertex stage: the light there. In game (PAD_KSA_LIGHT) the game's own - its sun behind its clouds, its sky under them - so the steam
    /// is grey on a grey day; offline (tools/fxview.py) the plain numbers of the block.</summary>
    public const string Light = @"
#ifdef PAD_KSA_LIGHT
float padCloudShadow(vec3 p)
{
    if (global.lighting.cloudShadowVolumeHandle < 0) return 1.0;
    vec3 c = global.lighting.planetPosition.xyz, s = normalize(global.lighting.sunPosition.xyz - p), q;
    if (!GetShadowVolumeSamplePosition(p, c, s, global.lighting.cloudShadowBottomRadius, global.lighting.cloudShadowTopRadius, q)) return 1.0;
    return exp(-SampleShadowVolumeDensity(q, c, CLOUD_SHADOW_VOLUME_TEXTURE, GLOBAL_CLAMP_SAMPLER, global.lighting.cloudShadowBottomRadius, global.lighting.cloudShadowTopRadius,
        global.lighting.cloudShadowVolumeOrigin.xyz, mat3(global.lighting.egoToCloudShadowVolume)));
}
#endif

void padLight(vec3 p, out vec3 sun, out vec3 sky)
{
    sun = fx.padSun.rgb; sky = fx.padSky.rgb;
#ifdef PAD_KSA_LIGHT
    vec3 rel = p - global.lighting.planetPosition.xyz;
    vec3 zen = normalize(rel), S = normalize(global.lighting.sunPosition.xyz - p);
    float up = dot(zen, S);
    vec3 warm = mix(vec3(1.0, 0.62, 0.36), vec3(1.0), smoothstep(0.0, 0.30, up)) * smoothstep(-0.03, 0.10, up);
    vec3 E = global.lighting.sunColor.rgb * global.lighting.occlusionColor.rgb;
    sun = E * warm * padCloudShadow(p) * (0.92 / 3.14159265);
    if (global.lighting.atmosphereHeight > 0.0)
    {
        sky = GetAmbient(p, global.lighting.planetPosition.xyz, S, global.lighting.planetRadius, global.lighting.planetRadius + global.lighting.atmosphereHeight,
            AMBIENT_LUT_TEXTURE, GLOBAL_CLAMP_SAMPLER, float(global.lighting.atmosphereLutLayer)) * global.lighting.sunColor.rgb;
        vec3 unused = sky;
        ApplyCloudLighting(p, zen, zen, global.lighting.sunColor.rgb, sky, unused);
        sky = sky * 0.92 + vec3(0.004, 0.005, 0.008);
    }
#endif
}
";

    public const string PuffVert = @"
layout(location = 8) out flat vec3 vSunC;
layout(location = 9) out flat vec3 vSkyC;
layout(location = 0) out vec3 vWorld;
layout(location = 1) out flat vec4 vCR;
layout(location = 2) out flat vec4 vA;
layout(location = 3) out flat vec4 vB;
layout(location = 4) out flat vec4 vD;
layout(location = 5) out vec2 vClipZW;
layout(location = 6) out flat vec2 vEyeZW;
layout(location = 7) out flat vec3 vN;

void main()
{
    int b = int(fx.padSun.w + 0.5) + gl_InstanceIndex * 2;
    vCR = fxa.a[b].posVehicle;
    vA = fxa.a[b].normalKey;
    vB = fxa.a[b + 1].posVehicle;
    vD = fxa.a[b + 1].normalKey;
    vec3 c = vCR.xyz;
    float R = vCR.w * max(vB.w, 1.0), d = length(c);
    vec3 p;
    vN = vec3(0.0);
    if (d > R * 1.25)
    {
        // a square facing the eye that just holds the ball
        if (gl_VertexIndex >= 6) { gl_Position = vec4(0.0, 0.0, -2.0, 1.0); vWorld = vec3(0.0); vClipZW = vec2(0.0); vEyeZW = vec2(0.0); vSunC = vec3(0.0); vSkyC = vec3(0.0); return; }
        vec3 f = c / d;
        vec3 s = normalize(abs(f.z) < 0.9 ? cross(f, vec3(0.0, 0.0, 1.0)) : cross(f, vec3(1.0, 0.0, 0.0)));
        vec3 u = cross(s, f);
        float h = R * d / sqrt(max(d * d - R * R, 1e-3));
        int k = gl_VertexIndex;
        vec2 q = vec2((k == 1 || k == 2 || k == 4) ? 1.0 : -1.0, (k == 2 || k == 4 || k == 5) ? 1.0 : -1.0);
        p = c + (s * q.x + u * q.y) * h;
    }
    else
    {
        // the eye in it or near it: a cube round the ball, its far faces
        const int idx[36] = int[36](0,1,3, 0,3,2, 4,6,7, 4,7,5, 0,4,5, 0,5,1, 2,3,7, 2,7,6, 0,2,6, 0,6,4, 1,5,7, 1,7,3);
        int k = idx[gl_VertexIndex];
        int face = gl_VertexIndex / 6;
        vN = face == 0 ? vec3(0,0,-1) : face == 1 ? vec3(0,0,1) : face == 2 ? vec3(0,-1,0) : face == 3 ? vec3(0,1,0) : face == 4 ? vec3(-1,0,0) : vec3(1,0,0);
        p = c + vec3((k & 1) != 0 ? 1.0 : -1.0, (k & 2) != 0 ? 1.0 : -1.0, (k & 4) != 0 ? 1.0 : -1.0) * R;
    }
    vWorld = p;
    gl_Position = global.camera.viewProjection * vec4(p, 1.0);
    vClipZW = gl_Position.zw;
    vEyeZW = (global.camera.viewProjection * vec4(0.0, 0.0, 0.0, 1.0)).zw;
    padLight(c + fx.padUp.xyz * R * 0.3, vSunC, vSkyC);
}
";

    /// <summary>Before PuffFrag for the half-size pass: the puff ends, softly, where the scene's own depth says something solid stands.</summary>
    public const string SceneDepth = @"
#define PAD_SCENE
layout(set = 9, binding = 2) uniform sampler2D sceneDepth;
" + PadHalf.Scene;

    public const string PuffFrag = @"
layout(location = 8) in flat vec3 vSunC;
layout(location = 9) in flat vec3 vSkyC;
layout(location = 0) in vec3 vWorld;
layout(location = 1) in flat vec4 vCR;
layout(location = 2) in flat vec4 vA;
layout(location = 3) in flat vec4 vB;
layout(location = 4) in flat vec4 vD;
layout(location = 5) in vec2 vClipZW;
layout(location = 6) in flat vec2 vEyeZW;
layout(location = 7) in flat vec3 vN;

layout(location = 0) out vec4 outColor;

mat3 gM;            // the puff's own turning frame
float gN;           // the lumps where steam() last looked: low = in a crease
float gLod;         // finest noise worth it at this size on screen (0..1)

// fxNoise's numbers with a third of the work: the eight corners share their parts
float padNoise(vec3 x)
{
    vec3 i = floor(x), f = x - i;
    f = f * f * (3.0 - 2.0 * f);
    vec3 a = fract(i * 0.3183099 + 0.1) * 17.0, b = fract(i * 0.3183099 + 0.4183099) * 17.0;
    vec4 X = vec4(a.x, b.x, a.x, b.x), Y = vec4(a.y, a.y, b.y, b.y), XY = X * Y, S = X + Y;
    vec4 h = mix(fract(XY * a.z * (S + a.z)), fract(XY * b.z * (S + b.z)), f.z);
    vec2 g = mix(h.xz, h.yw, f.x);
    return mix(g.x, g.y, f.y);
}

float ridge(vec3 q) { return abs(2.0 * padNoise(q) - 1.0); }     // rounded lumps with creases between them

// thickness of the steam at p (in radii from the centre): a ball whose surface is lumps on lumps, large to small (a cauliflower). Each
// size of lump is only worked out while it can still change the answer
float steam(vec3 p, bool fine)
{
    float r2 = dot(p, p);
    if (r2 > 1.0) return 0.0;
    float r = sqrt(r2), ero = vA.x, soft = mix(0.10, 0.62, ero), young = 1.0 - step(0.12, ero);
    vec3 q = gM * p * 1.55 + vA.z * 37.0;
    // (it must stay inside the ball: where the lumps reached past radius 1 the ball itself cut them, a smooth round balloon)
    float bulge = 0.06 + 0.62 * padNoise(q * 0.80 + 19.0);
    if (bulge + 0.52 < r) return 0.0;
    float n = ridge(q) * 0.56;
    gN = n + 0.20;
    if (bulge + 0.50 * (n + 0.47) < r) return 0.0;
    if (young > 0.5 && bulge + 0.50 * n - r > soft) return 1.0;
    n += ridge(q * 2.17 + 7.3) * 0.27;
    gN = n + 0.07;
    if (bulge + 0.50 * (n + 0.20) < r) return 0.0;
    if (young > 0.5 && bulge + 0.50 * n - r > soft) return 1.0;
    if (fine)
    {
        n += ridge(q * 4.61 + 3.1) * 0.13;
        if (gLod > 0.25) n += (ridge(q * 9.7 + 1.7) - 0.45) * 0.075 * gLod;
        n += 0.02;
    }
    else n += 0.075;
    gN = n;
    float d = smoothstep(0.0, soft, bulge + 0.50 * n - r);
    // evaporating: holes and wisps eat in from the outside (where the crease is deepest goes first)
    float w = n * 1.05 + 0.34 * (1.0 - r);
    return d * smoothstep(ero * 0.86, ero * 0.86 + 0.16 + 0.28 * ero, w + 0.05);
}

void main()
{
    vec3 rd = normalize(vWorld);
    // (inside: only the cube's far faces)
    if (dot(vN, vN) > 0.5 && dot(vN, rd) <= 0.0) discard;
    float R = vCR.w, stretch = max(vB.w, 1.0);
    vec3 up = fx.padUp.xyz;
    // the puff's own space: a ball squeezed along its axis (jets throw long puffs), radius 1
    vec3 ax = vD.xyz;
    vec3 o = -vCR.xyz, dv = rd;
    o += ax * dot(o, ax) * (1.0 / stretch - 1.0); dv += ax * dot(dv, ax) * (1.0 / stretch - 1.0);
    o /= R; dv /= R;
    float A = dot(dv, dv), B = dot(o, dv), C = dot(o, o) - 1.0;
    float D = B * B - A * C;
    if (D <= 0.0) discard;
    float sD = sqrt(D);
    float t0 = max((-B - sD) / A, 0.05), t1 = (-B + sD) / A;
    // (the ground cuts it)
    float gd = dot(rd, up);
    float hEye = vB.z - dot(vCR.xyz, up);            // the eye's height over the ground
    if (gd < -1e-4) t1 = min(t1, -hEye / gd);
#ifdef PAD_SCENE
    float zs = padScene(ivec2(gl_FragCoord.xy), fx.padQ.y);
    if (zs > 0.0)
    {
        // that depth as metres along this ray
        vec2 dz = vClipZW - vEyeZW;
        float k = (zs * vEyeZW.y - vEyeZW.x) / (dz.x - zs * dz.y);
        if (k > 0.0) t1 = min(t1, k * length(vWorld));
    }
#endif
    if (t1 <= t0) discard;
    float roll = vA.w, cr = cos(roll), sr = sin(roll);
    vec3 side = normalize(abs(up.z) < 0.9 ? cross(up, vec3(0.0, 0.0, 1.0)) : cross(up, vec3(1.0, 0.0, 0.0)));
    side = normalize(side * cos(vA.z * 6.28) + cross(up, side) * sin(vA.z * 6.28));
    vec3 fwd = cross(up, side);
    gM = mat3(vec3(side.x, up.x, fwd.x), vec3(side.y, up.y, fwd.y), vec3(side.z, up.z, fwd.z));
    gM = mat3(1.0, 0.0, 0.0, 0.0, cr, sr, 0.0, -sr, cr) * gM;
    float dist = length(vCR.xyz);
    gLod = clamp(R / max(dist, 1.0) * 18.0 - 0.25, 0.0, 1.0) * (1.0 - smoothstep(0.25, 0.60, vA.x));
    int STEPS = int(mix(6.0, 11.0, clamp(R / max(dist, 1.0) * 4.0, 0.0, 1.0)) * mix(0.6, 1.0, fx.padQ.x) + 0.5);
    float dt = (t1 - t0) / float(STEPS);
    float jit = fract(52.9829189 * fract(dot(gl_FragCoord.xy + vec2(fract(vA.z * 13.7) * 64.0, fract(fx.header.x * 13.0) * 64.0), vec2(0.06711056, 0.00583715))));
    vec3 S = normalize(fx.vapSun.xyz);
    float mu = dot(rd, S);
    float g = 0.62;
    float fwdGlow = (1.0 - g * g) / pow(1.0 + g * g - 2.0 * g * mu, 1.5) * 0.16;
    float sigma = vA.y * mix(11.0, 3.2, sqrt(clamp(vA.x, 0.0, 1.0)));                       // optical depth over a radius
    float sigStep = sigma * dt / R;
    vec3 Sl = S + ax * dot(S, ax) * (1.0 / stretch - 1.0);
    vec3 col = vec3(0.0);
    float od = -1.0, base = t0;
    bool inside = false;
    float T = 1.0, tHit = -1.0, tSum = 0.0, wSum = 0.0;
    for (int i = 0; i < STEPS; i++)
    {
        float t = base + (float(i) + jit) * dt;
        if (t > t1) break;
        vec3 p = o + dv * t;
        float d = steam(p, true);
        if (d >= 0.03 && !inside)
        {
            // entering the steam: the surface between this look and the one before, by halves - the same from pixel to pixel (no dither pattern)
            float a0 = max(t - dt, t0), b0 = t;
            for (int k = 0; k < 3; k++) { float m0 = 0.5 * (a0 + b0); if (steam(o + dv * m0, true) >= 0.03) b0 = m0; else a0 = m0; }
            t = b0 + 0.35 * dt * 0.5; base = t - (float(i) + jit) * dt; p = o + dv * t; d = steam(p, true); inside = true;
        }
        else if (d < 0.03) inside = false;
        vec3 w = rd * t;
        float hg = hEye + gd * t;                    // over the ground: it thins out onto it instead of a hard cut
        d *= smoothstep(-0.02, 0.10, hg / R);
        if (d < 0.004) continue;
        float a = 1.0 - exp(-d * sigStep);
        float crease = smoothstep(0.10, 0.52, gN + 0.55 * (length(p) - 0.46));      // the folds between the lumps stay darker
        // light through the puff towards the sun: two looks, the second one long
        if (T * a > 0.02 || od < 0.0) od = (vA.x > 0.35 ? steam(p + Sl * 0.30, false) * 0.60 : steam(p + Sl * 0.16, false) * 0.22 + steam(p + Sl * 0.48, false) * 0.42) * sigma;
        float sun = (exp(-od) * 0.72 + exp(-od * 0.22) * 0.28) * vB.x;     // (the second term: light scattered many times)
        float powder = 1.0 - 0.45 * exp(-d * sigma * 0.55);
        float hUp = dot(p, up);
        float sky = mix(0.55, 1.0, vB.y) * (0.66 + 0.44 * clamp(0.5 + 0.75 * hUp, 0.0, 1.0)) * (0.80 + 0.20 * exp(-od * 0.3)) * (0.70 + 0.30 * crease) * 1.22;
        vec3 L = vSunC * sun * powder * (0.86 + fwdGlow) + vSkyC * sky;
        // the fire under and beside it
        for (int k = 0; k < 4; k++)
        {
            vec4 F = fx.padLight[k];
            if (F.w <= 0.0) continue;
            vec3 to = F.xyz - w;
            float r2 = dot(to, to);
            float facing = clamp(0.5 + 0.5 * dot(normalize(p + 1e-4), to / sqrt(r2 + 1e-3)), 0.0, 1.0);
            facing = (0.12 + 0.88 * facing * facing) * (0.30 + 0.70 * crease);
            L += vec3(1.0, 0.40, 0.105) * F.w * facing / (1.0 + r2 / 260.0) * exp(-r2 / 9000.0);
        }
        // (still burning inside)
        L += vec3(1.0, 0.33, 0.06) * vD.w * vD.w * 5.0 * smoothstep(0.1, 0.8, d);
        col += T * a * L;
        tSum += t * T * a; wSum += T * a;
        T *= 1.0 - a;
        if (tHit < 0.0 && T < 0.75) tHit = t;
        if (T < 0.05) break;
    }
    float alpha = 1.0 - T;
    if (alpha < 0.004) discard;
    if (tHit < 0.0) tHit = tSum / max(wSum, 1e-5);
#ifndef PAD_SCENE
    float tf = length(vWorld);
    vec2 zw = vEyeZW + (vClipZW - vEyeZW) * (max(tHit, 0.3) / tf);
    gl_FragDepth = clamp(zw.x / zw.y, 0.0, 1.0);
#endif
    col *= fx.padUp.w;
    if (any(isnan(col)) || any(isinf(col))) discard;
    outColor = vec4(col, alpha);
}
";

    /// <summary>The water's path, shared: a strand's place at flight time tau.</summary>
    public const string JetVert = @"
layout(location = 5) out flat vec3 vSunC;
layout(location = 6) out flat vec3 vSkyC;
layout(location = 0) out vec3 vWorld;
layout(location = 1) out vec2 vUV;             // metres along the water itself (by when it left), -1..1 across
layout(location = 2) out flat vec4 vK;         // key, kind, share, width at the nozzle
layout(location = 3) out vec4 vF;              // flight time, on the ground 0..1, width (m), emission time ok (>0)
layout(location = 4) out vec3 vAcross;

const int STRANDS = 14;
const int SEGS = 26;
const float G = 9.81;

float h1(float n) { return fract(sin(n * 12.9898) * 43758.5453); }

void main()
{
    int noz = gl_InstanceIndex / STRANDS, st = gl_InstanceIndex % STRANDS;
    int b = int(fx.padSky.w + 0.5) + noz * 2;
    vec4 P = fxa.a[b].posVehicle, V = fxa.a[b].normalKey, Q = fxa.a[b + 1].posVehicle, X = fxa.a[b + 1].normalKey;
    vec3 up = fx.padUp.xyz;
    float kind = floor(X.w), key = h1(float(st) * 1.37 + fract(X.w) * 91.7);
    float k2 = h1(key * 71.3 + 2.0), k3 = h1(key * 37.9 + 5.0), k4 = h1(key * 19.1 + 9.0);
    vec3 dir = normalize(V.xyz);
    vec3 s1 = normalize(X.xyz), s2 = cross(dir, s1);
    // the strand's own direction in the jet's cone, wandering a little; its place in the row
    float cone = kind < 0.5 ? 0.105 : 0.085;
    float rad = sqrt(k2) * cone, an = k3 * 6.2831853;
    float time = mod(fx.header.x, 256.0);
    float wob = (fxNoise(vec3(time * 1.9, key * 41.0, 1.0)) - 0.5) * 0.05;
    vec3 d = normalize(dir + s1 * (cos(an) * rad + wob) + s2 * sin(an) * rad);
    float speed = V.w * (0.86 + 0.22 * k4) * (1.0 - 0.35 * rad / cone * 0.5);
    vec3 p0 = P.xyz + s1 * (float(st) + 0.5 - float(STRANDS) * 0.5 + (k2 - 0.5) * 0.9) / float(STRANDS) * 2.0 * Q.y;
    vec3 v0 = d * speed;
    // flight until it meets the ground (Q.x below the nozzle), then it runs out along it
    float vy = dot(v0, up);
    float tl = (vy + sqrt(max(vy * vy + 2.0 * G * max(Q.x, 0.0), 0.0))) / G;
    float run = kind < 0.5 ? 0.55 : 1.6;
    float T = tl + run;
    int seg = gl_VertexIndex / 6, c = gl_VertexIndex % 6;
    float ts = (c == 1 || c == 2 || c == 4) ? 1.0 : 0.0, sd = (c == 2 || c == 4 || c == 5) ? 1.0 : -1.0;
    float tau = T * pow((float(seg) + ts) / float(SEGS), 1.15);
    vec3 vh = v0 - up * vy;
    float drag = 0.10;
    #define PATH(q_) ((q_) < tl ? p0 + vh * ((1.0 - exp(-drag * (q_))) / drag) + up * (vy * (q_) - 0.5 * G * (q_) * (q_)) : p0 + vh * ((1.0 - exp(-drag * tl)) / drag) - up * Q.x + vh * (1.0 - exp(-((q_) - tl) * 0.9)) * 0.75 + up * 0.12)
    vec3 p = PATH(tau), pn = PATH(tau + 0.03);
    vec3 tan_ = normalize(pn - p + dir * 1e-4);
    float ground = smoothstep(tl - 0.03, tl + 0.10, tau);
    vec3 toEye = normalize(-p);
    vec3 across = cross(tan_, toEye);
    across = length(across) > 1e-3 ? normalize(across) : s1;
    float w0 = kind < 0.5 ? 0.16 : kind < 1.5 ? 0.13 : 0.26;
    float width = w0 + (kind < 0.5 ? 0.62 : kind < 1.5 ? 0.50 : 0.80) * pow(tau, 0.85) * (0.7 + 0.6 * k3);
    width *= 0.55 + 0.45 * P.w;
    width = mix(width, width * 1.5, ground);
    p += across * sd * width;
    float born = Q.z - tau;                       // when this water left, against when the valve opened / closed
    float alive = smoothstep(0.0, 0.12, born) * (Q.w < 0.0 ? 1.0 : smoothstep(0.0, 0.25, tau - Q.w));
    vWorld = p;
    vUV = vec2((time - tau) * speed, sd);
    vK = vec4(key, kind, P.w, w0);
    vF = vec4(tau, max(0.0, tau - tl) / run * step(tl, tau), width, alive);
    vAcross = across;
    padLight(P.xyz, vSunC, vSkyC);
    gl_Position = global.camera.viewProjection * vec4(p, 1.0);
}
";

    public const string JetFrag = @"
layout(location = 5) in flat vec3 vSunC;
layout(location = 6) in flat vec3 vSkyC;
layout(location = 0) in vec3 vWorld;
layout(location = 1) in vec2 vUV;
layout(location = 2) in flat vec4 vK;
layout(location = 3) in vec4 vF;
layout(location = 4) in vec3 vAcross;

layout(location = 0) out vec4 outColor;
layout(early_fragment_tests) in;

void main()
{
    if (vF.w < 0.003) discard;
    float key = vK.x * 53.0, tau = vF.x, wid = vF.z, across = vUV.y * wid;
    float edge = 1.0 - vUV.y * vUV.y;
    // the water breaks up as it flies: ropes at first, then sheets with holes, then drops. Everything stretched along the flight
    float age = clamp(tau / 1.5, 0.0, 1.0);
    vec2 q = vec2(vUV.x * 0.42, across * 2.9);
    float n1 = fxNoise(vec3(q, key));
    float n2 = fxNoise(vec3(q * vec2(2.7, 2.6) + n1 * 1.4, key + 4.0));
    float n3 = fxNoise(vec3(q * vec2(6.2, 5.6) + n2 * 1.8, key + 9.0));
    float n = n1 * 0.46 + n2 * 0.36 + n3 * 0.18;
    float cut = mix(0.14, 0.47, smoothstep(0.02, 1.25, tau));
    float body = smoothstep(cut, cut + mix(0.12, 0.30, age), n * (0.45 + 0.62 * edge));
    // loose drops round it
    vec2 dq = vec2(vUV.x * 2.6, across * 9.0);
    vec2 cell = floor(dq), f = fract(dq) - 0.5;
    float h = fxHash(vec3(mod(cell, 512.0), key));
    vec2 off = vec2(fract(h * 7.3), fract(h * 13.7)) - 0.5;
    float drop = smoothstep(0.24, 0.05, length((f - off * 0.55) * vec2(0.55, 1.0))) * step(0.52, h) * smoothstep(0.12, 0.5, tau) * smoothstep(0.0, 0.35, edge);
    float a = clamp(body + drop * 0.75, 0.0, 1.0);
    // the fine spray that hangs about it
    float mist = edge * edge * (0.08 + 0.26 * n2) * smoothstep(0.05, 0.6, tau);
    float fade = vF.w * (1.0 - smoothstep(0.35, 1.0, vF.y)) * smoothstep(0.0, 0.03, tau) * vK.z;
    // light: a rounded, foamy surface
    vec3 V = normalize(-vWorld), S = normalize(fx.vapSun.xyz), up = fx.padUp.xyz;
    vec3 N = normalize(V * sqrt(max(edge, 0.03)) + vAcross * vUV.y * 0.9 + (up * (n3 - 0.5) + vAcross * (n2 - 0.5)) * 1.1);
    float nl = dot(N, S);
    float foam = clamp(smoothstep(0.0, 0.45, tau) * 0.8 + n3 * 0.35, 0.0, 1.0);    // air in it: white; without: glassy
    float thick = smoothstep(cut, cut + 0.45, n * (0.45 + 0.62 * edge));
    float wrap = clamp(nl * 0.6 + 0.4, 0.0, 1.0);
    float through = pow(clamp(dot(-V, S), 0.0, 1.0), 5.0) * (1.0 - 0.7 * thick);     // the sun behind the spray
    vec3 white = mix(vec3(0.42, 0.52, 0.56), vec3(0.93, 0.96, 0.98), foam) * mix(1.0, 0.70, thick * (1.0 - wrap));
    vec3 col = white * (vSunC * (wrap * 0.78 + through * 1.3) + vSkyC * (0.62 + 0.38 * dot(N, up)));
    vec3 H = normalize(S + V);
    float glint = pow(clamp(dot(N, H), 0.0, 1.0), 60.0) * (1.0 - 0.5 * foam);
    col += vSunC * glint * 3.5;
    for (int k = 0; k < 4; k++)
    {
        vec4 F = fx.padLight[k];
        if (F.w <= 0.0) continue;
        vec3 to = F.xyz - vWorld;
        float r2 = dot(to, to);
        col += white * vec3(1.0, 0.45, 0.13) * F.w * (0.4 + 0.6 * clamp(dot(N, to / sqrt(r2 + 1e-3)), 0.0, 1.0)) / (1.0 + r2 / 260.0);
    }
    float alpha = clamp(a * mix(0.62, 0.90, thick) + mist * (1.0 - a), 0.0, 1.0) * fade;
    if (alpha < 0.004 || any(isnan(col))) discard;
    outColor = vec4(col * alpha, alpha);
}
";
}
