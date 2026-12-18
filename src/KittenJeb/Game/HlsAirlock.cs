using System;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// The HLS V3 airlock as a real one (user 10-30: "una esclusa de aire ... con lo de presiones", nothing clipping): the
/// chamber between the inner hatch (tools/hls/airlock.py: a plug door that pulls out of its frame into the cabin and
/// swings aside) and the outer door (the hull door the elevator's booms carry out, HlsElevator). Its pressure is
/// pumped down before the outer door may open and brought back before the inner hatch may: never both open, the outer
/// one never against pressure, the inner one never against vacuum, and no kitten without its helmet in the chamber
/// when it is pumped down.
/// <para>Cycle out: inner hatch shut -> pumps (the air back into the cabin's tanks: fast at first, slower toward
/// vacuum) -> outer door (the elevator deploys). Cycle in: outer door in (the elevator stows) -> the chamber filled back
/// from the tanks -> inner hatch opens. HlsInteract presses these from the panels' buttons; HlsElevator.Deploy goes
/// through CycleOut.</para>
/// </summary>
internal static class HlsAirlock
{
    public const double Cabin = 101.3;             // kPa
    private const double PumpTau = 5.0;            // s: the pumps' time constant (101 -> 0.5 kPa in ~27 s)
    private const double Vacuum = 0.5;             // kPa: pumped down
    private const double FillRate = 9.0;           // kPa/s: back to the cabin's pressure in ~12 s (equalising valve)

    private enum Phase { Idle, ClosingHatch, Pumping, Stowing, Filling }

    private sealed class St
    {
        public bool Init;
        public double P = Cabin;
        public Phase Phase = Phase.Idle;
        public bool DeployAfter, OpenAfter;
        public double LastT = double.NaN;
        public string Msg = "";
        public double MsgAt;
    }

    private static readonly ConditionalWeakTable<Vehicle, St> S = new();
    /// <summary>The hatch's opening (0 shut .. 1 open) per HLS id, for the physics step (HlsDecks), set every frame.</summary>
    private static readonly ConcurrentDictionary<string, double> HatchCache = new();

    private static KeyframeAnimationModule? Hatch(Vehicle v)
    {
        foreach (KeyframeAnimationModule a in v.Parts.Modules.Get<KeyframeAnimationModule>())
            if (a.TemplateId == HlsAirlockGeo.Module) return a;
        return null;
    }

    public static bool Has(Vehicle v) => Hatch(v) != null;

    private static double HatchTime(Vehicle v, KeyframeAnimationModule a)
    {
        if (v.Parts.States.TryGetTypeList(out ModuleStateful<KeyframeAnimationModule, KeyframeAnimationModule.State, EmptyStruct, EmptyStruct>.StateList al))
            return al.GetModuleAndState(a).State.TimeCurrent;
        return a.TimeGoal;
    }

    /// <summary>The hatch's opening now: 0 shut, 1 open (no hatch: open, as before it existed).</summary>
    public static double HatchOpening(Vehicle v)
    {
        var a = Hatch(v);
        if (a == null || a.Shared.Duration <= 0) return 1;
        return Math.Clamp(HatchTime(v, a) / a.Shared.Duration, 0, 1);
    }

    /// <summary>The hatch's opening seen by the physics (last frame's).</summary>
    public static double HatchOpeningCached(Vehicle v) => HatchCache.TryGetValue(v.Id, out double o) ? o : 1;

    public static bool HatchShut(Vehicle v) => Hatch(v) is not { } a || (a.TimeGoal <= 0 && HatchOpening(v) < 0.001);
    private static bool HatchCommandedOpen(Vehicle v) => Hatch(v) is { } a && a.TimeGoal > 0;

    public static double Pressure(Vehicle v) => S.TryGetValue(v, out var s) ? s.P : Cabin;

    /// <summary>The outer door may open: chamber pumped down, inner hatch shut.</summary>
    public static bool ReadyForOuter(Vehicle v) => !Has(v) || (Pressure(v) <= Vacuum && HatchShut(v));

    public static string Status(Vehicle v)
    {
        if (!Has(v)) return "";
        var s = S.GetValue(v, _ => new St());
        string hatch = HatchShut(v) ? "hatch shut" : HatchOpening(v) > 0.999 ? "hatch open" : HatchCommandedOpen(v) ? "hatch opening" : "hatch closing";
        string outer = HlsElevator.Stowed(v) ? "outer door shut" : "outer door open";
        string phase = s.Phase switch
        {
            Phase.ClosingHatch => " - closing the hatch",
            Phase.Pumping => " - depressurising",
            Phase.Stowing => " - closing the outer door",
            Phase.Filling => " - pressurising",
            _ => "",
        };
        return $"Airlock {s.P:0.0} kPa, {hatch}, {outer}{phase}";
    }

