using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Brutal.VulkanApi;
using HarmonyLib;
using KSA;

namespace KittenIce;

/// <summary>
/// KSA's part shader (MeshIndirect.vert/.frag) with the tank ice added. The game's own files are read when KSA first
/// compiles them, their includes inlined and our lines added at fixed anchors; the result goes to Shaders\ next to the
/// DLL and KSA is pointed at it for that compile. Every addition is inside "#if ENABLE_TEMPERATURE &amp;&amp;
/// ENABLE_THIN_FILM", which only the dynamic part pipeline has, so the other variants compile as before. A missing anchor
/// (KSA update) or a compile error falls back to the original shader: no ice, nothing broken.
///
/// Per-part data: KSA gives each dynamic part model a Temperature and a TfiThickness; KittenIce writes there
/// A and B, two 24-bit integers (see <see cref="Pack"/>), which the vertex shader unpacks into flat
/// varyings: two tank bands (bottom, top of the frost along the hull axis), the frost cover and the axis.
/// </summary>
internal static class IceShader
{
    private const string VertId = "MeshIndirectVert";
    private const string FragId = "MeshIndirectFrag";
    /// <summary>12-23: the MAIN view's parts are lit here since 6067 (deferred, from the pre-pass g-buffer: Program.RenderGame's fixed "flag = true");
    /// MeshIndirectFrag only draws the secondary views now, so every light fix made there never reached the player's picture.</summary>
    private const string DeferredId = "PbrMaterialFrag";
    // KSA 6067: a g-buffer pre-pass (normals, PBR, albedo for SSAO and the pre-pass lights) draws every part first with
    // MeshNormalIndirect.frag and our vertex shader. Unpatched it read the packed ice data as wetness / thin film / cold
    // (values in the millions): the ice parts' g-buffer went to garbage and the tanks drew black, without our frost.
    private const string PrePassId = "PrePassIndirectFrag";

    private static readonly Dictionary<string, string?> Generated = new(StringComparer.OrdinalIgnoreCase);
    [ThreadStatic] private static bool _bypass;
    [ThreadStatic] private static string? _savedLocalPath;
    [ThreadStatic] private static string? _swappedFor;

    /// <summary>Last compile result per stage, for the window and the log.</summary>
    public static string VertStatus = "not compiled yet", FragStatus = "not compiled yet", PrePassStatus = "not compiled yet", DeferredStatus = "not compiled yet";
    public static bool FragActive, VertActive, PrePassActive;
    public static bool Active => FragActive && VertActive;

    public static bool Install(Harmony h)
    {
        bool ok = true;
        foreach (string name in new[] { "CompileVariantWithCustomOptions", "Compile" })
        {
            var m = AccessTools.Method(typeof(ShaderReference), name);
            if (m == null) { Log.Error($"ShaderReference.{name} not found"); ok = false; continue; }
            h.Patch(m, prefix: new HarmonyMethod(typeof(IceShader), nameof(Prefix)),
                finalizer: new HarmonyMethod(typeof(IceShader), nameof(Finalizer)));
        }
        return ok;
    }

    private static string? Kind(ShaderReference s)
    {
        string id = s.Id ?? "";
        if (id == VertId) return "vert";
        if (id == FragId) return "frag";
        if (id == PrePassId) return "prepass";
        if (id == DeferredId && (Settings.Current.SteelGain > 0 || Settings.Current.SteelMirror > 0)) return "deferred";
        return null;
    }

    private static void Prefix(ShaderReference __instance)
    {
        _savedLocalPath = null;
        _swappedFor = null;
        if (_bypass) return;
        try
        {
            string? kind = Kind(__instance);
            if (kind == null) return;
            string orig = __instance.ModPath;
            string? gen = GetGenerated(orig, kind);
            if (gen == null) return;
            _savedLocalPath = __instance.LocalPath;
            _swappedFor = kind;
            __instance.LocalPath = gen;   // absolute: Mod.GetPath -> Path.Combine keeps it
        }
        catch (Exception ex)
        {
            Log.Error("shader prefix", ex);
        }
    }

    private static Exception? Finalizer(ShaderReference __instance, Exception? __exception, MethodBase __originalMethod, object[] __args, ref VkShaderModule? __result)
    {
        string? kind = _swappedFor;
        if (_savedLocalPath != null) __instance.LocalPath = _savedLocalPath;
        _savedLocalPath = null;
        _swappedFor = null;
        if (kind == null) return __exception;
        if (__exception == null)
        {
            if (kind == "vert") { VertActive = true; VertStatus = "KittenIce vertex shader in use"; }
            else if (kind == "prepass") { PrePassActive = true; PrePassStatus = "KittenIce pre-pass shader in use"; }
            else if (kind == "deferred") DeferredStatus = "KittenIce main view light in use";
            else { FragActive = true; FragStatus = "KittenIce fragment shader in use"; }
            Log.Info($"{kind} shader compiled and in use");
            return null;
        }
        // our shader failed: log why, never use it again, compile KSA's own
        string msg = (__exception is TargetInvocationException tie ? tie.InnerException ?? tie : __exception).Message;
        Log.Error($"KittenIce {kind} shader failed to compile, using KSA's own: {msg}");
        if (kind == "vert") { VertActive = false; VertStatus = "compile error (see KittenIce.log)"; }
        else if (kind == "prepass") { PrePassActive = false; PrePassStatus = "compile error (see KittenIce.log)"; }
        else if (kind == "deferred") DeferredStatus = "compile error (see KittenIce.log)";
        else { FragActive = false; FragStatus = "compile error (see KittenIce.log)"; }
        foreach (var key in new List<string>(Generated.Keys)) if (Generated[key] != null && Generated[key]!.EndsWith(FileName(kind), StringComparison.OrdinalIgnoreCase)) Generated[key] = null;
        _bypass = true;
        try
        {
            __result = (VkShaderModule?)__originalMethod.Invoke(__instance, __args);
            return null;
        }
        catch (TargetInvocationException ex)
        {
            return ex.InnerException ?? ex;
        }
        finally
        {
            _bypass = false;
        }
    }

    /// <summary>The generated file; its extension tells KSA the stage.</summary>
    private static string FileName(string kind) => kind == "prepass" ? "MeshNormalIndirect_KittenIce.frag" : kind == "deferred" ? "PbrMaterial_KittenIce.frag" : "MeshIndirect_KittenIce." + kind;

