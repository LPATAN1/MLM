using System;
using System.IO;
using System.Reflection;
using System.Text;
using Brutal.VulkanApi;
using HarmonyLib;
using KSA;

namespace KittenPlasma;

/// <summary>
/// KSA's plume shader (VolumetricExhaust.frag) with its march kept to where a plume can be. 12-23 user, with a video: single frames with a white,
/// pink-edged cylinder up the OUTSIDE of the vacuum Raptors' bells. In hard vacuum the visible part of the RVac's plume comes out 0 m long (the
/// sea-level's does not: those never flickered), so the cone KSA bounds it with has no height and no direction. A ray whose bounds then run on past
/// the exit plane reads the bell's bright inside, and unfolded plumes have no radius limit there. The trigger was never reproduced outside the game;
/// what is cut here is what was drawn: behind the exit plane only rays that go in through the exit's disc go on, as KSA's own comment intends.
/// Its file is read when KSA compiles it, includes inlined; a missing anchor or a compile error falls back to KSA's own.
/// </summary>
internal static class PlumeShader
{
    private const string ShaderId = "VolumetricExhaustFrag";
    private static string? _generated;
    private static bool _failed;
    [ThreadStatic] private static bool _bypass;
    [ThreadStatic] private static string? _saved;
    public static bool Active;

    public static void Install(Harmony h)
    {
        InstallLook(h);
        InstallWind(h);
        foreach (string name in new[] { "CompileVariantWithCustomOptions", "Compile" })
        {
            var m = AccessTools.Method(typeof(ShaderReference), name);
            if (m == null) { Log.Error($"plume shader: ShaderReference.{name} not found"); continue; }
            h.Patch(m, prefix: new HarmonyMethod(typeof(PlumeShader), nameof(Prefix)), finalizer: new HarmonyMethod(typeof(PlumeShader), nameof(Finalizer)));
        }
        try
        {
            ShaderReference? s = null;
            try { s = ModLibrary.Get<ShaderReference>(ShaderId); } catch { }
            if (s == null || !s.Shader.HasValue || Active) return;      // (compiled later, with the patch)
            AccessTools.Method(typeof(ShaderReference), "DoLoad")?.Invoke(s, null);
        }
        catch (Exception ex) { Log.Error("plume shader recompile", ex); }
    }

    private static void Prefix(ShaderReference __instance)
    {
        _saved = null;
        if (_bypass || _failed || (__instance.Id ?? "") != ShaderId) return;
        try
        {
            if (_generated == null)
            {
                string dir = Path.Combine(Log.Folder, "Shaders"), path = Path.Combine(dir, "VolumetricExhaust_KittenPlasma.frag");
                string src = Patch(PlasmaShader.Inline(__instance.ModPath, 0));
                Directory.CreateDirectory(dir);
                File.WriteAllText(path, src, new UTF8Encoding(false));
                _generated = path;
            }
            _saved = __instance.LocalPath;
            __instance.LocalPath = _generated;
        }
        catch (Exception ex)
        {
            _failed = true;
            Log.Error("plume shader not patched (KSA's own is used)", ex);
        }
    }

    private static Exception? Finalizer(ShaderReference __instance, Exception? __exception, MethodBase __originalMethod, object[] __args, ref VkShaderModule? __result)
    {
        if (_saved == null) return __exception;
        __instance.LocalPath = _saved;
        _saved = null;
        if (__exception == null) { Active = true; Log.Info("plume shader: nothing drawn behind the nozzles but inside their bells"); return null; }
        Log.Error("plume shader failed to compile, using KSA's own: " + (__exception is TargetInvocationException t ? t.InnerException ?? t : __exception).Message);
        Active = false;
        _failed = _bypass = true;
        try { __result = (VkShaderModule?)__originalMethod.Invoke(__instance, __args); return null; }
        catch (TargetInvocationException ex) { return ex.InnerException ?? ex; }
        finally { _bypass = false; }
    }