    /// <summary>What the airlock is doing now, for its panels (user 10-31: an animation while it cycles): the step's
    /// name, its progress 0..1, whether a cycle is running; "" when idle.</summary>
    public static (string Step, double Progress, bool Cycling) Cycle(Vehicle v)
    {
        if (!Has(v)) return ("", 1, false);
        var s = S.GetValue(v, _ => new St());
        double ho = HatchOpening(v);
        double boom = Math.Clamp(HlsElevator.Time(v) / Math.Max(HlsElevator.DeployTime, 1e-3), 0, 1);
        switch (s.Phase)
        {
            case Phase.ClosingHatch: return ("CLOSING INNER HATCH", 1 - ho, true);
            case Phase.Pumping: return ("DEPRESSURIZING", Math.Clamp(1 - Math.Log(Math.Max(s.P, Vacuum) / Vacuum) / Math.Log(Cabin / Vacuum), 0, 1), true);
            case Phase.Stowing: return ("CLOSING OUTER DOOR", HlsElevator.Stowed(v) ? 1 : 1 - boom, true);
            case Phase.Filling: return ("PRESSURIZING", s.P / Cabin, true);
        }
        if (HlsElevator.Moving(v) && boom < 0.999 && !HlsElevator.Stowed(v)) return ("OUTER DOOR MOVING", boom, true);
        if (HatchCommandedOpen(v) && ho < 0.999) return ("INNER HATCH OPENING", ho, true);
        if (Hatch(v) is { } a && a.TimeGoal <= 0 && ho > 0.001) return ("INNER HATCH CLOSING", 1 - ho, true);
        return ("", 1, false);
    }

    public static string LastMessage(Vehicle v) =>
        S.TryGetValue(v, out var s) && KsaBridge.Now - s.MsgAt < 6 ? s.Msg : "";

    private static string Say(Vehicle v, St s, string msg)
    {
        s.Msg = msg;
        s.MsgAt = KsaBridge.Now;
        if (msg != "") Log.Info($"'{v.Id}': HLS airlock: {msg}");
        return msg;
    }

    private static void MoveHatch(Vehicle v, bool open)
    {
        if (Hatch(v) is not { } a) return;
        a.TimeGoal = open ? a.Shared.Duration : 0;
    }

    // ------------------------------------------------------------------------------------------------ commands

    /// <summary>The inner hatch's button: shut it, or open it (filling the chamber first if it is not at the cabin's
    /// pressure - only with the outer door shut).</summary>
    public static string ToggleHatch(Vehicle v)
    {
        if (!Has(v)) return "no hatch";
        var s = S.GetValue(v, _ => new St());
        if (HatchCommandedOpen(v))
        {
            s.OpenAfter = false;
            MoveHatch(v, false);
            return Say(v, s, "hatch closing");
        }
        if (s.Phase is Phase.Pumping or Phase.ClosingHatch) return Say(v, s, "no: the airlock is depressurising");
        if (!HlsElevator.Stowed(v)) return Say(v, s, "no: the outer door is open (cycle in first)");
        if (s.P < Cabin - 0.5)
        {
            s.Phase = Phase.Filling;
            s.OpenAfter = true;
            return Say(v, s, "pressurising the airlock before opening the hatch");
        }
        MoveHatch(v, true);
        return Say(v, s, "hatch opening");
    }

    /// <summary>Cycle out: hatch shut, pumped down, then the outer door (the elevator deploys) if deployAfter.</summary>
    public static string CycleOut(Vehicle v, bool deployAfter = true)
    {
        if (!Has(v)) return "no hatch";
        var s = S.GetValue(v, _ => new St());
        if (!HlsElevator.Stowed(v)) return Say(v, s, "the outer door is already open");
        if (HlsHelmet.BareHeadInChamber(v) is string bare) return Say(v, s, $"no: {bare} is in the airlock without a helmet");
        s.DeployAfter = deployAfter;
        s.OpenAfter = false;
        if (s.P <= Vacuum && HatchShut(v))
        {
            s.Phase = Phase.Idle;
            if (deployAfter) HlsElevator.DeployNow(v);
            return Say(v, s, "airlock in vacuum: opening the outer door");
        }
        MoveHatch(v, false);
        s.Phase = Phase.ClosingHatch;
        return Say(v, s, "cycle out: closing the hatch");
    }