    private static string? GetGenerated(string orig, string kind)
    {
        if (Generated.TryGetValue(orig, out var g)) return g;
        try
        {
            string src = Inline(orig, 0);
            string patched = kind == "vert" ? PatchVert(src) : kind == "prepass" ? PatchPrePass(src) : kind == "deferred" ? PatchDeferred(src) : PatchFrag(src);
            string dir = Path.Combine(Log.Folder, "Shaders");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, FileName(kind));
            File.WriteAllText(path, patched, new UTF8Encoding(false));
            Generated[orig] = path;
            Log.Info($"{kind} shader generated from {orig} -> {path}");
            return path;
        }
        catch (Exception ex)
        {
            Log.Error($"{kind} shader not generated (KSA's own is used, no ice)", ex);
            if (kind == "vert") VertStatus = "not generated: " + ex.Message; else if (kind == "prepass") PrePassStatus = "not generated: " + ex.Message; else if (kind == "deferred") DeferredStatus = "not generated: " + ex.Message; else FragStatus = "not generated: " + ex.Message;
            Generated[orig] = null;
            return null;
        }
    }

    // ---------------------------------------------------------------- source

    private static readonly Regex IncludeLine = new(@"^\s*#include\s+""([^""]+)""\s*$", RegexOptions.Multiline);

    /// <summary>The file with every #include replaced by the included text (their own guards keep them single).</summary>
    public static string Inline(string path, int depth)
    {
        if (depth > 40) throw new InvalidOperationException("include depth > 40 at " + path);
        string text = File.ReadAllText(path).Replace("\r\n", "\n");
        string dir = Path.GetDirectoryName(path) ?? ".";
        return IncludeLine.Replace(text, m =>
        {
            string inc = Path.GetFullPath(Path.Combine(dir, m.Groups[1].Value));
            return $"// ---- KittenIce inlined: {m.Groups[1].Value}\n" + Inline(inc, depth + 1) + "\n// ---- end " + m.Groups[1].Value;
        });
    }

    private static string ReplaceOnce(string s, string anchor, string with, string what)
    {
        int i = s.IndexOf(anchor, StringComparison.Ordinal);
        if (i < 0) throw new InvalidOperationException($"anchor not found ({what})");
        if (s.IndexOf(anchor, i + anchor.Length, StringComparison.Ordinal) >= 0) throw new InvalidOperationException($"anchor not unique ({what})");
        return s.Substring(0, i) + with + s.Substring(i + anchor.Length);
    }

    /// <summary>The re-entry wear's functions, only in the variant that carries the data.</summary>
    private static string WearText => "\n#ifdef KITTENICE" + WearShader.Numbers + WearShader.Decl + "#endif\n";

    public static string PatchVert(string s)
    {
        // the dynamic models' instance data always has Wetness (80-byte stride): KittenIce reads it even without KSA's wetness
        const string a0 = "    #ifdef ENABLE_WETNESS\n    float Wetness;\n    #endif\n};";
        s = ReplaceOnce(s, a0, "    #if defined(ENABLE_WETNESS) || (defined(ENABLE_TEMPERATURE) && defined(ENABLE_THIN_FILM) && !defined(ENABLE_EMISSIVE))\n    float Wetness;\n    #endif\n};", "instance struct");
        const string a1 = "#ifdef ENABLE_FROST\nlayout (location = 9) out vec3 outLocalPosition;\nlayout (location = 10) out vec3 outLocalNormal;\n#endif\n";
        s = ReplaceOnce(s, a1, a1 + VertDecl, "vertex outputs");
        const string a2 = "    #ifdef ENABLE_FROST\n    outLocalPosition = localPos;\n    outLocalNormal = localNormal;\n    #endif\n";
        s = ReplaceOnce(s, a2, a2 + VertMain, "vertex main");
        return s;
    }

    public static string PatchFrag(string s)
    {
        const string a1 = "layout (location = 10) in vec3 inLocalNormal;\n#endif\n";
        s = ReplaceOnce(s, a1, a1 + FragDecl + WearText, "fragment inputs");
        const string a2 = "if (drawData.tfiTextureIndex >= 0) {";
        s = ReplaceOnce(s, a2, "if (drawData.tfiTextureIndex >= 0 && !KI_ICE_PART) {", "thin film");
        const string a3 = "    if (inTemperature < 0)\n    {\n        const float maxFrostStrength";
        s = ReplaceOnce(s, a3, "    if (inTemperature < 0 && !KI_ICE_PART)\n    {\n        const float maxFrostStrength", "KSA frost");
        // the part's Wetness carries packed ice data too (Pack: up to 2^24): KSA's rain sheen read it as wetness and
        // mixed roughness and metal millions of times over - ice parts went mirror-like and dark (user 10-24)
        const string a5 = "    if (planetShine) {\n        rough = mix(rough, rough * 0.65f, inWetness);";
        s = ReplaceOnce(s, a5, "    if (planetShine && !KI_ICE_PART) {\n        rough = mix(rough, rough * 0.65f, inWetness);", "wetness");
        const string a4 = "        worldNormal = getNormalFromMap_ShaderX(sampledNormal, inNormal, -inWorldPosition, inUv);\n    }\n    #endif\n";
        s = ReplaceOnce(s, a4, a4 + FragWear + FragIce + MetalFinish(), "after KSA frost");
        if (Settings.Current.OctoberLighting)
        {
            const string a6 = "\nvec3 getLightColor(";
            s = ReplaceOnce(s, a6, "\n" + CloudFlags() + (Settings.Current.SteelDebug ? DebugView : "\n#define KI_DBG(x)\n") + OctoberAmbient + DeckLight + a6, "before getLightColor");
            const string a7 = "    lightColor += getPBRLightingAmbient(";
            s = ReplaceOnce(s, a7, "    KI_DBG(kiDbg[0].x = kiBad(lightColor);)\n    if (planetShine) lightColor += kiDeckLight(inWorldPosition, N, V, L, dotNV, F0, sampledColor, metallic, rough, ao);\n    float kiSatin = planetShine ? kiSteel(inWorldPosition, metallic) : 0.0;\n    if (kiSatin < 1.0) lightColor += (1.0 - kiSatin) * kiOctoberAmbient(", "ambient call");
        }
        if (Settings.Current.SteelDebug)
            s = ReplaceOnce(s, "    outColor = preColor;\n", "    outColor = kiDbg[6].y > 0.5 ? vec4(kiDebug(preColor.rgb), 1.0) : preColor;\n", "debug view");
        return UseSafeNormals(s);
    }

    /// <summary>The main view's light: bare metal in the air gets the satin steel light (kiDeckLight) in place of KSA's ambient, whose reflection
    /// is black under the horizon; all else (frost, paint, interiors, the editor, space) keeps KSA's.</summary>
    public static string PatchDeferred(string s)
    {
        s = ReplaceOnce(s, "\nvoid main()\n", "\n" + CloudFlags() + (Settings.Current.SteelDebug ? DebugView : "\n#define KI_DBG(x)\n") + DeferredFrag + DeckLight + "\nvoid main()\n", "deferred main");
        s = ReplaceOnce(s, MirrorAnchor, MirrorAnchor + MirrorSetup, "deferred mirror");
        s = ReplaceOnce(s, "    lightColor += getPBRLightingAmbient(", DeferredCall, "deferred ambient call");
        if (Settings.Current.SteelDebug)
            s = ReplaceOnce(s, "    outColor = preColor;\n", "    outColor = kiDbg[6].y > 0.5 ? vec4(kiDebug(preColor.rgb), 1.0) : preColor;\n", "deferred debug view");
        return s;
    }

    // (the full-screen quad's own depth is not the surface's: the cloud shadow's upscaling needs that one, as in KSA's shadow pre-pass)
    private const string DeferredFrag = @"
vec4 kiFrag = vec4(0.0);
#define KI_LAMP_METAL 0.65
#define KI_FRAGCOORD kiFrag