    public const string Length = "axis * instance.visualExpansionLength;", SafeLength = "axis * max(instance.visualExpansionLength, min(0.01, 0.5 * instance.boundingLength));";
    public const string Anchor = "    volumeIntersects.y = max(volumeIntersects.y, bellEndDistance);\n";
    public const string Cut = @"
    // KittenPlasma: an unfolded plume has nothing behind its exit plane but what fills the bell, seen through the exit's disc
    if (!(ENABLE_PLUME_FOLD && instance.foldParameters.z > 0.0))
    {
        float kpFacing = dot(instance.axisAndBoundingRadius.xyz, worldViewDir);
        float kpExit = dot(instance.volumeTopAndLength.xyz, instance.axisAndBoundingRadius.xyz) / kpFacing;
        if (kpFacing < -1e-4) volumeIntersects.y = min(volumeIntersects.y, max(kpExit, bellEndDistance));
        else if (kpFacing > 1e-4) volumeIntersects.x = max(volumeIntersects.x, kpExit);
    }
";

    // ---- the Raptors' own look (12-24, 284; from photos of the first V3's launch): see-through and lilac at the exits, whiter and denser further down,
    // threads that grow into ragged tongues, sky through it. Only plumes whose template carries a strength in padding1 (see Mark), only in the air:
    // gone by the time the plume has opened out to six times its exit. Works in exit diameters, so one engine and 33 merged look alike.
    // tools/plumelook/look.py draws these same strings outside the game.
    public const string LookFnAnchor = "// Sample the plume at the current position and return the density for the scattering/absorbing component\n";
    public const string LookFn = @"
float KpLook()
{
    float on = intBitsToFloat(exhaustTemplate.padding1);
    return on > 0.0 ? on * (1.0 - smoothstep(2.5, 6.0, instance.coreExpansionRadius / instance.nozzleRadius)) : 0.0;
}

// x: tongues, y: threads; both about -2..2, carried along with the gas, the outside lagging behind the middle
vec2 KpFlow(float axial, vec2 across, float azimuth, float diameter, bool threadsOnly)
{
    across /= diameter;
    float radial = length(across), along = axial / diameter + 1.5 * radial * radial
        - mod(passPushConsts.animationTime * 26.0 * min(2.5, 9.0 / diameter) + 31.0 * instance.instanceRandomValue, 100.0);   // (every noise below repeats in 100)
    float thin = (textureLod(densityNoiseSampler, vec2(azimuth * 3.0 + 0.11, along * 0.05 + 0.4 * radial), 0.0).r - 0.455) * 6.0;
    if (threadsOnly) return vec2(thin);
    // across the plume in its own two directions, not round it: nothing meets on the axis
    float a = textureLod(densityNoiseSampler, vec2(across.x * 0.30 + 0.13, along * 0.11), 0.0).r;
    float b = textureLod(densityNoiseSampler, vec2(across.y * 0.30 + 0.61, along * 0.13 + 0.40), 0.0).r;
    float c = textureLod(densityNoiseSampler, vec2((across.x + across.y) * 0.62, along * 0.19 + 0.21), 0.0).r;
    float d = textureLod(densityNoiseSampler, vec2((across.x - across.y) * 0.62 + 0.5, along * 0.23 + 0.77), 0.0).r;
    return vec2((0.3 * (a + b) + 0.2 * (c + d) - 0.455) * 13.0, thin);
}

";
    public const string LookShapeAnchor = "    radialDistance += shapeNoise * coreRadius;\n";
    public const string LookShape = @"
    float kpLook = KpLook(), kpDiameter = 2.0 * instance.nozzleRadius, kpStation = axialDistance / kpDiameter;
    vec2 kpFlow = vec2(0.0);
    if (kpLook > 0.0)
    {
        if (radialDistance > 2.3 * outerRadius) return 0.0;     // (1.35 wider, 0.6 of the way in: nothing further out can be plume)
        kpFlow = KpFlow(axialDistance, vec2(dot(radialComponent, tangent), dot(radialComponent, bitangent)), azimuthalAngle, kpDiameter,
            instance.shapeLutRow < 0.0 && instance.diamondFadeAmount > 0.99);
        float kpWiden = mix(1.0, min(1.0 + 0.35 * axialFraction, max(0.8 * instance.visualExpansionRadius / outerRadius, 1.0)), kpLook);
        // stopped by the air it is flying into (PlumeWind): it opens out before it ends
        if (instance.shapeLutRow >= 0.0 && instance.axialFadeOutEnd < 0.98 * instance.coreLength)
            kpWiden = min(kpWiden * (1.0 + 0.55 * kpLook * smoothstep(0.25, 1.0, axialDistance / instance.axialFadeOutEnd)), max(0.86 * instance.visualExpansionRadius / outerRadius, 1.0));
        outerRadius *= kpWiden;
        coreRadius = mix(coreRadius * kpWiden, outerRadius, kpLook);
        radialDistance *= 1.0 - kpLook * clamp(0.16 * smoothstep(0.3, 7.0, kpStation) * kpFlow.x, -0.4, 0.3);
        barrelShockRadialDistance = mix(barrelShockRadialDistance, radialDistance, kpLook);
    }
";
    public const string LookGlowAnchor = "    float currentMach;\n";
    public const string LookGlow = @"
    vec3 kpGlow = vec3(0.0);
    if (kpLook > 0.0 && bellFraction <= 0.0)
    {
        // how hard it burns, from how long the plume is for its width: throttled down it is short, blue and attached, never a cloud hanging below the engine
        bool kpEngine = instance.shapeLutRow < 0.0;
        float kpPower = smoothstep(9.0, 16.0, (kpEngine ? 0.7 : 1.0) * instance.coreLength / kpDiameter);
        float kpEdge = radialDistance / outerRadius, kpFull = smoothstep(0.3, mix(2.0, 6.0, kpPower), kpStation);
        float kpFill = mix(0.35 + 0.65 * exp(-pow((kpEdge - 0.84) / 0.13, 2.0)), 1.0, kpFull) * (1.0 - smoothstep(0.72, 1.0, kpEdge));
        // threads at the exit, tongues further down
        float kpGrain = clamp(0.5 + 0.30 * mix(kpFlow.y, 0.85 * kpFlow.x + 0.5 * kpFlow.y, smoothstep(0.5, 4.0, kpStation)), 0.0, 1.5);
        kpGrain *= kpGrain * 2.2;
        kpGrain = mix(0.6 + 0.4 * kpGrain, kpGrain, 0.25 + 0.6 * kpPower);
        float kpLight = mix(mix(0.75, 0.40, kpPower), mix(0.40, 1.0, kpPower), kpFull) * (1.0 - axialFraction) * mix(1.0 - axialFraction, 1.0, kpPower);
        // an engine in a cluster is one of many threads until its plume joins the others'
        if (kpEngine) kpLight = mix(kpLight, 0.34 * (1.0 - smoothstep(0.25, 1.0, axialDistance / instance.axialFadeOutStart)), instance.diamondFadeAmount);
        kpLight *= smoothstep(0.0005, 0.004, instance.corePhysicalDensity) * transientProperties.y * foldDensityScale
            * smoothstep(instance.axialFadeInStart, instance.axialFadeInEnd, axialDistance)
            * (1.0 - smoothstep(instance.axialFadeOutStart, instance.axialFadeOutEnd, axialDistance));
        float kpDay = clamp(1.6 * max(global.lighting.occlusionColor.r, global.lighting.occlusionColor.g), 0.0, 1.0);
        vec3 kpColor = mix(vec3(0.95, 0.26, 0.80), vec3(1.0, 0.60, 0.78), clamp(0.55 * kpGrain * kpFull + 0.2, 0.0, 1.0));
        kpColor = mix(kpColor, vec3(1.0, 0.55, 0.48), 0.6 * smoothstep(0.4, 1.0, axialFraction));
        kpColor = mix(mix(vec3(0.42, 0.40, 1.0), kpColor, 0.35 + 0.5 * axialFraction), kpColor, kpPower);
        kpColor = mix(kpColor * vec3(1.10, 0.95, 0.42), kpColor, kpDay);
        kpGrain = mix(0.45 + 0.7 * kpGrain, kpGrain, kpDay);
        kpGlow = kpColor * kpLight * kpFill * kpGrain * mix(4.4, 2.5, kpDay) / (kpDiameter * max(outerRadius / instance.nozzleRadius, 1.0));
        // the shock diamonds: a row under every engine, and the bright knots of the merged plume further down
        float kpShock = max(instance.shockCellVisibility, 0.75);
        float kpDiamond = GetMachDiamondLut(coreRadius * (kpEngine ? 0.66 : 0.8), cellId, cellFraction, radialDistance + lobeOffset, 1.0 - kpShock * (1.0 - 0.6 * axialFraction))
            * (1.0 - instance.diamondFadeAmount * smoothstep(instance.diamondFadeStart, instance.diamondFadeEnd, axialDistance))
            * (1.0 - smoothstep(instance.axialFadeOutStart, instance.axialFadeOutEnd, axialDistance)) * smoothstep(instance.axialFadeInStart, instance.axialFadeInEnd, axialDistance);
        if (ENABLE_PLUME_FOLD && instance.foldParameters.z > 0.0)
            kpDiamond *= saturate((instance.foldParameters.x - axialDistance) / max(instance.shockCellLength, 1e-4));
        kpGlow += mix(vec3(0.80, 0.50, 0.95), vec3(1.0, 0.56, 0.52), kpPower) * kpDiamond * kpShock * (1.0 - axialFraction) * transientProperties.y * foldDensityScale
            * smoothstep(0.0005, 0.004, instance.corePhysicalDensity) * mix(0.5, 1.0, kpPower) * (kpEngine ? 7.5 : 3.6) / kpDiameter;
        kpGlow *= GetShockCoherence(axialDistance);
        // nothing of KSA's own shows here (a Raptor's plume absorbs nothing), so it is not worked out
        if (kpLook > 0.999 && instance.absorptionDensity <= 0.0) { emission = kpGlow; return 0.0; }
    }
";
    public const string LookMixAnchor = "        * exhaustTemplate.emissiveBrightness * GetEmissiveColorGradient(axialFraction);\n";
    public const string LookMix = @"
    if (kpLook > 0.0 && bellFraction <= 0.0) emission = mix(emission, kpGlow, min(kpLook, 1.0));
";

