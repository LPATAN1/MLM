using System;
using System.Runtime.CompilerServices;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// The Starship HLS's landing-thruster ring (KJHLS_RING; the old HLS_draco_hls) fires only for the lunar landing (the last ~50 m, sea-level and
/// vacuum Raptors off) and the lunar ascent (docs/HLS.md). Everywhere else its engines are kept off every frame,
/// whatever the staging lights: it shares the HLS's sequence with the Raptors, and the whole lot lit at liftoff
/// (user 10-24). The lunar autopilot opens it with <see cref="SetAllowed"/>.
/// </summary>
internal static class HlsRing
{
    private static readonly ConditionalWeakTable<Vehicle, StrongBox<bool>> Allowed = new();
    private static readonly ConditionalWeakTable<Vehicle, StrongBox<bool>> Logged = new();

    /// <summary>The HLS V3 ring (KJHLS_RING, 18 thrusters, tools/hls/ring.py) or the HLS project's Draco ring.</summary>
    public static bool IsRing(EngineController c)
    {
        string id = c.TemplateId ?? "";
        return id.StartsWith("KJHLS_RING", StringComparison.Ordinal) || id.StartsWith("HLS_draco", StringComparison.Ordinal);
    }

    public static bool IsAllowed(Vehicle v) => Allowed.TryGetValue(v, out var b) && b.Value;

    public static void SetAllowed(Vehicle v, bool on)
    {
        Allowed.GetOrCreateValue(v).Value = on;
        Log.Info($"'{v.Id}': HLS landing-thruster ring {(on ? "enabled" : "locked")}");
    }

    private static readonly ConditionalWeakTable<Vehicle, StrongBox<bool>> Unlocked = new();

    /// <summary>Landed, the pilot's engine commands on the screens are refused: arming a Raptor there lifted the HLS off
    /// (11-02). The autopilots are not affected. MANUAL (screens, Starship tab) opens it until the next liftoff (user 11-03).</summary>
    public static bool EnginesLocked(Vehicle v) => KsaBridge.OnGround(v) && !(Unlocked.TryGetValue(v, out var b) && b.Value);

    public static bool EnginesUnlocked(Vehicle v) => Unlocked.TryGetValue(v, out var b) && b.Value;

    public static void SetEnginesUnlocked(Vehicle v, bool on)
    {
        Unlocked.GetOrCreateValue(v).Value = on;
        Log.Info($"'{v.Id}': HLS pilot engine commands {(on ? "UNLOCKED (manual)" : "locked while landed")}");
    }

    public static void Update(Vehicle v)
    {
        if (EnginesUnlocked(v) && !KsaBridge.OnGround(v)) SetEnginesUnlocked(v, false);
        GimbalActuator.SetSmooth(v.Parts.Modules, StarshipControl.IsHls(v));
        if (IsAllowed(v)) return;
        try
        {
            var span = v.Parts.Modules.Get<EngineController>();
            int n = 0;
            for (int i = 0; i < span.Length; i++)
            {
                EngineController c = span[i];
                if (!IsRing(c) || !c.IsActive) continue;
                c.SetIsActive(v, false);
                n++;
            }
            if (n > 0)
            {
                var logged = Logged.GetOrCreateValue(v);
                if (!logged.Value) Log.Info($"'{v.Id}': HLS landing-thruster ring kept off ({n} controller(s)): only for the lunar landing and ascent");
                logged.Value = true;
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"HLS ring: {ex.Message}");
        }
    }