// ---- KittenIce: polished steel (12-23, user: 'casi espejo, casi cromado'). KSA films the surroundings of the followed vessel into a cube (ground,
// clouds, sky, tower, other vessels; not itself) but only its secondary views use it. Bright bare metal only: dark machinery stays as it is.
float kiMirrorShare(vec3 albedo, float metallic)
{
    if (KI_MIRROR <= 0.0 || !ReflectionProbeAvailable()) return 0.0;
    return KI_MIRROR * smoothstep(0.5, 0.9, metallic) * smoothstep(0.30, 0.55, dot(albedo, vec3(0.2126, 0.7152, 0.0722)));
}

// the cube has 128 texels a side: five taps over a texel hide its squares on a big hull
vec3 kiProbe(vec3 R, float roughness)
{
    vec3 a = normalize(abs(R.y) < 0.9 ? cross(R, vec3(0.0, 1.0, 0.0)) : cross(R, vec3(1.0, 0.0, 0.0))) * 0.007;
    vec3 b = cross(R, a);
    vec3 c = ReflectionProbeSpecular(R, roughness) * 2.0 + ReflectionProbeSpecular(normalize(R + a + b), roughness) + ReflectionProbeSpecular(normalize(R + a - b), roughness)
        + ReflectionProbeSpecular(normalize(R - a + b), roughness) + ReflectionProbeSpecular(normalize(R - a - b), roughness);
    return clamp(c / 6.0, vec3(0.0), vec3(8.0));
}
";

    private const string MirrorAnchor = "    vec3 F0 = mix(vec3(0.04), sampledColor, metallic);\n";
    // (the sun's highlight tightens with the polish, less than the reflection: the normal map would sparkle)
    private const string MirrorSetup = @"    float kiRough = rough;
    float kiMirror = planetShine && celestialShadow ? kiMirrorShare(sampledColor, metallic) : 0.0;
    rough = mix(rough, max(rough * 0.7, 0.12), kiMirror);