    public static string Patch(string s)
    {
        int i = s.IndexOf(Anchor, StringComparison.Ordinal);
        if (i < 0 || s.IndexOf(Anchor, i + 1, StringComparison.Ordinal) >= 0) throw new InvalidOperationException("anchor not found or not unique (bell end)");
        if (!s.Contains(Length, StringComparison.Ordinal)) throw new InvalidOperationException("anchor not found (expansion length)");
        i += Anchor.Length;
        s = (s[..i] + Cut.Replace("\r\n", "\n") + s[i..]).Replace(Length, SafeLength);
        try { string t = PatchLook(s); HasLook = true; return t; }
        catch (Exception ex) { HasLook = false; Log.Error("Raptor plume look not in the shader (KSA's own look stays)", ex); return s; }
    }

    public static bool HasLook;

    public static string PatchLook(string s)
    {
        foreach (var (anchor, code, after) in new[] { (LookFnAnchor, LookFn, false), (LookShapeAnchor, LookShape, true), (LookGlowAnchor, LookGlow, true), (LookMixAnchor, LookMix, true) })
        {
            int i = s.IndexOf(anchor, StringComparison.Ordinal);
            if (i < 0 || s.IndexOf(anchor, i + 1, StringComparison.Ordinal) >= 0) throw new InvalidOperationException("anchor not found or not unique: " + anchor.Trim());
            s = s.Insert(after ? i + anchor.Length : i, code.Replace("\r\n", "\n"));
        }
        return s;
    }

