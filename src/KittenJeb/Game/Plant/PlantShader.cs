using System;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using KittenJeb.Util;
using Brutal.Numerics;
using KittenJeb.Game.GroundCrew;
using KSA;

namespace KittenJeb.Game.Starfactory;

/// <summary>
/// KSA's static objects cast no shadow and have no light of their own: a hall drawn with them would have the sun on its floor, and its lamps would be grey.
/// A copy of StaticObject.frag (as GlassShader does it) reads the emissive map KSA hands over but never uses: red = how much the hall's lamps light the
/// surface, green = own glow, blue = how much of the sun and the sky the roof takes away. Materials without one (every other static object) draw as before.
/// How a map is told: up to 100 texels a hall's own (above); larger and not square a hall's floor; larger and square a sheet of paints (the crew's way, mission control), whose
/// map is the light of its lamps and screens: outside as KSA lights it, inside (normals shorter than 0.9) without sun and sky. Until 375 the sheets were taken for floors: the access arm, the
/// cars and the building stood black in the sun, the screens dark (user 12-28).
/// If KSA changes the shader it stays KSA's: the halls are then lit by the sun, nothing breaks.
/// </summary>
internal static class PlantShader
{
    internal const string SunAt = "    lightColor += SampleLightPrePass(";
    internal const string AmbientAt = "    lightColor += ambient * ao;";
    /// <summary>What the vertex shader hands over besides: where the point is on its own piece, how much light was baked for it (tools/starfactory/bake.py: the length
    /// of the normal), and the way from the eye in the piece's own axes.</summary>
    internal const string VertAt = "    outDrawIndex = gl_DrawID;";
    internal const string Vert = @"    kjLocal = vec4(inPos, length(inNormal));
    kjSeen = transpose(mat3(worldMatrix)) * worldPosVec4.xyz;";
    internal const string VertOut = @"layout(location = 4) out vec4 kjLocal;
layout(location = 5) out vec3 kjSeen;
";
    internal const string FragIn = @"layout(location = 4) in vec4 kjLocal;
layout(location = 5) in vec3 kjSeen;
";
    /// <summary>The halls' light against the sun's outside, and the lamps' own.</summary>
    internal const string Levels = "#define KJ_ROOM 0.085\n#define KJ_GLOW 0.55\n#define KJ_LED 0.30\n";
    internal const string Tools = @"
float kjHash(vec3 p) { p = fract(p * 0.1031); p += dot(p, p.zyx + 31.32); return fract((p.x + p.y) * p.z); }
float kjNoise(vec3 x)
{
    vec3 i = floor(x), f = fract(x); f = f * f * (3.0 - 2.0 * f);
    return mix(mix(mix(kjHash(i), kjHash(i + vec3(1, 0, 0)), f.x), mix(kjHash(i + vec3(0, 1, 0)), kjHash(i + vec3(1, 1, 0)), f.x), f.y),
               mix(mix(kjHash(i + vec3(0, 0, 1)), kjHash(i + vec3(1, 0, 1)), f.x), mix(kjHash(i + vec3(0, 1, 1)), kjHash(i + vec3(1, 1, 1)), f.x), f.y), f.z);
}
// the hall as polished steel sees it, r in the hall's axes (along, across, up): rows of lamps, girders, white walls with their columns, the floor
vec3 kjHall(vec3 r, float rough)
{
    float soft = rough * rough, az = atan(r.y, r.x);
    float dark = smoothstep(0.40 - soft, 0.60 + soft, kjNoise(vec3(az * 5.0, 3.0, r.z * 0.5)));
    float thin = smoothstep(0.52 - soft, 0.66 + soft, kjNoise(vec3(az * 17.0, 7.0, r.z * 0.5))) * (1.0 - rough);
    float shine = smoothstep(0.66 - soft, 0.80 + soft, kjNoise(vec3(az * 7.0, 13.0, 0.5)));
    float wall = mix(0.62, 0.07, clamp(dark * 0.85 + thin * 0.45, 0.0, 1.0)) + shine * 1.5 * (1.0 - 0.5 * rough);
    vec2 p = r.xy / max(abs(r.z), 0.02);
    float w = 0.030 + 0.55 * soft + 0.012 * length(p);
    vec2 q = p * 12.0 / vec2(6.8, 9.6);
    vec2 d = abs(fract(q) - 0.5) * vec2(6.8, 9.6) / 12.0;
    float lamp = smoothstep(w, 0.0, d.y - 0.012) * mix(smoothstep(0.16 + w, 0.13 - w, d.x), 0.5, clamp(w * 4.0, 0.0, 1.0)) * 0.05 / (0.012 + w);
    float girder = smoothstep(0.06 + w, 0.0, abs(fract(p.x * 12.0 / 13.6) - 0.5) * 13.6 / 12.0) * 0.5;
    float roof = 0.40 * (1.0 - girder * 0.6) + min(lamp, 5.0) * 1.5;
    float deck = 0.34 + 0.10 * kjNoise(vec3(p * 3.0, 1.0)) - 0.16 * smoothstep(0.5, 0.8, kjNoise(vec3(p * 0.9, 5.0)));
    float h = r.z, e = 0.10 + 0.25 * rough;
    float v = h > 0.0 ? mix(wall, roof, smoothstep(0.16 - e * 0.5, 0.30 + e, h)) : mix(wall, deck, smoothstep(0.06, 0.20 + e, -h));
    return v * mix(vec3(0.97, 0.99, 1.03), vec3(1.02, 1.0, 0.97), smoothstep(0.2, -0.4, h));
}
";
    internal const string Sun = @"#ifndef SAMPLE_TERRAIN
    vec3 kjRoom = vec3(0.0);
    bool kjFloor = false, kjOwn = false;
    vec2 kjMap = vec2(1.0);
    vec3 kjLed = vec3(0.0);
    if (drawData.emissiveTextureIndex >= 0)
    {
        kjMap = vec2(textureSize(sampler2D(globalTextures[drawData.emissiveTextureIndex], textureSampler), 0));
        bool kjSheet = kjMap.x > 100.0 && kjMap.x == kjMap.y;
        kjFloor = kjMap.x > 100.0 && !kjSheet;
        kjRoom = kjFloor ? vec3(1.0, 0.0, 1.0) : texture(sampler2D(globalTextures[drawData.emissiveTextureIndex], textureSampler), inUv).rgb;
        if (kjSheet)
        {
            kjLed = gammaToLinear(kjRoom);
            kjRoom = kjLocal.w < 0.9 ? vec3(0.25, 0.0, 1.0) : vec3(0.0);
        }
        kjOwn = kjSheet || kjRoom.b < 0.985;                                     // a vehicle's own picture: no dirt of ours on it
        if (kjRoom.b > 0.9)
        {
            kjRoom.b = 1.0;
            vec3 kjP = kjLocal.xyz;
            if (metallic > 0.5 && !kjFloor)
            {
                // thin plate is never quite flat: what it mirrors swims
                // (slowly along its height; no step anywhere inside a piece: the pieces are cut at their welds, so the mirror breaks there by itself)
                float a = kjNoise(kjP * vec3(0.35, 0.8, 0.8)), b = kjNoise(kjP * vec3(0.9, 0.5, 0.5) + 17.0);
                vec3 t = normalize(cross(N, abs(N.y) < 0.9 ? vec3(0, 1, 0) : vec3(1, 0, 0)));
                N = normalize(N + (t * (a - 0.5) + cross(N, t) * (b - 0.5)) * 0.034);
                dotNV = clamp(dot(N, V), 0.0, 1.0);
            }
            if (!kjOwn && kjRoom.g < 0.5)
            {
                // paint that has been worked on: grime where the light does not reach, runs, scuffs, a hand's height of wear
                float far = clamp(length(inWorldPosition) / 90.0, 0.0, 1.0), big = kjNoise(kjP * 0.55) * 0.6 + kjNoise(kjP * 1.9 + 3.0) * 0.4;
                float mid = kjNoise(kjP * vec3(2.2, 9.0, 9.0) + 11.0), fine = mix(kjNoise(kjP * 55.0), 0.5, clamp(far * 3.0, 0.0, 1.0));
                float shade = clamp(kjFloor ? 1.0 : kjLocal.w, 0.0, 1.0);
                float dirt = smoothstep(0.50, 0.90, big * 0.75 + mid * 0.35) * 0.13 + (1.0 - shade) * 0.16;
                sampledColor *= (0.95 + 0.10 * fine) * (0.97 + 0.06 * big);
                sampledColor = mix(sampledColor, sampledColor * vec3(0.46, 0.42, 0.37), dirt);
                rough = clamp(rough + dirt * 0.30 + (big - 0.5) * 0.12 + (fine - 0.5) * 0.10, 0.05, 1.0);
                F0 = mix(vec3(0.04), sampledColor, metallic);
            }
        }
    }
    lightColor *= 1.0 - kjRoom.b;
#endif
";
    internal const string Room = @"#ifndef SAMPLE_TERRAIN
    lightColor += ambient * ao * (1.0 - kjRoom.b);
    if (kjRoom.r + kjRoom.g > 0.01)
    {
        // rows of lamps under a white roof: light from everywhere, most of it from above; polished steel mirrors roof, walls and floor
        vec3 kjUp = normalize(inWorldPosition - planetPos()), kjE = normalize(cross(KJ_POLE, kjUp)), kjNo = cross(kjUp, kjE);
        vec3 kjA = kjE * 0.690882 + kjNo * 0.722967, kjB = kjNo * 0.690882 - kjE * 0.722967;       // PlantSite.Turned
        vec3 kjRw = reflect(-V, N), kjRr = vec3(dot(kjRw, kjA), dot(kjRw, kjB), dot(kjRw, kjUp));
        float kjSide = dot(N, kjUp), kjBake = kjFloor ? 1.0 : pow(clamp(kjLocal.w * 1.08, 0.0, 1.0), 1.5);
        float kjFace = 0.5 + 0.5 * dot(N, kjA) * 0.6 + 0.15 * dot(N, kjB);
        vec3 kjLit = mix(vec3(0.36, 0.35, 0.335), vec3(0.98, 1.0, 1.02), smoothstep(-1.0, 1.0, kjSide)) * (0.72 + 0.50 * kjFace * (1.0 - abs(kjSide)));
        vec3 kjF = F0 + (max(vec3(1.0 - rough), F0) - F0) * pow(1.0 - dotNV, 5.0);
        vec3 kjMirror;
        if (kjFloor)
        {
            // the floor: its light and shadows are baked in one picture (8 texels a metre), with the lamps over it to be mirrored
            vec2 kjUv = inUv * 96.0 / kjMap;
            vec3 kjS = normalize(kjSeen);                               // x up, y ahead, z left
            float kjDown = max(-kjS.x, 0.02), kjGo = 13.0 / kjDown;
            vec2 kjWave = (vec2(kjNoise(kjLocal.xyz * 1.1), kjNoise(kjLocal.xyz * 1.1 + 9.0)) - 0.5) * 0.012;
            vec2 kjHit = kjUv + (kjS.yz + kjWave) * kjGo * 8.0 / kjMap;
            float kjWorn = smoothstep(0.35, 0.75, kjNoise(kjLocal.xyz * 0.33) * 0.65 + kjNoise(kjLocal.xyz * vec3(1.0, 1.2, 1.5)) * 0.35);
            float kjBlur = 0.010 + 0.030 * kjWorn + rough * 0.05;
            float kjTrack = smoothstep(0.62, 0.80, kjNoise(vec3(kjLocal.y * 0.06, kjLocal.z * 5.0, 2.0))) * smoothstep(0.45, 0.7, kjNoise(vec3(kjLocal.y * 0.02, kjLocal.z * 0.12, 8.0)));
            float kjInside = step(0.0, kjHit.x) * step(kjHit.x, 1.0) * step(0.0, kjHit.y) * step(kjHit.y, 1.0);
            float kjLamp = kjInside * textureLod(sampler2D(globalTextures[drawData.emissiveTextureIndex], textureSampler), kjHit, clamp(log2(kjBlur * kjGo * 8.0), 0.0, 8.0)).g;
            kjBake = texture(sampler2D(globalTextures[drawData.emissiveTextureIndex], textureSampler), kjUv).r;
            float kjWide = textureLod(sampler2D(globalTextures[drawData.emissiveTextureIndex], textureSampler), kjUv, 2.6).r;
            kjBake = pow(clamp(kjBake / 0.82, 0.0, 1.0), 2.3) * mix(0.45, 1.0, smoothstep(0.42, 0.80, kjWide));
            // what stands on it, mirrored: where the way back up from here crosses the dark foot of something no higher than its shadow says
            float kjFlat = max(length(kjS.yz), 0.02), kjStand = 0.0;
            for (int i = 1; i <= 9; i++)
            {
                float kjT = 0.22 * pow(1.45, float(i));
                float kjFoot = textureLod(sampler2D(globalTextures[drawData.emissiveTextureIndex], textureSampler), kjUv + (kjS.yz / kjFlat + kjWave * 3.0) * kjT * 8.0 / kjMap, 0.6 + 0.18 * float(i)).r;
                kjStand = max(kjStand, (1.0 - smoothstep(0.30, 0.62, kjFoot)) * (1.0 - smoothstep(1.3, 2.6, kjT * kjDown / kjFlat)));
            }
            sampledColor *= (1.0 - 0.34 * kjStand) * (1.0 - 0.07 * kjTrack) * mix(1.0, 0.97, kjWorn);
            float kjGraze = 0.075 + 0.85 * pow(1.0 - kjDown, 5.0);
            kjF = vec3(kjGraze * mix(1.0, 0.80, kjWorn));
            kjMirror = kjF * (vec3(0.42) * mix(0.55, 1.0, kjBake) + min(kjLamp, 1.0) * 9.0) * (1.0 - 0.88 * kjStand);
        }
        else
        {
            kjMirror = kjF * kjHall(kjRr, rough) * mix(0.30, 1.0, kjBake);
            kjMirror *= mix(1.0, 1.55, metallic);
        }
        vec3 kjMatt = sampledColor * (1.0 - metallic) * kjLit * mix(0.10, 1.0, kjBake) * (kjFloor ? 0.80 : 1.0);
        lightColor += global.lighting.sunColor.rgb * (kjRoom.r * KJ_ROOM * ao * (kjMatt + kjMirror) + kjRoom.g * KJ_GLOW * sampledColor);
    }
    lightColor += global.lighting.sunColor.rgb * KJ_LED * kjLed;
#else
    lightColor += ambient * ao;
#endif";

