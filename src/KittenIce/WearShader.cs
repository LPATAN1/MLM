namespace KittenIce;

/// <summary>
/// What a re-entry leaves on a Starship (user 12-26, photos in docs/refs/desgaste): white scuffs fanning out from the nose, burnt out of the joints
/// between the tiles and soft white deltas on the belly; heat colours on the bare steel next to the shield. Drawn by formula from the ship's own number and how much heat it
/// has taken, so no two ships are alike, one ship keeps its marks, and every mark comes out at its own dose while it re-enters.
/// tools/wearview.py draws this same text on the real model without the game.
/// Ship frame: s = metres from the tip along the hull, a = angle round it from the middle of the shield (+Z of the core), u = the arc.
/// </summary>
internal static class WearShader
{
    public const string Decl = @"
// ---- KittenIce: re-entry wear
uint kwMix(uint h) { h ^= h >> 16; h *= 0x7feb352du; h ^= h >> 15; h *= 0x846ca68bu; h ^= h >> 16; return h; }
float kwRnd(int x, int y, int salt)
{
    return float(kwMix(uint(x) * 0x9e3779b1u ^ kwMix(uint(y) * 0x85ebca77u ^ kwMix(uint(salt) * 0xc2b2ae3du + 0x27d4eb2fu))) >> 8) / 16777216.0;
}
float kwNoise(vec2 p, int salt)
{
    ivec2 i = ivec2(floor(p));
    vec2 f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    return mix(mix(kwRnd(i.x, i.y, salt), kwRnd(i.x + 1, i.y, salt), f.x), mix(kwRnd(i.x, i.y + 1, salt), kwRnd(i.x + 1, i.y + 1, salt), f.x), f.y);
}
float kwFbm(vec2 p, int salt) { return 0.5333 * kwNoise(p, salt) + 0.2667 * kwNoise(p * 2.03 + 7.1, salt + 1) + 0.2 * kwNoise(p * 4.1 + 3.7, salt + 2); }

// a mark comes out at its own dose (when) and stays
float kwOut(float when, float dose) { return smoothstep(when * 0.92, when * 0.92 + 0.12, dose); }

// thin scratches: x across them (one a unit), y along them (m), len their longest; share: how many of the cells hold one. A sharp start, a long tail.
float kwScratch(vec2 q, float len, float share, float dose, int salt)
{
    int cx = int(floor(q.x));
    float y = q.y / len + kwRnd(cx, 0, salt);
    int cy = int(floor(y));
    float have = kwRnd(cx, cy, salt + 1);
    if (have > share) return 0.0;
    float t = fract(y), cut = 0.35 + 0.65 * kwRnd(cx, cy, salt + 2);
    if (t > cut) return 0.0;
    t /= cut;
    float w = 0.12 + 0.30 * kwRnd(cx, cy, salt + 3);
    float at = 0.5 + (0.5 - w) * (2.0 * kwRnd(cx, cy, salt + 4) - 1.0);
    float d = abs(fract(q.x) - at) / (w * (0.45 + 0.55 * t));
    return (1.0 - smoothstep(0.70, 1.0, d)) * smoothstep(0.0, 0.04, t) * (1.0 - smoothstep(0.55, 1.0, t)) * (0.45 + 0.55 * kwRnd(cx, cy, salt + 5)) * kwOut(have / share, dose);
}

// the joints between the tiles, where the crunch wrap sits (the texture's own corners: 16 hexagons across and 16 rows a repeat; +v runs back along the
// hull): how far the nearest is, in tiles
float kwJoint(vec2 g)
{
    float row = floor(g.y), fy = g.y - row, fx = fract(g.x + (mod(row, 2.0) == 0.0 ? 0.0 : 0.5));
    float side = min(fx, 1.0 - fx), low = 0.67 + 0.66 * side;             // the lower edges of this row's hexagon
    float d = abs(low - fy) * 0.83;
    return fy < low ? min(d, side) : d;
}

// The tiles lie in rings on the nose: 16, 32, 48, 64, 80 round, then the barrel's (measured on the model). A streak keeps the joint it was born at when it
// runs into the next ring, so its start is worked out from the shape and not from the pixel's own tile (else it broke at every ring).
float kwTile(float s, float a)
{
    float n = s < 1.323 ? 1.0 : s < 2.823 ? 2.0 : s < 4.723 ? 3.0 : s < 7.423 ? 4.0 : 5.0;
    return s < 10.318 ? 1.0 - 0.0014 * n - 2.546479 * n * a : 0.76 - 13.8578 * a;
}
// metres behind the tip of a tile row, and the hull's radius there
float kwRowS(float y)
{
    float x = (y + 145.0) / 25.0;
    return y > -122.2 ? (y + 169.0737) / 3.60848 : ((-0.09163 * x + 0.26327) * x + 6.66950) * x + 6.75757;
}
float kwHullR(float s)
{
    float x = s * 0.1;
    return s > 13.3 ? 4.4348 : (((-0.36329 * x + 1.31420) * x - 3.86622) * x + 6.68604) * x + 0.41249;
}

// What burns out of a joint and is blown back over the tiles behind: a bright head at the joint, a thin tail. q: across, one column a unit; g: tiles;
// at: metres behind the tip, angle, radius, 1 = running out from the tip as a fan (0 = straight back); wide: a metre in columns; far: the longest, in rows. They come in brushes of neighbours, and many start along the same row.
float kwBurn(float q, vec2 g, vec4 at, float wide, int far, float share, float dose, int salt)
{
    int cx = int(floor(q)), brush = int(floor((q + 2.0 * kwRnd(cx / 40, 3, salt)) / 5.0));
    float row = floor(g.y), best = 0.0, here = kwRowS(g.y), hull = kwHullR(at.x);
    for (int i = 0; i <= far; i++)
    {
        float from = row - float(i);
        int r = int(from);
        float line = kwRnd(0, r, salt + 1) < 0.35 ? 1.0 : 0.55;
        float have = kwRnd(brush, r, salt + 2) / (share * line);
        if (have > 1.0) continue;
        float mine = kwRnd(cx, r, salt + 3);
        if (mine > 0.62) continue;
        float s0 = at.x + kwRowS(from + 0.83) - here;
        if (s0 < 0.5) continue;
        float a0 = at.y * at.z / max(at.z + kwHullR(s0) - hull, 0.1) * (at.w > 0.5 ? (s0 - 0.35) / max(at.x - 0.35, 0.1) : 1.0);
        float fx = fract(kwTile(s0, a0) + (mod(from, 2.0) == 0.0 ? 0.0 : 0.5));
        float t = g.y - from - (0.67 + 0.66 * min(fx, 1.0 - fx));
        float len = float(far) * (0.25 + 0.75 * pow(kwRnd(brush, r, salt + 4), 1.3)) * (0.4 + 0.6 * kwRnd(cx, r, salt + 5));
        if (t <= 0.0 || t >= len) continue;
        float u = t / len, w = clamp(mix(0.009, 0.034, pow(kwRnd(cx, r, salt + 6), 1.5)) * wide, 0.10, 0.5);
        float mid = 0.5 + (0.5 - min(w, 0.45)) * (2.0 * kwRnd(cx, r, salt + 7) - 1.0);
        float d = abs(fract(q) - mid) / (w * (1.0 - 0.45 * u));
        float b = (1.0 - smoothstep(0.70, 1.0, d)) * smoothstep(0.0, 0.03, t) * pow(1.0 - u, 0.55) * (0.72 + 0.5 * exp(-t * 2.5)) * (0.4 + 0.6 * kwRnd(cx, r, salt + 8));
        best = max(best, b * kwOut(have, dose));
    }
    return best;
}

// where the shield ends, round the hull from the middle of the belly (measured on the model, radians): the step behind the forward flaps, the aft flaps' roots
float kwEdge(float s)
{
    float e = mix(1.87, 2.27, smoothstep(9.0, 10.0, s));
    e = mix(e, 1.765, smoothstep(13.3, 15.0, s));
    return mix(e, 1.43, smoothstep(39.4, 39.9, s));
}

// kind: 0 hull, 1 nose section, 2 forward flap, 3 aft flap, 4 the payload door, 5 and 6 the V3 Cargo's right and left doors; surf: 1 tiles, 2 steel
void kiWear(int surf, int kind, vec3 p, vec3 n, vec2 uv, float dose, int seed, inout vec3 color, inout float rough, inout float metallic)
{
    int k = seed * 64 + 11;
    if (kind >= 5)
    {
        p += vec3(0.8, kind == 5 ? 3.23014 : -3.23014, -2.9648);      // from the door's hinge to the nose section: one skin with it
        kind = 1;
    }
    bool flap = kind >= 2;
    float s = flap ? 20.0 : KW_TIP - p.x - (kind == 1 ? KW_NOSE : 0.0);
    float r = max(length(p.yz), 0.02);
    float a = atan(p.y, p.z);
    float u = a * r;
    if (surf == 1)
    {
        vec2 g = uv * 16.0 - vec2(0.0, 0.664);      // (fitted to the tiles' normal map: with 0.332 a second grid showed beside the real one)
        // (at the mesh's own seams the texture is stretched over slivers)
        vec2 ux = dFdx(uv), uy = dFdy(uv);
        float gx = length(ux) / max(length(dFdx(p)), 1e-9), gy = length(uy) / max(length(dFdy(p)), 1e-9);
        bool whole = min(gx, gy) > 0.12 && max(gx, gy) < 0.34;
        float mark = 0.0, soft = 0.0, joints = 0.35;
        if (!flap)
        {
            // the nose: all runs from a point just behind the tip, back and round the sides; a dark wedge stays in the middle behind it
            vec2 d = vec2(u, s - 0.35);
            float rho = max(length(d), 0.05), phi = atan(d.x, d.y);
            float side = 1.0 - smoothstep(0.95, 1.5, abs(a));
            float reach = 9.0 + 2.5 * kwRnd(1, 1, k + 3);
            float fan = smoothstep(0.9, 1.9, rho) * (1.0 - smoothstep(0.5 * reach, reach, rho + 2.0 * (kwNoise(vec2(phi * 8.0, 0.0), k + 4) - 0.5))) * side;
            fan *= 1.0 - 0.85 * (1.0 - smoothstep(0.10, 0.34, abs(phi + 0.1 * (kwRnd(1, 2, k + 3) - 0.5)))) * (1.0 - smoothstep(3.0, 4.4, rho));
            if (fan > 0.001)
            {
                float most = smoothstep(0.26, 0.50, kwFbm(vec2(phi * 6.0, rho * 0.45), k + 26));
                float m = kwBurn(phi * 34.0, g, vec4(s, a, r, 1.0), 34.0 / rho, 11, 0.62, dose, k + 5);
                m = max(m, 0.9 * kwBurn(phi * 71.0 + 0.4, g, vec4(s, a, r, 1.0), 71.0 / rho, 8, 0.60, dose, k + 14));
                // the long ones
                m = max(m, 0.8 * kwScratch(vec2(phi * 26.0 + 0.3, rho), 4.2, 0.24, dose, k + 23));
                mark = m * smoothstep(0.0, 0.35, fan) * (0.4 + 0.6 * fan) * (0.40 + 0.75 * most);
                // the finest of it, a veil between them
                float veil = smoothstep(0.52, 0.62, kwFbm(vec2(phi * 60.0, rho * 0.55), k + 27));
                soft = fan * most * dose * (0.01 + 0.13 * veil);
                joints += 0.5 * fan;
            }
            // the belly: a wide soft delta or two, from a sharp point, dark strands fanning out of the same point
            float belly = 0.0;
            for (int i = 0; i < 2; i++)
            {
                float have = i == 0 ? 0.1 : kwRnd(i, 0, k + 30);
                float big = i == 0 ? 1.0 : 0.35 + 0.4 * kwRnd(i, 5, k + 30);
                float s0 = i == 0 ? 15.0 + 13.0 * kwRnd(i, 1, k + 30) : 10.0 + 9.0 * float(i) + 7.0 * kwRnd(i, 1, k + 30), len = big * (5.5 + 4.0 * kwRnd(i, 2, k + 30));
                float along = s - s0, t = along / len;
                if (t <= 0.0 || t >= 1.0) continue;
                float c = (i == 0 ? 2.0 : 5.0) * (kwRnd(i, 3, k + 30) - 0.5);
                float th = (u - c) / (along + 0.25), open = 0.24 + 0.14 * kwRnd(i, 4, k + 30);
                float strand = kwFbm(vec2(th * 17.0, along * 0.10), k + 33 + 9 * i), fine = kwFbm(vec2(th * 52.0, along * 0.16), k + 36 + 9 * i);
                float x = abs(th) / open;
                float edge = 1.0 - smoothstep(0.62, 0.86, x + 1.9 * (strand - 0.5) + 1.1 * (fine - 0.5));
                float dark = mix(1.0, smoothstep(0.42, 0.49, strand), smoothstep(0.10, 0.35, x)) * (0.55 + 0.45 * smoothstep(0.42, 0.52, fine)) * (0.70 + 0.45 * kwFbm(vec2(u * 0.9, s * 0.6), k + 39));
                float tail = 1.0 - smoothstep(0.55, 0.95, t + 1.3 * (strand - 0.5) + 0.9 * (fine - 0.5));
                belly = max(belly, edge * dark * tail * smoothstep(0.0, 0.03, t) * (0.7 + 0.3 * exp(-along * 0.8)) * mix(0.25, 1.0, big) * (1.0 - smoothstep(0.72, 1.0, t)) * smoothstep(0.08 + 0.45 * have, 0.55 + 0.45 * have, dose));
            }
            float round_ = 1.0 - smoothstep(1.0, 1.6, abs(a));
            float back = round_ * smoothstep(6.0, 11.0, s);
            if (back > 0.001)
            {
                // out of the joints here too, few and in patches, and faint wide wisps
                float where = smoothstep(0.52, 0.72, kwFbm(vec2(u * 0.6, s * 0.18), k + 40));
                if (where > 0.001) mark = max(mark, 0.20 * back * where * (1.0 - 0.7 * smoothstep(12.0, 24.0, s)) * kwBurn(u * 11.0, g, vec4(s, a, r, 0.0), 11.0, 12, 0.20, dose, k + 44));
                float wisp = smoothstep(0.62, 0.70, kwFbm(vec2(u * 6.0, s * 0.10), k + 52));
                soft = max(soft, 0.035 * back * wisp * dose);
            }
            soft = max(soft, 0.26 * belly);
            joints = max(joints * round_, joints * 0.3) + 0.15 * belly;
            // a film of grey, more towards the nose
            soft += 0.012 * dose * round_ * (0.4 + 1.2 * kwFbm(vec2(u * 0.8, s * 0.16), k + 60)) * (1.0 + 1.2 * (1.0 - smoothstep(4.0, 14.0, s)));
        }
        else
        {
            // flaps: from the hinge outwards, the forward pair more
            float where = smoothstep(0.36, 0.68, kwFbm(p.yz * vec2(0.7, 0.5), k + 64));
            float m = max(kwScratch(vec2(p.y * 13.0, p.z), 1.3, 0.40, dose, k + 50), 0.8 * kwScratch(vec2(p.y * 24.0, p.z), 0.8, 0.40, dose, k + 57));
            float most = kind == 2 ? 0.8 : 0.5;
            mark = most * m * where;
            soft = most * dose * (0.03 + 0.07 * where);
        }
        float white = clamp(mark * 0.95 + soft * (1.0 - 0.5 * mark), 0.0, 0.85);
        // rubbed on, not painted: a fine grain
        white *= 0.84 + 0.32 * kwNoise(flap ? uv * vec2(900.0, 220.0) : vec2(u * 176.0, uv.y * 220.0), k + 70);
        // the burnt joints show paler (from near only: too thin for a pixel farther off)
        float px = max(fwidth(g.x), fwidth(g.y));
        float joint = px < 0.25 ? (1.0 - smoothstep(0.006, 0.02 + 0.7 * px, kwJoint(g))) * (1.0 - smoothstep(0.08, 0.25, px)) : 0.0;
        color = mix(color, vec3(0.30, 0.33, 0.36), (whole ? 0.24 : 0.0) * joint * joints * smoothstep(0.0, 0.5, dose));
        color = mix(color, mix(vec3(0.46, 0.50, 0.53), vec3(0.50, 0.57, 0.66), clamp(mark * 2.0, 0.0, 1.0)), white);
        rough = mix(rough, 0.92, white);
    }
    else if (surf == 2)
    {
        // heat colours only in a strip along the edge of the shield, where the hot gas comes round, running back in streaks; the rest of the steel stays
        // clean (user 12-26: 'solo en los bordes de la ship')
        float near, run;
        if (kind < 2)
        {
            run = kwFbm(vec2(u * 2.6, s * 0.11), k + 80);
            float off = (abs(a) - kwEdge(s)) * r, wide = 0.9 + 1.7 * kwFbm(vec2(a > 0.0 ? 3.0 : 9.0, s * 0.16), k + 84);
            near = (1.0 - smoothstep(0.0, wide, off + 1.3 * (run - 0.5))) * smoothstep(5.0, 7.0, s);
        }
        else
        {
            run = kwFbm(vec2(p.y * 1.6, p.z * 0.35), k + 80);
            near = kind == 4 ? 0.0 : 0.6 * smoothstep(2.45, 3.05, p.z + 0.6 * (run - 0.5));
        }
        if (near < 0.002) return;
        float t = clamp(0.12 + 0.90 * near + 0.7 * (run - 0.5), 0.0, 1.0) * smoothstep(0.0, 0.75, dose);
        // the oxide's colours as it grows: straw, bronze, purple, blue, pale blue
        vec3 c = mix(vec3(1.0), vec3(1.00, 0.86, 0.60), smoothstep(0.05, 0.25, t));
        c = mix(c, vec3(0.80, 0.56, 0.34), smoothstep(0.25, 0.42, t));
        c = mix(c, vec3(0.58, 0.42, 0.50), smoothstep(0.42, 0.56, t));
        c = mix(c, vec3(0.38, 0.50, 0.78), smoothstep(0.56, 0.70, t));
        c = mix(c, vec3(0.62, 0.74, 0.86), smoothstep(0.76, 0.98, t));
        // and a little soot in the streaks
        float soot = 1.0 - 0.28 * smoothstep(0.45, 0.75, run) * smoothstep(0.1, 0.8, dose) * near;
        color *= mix(vec3(1.0), c, KW_STEEL * smoothstep(0.0, 0.6, near)) * soot;
        rough = mix(rough, min(rough + 0.12, 1.0), smoothstep(0.1, 0.8, dose) * near);
    }
}
";

    /// <summary>Metres: the tip of the nose in the hull's frame, and the nose section's origin in it.</summary>
    public const string Numbers = "\n#define KW_TIP 31.24\n#define KW_NOSE 17.828\n#define KW_STEEL 0.62\n";
}