    // KSA rebuilds every template's data each frame: a strength in a field its shaders leave alone switches the look on, live, for the sea-level Raptors only
    private const string RaptorId = "KJ_Raptor_Med";
    private static bool _marked;

    private static void Mark(VolumetricExhaustTemplate? template, ref ExhaustTemplateData data)
    {
        if (!Active || !HasLook || !Settings.Current.RaptorLook || template?.Id != RaptorId) return;
        data.padding1 = BitConverter.SingleToInt32Bits(1f);
        if (!_marked) { _marked = true; Log.Info("Raptor plume look: on (window: Raptor glow and frost)"); }
    }

    private static void BuildPostfix(VolumetricExhaustTemplate __instance, ref ExhaustTemplateData __result) => Mark(__instance, ref __result);
    private static void BlendPostfix(VolumetricExhaustTemplate dominantTemplate, ref ExhaustTemplateData templateData) => Mark(dominantTemplate, ref templateData);

    // ---- landing burns: the Raptors' plumes are not folded back over themselves (PlumeWind.cs)
    [ThreadStatic] private static bool _raptor, _merged;
    private static bool _windSeen;

    private static void CorePrefix(VolumetricExhaustInstance volumetricExhaustInstance, bool isMerged)
    {
        _raptor = volumetricExhaustInstance?.Template?.Id?.StartsWith("KJ_Raptor", StringComparison.Ordinal) == true;
        _merged = isMerged;
    }