    /// <summary>Cycle in: the outer door in (the elevator stows), the chamber filled, the hatch opened.</summary>
    public static string CycleIn(Vehicle v)
    {
        if (!Has(v)) return "no hatch";
        var s = S.GetValue(v, _ => new St());
        s.DeployAfter = false;
        s.OpenAfter = true;
        if (!HlsElevator.Stowed(v))
        {
            string why = HlsElevator.Stow(v);
            if (why != "") return Say(v, s, why);
            s.Phase = Phase.Stowing;
            return Say(v, s, "cycle in: closing the outer door");
        }
        if (s.P < Cabin - 0.5)
        {
            s.Phase = Phase.Filling;
            return Say(v, s, "cycle in: pressurising");
        }
        MoveHatch(v, true);
        HlsElevator.OpenHullGateStowed(v);
        s.Phase = Phase.Idle;
        return Say(v, s, "hatch opening");
    }

    // ------------------------------------------------------------------------------------------------ every frame

    public static void Update(Vehicle v)
    {
        try
        {
            if (!Has(v)) return;
            var s = S.GetValue(v, _ => new St());
            double now = KsaBridge.Now;
            if (!s.Init)
            {
                s.Init = true;
                // as found: outer door out -> the chamber is in vacuum, the hatch shut; in -> at the cabin's pressure,
                // the hatch open (the crew walks down into it, as before the hatch moved)
                s.P = HlsElevator.Stowed(v) ? Cabin : 0;
                MoveHatch(v, s.P >= Cabin - 0.5);
                Log.Info($"'{v.Id}': HLS airlock found {s.P:0} kPa, hatch {(HatchCommandedOpen(v) ? "open" : "shut")}");
            }
            double dt = double.IsNaN(s.LastT) ? 0 : Math.Clamp(now - s.LastT, 0, 1);
            s.LastT = now;
            bool outerShut = HlsElevator.Stowed(v);
            // the outer door open (whoever opened it): the chamber is open to the vacuum
            if (!outerShut) s.P = 0;
            switch (s.Phase)
            {
                case Phase.ClosingHatch:
                    if (HatchShut(v)) { s.Phase = Phase.Pumping; Say(v, s, "depressurising the airlock"); }
                    else if (!HatchCommandedOpen(v)) { } else MoveHatch(v, false);
                    break;
                case Phase.Pumping:
                    if (!HatchShut(v)) { s.Phase = Phase.Idle; Say(v, s, "cycle stopped: the hatch was opened"); break; }
                    s.P -= s.P / PumpTau * dt;
                    if (s.P <= Vacuum)
                    {
                        s.P = 0;
                        s.Phase = Phase.Idle;
                        if (s.DeployAfter)
                        {
                            s.DeployAfter = false;
                            string why = HlsElevator.DeployNow(v);
                            Say(v, s, why == "" ? "vacuum: opening the outer door" : $"vacuum; the outer door does not open: {why}");
                        }
                        else Say(v, s, "airlock in vacuum");
                    }
                    break;
                case Phase.Stowing:
                    if (outerShut) { s.Phase = Phase.Filling; Say(v, s, "outer door shut: pressurising"); }
                    break;
                case Phase.Filling:
                    if (!outerShut) { s.Phase = Phase.Idle; break; }
                    s.P = Math.Min(Cabin, s.P + FillRate * dt);
                    if (s.P >= Cabin - 0.01)
                    {
                        s.Phase = Phase.Idle;
                        if (s.OpenAfter)
                        {
                            s.OpenAfter = false;
                            MoveHatch(v, true);
                            HlsElevator.OpenHullGateStowed(v);          // out of the stowed cage to the hatch
                            Say(v, s, "pressure equalised: hatch opening");
                        }
                        else Say(v, s, "airlock pressurised");
                    }
                    break;
            }
            // interlocks, whatever commanded the doors: the hatch never open against a chamber not at the cabin's
            // pressure (the outer door out, say)
            if (HatchCommandedOpen(v) && s.P < Cabin - 0.5 && s.Phase != Phase.Filling)
            {
                MoveHatch(v, false);
                Say(v, s, "hatch shut: the airlock is not pressurised");
            }
            HatchCache[v.Id] = HatchOpening(v);
        }
        catch (Exception ex)
        {
            Log.Debug($"HLS airlock: {ex.Message}");
        }
    }
}