";

    private const string DeferredCall = @"    kiFrag = vec4(gl_FragCoord.xy, depth, gl_FragCoord.w);
    rough = kiRough;
    KI_DBG(kiDbg[0].x = kiBad(lightColor);)
    // the lamps on bare metal: KSA gives it only each lamp's own pinpoint, so by night steel stood black beside lit concrete (user 12-27). It shows what the lamps
    // light around it, as a wide lobe; what is very bright (engines) is held back
    if (planetShine && metallic > 0.0 && global.lighting.hasLightPrePass != 0)
    {
        vec3 kiLamps = texelFetch(lightPrePassDiffuse, ivec2(gl_FragCoord.xy), 0).rgb;
        lightColor += metallic * sampledColor * (KI_LAMP_METAL / PI) * kiLamps / (1.0 + max(kiLamps.r, max(kiLamps.g, kiLamps.b)) * (1.0 / 12.0));
    }
    if (kiMirror > 0.0)
    {
        float kiR = rough * KI_MIRROR_ROUGH;
        vec2 kiBrdf = texture(BRDF_SAMPLER, vec2(dotNV, kiR)).rg;
        lightColor += kiMirror * 1.2 * kiProbe(reflect(-V, N), kiR) * (F0 * kiBrdf.r + kiBrdf.g) * ao;
    }
    float kiSatin = planetShine && celestialShadow ? kiSteel(worldPos, metallic) : 0.0;
    if (kiSatin > 0.0) lightColor += (1.0 - kiMirror) * kiSatin * kiDeckLight(worldPos, N, V, L, dotNV, F0, sampledColor, metallic, rough, ao);
    if (kiSatin < 1.0) lightColor += (1.0 - kiMirror) * (1.0 - kiSatin) * getPBRLightingAmbient(";

    /// <summary>The 6067 g-buffer pre-pass: KSA's wetness, thin film and frost off on ice parts (they read our packed
    /// values), our ice drawn into the same normal / PBR / albedo the forward pass uses.</summary>
    public static string PatchPrePass(string s)
    {
        const string a1 = "layout(location = 10) in vec3 inLocalNormal;\n#endif\n";
        s = ReplaceOnce(s, a1, a1 + FragDecl + WearText, "pre-pass inputs");
        const string a2 = "if (drawData.tfiTextureIndex >= 0) {";
        s = ReplaceOnce(s, a2, "if (drawData.tfiTextureIndex >= 0 && !KI_ICE_PART) {", "pre-pass thin film");
        const string a3 = "    if (inTemperature < 0)\n    {\n        const float maxFrostStrength";
        s = ReplaceOnce(s, a3, "    if (inTemperature < 0 && !KI_ICE_PART)\n    {\n        const float maxFrostStrength", "pre-pass KSA frost");
        const string a5 = "    if (planetShine) {\n        rough = mix(rough, rough * 0.65f, inWetness);";
        s = ReplaceOnce(s, a5, "    if (planetShine && !KI_ICE_PART) {\n        rough = mix(rough, rough * 0.65f, inWetness);", "pre-pass wetness");
        const string a4 = "        worldNormal = getNormalFromMap_ShaderX(sampledNormal, inNormal, -inWorldPosition, inUv);\n    }\n    #endif\n";
        s = ReplaceOnce(s, a4, a4 + FragWear + FragIce + MetalFinish(), "pre-pass after KSA frost");
        return UseSafeNormals(s);
    }

    /// <summary>KSA 5707's ambient / reflection term, verbatim (only renamed, plus an unused reflection-probe argument).
    /// 6067 counts the ground as black in reflections and dropped the rough-metal blend towards the whole-sky ambient:
    /// metal parts (Starship steel, tower arms) went near black (user 12-13: "se sigue viendo bastante negro").</summary>
    private const string OctoberAmbient = @"
// ---- KittenIce: KSA 5707 ambient lighting (October look)
vec3 kiOctoberAmbient(
    vec3 worldPos,
    vec3 N,
    vec3 V,
    float dotNV,
    vec3 F0,
    vec3 albedo,
    float metallic,
    float roughness,
    float ao,
    uint starReflections,
    uint atmosphereReflections,
    float starsMultiplier,
    bool receivesReflectionProbe
)
{

    vec3 F = F_SchlickR(dotNV, F0, roughness);
    vec3 kS = F;

    vec3 kD = 1.0 - kS;
    kD *= 1.0 - metallic;

    if ((starReflections == 0u) && (atmosphereReflections == 0u))
    {
        return vec3(0.0);
    }

    // Planet intersections
    // --------------------------------------------------------------------

    // N
    float planetRadius = global.lighting.planetRadius;
    
    // Approximate a smaller planet radius for when we are intersecting the planet surface inside a crater and don't 
    // want to have an intersection from being inside the planet
    float planetRadiusSmall = global.lighting.planetRadius * 0.9;
    
    vec3 planetPos = global.lighting.planetPosition.xyz;
    vec2 planetIntersectInfoNSmall = RaySphereIntersection(
        planetPos,
        planetRadiusSmall,
        worldPos,
        N
    );
    bool intersectPlanetNSmall = planetIntersectInfoNSmall.y > 0.0;
    
    // R
    vec3 R = reflect(-V, N);
    vec2 planetIntersectInfoRSmall = RaySphereIntersection(
        planetPos,
        planetRadiusSmall,
        worldPos,
        R
    );
    bool intersectPlanetRSmall = planetIntersectInfoRSmall.y > 0.0;

    float atmosDistFactor = atmosDistFactor(worldPos);
    
    // Stars
    // --------------------------------------------------------------------
    vec3 starsDiff = vec3(0.0);
    vec3 starsSpec = vec3(0.0);
    if (starReflections != 0u)
    {
        vec3 cubemapN = N;

        // Convert cubemap coordinates into Vulkan coordinate space as Vulkan is left-handed y down
        cubemapN.y *= -1.0;

        // Hardcode this number to be just above the max texel value of the irradiance texture to avoid needing the
        // texture at all. The result still looks the same.
        starsDiff = vec3(0.004);

        // Disable stars where we are intersecting with the planet when we are near the ground, but enable them if there
        // is no atmosphere so that we don't get an ugly black planet intersection
        //
        // atmosphereReflections != 0 to avoid bad looking black planet intersection
        if (intersectPlanetNSmall && (atmosphereReflections != 0))
        {
            // Disable stars near the ground
            starsDiff *= atmosDistFactor;
        }

        vec3 cubemapR = reflect(-V, N);

        // Convert cubemap coordinates into Vulkan coordinate space as Vulkan is left-handed y down
        cubemapR.y *= -1.0;

        // The textureLod will be slightly off blending between non-linear color values here, but it doesn't seem to make
        // much difference
        starsSpec = textureLod(STARS_PREFILTERED_SAMPLER, cubemapR, roughness * MAX_STARS_REFLECTION_LOD).rgb;

        // Disable stars where we are intersecting with the planet when we are near the ground, but enable them if there
        // is no atmosphere so that we don't get an ugly black planet intersection
        //
        // atmosphereReflections != 0 to avoid bad looking black planet intersection
        if (intersectPlanetRSmall && (atmosphereReflections != 0))
        {
            // Disable stars near the ground
            starsSpec *= atmosDistFactor;
        }
    }

    // Atmosphere
    vec3 transmittanceN = vec3(1.0);
    vec3 inscatterN = vec3(0.0);

    vec3 transmittanceR = vec3(1.0);
    vec3 inscatterR = vec3(0.0);
    
    if (atmosphereReflections != 0u && atmosDistFactor < 1.0)
    {
        float atmosRadius = global.lighting.planetRadius + global.lighting.atmosphereHeight;

        // Diffuse contribution
        // ------------------------------------------------------------
        // Use the ambient LUT for a pre-filtered ambient for all directions of the sky
        inscatterN = GetAmbient(worldPos, global.lighting.planetPosition.xyz, normalize(global.lighting.sunPosition.xyz - worldPos),
            global.lighting.planetRadius, atmosRadius, AMBIENT_LUT_TEXTURE, GLOBAL_CLAMP_SAMPLER,
            float(global.lighting.atmosphereLutLayer)) * global.lighting.sunColor.rgb;
        
        float ambientBrightness = 1.0; float ambientSaturation = 0.7;
        
        inscatterN = mix(vec3(length(inscatterN)), inscatterN, ambientSaturation);
        inscatterN *= ambientBrightness;

        // Futher darken ambient to emulate occlusion when pointing away from the sky
        inscatterN *= 0.5 + 0.5 * saturate(dot(N, normalize(worldPos - global.lighting.planetPosition.xyz)));

        inscatterN *= global.lighting.sunColor.rgb;

        // Disable atmosphere reflections in space as we don't have a way to reflect the planet, so it won't look good
        transmittanceN = mix(transmittanceN, vec3(1.0), atmosDistFactor);
        inscatterN *= 1.0 - atmosDistFactor;

        // Specular contribution
        // ------------------------------------------------------------
        vec2 atmosIntersectInfoR = RaySphereIntersection(
            global.lighting.planetPosition.xyz,
            atmosRadius,
            worldPos,
            R
        );
        bool intersectAtmosR = atmosIntersectInfoR.y > 0.0;

        // Use max() here as the intersection may return a negative value
        float atmosStartDistanceR = max(atmosIntersectInfoR.x, 0.0);

        // Avoid expensive atmosphere sampling when outside of the atmosphere
        if (intersectAtmosR)
        {
            // Use the sky lut for all reflection angles as the planet intersection doesn't look good as a grey circle.
            // The sky LUTs are per-viewport, so they are reached through this viewport's bindless handles
            GetSkyColorFromLuts(R, global.lighting.planetPosition.xyz, global.lighting.sunPosition.xyz,
                global.lighting.planetRadius, atmosRadius, SKY_LUT_R_TEXTURE, SKY_LUT_GB_TEXTURE, SKY_LUT_SAMPLER,
                inscatterR, transmittanceR);
            inscatterR *= global.lighting.sunColor.rgb;

            // Disable atmosphere reflections in space as we don't have a way to reflect the planet, so it won't look good
            transmittanceR = mix(transmittanceR, vec3(1.0), atmosDistFactor);
            inscatterR *= 1.0 - atmosDistFactor;
        }
    }

    // Hack: we don't have prefiltering based on roughness for reflections which gives a glossy look to many materials
    // Lerp towards the prefiltered diffuse ambient to give a plausible rough specular until we add a better reflection
    // filtering solution
    inscatterR = mix(inscatterR, inscatterN, roughness);
    
    // Final composition    
    vec3 skyDiffuse = starsDiff * starsMultiplier * transmittanceN + inscatterN;
    vec3 prefilteredColor = starsSpec * starsMultiplier * transmittanceR + inscatterR;
#if KI_CLOUD_LIGHT
    // 12-23: the clouds' own light (6067), which this October term never had: under an overcast sky the sun is shadowed by the clouds and
    // nothing took its place - the steel went black (user: 'cuando hay nubes se ve muy apagado y muy negro')
    if (atmosphereReflections != 0u)
        ApplyCloudLighting(worldPos, N, R, global.lighting.sunColor.rgb, skyDiffuse, prefilteredColor);
#endif
    vec3 diffuse = skyDiffuse * albedo;

    vec3 specular = vec3(0.0);
    
    // If prefilteredColor is black due to stars and atmosphere disabled in the game settings, skip the texture sample
    if (!all(equal(prefilteredColor, vec3(0.0))))
    {
        vec2 brdf = texture(BRDF_SAMPLER, vec2(dotNV, roughness)).rg;
        specular = prefilteredColor * (F * brdf.r + brdf.g);
    }

    return (kD * diffuse + specular) * ao;
}
";

    private static string CloudFlags()
    {
        var st = Settings.Current;
        string deck = Math.Clamp(st.GroundLight, 0, 3).ToString("0.0##", System.Globalization.CultureInfo.InvariantCulture);
        return "#define KI_CLOUD_LIGHT " + (st.CloudLight ? "1" : "0") + "\n#define KI_GROUND_LIGHT " + deck
            + "\n#define KI_STEEL_GAIN " + F(st.SteelGain, 3) + "\n#define KI_STEEL_WIDE " + F(st.SteelWide, 1)
            + "\n#define KI_MIRROR " + F(st.SteelMirror, 1) + "\n#define KI_MIRROR_ROUGH " + F(st.SteelMirrorRough, 1) + "\n";
        static string F(float v, float max) => Math.Clamp(v, 0, max).ToString("0.0##", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>What a polished hull sees below the horizon (12-23): KSA counts it as black (its sky and stars hold
    /// no ground; its reflection probe does, see kiProbe), so the steel's lower half mirrored nothing. Here: the lit ground near it, the bright cloud deck once above it, as a wide
    /// source filling the cap under the horizon - its reflection for the metal, its bounce for the rest. Dark at night.</summary>
    /// <summary>SteelDebug: every metal pixel in stripes of 16 px, 9 a cycle, the first one white: 1 not-a-number in the sun's light (red), in the steel's
    /// (green), in the sum (blue); 2 the BRDF table; 3 all it mirrors; 4 the sky's light on it; 5 the ground's light; 6 the metal's colour; 7 roughness,
    /// steel share, cos of the view; 8 the sum (red where negative).</summary>
    private const string DebugView = @"
vec3 kiDbg[7] = vec3[7](vec3(0.0), vec3(0.0), vec3(0.0), vec3(0.0), vec3(0.0), vec3(0.0), vec3(0.0));
float kiBad(vec3 v) { return any(isnan(v)) || any(isinf(v)) ? 1.0 : 0.0; }
vec3 kiDebug(vec3 sum)
{
    int k = int(gl_FragCoord.x / 16.0) % 9;
    if (k == 0) return vec3(1.0);
    if (k == 1) return vec3(kiDbg[0].x, kiDbg[0].y, kiBad(sum));
    if (k == 8) return kiBad(sum) > 0.0 ? vec3(1.0, 0.0, 1.0) : any(lessThan(sum, vec3(-1e-6))) ? vec3(1.0, 0.0, 0.0) : sum;
    vec3 v = kiDbg[k - 1];
    return kiBad(v) > 0.0 ? vec3(1.0, 0.0, 1.0) : v;
}
#define KI_DBG(x) x
";

    private const string DeckLight = @"
#ifndef KI_FRAGCOORD
#define KI_FRAGCOORD gl_FragCoord
#endif

// ---- KittenIce: light from the ground / the cloud deck below
vec3 kiAmbientLut(vec3 worldPos, vec3 L)
{
    return GetAmbient(worldPos, global.lighting.planetPosition.xyz, L, global.lighting.planetRadius,
        global.lighting.planetRadius + global.lighting.atmosphereHeight, AMBIENT_LUT_TEXTURE, GLOBAL_CLAMP_SAMPLER,
        float(global.lighting.atmosphereLutLayer)) * global.lighting.sunColor.rgb;
}

// how much of a surface is lit as satin steel (kiDeckLight): metal, in the air
float kiSteel(vec3 worldPos, float metallic)
{
    if (KI_STEEL_GAIN <= 0.0 || global.lighting.atmosphereHeight <= 0.0 || KI_GROUND_LIGHT <= 0.0 || SHOW_ATMOS == 0u) return 0.0;
    return smoothstep(0.5, 0.9, metallic) * (1.0 - atmosDistFactor(worldPos));
}

vec3 kiDeckLight(vec3 worldPos, vec3 N, vec3 V, vec3 L, float dotNV, vec3 F0, vec3 albedo, float metallic, float roughness, float ao)
{
    if (global.lighting.atmosphereHeight <= 0.0 || KI_GROUND_LIGHT <= 0.0 || SHOW_ATMOS == 0u) return vec3(0.0);
    vec3 rel = worldPos - global.lighting.planetPosition.xyz;
    float r = length(rel);
    vec3 zen = rel / r;
    float alt = max(r - global.lighting.planetRadius, 0.0);
    float ratio = clamp(global.lighting.planetRadius / r, 0.0, 1.0);
    float horizon = -sqrt(max(1.0 - ratio * ratio, 0.0));
    float above = smoothstep(3000.0, 13000.0, alt);      // over the clouds
    float space = atmosDistFactor(worldPos);
    // the sun on it, softened over the terminator; near the ground it stands in the same cloud shadow as the vessel
    float sunUp = dot(zen, L);
    float mu = max(sunUp, 0.0) * 0.96 + 0.04 * smoothstep(-0.10, 0.06, sunUp);
    vec3 sun = global.lighting.sunColor.rgb * global.lighting.occlusionColor.rgb;
    vec3 E = sun * mu / PI * mix(GetScreenCloudShadows(KI_FRAGCOORD), 1.0, above);
    vec3 ambientLut = kiAmbientLut(worldPos, L);
    if (above < 1.0)
    {
        // and the sky's and the clouds' light on it, by KSA's own terrain formula: with less, what the steel mirrors is dimmer than the
        // ground beside it and the tone curve's toe sinks it to black
        vec3 sky, unused;
        GetPresampledSkyLighting(worldPos, zen, 1.0, ambientLut, 1.0, sky, unused);
        E += sky * (1.0 - above);
    }
    vec3 deck = E * mix(vec3(0.24, 0.235, 0.21), vec3(0.56, 0.58, 0.61), above) * KI_GROUND_LIGHT;
    vec3 R = reflect(-V, N);
    float w = 0.08 + 0.45 * roughness;
    float seen = 1.0 - smoothstep(horizon - w, horizon + w, dot(R, zen));
    vec2 brdf = texture(BRDF_SAMPLER, vec2(dotNV, roughness)).rg;
    vec3 spec = deck * seen * (F0 * brdf.r + brdf.g);
    // (in space KSA adds the planet's diffuse shine itself)
    vec3 diff = deck * albedo * (1.0 - F_SchlickR(dotNV, F0, roughness)) * (1.0 - metallic) * (0.5 - 0.5 * dot(N, zen)) * ratio * ratio * (1.0 - space);
    // satin steel: a wide lobe, so it always holds some of the sky and some of the ground - no jump from white to black as the camera goes round
    float steel = kiSteel(worldPos, metallic);
    KI_DBG(kiDbg[1] = vec3(brdf, 0.0); kiDbg[4] = deck; kiDbg[5] = F0; kiDbg[6] = vec3(roughness, steel, dotNV);)
    if (steel > 0.0)
    {
        vec3 Rs = normalize(R + zen * max(0.03 - dot(R, zen), 0.0));     // KSA's sky is black under the horizon: that half is the ground's
        vec3 skyN, skyR;
        GetAmbientLutSurfaceLighting(worldPos, N, Rs, ambientLut, skyN, skyR);
        float nearCam = PrefilteredSkyWeight(worldPos);
        if (nearCam > 0.0)
        {
            vec3 d, s;
            GetPrefilteredSkyLighting(worldPos, N, Rs, roughness, d, s);
            skyN = mix(skyN, d, nearCam);
            skyR = mix(skyR, s, nearCam);
        }
        ApplyCloudLighting(worldPos, N, Rs, global.lighting.sunColor.rgb, skyN, skyR);
        vec3 wide = skyN + deck * (0.5 - 0.5 * dot(N, zen));
        vec3 env = mix(mix(skyR, deck, seen), wide, KI_STEEL_WIDE);
        KI_DBG(kiDbg[2] = env; kiDbg[3] = skyN;)
        spec = mix(spec, env * (F0 * brdf.r + brdf.g) * KI_STEEL_GAIN, steel);
    }
    KI_DBG(kiDbg[0].y = kiBad((spec + diff) * ao);)
    return (spec + diff) * ao;
}
";

    private const string SafeNormal = @"
// ---- KittenIce: normal map normal, safe on zero-area UV triangles
vec3 kiSafeNormal(vec3 normalMap, vec3 N, vec3 V, vec2 uv)
{
    vec2 du1 = dFdx(uv);
    vec2 du2 = dFdy(uv);
    float uvArea = abs(du1.x * du2.y - du1.y * du2.x);
    vec3 n = getNormalFromMap_ShaderX(normalMap, N, V, uv);
    if (!(uvArea > 1e-14) || any(isnan(n)) || any(isinf(n)) || !(dot(n, n) > 1e-6))
        return normalize(N);
    return n;
}
";

    /// <summary>Every normal-map call in the shader body goes through kiSafeNormal (declared just before main).</summary>
    private static string UseSafeNormals(string s)
    {
        if (!Settings.Current.SafeNormals) return s;
        int n = 0, i;
        const string call = "= getNormalFromMap_ShaderX(";
        while ((i = s.IndexOf(call, StringComparison.Ordinal)) >= 0) { s = s.Substring(0, i) + "= kiSafeNormal(" + s.Substring(i + call.Length); n++; }
        if (n == 0) throw new InvalidOperationException("no normal-map call found");
        // right after KSA's own function (SharedFrag.glsl), before any caller
        int def = s.IndexOf("vec3 getNormalFromMap_ShaderX(", StringComparison.Ordinal);
        if (def < 0) throw new InvalidOperationException("getNormalFromMap_ShaderX not found");
        int end = s.IndexOf("\n}\n", def, StringComparison.Ordinal);
        if (end < 0) throw new InvalidOperationException("end of getNormalFromMap_ShaderX not found");
        end += 3;
        return s.Substring(0, end) + SafeNormal + s.Substring(end);
    }

    /// <summary>Satin finish for every part (user 12-13: "que se vea bien siempre"): converted meshes are near-perfect mirrors
    /// (metallic 1, low roughness), so they show whatever the sky behind the camera is - black in a dark or low-sun sky.
    /// Like the HLS fix (roughness 0.6, 10-24) but in the shader for all parts: at most MaxMetallic metallic (the rest takes
    /// sun and ambient on its own colour) and at least MinRoughness (the reflection blends towards the whole-sky light).</summary>
    private static string MetalFinish()
    {
        var st = Settings.Current;
        if (st.MaxMetallic >= 1 && st.MinRoughness <= 0) return "";
        string mm = Math.Clamp(st.MaxMetallic, 0, 1).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        string mr = Math.Clamp(st.MinRoughness, 0, 1).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        return "\n    // ---- KittenIce: satin metal (never a black mirror)\n    metallic = min(metallic, " + mm + ");\n    rough = max(rough, " + mr + ");\n";
    }

    private const string VertDecl = @"
// ---- KittenIce: tank ice (packed by KittenIce into Temperature / TfiThickness)
#if defined(ENABLE_TEMPERATURE) && defined(ENABLE_THIN_FILM) && !defined(ENABLE_EMISSIVE)
#define KITTENICE 1
layout (location = 11) out flat vec4 outIceBands;   // bottom, top of band A; bottom, top of band B (hull axis, m)
layout (location = 12) out flat vec4 outIceParams;  // cover 0..1, axis, 1 = ice part, 1 = show bands
layout (location = 13) out vec3 outIceLocal;
layout (location = 14) out vec3 outIceLocalNormal;
layout (location = 15) out flat float outIceRMax;   // frost only inside this radius (tank wall, not chines)
layout (location = 16) out flat vec4 outIceRes;     // top of the leftover patches above band A, B; what is left there
layout (location = 17) out flat vec4 outWear;       // re-entry wear 0..1, the ship's own number, 1 tiles / 2 steel, which piece
#endif
";

    private const string VertMain = @"
    #ifdef KITTENICE
    outIceBands = vec4(0.0);
    outIceParams = vec4(0.0);
    outIceLocal = localPos;
    outIceLocalNormal = localNormal;
    outIceRMax = 1e6;
    outIceRes = vec4(-1e6, -1e6, 0.0, 0.0);
    outWear = vec4(0.0);
    if (instanceData.Temperature < -1.5)
    {
        // exact integers in floats (24 bits each), heights over -40..40 m along the hull axis - what moves, finely:
        // A = [hiA 14][leftA 7][cover hi 3], B = [hiB 14][leftB 7][cover lo 3], C (Wetness) = [resA 12][resB 12]
        // what stays put rides in the free high bits of the state flags: [loA 7][loB 7][rmax 3][axis 2] from bit 12
        // hi = frost line (5 mm), res = top of the leftovers (2 cm), left = share of them still there at res, lo = band
        // bottom (0.63 m)
        // the three are the low 24 bits of the floats; over them, wear: piece and surface, dose, the ship's number (IceShader.Bits)
        uint wt = floatBitsToUint(instanceData.Temperature), wf = floatBitsToUint(instanceData.TfiThickness), ww = floatBitsToUint(instanceData.Wetness);
        uint a = wt & 0xFFFFFFu, b = wf & 0xFFFFFFu, cw = ww & 0xFFFFFFu;
        uint what = ((wt >> 24u) & 0x7Fu) - 64u;
        outWear = vec4(float(((wf >> 24u) & 0x7Fu) - 32u + ((wf >> 31u) << 6u)) / 127.0, float(((ww >> 24u) & 0x7Fu) - 32u + ((ww >> 31u) << 6u)), float(what & 3u), float(what >> 2u));
        // bit 13 is KSA 6067's receives-the-reflection-probe flag (ORed in after us): ours sit at bit 12 and from bit 14
        uint hl = uint(instanceData.Highlighted);
        uint fl = ((hl >> 12u) & 1u) | ((hl >> 14u) << 1u);
        outIceBands = vec4(float(fl & 127u) * (80.0 / 128.0), float(a >> 10u) * (80.0 / 16384.0),
                           float((fl >> 7u) & 127u) * (80.0 / 128.0), float(b >> 10u) * (80.0 / 16384.0)) - 40.0;
        outIceRes = vec4(vec2(float((cw >> 12u) & 4095u), float(cw & 4095u)) * (80.0 / 4096.0) - 40.0,
                         float((a >> 3u) & 127u) / 127.0, float((b >> 3u) & 127u) / 127.0);
        uint cover = ((a & 7u) << 3u) | (b & 7u);
        uint rq = (fl >> 14u) & 7u;
        outIceRMax = rq == 7u ? 1e6 : 4.4 + float(rq) * 0.1;
        uint axis = (fl >> 17u) & 3u;
        outStateFlags = uint(instanceData.Highlighted) & 4095u;
        #ifdef ENABLE_WETNESS
        outWetness = 0.0;
        #endif
        outIceParams = vec4(float(cover) / 63.0, float(axis == 3u ? 0u : axis), 1.0, axis == 3u ? 1.0 : 0.0);
    }
    #endif
";

    private const string FragDecl = @"
// ---- KittenIce: tank ice
#if defined(ENABLE_TEMPERATURE) && defined(ENABLE_THIN_FILM) && !defined(ENABLE_EMISSIVE)
#define KITTENICE 1
layout (location = 11) in flat vec4 inIceBands;
layout (location = 12) in flat vec4 inIceParams;
layout (location = 13) in vec3 inIceLocal;
layout (location = 14) in vec3 inIceLocalNormal;
layout (location = 15) in flat float inIceRMax;
layout (location = 16) in flat vec4 inIceRes;
layout (location = 17) in flat vec4 inWear;
#define KI_ICE_PART (inIceParams.z > 0.5)

float kiHash(vec3 p)
{
    p = fract(p * 0.3183099 + 0.1);
    p *= 17.0;
    return fract(p.x * p.y * p.z * (p.x + p.y + p.z));
}

float kiNoise(vec3 x)
{
    vec3 i = floor(x);
    vec3 f = fract(x);
    f = f * f * (3.0 - 2.0 * f);
    return mix(mix(mix(kiHash(i + vec3(0, 0, 0)), kiHash(i + vec3(1, 0, 0)), f.x),
                   mix(kiHash(i + vec3(0, 1, 0)), kiHash(i + vec3(1, 1, 0)), f.x), f.y),
               mix(mix(kiHash(i + vec3(0, 0, 1)), kiHash(i + vec3(1, 0, 1)), f.x),
                   mix(kiHash(i + vec3(0, 1, 1)), kiHash(i + vec3(1, 1, 1)), f.x), f.y), f.z);
}

float kiFbm(vec3 p)
{
    float s = 0.0;
    float a = 0.5;
    for (int i = 0; i < 4; i++)
    {
        s += a * kiNoise(p);
        p = p * 2.03 + vec3(17.1, 5.3, 11.7);
        a *= 0.5;
    }
    return s / 0.9375;
}

// triplanar sample of one of KSA's frost textures in the mesh frame (macros: textureSampler is declared further down)
#define KI_TEX(tex, uv) texture(sampler2D(globalTextures[tex], textureSampler), uv)
#define kiTri(tex, p, bw) (KI_TEX(tex, (p).zy).rgb * (bw).x + KI_TEX(tex, (p).xz).rgb * (bw).y + KI_TEX(tex, (p).xy).rgb * (bw).z)
#define kiTriN(tex, p, bw) (vec3(KI_TEX(tex, (p).zy).rg * 2.0 - 1.0, 0.0) * (bw).x + vec3(KI_TEX(tex, (p).xz).rg * 2.0 - 1.0, 0.0) * (bw).y + vec3(KI_TEX(tex, (p).xy).rg * 2.0 - 1.0, 0.0) * (bw).z)

// leftover frost above a band's cold top (hi) up to res: patches survive longer where the wall went dry later
// (near the frost line); blot is the frost thickness noise, the thick blotches last longest
float kiResidue(float h, float hi, float res, float left, float blot)
{
    if (res <= hi + 0.05 || h <= hi) return 0.0;
    float u = clamp((h - hi) / (res - hi), 0.0, 1.0);
    // from all of it at the frost line to what is left on the longest-dry wall
    float surv = exp(log(max(left, 0.03)) * u);
    return smoothstep(1.0 - surv - 0.04, 1.0 - surv + 0.04, blot) * (1.0 - smoothstep(res - 0.5, res + 0.3, h));
}

// frost between bottom and top (hull axis); the top edge (the liquid level) is ragged
float kiBand(float h, float lo, float hi, float wobble)
{
    if (hi <= lo + 0.01) return 0.0;
    return smoothstep(lo - 0.12, lo + 0.12, h) * (1.0 - smoothstep(hi + wobble - 0.22, hi + wobble + 0.22, h));
}
#else
#define KI_ICE_PART false
#endif
";

    // (before the ice, which lies on top; it still tells tiles from steel by the clean colour)
    private const string FragWear = @"
    #ifdef KITTENICE
    float kiLum = dot(sampledColor, vec3(0.2126, 0.7152, 0.0722));
    if (KI_ICE_PART && inWear.x > 0.001 && inWear.z > 0.5)
        kiWear(int(inWear.z + 0.5), int(inWear.w + 0.5), inIceLocal, inIceLocalNormal, inUv, inWear.x, int(inWear.y + 0.5), sampledColor, rough, metallic);
    #endif
";

    private const string FragIce = @"
    #ifdef KITTENICE
    if (KI_ICE_PART && planetShine)
    {
        int kiAxis = int(inIceParams.y + 0.5);
        float h = kiAxis == 0 ? inIceLocal.x : (kiAxis == 1 ? inIceLocal.y : inIceLocal.z);
        vec2 radial = kiAxis == 0 ? inIceLocal.yz : (kiAxis == 1 ? inIceLocal.xz : inIceLocal.xy);
        vec3 nl = normalize(inIceLocalNormal);
        vec2 nRad = kiAxis == 0 ? nl.yz : (kiAxis == 1 ? nl.xz : nl.xy);
        float rLen = max(length(radial), 1e-4);
        // only the outer wall (not floors, rings' tops or the inside)
        float wall = smoothstep(0.35, 0.75, dot(nRad, radial / rLen));
        // only the tank wall and what sits on it: not chines or fairings standing off the hull
        wall *= 1.0 - smoothstep(inIceRMax - 0.03, inIceRMax + 0.03, rLen);
        vec3 cyl = vec3(radial / rLen * 4.5, h);
        float wobble = (kiFbm(cyl * vec3(0.9, 0.9, 0.35)) - 0.5) * 0.7;
        float bandA = kiBand(h, inIceBands.x, inIceBands.y, wobble);
        float bandB = kiBand(h, inIceBands.z, inIceBands.w, wobble);
        float inBand = max(bandA, bandB);
        bool inRes = (h > inIceBands.y - 0.3 && h < inIceRes.x + 0.3) || (h > inIceBands.w - 0.3 && h < inIceRes.y + 0.3);
        if (inIceParams.w > 0.5)
        {
            // tank check: band A blue, band B green
            vec3 tint = bandA >= bandB ? vec3(0.05, 0.25, 1.0) : vec3(0.1, 1.0, 0.2);
            sampledColor = mix(sampledColor, tint, 0.65 * inBand * max(wall, 0.3));
            if (inRes && inBand < 0.5) sampledColor = mix(sampledColor, vec3(0.9, 0.9, 0.95), 0.35 * max(wall, 0.3));
        }
        else if ((inBand > 0.001 || inRes) && wall > 0.001)
        {
            // frost thickness: big blotches, vertical streaks (condensate runs down the tank) and grain
            float big = kiFbm(cyl * 0.3);
            float streak = kiFbm(cyl * vec3(1.4, 1.4, 0.1));
            float grain = kiNoise(cyl * 11.0);
            float thick = clamp(0.45 * big + 0.42 * streak + 0.13 * grain, 0.0, 1.0);
            // leftovers above the cold wall: patches and streaks that thin out with time dry
            float res = max(kiResidue(h, inIceBands.y, inIceRes.x, inIceRes.z, thick), kiResidue(h, inIceBands.w, inIceRes.y, inIceRes.w, thick));
            float frost = max(inBand, res * 0.9);
            // as the layer goes (vacuum, re-entry) the thin parts clear first
            float cover = inIceParams.x;
            float keep = smoothstep(1.0 - cover - 0.06, 1.0 - cover + 0.06, thick * 0.92 + 0.08);
            // thinner right at the frost line
            float edge = max(smoothstep(0.0, 0.6, inBand), res);
            // no frost on the black heat-shield tiles, only on bare steel
            float tiles = smoothstep(0.05, 0.12, kiLum);
            float amount = frost * wall * keep * tiles;
            // thin frost lets the steel (welds, rings) show through; thick frost hides it
            float opacity = amount * mix(0.5, 0.97, smoothstep(0.2, 0.75, thick * edge));
            if (opacity > 0.001)
            {
                vec3 bw = abs(nl);
                bw = pow(bw, vec3(6.0));
                bw /= dot(bw, vec3(1.0));
                // two scales so the texture never repeats visibly
                vec3 d1 = kiTri(int(globalConstants.frostDiffuseHandle), inIceLocal * 0.75, bw);
                vec3 d2 = kiTri(int(globalConstants.frostDiffuseHandle), inIceLocal * 0.13 + vec3(3.1, 7.7, 1.3), bw);
                vec3 iceDiffuse = gammaToLinear(mix(d1, d2, 0.5));
                iceDiffuse = mix(iceDiffuse, vec3(0.93, 0.95, 0.97), 0.7);
                // thin: grey-blue film over the steel; thick: white, a little darker in the shadowed grain
                iceDiffuse = mix(vec3(0.62, 0.68, 0.74), iceDiffuse, smoothstep(0.15, 0.7, thick));
                iceDiffuse *= mix(0.9, 1.03, grain);
                vec3 iceORM = mix(kiTri(int(globalConstants.frostPbrHandle), inIceLocal * 0.75, bw), kiTri(int(globalConstants.frostPbrHandle), inIceLocal * 0.13, bw), 0.5);
                vec3 iceN = kiTriN(int(globalConstants.frostNormalHandle), inIceLocal * 0.75, bw) * mix(0.7, 1.6, thick)
                          + kiTriN(int(globalConstants.frostNormalHandle), inIceLocal * 0.13, bw) * 0.6;
                sampledNormal = mix(sampledNormal, iceN, opacity);
                sampledColor = mix(sampledColor, iceDiffuse, opacity);
                ao = mix(ao, iceORM.r * mix(0.8, 1.0, thick), opacity);
                rough = mix(rough, mix(0.6, 0.93, thick), opacity);
                metallic = mix(metallic, 0.0, opacity);
                worldNormal = getNormalFromMap_ShaderX(sampledNormal, inNormal, -inWorldPosition, inUv);
            }
        }
    }
    #endif
";

    // ---------------------------------------------------------------- packing

    /// <summary>Height along the hull axis (-40..40 m) to an n-bit code.</summary>
    private static uint Qh(double x, int bits, uint max) => (uint)Math.Clamp(Math.Round((x + 40.0) * (1 << bits) / 80.0), 0, max);
    private static uint QhFloor(double x, int bits, uint max) => (uint)Math.Clamp(Math.Floor((x + 40.0) * (1 << bits) / 80.0), 0, max);

    /// <summary>
    /// The three values written into the part's Temperature, TfiThickness and Wetness: A, B and C, 24 bits each, in the
    /// low bits of the floats (<see cref="Bits"/>). Bands with top &lt;= bottom draw nothing. leftA/B: share of the leftover patches
    /// still on the wall at resA/B. maxRadius: frost only inside it (4.4..5.0 m in 0.1 m steps; 0 = no limit).
    /// </summary>
    public static (float temperature, float tfi, float wetness, int flags) Pack(double loA, double hiA, double loB, double hiB, double resA, double resB,
        double leftA, double leftB, double cover, int axis, bool showBands, double maxRadius, bool floorLo = false)
    {
        uint c = (uint)Math.Clamp(Math.Round(cover * 63.0), 0, 63);
        uint rq = maxRadius > 0 && maxRadius < 5.05 ? (uint)Math.Clamp(Math.Round((maxRadius - 4.4) * 10.0), 0, 6) : 7u;
        uint ax = showBands ? 3u : (uint)Math.Clamp(axis, 0, 2);
        uint la = (uint)Math.Clamp(Math.Round(leftA * 127.0), 0, 127), lb = (uint)Math.Clamp(Math.Round(leftB * 127.0), 0, 127);
        uint a = (Qh(hiA, 14, 16380) << 10) | (la << 3) | (c >> 3);
        uint b = (Qh(hiB, 14, 16383) << 10) | (lb << 3) | (c & 7u);
        uint w = (Qh(resA, 12, 4095) << 12) | Qh(resB, 12, 4095);
        // band bottoms in 0.63 m steps: the lowest one rounded down on small auto tanks so their bottom is never left
        // bare (the mesh ends there anyway)
        uint qa = floorLo ? QhFloor(loA, 7, 127) : Qh(loA, 7, 127);
        uint f = (qa | (Qh(loB, 7, 127) << 7) | (rq << 14) | (ax << 17)) << 12;
        // 6067: bit 13 belongs to KSA (reflection probe, ORed in after us): bit 0 of ours at bit 12, the rest from bit 14
        uint fBits = f >> 12;
        uint placed = ((fBits & 1u) << 12) | ((fBits >> 1) << 14);
        return (Bits(a, 64, true), Bits(b, 32, false), Bits(w, 32, false), unchecked((int)placed));
    }

    /// <summary>24 bits in the low bits of a float that is always an ordinary number: the exponent's upper seven bits start at 64 (with the minus: at or
    /// below -2, what marks an ice part) or 32 and leave room for 5 and 6 more bits, the sign of the second kind for one more.</summary>
    private static float Bits(uint v, uint high, bool minus) => BitConverter.UInt32BitsToSingle((v & 0xFFFFFFu) | (high << 24) | (minus ? 0x80000000u : 0));

    /// <summary>The wear laid over what <see cref="Pack"/> made: surf 1 tiles, 2 steel; kind the piece (WearShader); dose and seed 0..127.</summary>
    public static (float temperature, float tfi, float wetness) WithWear(float temperature, float tfi, float wetness, int surf, int kind, int dose, int seed)
    {
        uint Up(float f, int extra) => (BitConverter.SingleToUInt32Bits(f) & 0xFFFFFFu) | ((32u + ((uint)extra & 63u)) << 24) | (((uint)extra >> 6 & 1u) << 31);
        uint t = (BitConverter.SingleToUInt32Bits(temperature) & 0xFFFFFFu) | ((64u + ((uint)surf & 3u | ((uint)kind & 7u) << 2)) << 24) | 0x80000000u;
        return (BitConverter.UInt32BitsToSingle(t), BitConverter.UInt32BitsToSingle(Up(tfi, dose)), BitConverter.UInt32BitsToSingle(Up(wetness, seed)));
    }
}
