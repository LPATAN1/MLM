using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using KittenJeb.Util;

namespace KittenJeb.Game;

/// <summary>
/// Development only (LegTest "kprof=1"): times every method of a few KSA classes (inclusive wall time, any thread)
/// and logs the most expensive ones every 5 s as KPROF lines. Finds where a frame goes when KittenJeb's own timings
/// (PERF) are small. Never active in normal play.
/// </summary>
internal static class KsaProfiler
{
    private static readonly string[] TypeNames =
    {
        "KSA.Program", "KSA.Universe", "KSA.PhysicsBubble", "KSA.VehicleUpdateTask", "KSA.ConstraintSim",
        "KSA.VolumetricExhaustRenderer", "KSA.ExhaustHierarchy", "KSA.KeyframeAnimationModule",
        // the Starlink deployment window (user 10-13: fps very low until the last satellite has opened)
        "KSA.Vehicle", "KSA.VehicleUpdateState", "KSA.PartModelRenderer", "KSA.PartModelShadowCull", "KSA.MeshIndirectSystem",
        "KSA.BubbleClusterJob", "KSA.BubbleStepSegmentJob", "KSA.BubbleApplyResultsJob", "KSA.BubblePostWorkJob", "KSA.LightModule",
        "KSA.ColliderModule", "KSA.GimbalController",
        "KittenJeb.Game.SatelliteControl", "KittenJeb.Game.Starlink", "KittenJeb.Game.HallPlume", "KittenJeb.Game.Patches",
        "KittenJeb.Game.PlumeGround", "KittenJeb.Game.Vent", "KittenJeb.Game.ConstellationControl", "KittenJeb.Game.Constellation",
        "KittenJeb.Game.LegTest", "KittenJeb.Mod", "KittenJeb.UI.MainWindow", "KSA.CelestialSystem", "KSA.Orbit", "KSA.FlightPlan", "KSA.PatchedConic",
        // the pad in time warp (user 10-14: fps fall with the warp even parked on rails)
        "KittenJeb.Game.Tower", "KittenJeb.Game.LegSuspension", "KittenJeb.Game.GridFins", "KittenJeb.Game.Flaps", "KittenJeb.Game.PadLaunch",
        "KittenJeb.Game.PadEffects", "KittenJeb.Game.PadFueling", "KittenJeb.Game.StarbasePad", "KittenJeb.Game.FlightRecorder",
        "KittenJeb.Game.VirtualConstellation", "KittenJeb.Game.BubbleMergeCache", "KSA.TerrainPatch", "KSA.Celestial",
        // ~1 s stutters every few seconds with KittenJeb at 0.2 ms and no GC (10-30): streaming, terrain, rendering
        "KSA.CelestialTextureStreamer", "KSA.GpuTextureSystem", "KSA.PlanetRenderer", "KSA.PlanetMeshCollection",
        "KSA.PlanetMeshLibrary", "KSA.BubbleTerrainGrid", "KSA.BubbleTerrainBlocks", "KSA.CascadedShadowSystem",
        "KSA.GroundClutterRenderer", "KSA.CloudRenderer", "KSA.AtmosphereRenderer", "KSA.PlanetFrustumCulling",
        "KittenJeb.Game.HlsRope", "KittenJeb.Game.HlsElevator", "KittenJeb.Game.HlsRing",
        // the rest of Program.PrepareFrame (its waits and Universe were all < 100 ms in the stutters, 10-30)
        "KSA.PartTree", "KSA.InputEvents", "KSA.ExplosionFlashSystem", "KSA.ScreenshotCapture", "KSA.Networking.Network",
    };

    private static long[] _ticks = Array.Empty<long>(), _calls = Array.Empty<long>(), _max = Array.Empty<long>();
    private static readonly Dictionary<MethodBase, int> Index = new();
    private static readonly List<string> Names = new();
    private static long _lastReport;
    public static bool Active;

    /// <summary>Pilot's MEASURE button: reported until this Environment.TickCount64 (ms); the hooks then stay but stay quiet.</summary>
    public static long Until = long.MaxValue;