    public static bool Active { get; private set; }

    /// <summary>KSA's text with ours, null when it is not the one we know.</summary>
    internal static string? Patch(string s)
    {
        s = s.Replace("\r\n", "\n");
        int main = s.IndexOf("\nvoid main()", StringComparison.Ordinal);
        if (main < 0 || Regex.Matches(s, Regex.Escape(SunAt)).Count != 1 || Regex.Matches(s, Regex.Escape(AmbientAt)).Count != 1) return null;
        return s.Insert(main + 1, FragIn + Levels + Pole() + Tools.Replace("\r\n", "\n")).Replace(SunAt, Sun.Replace("\r\n", "\n") + SunAt).Replace(AmbientAt, Room.Replace("\r\n", "\n"));
    }

    internal static string? PatchVert(string s)
    {
        s = s.Replace("\r\n", "\n");
        int main = s.IndexOf("\nvoid main()", StringComparison.Ordinal);
        if (main < 0 || Regex.Matches(s, Regex.Escape(VertAt)).Count != 1 || !s.Contains("worldPosVec4") || s.Contains("location = 4)")) return null;
        return s.Insert(main + 1, VertOut).Replace(VertAt, VertAt + "\n" + Vert.Replace("\r\n", "\n"));
    }

    /// <summary>The Earth's pole in the axes KSA draws in: with it the shader knows which way the halls run.</summary>
    private static string Pole()
    {
        double3 p = new(0, 0, 1);
        try { if (GroundSite.Earth is { } e) p = new double3(0, 0, 1).Transform(e.GetCcf2Cce()); } catch (Exception ex) { Log.Debug($"plant shader pole: {ex.Message}"); }
        return FormattableString.Invariant($"#define KJ_POLE vec3({p.X:0.000000}, {p.Y:0.000000}, {p.Z:0.000000})\n");
    }