    /// <summary>Lunar landing below the handover height: the ring lit, every other engine (the Raptors) off. Returns
    /// (ring controllers lit, engines shut down).</summary>
    public static (int lit, int off) TakeOver(Vehicle v)
    {
        SetAllowed(v, true);
        int lit = 0, off = 0;
        try
        {
            var span = v.Parts.Modules.Get<EngineController>();
            for (int i = 0; i < span.Length; i++)
            {
                EngineController c = span[i];
                if (IsRing(c))
                {
                    if (!c.IsActive) { c.SetIsActive(v, true); lit++; }
                }
                else if (c.IsActive)
                {
                    c.SetIsActive(v, false);
                    off++;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"HLS ring take-over: {ex.Message}");
        }
        return (lit, off);
    }

    /// <summary>The share of the throttle the 2 SL get in the deorbit burn: enough to steer, roll included (user 11-03: one
    /// gimballed engine has no roll, Q/E, and holding it on the RCS is dear).</summary>
    public const float BrakeSlThrottle = 0.10f;

    /// <summary>What the deorbit burn has: 3 RVac + 2 Raptor SL at 10 %, N. LunarBrake plans and flies with it.</summary>
    public const double BrakeThrust = 3 * 3060e3 + 2 * 2980e3 * BrakeSlThrottle;

    // by the engine controllers themselves. Keyed by the FlightComputer (a copy per step) or its VehicleConfig (rebuilt when an engine
    // is switched, as the burn does right after) it stopped matching: 11-03 10:08 and 10:43, the 2 SL at the full throttle, 11.3 MN at
    // 0.75 and a screen showing them equal to the VAC (the pilot saw it)
    private static readonly ConditionalWeakTable<EngineController, StrongBox<float>> SlCap = new();
    private static volatile int _capped;
    private static bool _capLogged;

    public static void Apply(HarmonyLib.Harmony h)
    {
        try
        {
            var m = HarmonyLib.AccessTools.Method(typeof(FlightComputer), "ComputeControl");
            h.Patch(m, postfix: new HarmonyLib.HarmonyMethod(typeof(HlsRing), nameof(ComputeControlPostfix)));
            Log.Info("HLS engines: per-engine throttle hook on");
        }
        catch (Exception ex) { Log.Error("HLS engines: hooking failed", ex); }
    }

    /// <summary>KSA gives every engine the one throttle; here the sea-level Raptors are held under their cap.</summary>
    private static void ComputeControlPostfix(FlightComputer __instance, ref FlightComputerOutput outputs)
    {
        try
        {
            if (_capped == 0) return;
            var en = outputs.Engines.GetModulesAndNewStates().GetEnumerator();
            while (en.MoveNext())
            {
                var cur = en.Current;
                if (!SlCap.TryGetValue(cur.Module, out var box) || box.Value <= 0) continue;
                float cap = box.Value;
                if (cur.State.CommandThrottle > cap)
                {
                    cur.State.CommandThrottle = cap;
                    if (!_capLogged) { _capLogged = true; Log.Info($"HLS engines: sea-level Raptors held at {cap:0.00} of the throttle"); }
                }
            }
        }
        catch
        {
            // never break the flight computer
        }
    }

    /// <summary>Every sea-level Raptor held at BrakeSlThrottle: the burns are paid by the vacuum ones, more efficient (user 11-03). Not with no vacuum
    /// Raptor on: the pilot chose to fly on the sea-level ones, and 10 % of them is no burn at all.</summary>
    public static void CapSeaLevel(Vehicle v)
    {
        try
        {
            var span = v.Parts.Modules.Get<EngineController>();
            bool anyVac = false;
            for (int i = 0; i < span.Length; i++) if (!IsRing(span[i]) && IsVac(span[i]) && span[i].IsActive) anyVac = true;
            if (!anyVac) return;
            for (int i = 0; i < span.Length; i++)
                if (!IsRing(span[i]) && !IsVac(span[i])) { SlCap.GetOrCreateValue(span[i]).Value = BrakeSlThrottle; _capped = 1; }
        }
        catch (Exception ex) { Log.Debug($"HLS cap: {ex.Message}"); }
    }

    internal static bool IsCapped(Vehicle v)
    {
        if (_capped == 0) return false;
        foreach (EngineController c in v.Parts.Modules.Get<EngineController>()) if (SlCap.TryGetValue(c, out var box) && box.Value > 0) return true;
        return false;
    }

    /// <summary>Back to one throttle for all: at the end of a burn, so that the pilot's own flying is never held down.</summary>
    public static void ReleaseCap(Vehicle v)
    {
        if (_capped == 0) return;
        try
        {
            foreach (EngineController c in v.Parts.Modules.Get<EngineController>())
                if (SlCap.TryGetValue(c, out var box)) box.Value = 0;
        }
        catch (Exception ex) { Log.Debug($"HLS cap: {ex.Message}"); }
        _capped = 0;
    }

    /// <summary>The thrust KSA counts at full throttle and a held sea-level Raptor cannot give, N: guidance plans with what there really is.</summary>
    public static double CappedThrustMissing(Vehicle v)
    {
        if (_capped == 0) return 0;
        double missing = 0;
        var span = v.Parts.Modules.Get<EngineController>();
        for (int i = 0; i < span.Length; i++)
            if (span[i].IsActive && SlCap.TryGetValue(span[i], out var box) && box.Value > 0) missing += 2980e3 * (1 - box.Value);
        return missing;
    }

    private static bool IsVac(EngineController c)
    {
        string id = (c.TemplateId ?? "").ToUpperInvariant();
        return id.Contains("_VAC") || id.Contains("R1V") || id.Contains("RVAC");
    }

    /// <summary>The deorbit burn: the 3 vacuum Raptors and 2 sea-level ones under their cap, the rest off. Returns the controllers on.</summary>
    public static int LightBrakeEngines(Vehicle v)
    {
        SetAllowed(v, false);
        int on = 0, sl = 0;
        try
        {
            var span = v.Parts.Modules.Get<EngineController>();
            for (int i = 0; i < span.Length; i++)
            {
                EngineController c = span[i];
                if (IsRing(c)) continue;
                string id = (c.TemplateId ?? "").ToUpperInvariant();
                bool vac = id.Contains("_VAC") || id.Contains("R1V") || id.Contains("RVAC");
                bool want = vac || sl++ < 2;
                if (!vac) { SlCap.GetOrCreateValue(c).Value = BrakeSlThrottle; _capped = 1; }
                if (c.IsActive != want) c.SetIsActive(v, want);
                if (want) on++;
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"HLS brake engines: {ex.Message}");
        }
        return on;
    }

    /// <summary>Lunar landing engaged: the sea-level Raptors lit (vacuum ones off) (they are off after the orbit insertion), the ring locked until the
    /// handover. Returns the controllers lit.</summary>
    public static int LightRaptors(Vehicle v)
    {
        SetAllowed(v, false);
        if (_capped != 0)
        {
            foreach (EngineController c in v.Parts.Modules.Get<EngineController>())
                if (SlCap.TryGetValue(c, out var capBox)) capBox.Value = 0;
            _capped = 0;
        }
        int lit = 0, litBefore = 0;
        try
        {
            var span = v.Parts.Modules.Get<EngineController>();
            for (int i = 0; i < span.Length; i++)
            {
                EngineController c = span[i];
                if (IsRing(c)) continue;
                // the landing burn on the 3 centre sea-level Raptors only, the vacuum ones off (user 10-25)
                string id = (c.TemplateId ?? "").ToUpperInvariant();
                bool vac = id.Contains("_VAC") || id.Contains("R1V") || id.Contains("RVAC");
                if (vac) { if (c.IsActive) c.SetIsActive(v, false); continue; }
                // only HlsLandingSL of the sea-level ones (user 10-25: 2 of the 3 centre Raptors)
                if (lit + litBefore >= Config.Current.Starship.HlsLandingSL) { if (c.IsActive) c.SetIsActive(v, false); continue; }
                if (c.IsActive) { litBefore++; continue; }
                c.SetIsActive(v, true);
                lit++;
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"HLS raptors: {ex.Message}");
        }
        return lit;
    }
}