    public static void Start(Harmony harmony)
    {
        if (Active) return;
        Active = true;
        var asm = typeof(KSA.Vehicle).Assembly;
        var targets = new List<MethodInfo>();
        foreach (string tn in TypeNames)
        {
            Type? t = asm.GetType(tn) ?? typeof(KsaProfiler).Assembly.GetType(tn);
            if (t == null) { Log.Warn($"KPROF: type {tn} not found"); continue; }
            foreach (var m in t.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (m.IsAbstract || m.ContainsGenericParameters || m.GetMethodBody() == null) continue;
                if (m.Name.StartsWith("get_") || m.Name.StartsWith("set_") || m.Name.StartsWith("op_") || m.Name.Contains('<')) continue;
                if (m.GetMethodBody()!.GetILAsByteArray()!.Length < 24) continue;     // tiny accessors: overhead only
                if (m.DeclaringType == typeof(KsaProfiler)) continue;
                targets.Add(m);
            }
        }
        // the waits inside Program.PrepareFrame (the ~1 s stutters are in it, nothing it calls in KSA's own classes took
        // > 100 ms, 10-30): the previous frame's GPU present and the job systems' Wait - types from KSA's engine assembly
        try
        {
            var prog = asm.GetType("KSA.Program");
            Type? rt = prog?.GetField("_renderer", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)?.FieldType;
            Type? jt = asm.GetType("KSA.JobSystems")?.GetField("OrbitSolvers", BindingFlags.Static | BindingFlags.Public)?.FieldType;
            foreach (var (t, names) in new[] { (rt, new[] { "WaitForPreviousPresent", "Present", "BeginFrame", "EndFrame", "Submit" }),
                                              (jt, new[] { "Wait", "ExecuteJobs" }) })
            {
                if (t == null) { Log.Warn("KPROF: a PrepareFrame wait type not found"); continue; }
                foreach (var m in t.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    if (Array.IndexOf(names, m.Name) >= 0 && !m.IsAbstract && !m.ContainsGenericParameters && m.GetMethodBody() != null)
                        targets.Add(m);
                Log.Info($"KPROF: + {t.FullName} ({string.Join(", ", names)})");
            }
            foreach (string tn in new[] { "KSA.NearestOrbitPointJob", "KSA.Glfw" })
            {
                Type? t = asm.GetType(tn) ?? AccessTools.TypeByName(tn.Substring(4));
                if (t == null) continue;
                foreach (var m in t.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    if (!m.IsAbstract && !m.ContainsGenericParameters && m.GetMethodBody() != null && m.Name is "Execute" or "PollEvents") targets.Add(m);
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"KPROF: PrepareFrame waits: {ex.Message}");
        }
        _ticks = new long[targets.Count];
        _calls = new long[targets.Count];
        _max = new long[targets.Count];
        var pre = new HarmonyMethod(typeof(KsaProfiler), nameof(Prefix));
        var post = new HarmonyMethod(typeof(KsaProfiler), nameof(Postfix));
        int ok = 0;
        foreach (var m in targets)
        {
            lock (Index) { Index[m] = Names.Count; Names.Add($"{m.DeclaringType!.Name}.{m.Name}"); }
            try { harmony.Patch(m, prefix: pre, postfix: post); ok++; }
            catch { }
        }
        // Glfw.PollEvents (a native call, not patchable) sits between the GPU present wait and the input events: timed as
        // the gap from the end of one to the start of the other
        try
        {
            var prog = asm.GetType("KSA.Program");
            Type? rt = prog?.GetField("_renderer", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)?.FieldType;
            MethodInfo? wait = rt?.GetMethod("WaitForPreviousPresent", BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            MethodInfo? input = asm.GetType("KSA.InputEvents")?.GetMethod("ApplyInputEvents", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (wait != null && input != null)
            {
                harmony.Patch(wait, postfix: new HarmonyMethod(typeof(KsaProfiler), nameof(PresentDone)));
                harmony.Patch(input, prefix: new HarmonyMethod(typeof(KsaProfiler), nameof(InputStart)));
                Log.Info("KPROF: + Glfw.PollEvents gap");
                WndProcTimer.Start();
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"KPROF: PollEvents gap: {ex.Message}");
        }
        _lastReport = Stopwatch.GetTimestamp();
        Log.Info($"KPROF: timing {ok}/{targets.Count} KSA methods");
    }

    private static long _presentDone, _pollMax;

    private static void PresentDone() => _presentDone = Stopwatch.GetTimestamp();

    private static void InputStart()
    {
        if (_presentDone == 0) return;
        long dt = Stopwatch.GetTimestamp() - _presentDone;
        _presentDone = 0;
        if (dt > _pollMax) _pollMax = dt;
        WndProcTimer.Gap(dt * 1000.0 / Stopwatch.Frequency);
    }

    private static void Prefix(out long __state) => __state = Stopwatch.GetTimestamp();

    private static void Postfix(long __state, MethodBase __originalMethod)
    {
        long dt = Stopwatch.GetTimestamp() - __state;
        if (Index.TryGetValue(__originalMethod, out int i))
        {
            Interlocked.Add(ref _ticks[i], dt);
            Interlocked.Increment(ref _calls[i]);
            // the slowest single call: a ~1 s stutter every few seconds (10-30) is one long call, not a high average
            long m;
            while (dt > (m = Interlocked.Read(ref _max[i])) && Interlocked.CompareExchange(ref _max[i], dt, m) != m) { }
        }
    }

    /// <summary>Main thread, once per frame.</summary>
    public static void Report()
    {
        if (!Active || Environment.TickCount64 > Until) return;
        long now = Stopwatch.GetTimestamp();
        double secs = (now - _lastReport) / (double)Stopwatch.Frequency;
        if (secs < 5) return;
        _lastReport = now;
        var rows = new List<(double ms, long calls, string name)>();
        for (int i = 0; i < _ticks.Length; i++)
        {
            long t = Interlocked.Exchange(ref _ticks[i], 0), c = Interlocked.Exchange(ref _calls[i], 0);
            if (t > 0) rows.Add((t * 1000.0 / Stopwatch.Frequency / secs, c, Names[i]));
        }
        var top = rows.OrderByDescending(r => r.ms).Take(18)
            .Select(r => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{r.name} {r.ms:0.0}ms/s x{r.calls / secs:0}/s"));
        Log.Info("KPROF (inclusive, per wall second): " + string.Join(" | ", top));
        var worst = new List<(double ms, string name)>();
        for (int i = 0; i < _max.Length; i++)
        {
            long t = Interlocked.Exchange(ref _max[i], 0);
            if (t * 1000.0 / Stopwatch.Frequency > 100) worst.Add((t * 1000.0 / Stopwatch.Frequency, Names[i]));
        }
        double poll = Interlocked.Exchange(ref _pollMax, 0) * 1000.0 / Stopwatch.Frequency;
        if (poll > 100) worst.Add((poll, "Glfw.PollEvents(gap)"));
        if (worst.Count > 0)
            Log.Info("KPROF slowest single calls (> 100 ms): " + string.Join(" | ", worst.OrderByDescending(r => r.ms).Take(25)
                .Select(r => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{r.name} {r.ms:0}ms"))));
        try { Log.Info("KPROF satellites: " + SatelliteControl.DeployStats()); } catch { }
    }
}