    public static void Apply()
    {
        if (Active) return;
        try
        {
            if (Swap("StaticObjectVert", "StaticObject.vert", PatchVert) is not { } back) return;
            if (Swap("StaticObjectFrag", "StaticObject.frag", Patch) == null) { back(); return; }
            Active = true;
            Program.RendererRebuildNeeded = true;
            Log.Info("plant shader: the halls have their lamps");
        }
        catch (Exception ex) { Log.Warn($"plant shader: {ex.Message}"); }
    }

    /// <summary>One of KSA's shaders with our lines in it. What undoes it, null when it could not be done.</summary>
    private static Action? Swap(string id, string file, Func<string, string?> patch)
    {
        ShaderReference? sr = ModLibrary.Get<ShaderReference>(id);
        string src = sr?.ModPath ?? "";
        if (sr == null || !File.Exists(src)) { Log.Warn($"plant shader: KSA's {file} not found"); return null; }
        string dir = Path.GetDirectoryName(Path.GetFullPath(src))!;
        string? text = patch(File.ReadAllText(src));
        if (text == null) { Log.Warn($"plant shader: KSA's {file} changed, left as it is: the halls have no lamps"); return null; }
        text = Regex.Replace(text, "#include \"([^\"]+)\"", m => "#include \"" + Path.GetFullPath(Path.Combine(dir, m.Groups[1].Value)).Replace('\\', '/') + "\"");
        string to = Path.Combine(Path.GetDirectoryName(typeof(PlantShader).Assembly.Location) ?? ".", "Shaders");
        Directory.CreateDirectory(to);
        string dst = Path.Combine(to, file), was = sr.LocalPath;
        File.WriteAllText(dst, text);
        MethodInfo? make = typeof(ShaderReference).GetMethod("Compile", BindingFlags.Instance | BindingFlags.NonPublic);
        MethodInfo set = typeof(ShaderReference).GetProperty("Shader")!.GetSetMethod(true)!;
        object? old = sr.Shader;
        sr.LocalPath = dst;
        object? mod = make?.Invoke(sr, null);
        if (mod == null) { sr.LocalPath = was; Log.Warn($"plant shader: {file} did not compile, KSA's stays"); return null; }
        set.Invoke(sr, new[] { mod });
        return () => { sr.LocalPath = was; set.Invoke(sr, new[] { old }); };
    }
}