    private static void CoreFinalizer() => _raptor = false;

    private static bool FoldPrefix(ref ExhaustInstance shaderData, float axialWindSpeed, float airDensity, float exitDensity)
    {
        if (!_raptor || Settings.Current.RaptorFold) return true;
        PlumeWind.Shorten(ref shaderData, _merged, axialWindSpeed, airDensity, exitDensity);
        if (!_windSeen && axialWindSpeed < -30f && airDensity > 0.05f) { _windSeen = true; Log.Info("Raptor plumes into the wind: shortened, not folded"); }
        return false;
    }

    private static void InstallWind(Harmony h)
    {
        try
        {
            var core = AccessTools.Method(typeof(VolumetricExhaustRenderer), "AddInstanceCore");
            var fold = AccessTools.Method(typeof(ExhaustDeformation), "ComputePlumeFold");
            if (core == null || fold == null) { Log.Error("Raptor plumes in the wind: KSA's methods not found, they fold as before"); return; }
            h.Patch(core, prefix: new HarmonyMethod(typeof(PlumeShader), nameof(CorePrefix)), finalizer: new HarmonyMethod(typeof(PlumeShader), nameof(CoreFinalizer)));
            h.Patch(fold, prefix: new HarmonyMethod(typeof(PlumeShader), nameof(FoldPrefix)));
        }
        catch (Exception ex) { Log.Error("Raptor plumes in the wind", ex); }
    }

    private static void InstallLook(Harmony h)
    {
        try
        {
            var build = AccessTools.Method(typeof(VolumetricExhaustTemplate), "BuildShaderData");
            var blend = AccessTools.Method(typeof(VolumetricExhaustTemplate), "BlendShaderData");
            if (build == null || blend == null) { Log.Error("Raptor plume look: template methods not found"); return; }
            h.Patch(build, postfix: new HarmonyMethod(typeof(PlumeShader), nameof(BuildPostfix)));
            h.Patch(blend, postfix: new HarmonyMethod(typeof(PlumeShader), nameof(BlendPostfix)));
        }
        catch (Exception ex) { Log.Error("Raptor plume look", ex); }
    }

    // ---- what the big bells' plumes are given, every 10 s while they burn: if a flicker is ever seen again, the log says what changed between frames
    private static long _next;
    private static int _frames, _most;
    private static float _l0, _l1, _c0, _c1, _fold, _bend, _lobes, _slack;

    public static void Watch(ExhaustInstance[] all, int count)
    {
        int n = 0;
        for (int i = 0; i < count; i++)
        {
            ref ExhaustInstance e = ref all[i];
            if (e.nozzleRadius < 0.9f || e.nozzleRadius > 1.4f) continue;
            if (_frames == 0 && n == 0) { _l0 = _c0 = float.MaxValue; _l1 = _c1 = _fold = _bend = _slack = 0; _lobes = -1; _most = 0; }
            n++;
            _l0 = Math.Min(_l0, e.visualExpansionLength); _l1 = Math.Max(_l1, e.visualExpansionLength);
            _c0 = Math.Min(_c0, e.coreLength); _c1 = Math.Max(_c1, e.coreLength);
            _fold = Math.Max(_fold, e.foldParameters.Z); _bend = Math.Max(_bend, e.bendDirectionAndAngle.W);
            _lobes = Math.Max(_lobes, e.shapeLutRow); _slack = Math.Min(_slack, e.foldParameters.W);
        }
        if (n == 0) return;
        _frames++;
        _most = Math.Max(_most, n);
        long now = Environment.TickCount64;
        if (now < _next) return;
        _next = now + 10000;
        Log.Info(FormattableString.Invariant($"PLUME big bells: up to {_most} in {_frames} frames, visible length {_l0:G4}..{_l1:G4} m, core {_c0:G5}..{_c1:G5} m, fold {_fold:G3} (starts {_slack:G3} m), bend {_bend:G3}, lobes {_lobes:G3}, shader {(Active ? "ours" : "KSA's")}"));
        _frames = 0;
    }
}
