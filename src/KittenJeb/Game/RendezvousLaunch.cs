using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Core.Math;
using KittenJeb.Core.Orbital;
using KittenJeb.Modules;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Launch to a rendezvous with a ship in orbit (refuelling, step 2): which launch, then all of it by itself.
///  * Windows: the times the pad passes under the target's orbital plane (ConstellationPlanner.Windows, two a day).
///  * For each window, where the ship will be after the ascent (in the target's plane, RdvInsertBelowKm under it,
///    RdvDownrangeDeg along the plane from the pad, RdvAscentToOrbitS after T-0) and so how long it would wait in that
///    lower orbit before the Hohmann transfer that arrives just behind the target (the lower orbit catches up). The
///    window with the earliest arrival is the plan: on the right day the phasing wait is short - the cheap, direct way.
///  * Auto: the ascent set (inclination, direction, insertion altitude), time warp to the window, the pad countdown at
///    T-10 (PadLaunch.Start), and once the ship (free ACTIVE docking hardware) is in orbit, RendezvousMission - which
///    ends in the docking.
///  * The estimate learns: after the insertion the real downrange angle and time are compared with the guesses and the
///    guesses moved halfway towards them (config), so the next plan is closer.
/// </summary>
internal static class RendezvousLaunch
{
    public sealed class Option
    {
        public double T0;                       // game s of T-0 (liftoff)
        public bool Northbound;
        public double AzimuthDeg, InsertKm, PhasingS, ArriveS, PhaseDeg, SlackS, PlaneDv, TransferDv, Cost;
        public bool Direct, Prepared;          // Prepared: DIRECT on the window PREPARE MEETING put the tanker on
        public string Text = "";
    }

    public enum Stage { Off, Warping, Countdown, Ascending, Rendezvous, Done }

    public static Stage State = Stage.Off;
    /// <summary>Why the last plan has what it has (windows found, planes).</summary>
    public static string LastWhy = "";
    public static Option? Plan;
    public static Vehicle? Pad, Target;
    private static Part? _port;               // the target is where this is
    public static string Status = "";
    private static double _insertAt = double.NaN;
    private static double3 _siteCcf;

    private static StarshipSettings Cfg => Config.Current.Starship;

    /// <summary>The ship (free ACTIVE docking hardware) on this vehicle or after its staging.</summary>
    public static bool HasActivePort(Vehicle v)
    {
        try
        {
            foreach (DockingPort d in v.Parts.DockingPorts.Modules)
                if (!d.Docked && Modules.DockingModule.IsActiveHardware(d.Parent.FullPart.Template?.Id ?? "")) return true;
        }
        catch { }
        return false;
    }

    private static double3 H(Vehicle v) => double3.Normalize(double3.Cross(v.GetPositionCci(), v.GetVelocityCci()));

    /// <summary>The launch options of the next 'days' days, the best first. For every window (the pad under the target's
    /// plane) the liftoff is tried up to LaunchSlackS early or late (the plane then misses by ~ the planet's turn x
    /// sin(inclination): 0.03 deg / 7 m/s for 1 min at 26 deg) and the insertion 15-80 km below the target (it catches
    /// up) or above it (the target catches up): the phasing wait in that orbit before the Hohmann transfer that ends at
    /// the target goes from hours to minutes when the phase is right. With 26 deg orbits from Starbase there is one
    /// window a day and the target's phase there moves ~49 deg a day (300 km): the insertion height and the slack take
    /// out what the day leaves. Best = earliest docking, each m/s of plane change or transfer costing PlanSecPerMs s.</summary>
    public static List<Option> Options(Vehicle pad, Vehicle target, int days = 4)
    {
        days = Reach(days, KsaBridge.Now, Cfg.RdvPreparedT0);
        string craft = CraftKey(pad.Id);
        // the craft on the launch mount is the one that flies to the tanker (12-13: the HLS stack's port was not seen as active
        // hardware, "active craft ''": the tanker was phased for another craft's ascent, 11.4 deg / 493 s for the HLS's 10.7 / 461)
        bool onMount = false;
        try { onMount = PadLaunch.Detect(pad); } catch { }
        if ((onMount || HasActivePort(pad)) && Cfg.RdvActiveCraft != craft) { Cfg.RdvActiveCraft = craft; Config.Save(); Log.Info($"RDVLAUNCH: '{craft}' is the active craft (its own ascent plans the meeting)"); }
        if (craft == Cfg.RdvActiveCraft) Cfg.RdvActiveLoadT = LoadOf(pad, craft);
        return Options(target.Orbit.Parent, pad.Orbit.StateVectors.PositionCci.Transform(target.Orbit.Parent.GetCcf2Cci(Universe.GetElapsedTime()).Inverse()), target, days, craft);
    }

    /// <summary>The craft's name at liftoff, without the legtest tag and the staging suffixes ("FULLSTACKACTIVE_2" ->
    /// "FULLSTACKACTIVE").</summary>
    /// <summary>... and a numbered ship's is its build's (S42 -> "STARLINK 58", mission menu).</summary>
    public static string CraftKey(string id) =>
        KittenJeb.Core.Crafts.ShipNumber.CraftOf(Cfg.ShipCrafts, System.Text.RegularExpressions.Regex.Replace(id.Replace("_LEGTEST", ""), @"(_\d+)+$", ""));

    /// <summary>A craft's measured ascent (deg along the plane, s from T-0), else the last one measured.</summary>
    /// <summary>... and DR: how far its orbit's node ends from the plane through the pad at T-0 (deg; the ascent aims at the
    /// inclination only and the planet turns under it for ~12 min: 1.14 deg for a FULLSTACKACTIVE, 10-20).</summary>
    /// <summary>... measured at the insertion height asked ('km'): an ascent to 269 km took 14.8 s longer than the one to
    /// 232 km it was planned with, and the active ship came out 170 km behind the tanker instead of 1 km (10-20). The
    /// craft's measurement nearest that height (within AltTolKm), else its last one, else the last of any craft.</summary>
    /// <summary>... and for that plane: each orbit's own ascent ("craft@km@S27.0": a polar one to 500 km is another path than
    /// the 27 deg one to 269 km) - the nearest within AltTolKm and IncTolDeg, the right way (north / south) when given.</summary>
    /// <summary>It has met somebody before: by its name alone, or with a height behind it.</summary>
    private static bool Learnt(string craft) { foreach (string k in Cfg.RdvAscents.Keys) if (k == craft || k.StartsWith(craft + "@", StringComparison.Ordinal)) return true; return false; }
    public static (double Deg, double S, bool Own, double DR) AscentOf(string craft, double km = double.NaN, double incl = double.NaN, bool? north = null)
    {
        double load = craft == Cfg.RdvActiveCraft ? Cfg.RdvActiveLoadT : LoadOf(null, craft);
        // the cargo ship not flown from a pad yet: the HLS's ascent, the same tanks and engines on the same booster (12-25)
        if (craft == "KJ_CARGO_STACK" && !Cfg.RdvAscents.ContainsKey(craft)) craft = "HLS_FULL_STACK";
        // the ship V3 with the bay: the same ship as the tanker, on the same booster (12-31)
        if ((craft == MissionMenu.BayStack || craft.StartsWith("STARLINK ", StringComparison.Ordinal)) && !Learnt(craft)) craft = "FULLSTACKACTIVE";
        if (craft.Length > 0 && double.IsFinite(km) && double.IsFinite(incl))
        {
            double[]? m = null;
            double score = double.PositiveInfinity, from = incl;
            foreach (var kv in Cfg.RdvAscents)
            {
                var parts = kv.Key.Split('@');
                if (parts.Length != 3 || parts[0] != craft || parts[2].Length < 2 || kv.Value.Length < 2) continue;
                bool n = parts[2][0] == 'N';
                if (north is { } want && want != n) continue;
                if (!double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double k)
                    || !double.TryParse(parts[2].Substring(1), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double i)) continue;
                if (Math.Abs(k - km) > AltTolKm) continue;
                double sc = Math.Abs(k - km) + 5 * Math.Abs(i - incl);          // another plane's too, moved to this one
                if (sc < score) { score = sc; m = kv.Value; from = i; }
            }
            if (m != null)
            {
                var (d, s) = Moved(m[0], m[1], from, m.Length >= 5 ? m[4] : craft == "FULLSTACKACTIVE" ? 0 : load, incl, load);
                return (d, s, true, m.Length >= 3 ? m[2] : 0);
            }
        }
        double[]? a = null;
        if (craft.Length > 0 && double.IsFinite(km))
        {
            double best = AltTolKm;
            foreach (var kv in Cfg.RdvAscents)
            {
                int at = kv.Key.LastIndexOf('@');
                if (at <= 0 || kv.Key.Substring(0, at) != craft || kv.Value.Length < 2) continue;
                if (!double.TryParse(kv.Key.Substring(at + 1), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double k)) continue;
                if (Math.Abs(k - km) <= best) { best = Math.Abs(k - km); a = kv.Value; }
            }
        }
        if (a == null && craft.Length > 0 && Cfg.RdvAscents.TryGetValue(craft, out var c) && c.Length >= 2) a = c;
        if (a != null) return (a[0], a[1], true, a.Length >= 3 ? a[2] : 0);
        return Cfg.RdvLastAscent.Length >= 3 ? (Cfg.RdvLastAscent[0], Cfg.RdvLastAscent[1], false, Cfg.RdvLastAscent[2])
            : (Cfg.RdvDownrangeDeg, Cfg.RdvAscentToOrbitS, false, 0);
    }

    /// <summary>A climb measured in one plane with one load, in another plane with another load. The planet's turn gives 465 cos(i) m/s along the
    /// orbit: 126 m/s more to 28.3 deg than to 52.4 (HLS, both measured: +0.262 deg, -3.35 s). 116 t of Starlinks: +0.657 deg, +27.9 s.
    /// The first V3 Cargo to a depot was planned with its climb to 52.4 deg and 14 t more: 75 km too early (01-01-2027); this gives 73 of them.</summary>
    internal static (double deg, double s) Moved(double deg, double s, double incl, double load, double toIncl, double toLoad)
    {
        double ms = 465.1 * (Math.Cos(toIncl * Math.PI / 180) - Math.Cos(incl * Math.PI / 180)), t = toLoad - load;
        return (deg + 0.262 / 125.7 * ms + 0.657 / 116 * t, s - 3.35 / 125.7 * ms + 27.9 / 116 * t);
    }

    /// <summary>What a craft carries (t): the Starlinks by its name, two tonnes each; the V3 Cargo by what is in its bay.</summary>
    internal static double LoadOf(Vehicle? v, string craft) =>
        craft.StartsWith("STARLINK ", StringComparison.Ordinal) ? int.TryParse(craft.Split(' ')[1], out int n) ? 2 * n : 0 : Payload.PayloadBay.Payload(v) is { } p ? Payload.PayloadBay.MassOf(p).Kg / 1000 : 0;

    /// <summary>A measurement counts for an insertion within this (km) of the height it was made at.</summary>
    public const double AltTolKm = 15;

    /// <summary>... and within this (deg) of the plane's inclination.</summary>
    public const double IncTolDeg = 2;

    /// <summary>A new measurement replaces the craft's ones within this (km) of its height.</summary>
    public const double AltMergeKm = 5;

    /// <summary>Its measured inclination shortfall (deg), else the last ascent's.</summary>
    public static double InclOf(string craft) =>
        Cfg.RdvAscents.TryGetValue(craft, out var a) && a.Length >= 4 ? a[3] : Cfg.RdvLastAscent.Length >= 4 ? Cfg.RdvLastAscent[3] : 0;

    /// <summary>Is the target the tanker being prepared (its phasing orbit flown, its return burn still to come)?</summary>
    private static bool PreparingFor(Vehicle target) => Prep != null && Prep.Tanker == target && !target.IsDisposed;

    /// <summary>Where the target is 'dt' s from now. A tanker in the middle of PREPARE MEETING is on its phasing orbit (not
    /// round: the planner offered no DIRECT launch on the prepared window and the active ship left on another one, 10-20):
    /// its two burns are put in - after the return burn it is back on its round orbit, where the active ship meets it.</summary>
    private static double3 TargetPosAt(Vehicle target, UniverseTime now, double dt)
    {
        var p = Prep;
        double at = KsaBridge.Now + dt;
        if (p == null || p.Tanker != target || p.Stage > 2 || at <= p.ReturnAt) return target.Orbit.GetStateVectorsAt(now + dt).PositionCci;
        double mu = target.Orbit.Parent.Mu;
        Vec3 r, v;
        if (p.Stage == 0)
        {
            var s1 = target.Orbit.GetStateVectorsAt(new UniverseTime(p.Burn1At));
            (r, v) = OrbitMath.Propagate(KsaBridge.V(s1.PositionCci), KsaBridge.V(s1.VelocityCci) + KsaBridge.V(p.Dv1), mu, p.ReturnAt - p.Burn1At);
        }
        else
        {
            var s2 = target.Orbit.GetStateVectorsAt(new UniverseTime(p.ReturnAt));
            (r, v) = (KsaBridge.V(s2.PositionCci), KsaBridge.V(s2.VelocityCci));
        }
        (r, _) = OrbitMath.Propagate(r, v + OrbitMath.CircularizeDv(r, v, mu), mu, at - p.ReturnAt);
        return KsaBridge.D(r);
    }

    public static List<Option> Options(IParentBody parent, double3 siteCcf, Vehicle target, int days = 4, string craft = "")
    {
        var res = new List<Option>();
        double mu = parent.Mu;
        double3 north = ConstellationPlanner.North(parent);
        double3 h = H(target);
        double incl = Math.Acos(Math.Clamp(double3.Dot(h, north), -1, 1)) * 180 / Math.PI;
        double tKm = (target.Orbit.SemiMajorAxis - parent.MeanRadius) / 1000;
        var (_, _, _, ascDR) = AscentOf(craft, tKm, incl);
        double raan = ConstellationPlanner.RaanDeg(target.Orbit);
        double rt = target.Orbit.SemiMajorAxis;
        double nt = Math.Sqrt(mu / Math.Pow(rt, 3)), vt = Math.Sqrt(mu / rt);
        double spin = Math.Abs(parent.GetAngularVelocity());
        var now = Universe.GetElapsedTime();
        double nowS = KsaBridge.Now;
        double minIns = parent.MeanRadius + MinInsertKm * 1000;
        // a direct launch meets a round orbit only (the ascent ends circular)
        bool prep = PreparingFor(target);
        bool round = prep || target.Orbit.Apoapsis - target.Orbit.Periapsis < 25_000;
        // grazes up to 2 deg off count too (a 26 deg plane from a 26 deg pad: a hair under the latitude never reaches it and
        // there was "no launch window" at all, 10-20): their miss is paid as a plane change
        // the pad under the plane whose launch ends in the target's plane (its node shifted by DR)
        var wins = ConstellationPlanner.Windows(parent, siteCcf, raan - ascDR, incl, 4 * days, days, 0.035);
        double3 hPad = ConstellationPlanner.PlaneNormal(parent, raan - ascDR, incl);
        if (double3.Dot(hPad, h) < 0) hPad = -hPad;
        LastWhy = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{(round ? "" : $"target orbit not round ({(target.Orbit.Periapsis - parent.MeanRadius) / 1000:0} x {(target.Orbit.Apoapsis - parent.MeanRadius) / 1000:0} km): no direct launch; ")}target plane {incl:0.000} deg, pad latitude {Math.Asin(Math.Clamp(double3.Dot(double3.Normalize(siteCcf), north), -1, 1)) * 180 / Math.PI:0.000} deg: {wins.Count} window(s) in {days} days");
        Log.Info("RDVLAUNCH plan: " + LastWhy);
        foreach (var w in wins)
        {
            Option? best = null;
            double bestCost = double.PositiveInfinity;
            // this window's way (north / south): its own measured ascent
            var (ascDeg, ascS, _, _) = AscentOf(craft, tKm, incl, w.Northbound);
            // DIRECT, to the second: each second later the target is 7.7 km further along while the insertion point hardly
            // moves (the pad turns with the planet): the liftoff second that puts the target DirectLeadM ahead of where the
            // ascent ends (its measured angle and time), within the window's slack
            if (round)
            {
                double Off(double tL)
                {
                    double3 siteD = siteCcf.Transform(parent.GetCcf2Cci(now + tL));
                    double3 inPl = double3.Normalize(siteD - h * double3.Dot(siteD, h));
                    double3 insD = inPl.Transform(doubleQuat.CreateFromAxisAngle(h, ascDeg * Math.PI / 180));
                    double3 tpD = TargetPosAt(target, now, tL + ascS);
                    return Math.Atan2(double3.Dot(double3.Cross(insD, tpD), h), double3.Dot(insD, tpD)) - PlanLeadM / rt;
                }
                double lo = double.NaN, hi = double.NaN, fl = 0;
                for (double sl = -LaunchSlackS; sl <= LaunchSlackS + 1e-6; sl += 5)
                {
                    double tL = w.InSeconds + sl;
                    if (tL < PadLaunch.CountdownSeconds + 60) continue;
                    double f = Off(tL);
                    if (!double.IsNaN(lo) && Math.Sign(f) != Math.Sign(fl) && Math.Abs(f - fl) < 1) { hi = tL; break; }
                    lo = tL; fl = f;
                }
                if (!double.IsNaN(hi))
                {
                    double a = lo, b = hi, fa = fl;
                    for (int k = 0; k < 40; k++) { double mid = 0.5 * (a + b), fm = Off(mid); if (Math.Sign(fm) == Math.Sign(fa)) { a = mid; fa = fm; } else b = mid; }
                    double tL = 0.5 * (a + b), tIns = tL + ascS;
                    double3 siteL0 = siteCcf.Transform(parent.GetCcf2Cci(now + tL));
                    double planeDeg0 = Math.Asin(Math.Min(1, Math.Abs(double3.Dot(hPad, double3.Normalize(siteL0))))) * 180 / Math.PI;
                    double planeDv0 = 2 * vt * Math.Sin(planeDeg0 * Math.PI / 360);
                    double3 tp0 = TargetPosAt(target, now, tIns);
                    double cost0 = tIns + PlanSecPerMs * planeDv0;
                    bestCost = cost0;
                    best = new Option
                    {
                        T0 = nowS + tL, Northbound = w.Northbound, AzimuthDeg = w.AzimuthDeg, InsertKm = (tp0.Length() - DirectBelowM - parent.MeanRadius) / 1000,
                        PhasingS = 0, ArriveS = tIns, PhaseDeg = DirectLeadM / rt * 180 / Math.PI, SlackS = tL - w.InSeconds, PlaneDv = planeDv0, TransferDv = 0,
                        Cost = cost0, Direct = true,
                    };
                }
            }
            for (double slack = -LaunchSlackS; slack <= LaunchSlackS + 1e-6; slack += 10)
            {
                double tL = w.InSeconds + slack;
                if (tL < PadLaunch.CountdownSeconds + 60) continue;
                // the plane missed at liftoff: the pad's angle off the target's plane then, exactly (the estimate from the
                // planet's turn gave 78 m/s for 133 near the plane's top, 10-20)
                double3 siteL = siteCcf.Transform(parent.GetCcf2Cci(now + tL));
                double planeDeg = Math.Asin(Math.Min(1, Math.Abs(double3.Dot(hPad, double3.Normalize(siteL))))) * 180 / Math.PI;
                double planeDv = 2 * vt * Math.Sin(planeDeg * Math.PI / 360);
                // the pad at liftoff, put in the plane; the insertion RdvDownrangeDeg further along it
                double3 site = siteCcf.Transform(parent.GetCcf2Cci(now + tL));
                double3 inPlane = double3.Normalize(site - h * double3.Dot(site, h));
                double3 ins = inPlane.Transform(doubleQuat.CreateFromAxisAngle(h, ascDeg * Math.PI / 180));
                double tIns = tL + ascS;
                double3 tp = TargetPosAt(target, now, tIns);
                double phase = Math.Atan2(double3.Dot(double3.Cross(ins, tp), h), double3.Dot(ins, tp));   // target ahead (rad)
                // DIRECT: the ascent ends next to the target (a tanker put there by PREPARE MEETING, or a lucky day) - no
                // phasing orbit, no transfer: the rendezvous matches velocities and the docking flies in
                if (false)
                {
                    double costD = tIns + PlanSecPerMs * planeDv;
                    if (costD < bestCost)
                    {
                        bestCost = costD;
                        best = new Option
                        {
                            // its altitude there (not the mean of its orbit: a tanker on a 250 x 1900 km orbit asked 1068 km, 10-20)
                            T0 = nowS + tL, Northbound = w.Northbound, AzimuthDeg = w.AzimuthDeg, InsertKm = (tp.Length() - parent.MeanRadius) / 1000,
                            PhasingS = 0, ArriveS = tIns, PhaseDeg = phase * 180 / Math.PI, SlackS = slack, PlaneDv = planeDv, TransferDv = 0,
                            Cost = costD, Direct = true,
                        };
                    }
                }
                for (double dh = -MaxOffsetKm; dh <= MaxOffsetKm + 1e-6; dh += 5)
                {
                    if (Math.Abs(dh) < MinOffsetKm) continue;
                    double rc = rt + dh * 1000;
                    if (rc < minIns) continue;
                    double nc = Math.Sqrt(mu / Math.Pow(rc, 3));
                    double th = Math.PI * Math.Sqrt(Math.Pow((rc + rt) / 2, 3) / mu);
                    // the target's lead at burn 1 for the transfer to end at the target (below: ahead; above: behind)
                    double need = Math.PI - nt * th + RendezvousMission.LeadM / rt;
                    // below we gain on it (the phase falls), above it gains on us (the phase grows)
                    double gap = dh < 0 ? phase - need : need - phase;
                    gap = ((gap % (2 * Math.PI)) + 2 * Math.PI) % (2 * Math.PI);
                    double wait = gap / Math.Abs(nc - nt);
                    double transferDv = Math.Abs(Math.Sqrt(mu / rc) * (Math.Sqrt(2 * rt / (rc + rt)) - 1)) + Math.Abs(vt * (1 - Math.Sqrt(2 * rc / (rc + rt))));
                    double arrive = tIns + wait + th;
                    double cost = arrive + PlanSecPerMs * (planeDv + transferDv);
                    if (cost >= bestCost) continue;
                    bestCost = cost;
                    best = new Option
                    {
                        T0 = nowS + tL, Northbound = w.Northbound, AzimuthDeg = w.AzimuthDeg, InsertKm = (rc - parent.MeanRadius) / 1000,
                        PhasingS = wait, ArriveS = arrive, PhaseDeg = phase * 180 / Math.PI, SlackS = slack, PlaneDv = planeDv, TransferDv = transferDv,
                        Cost = cost,
                    };
                }
            }
            if (best == null) continue;
            double period = 2 * Math.PI / nt;
            // the window the tanker was phased for: the same launch to the minute (900 s let a launch 3 min off pass as
            // prepared; every second is 7.7 km along the orbit, 12-13)
            best.Prepared = best.Direct && Cfg.RdvPreparedT0 > nowS && Math.Abs(best.T0 - Cfg.RdvPreparedT0) < PreparedTolS;
            best.Text = string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{(best.Prepared ? "PREPARED: " : "")}launch in {KittenJeb.Util.Dur.Of((best.T0 - nowS))} ({(best.Northbound ? "N" : "S")}bound{(Math.Abs(best.SlackS) > 1 ? $", {best.SlackS:+0;-0} s off the plane" : "")}), insert {best.InsertKm:0} km ({best.InsertKm - (rt - parent.MeanRadius) / 1000:+0;-0} km), " +
                $"{(best.Direct ? $"DIRECT (liftoff {best.SlackS:+0;-0} s off the window: it reaches orbit {DirectLeadM:0} m behind and {DirectBelowM:0} m below it)" : best.PhasingS < 0.5 * period ? "short phasing" : $"phasing {KittenJeb.Util.Dur.Of(best.PhasingS)}")}, ~{best.PlaneDv + best.TransferDv:0} m/s, docked in ~{KittenJeb.Util.Dur.Of(best.ArriveS)}");
            res.Add(best);
        }
        // the window the tanker was prepared for comes first (cheaper-looking phasing launches the day before took the
        // active ship there, 1591 km from the tanker, 10-20)
        return res.OrderBy(o => o.Prepared ? 0 : 1).ThenBy(o => o.Cost).ToList();
    }

    /// <summary>Liftoff tried this much (s) before/after each window; insertion offsets from the target (km); the price of
    /// a m/s against the docking time (s); the lowest insertion (km).</summary>
    // (insertion at 181 km fell to 160 x 177 km after the plane change - KSA's air reaches 167 km - and the ship broke up in
    // the time warp, 10-20; a m/s at 120 s traded 133 m/s of plane for hours of phasing that time warp flies in seconds)
    public const double LaunchSlackS = 120, MinOffsetKm = 15, MaxOffsetKm = 60, PlanSecPerMs = 600, MinInsertKm = 220;
    /// <summary>A direct launch when the target is within this (deg along its orbit, ~0.5 deg = 58 km) of the insertion.</summary>
    public const double DirectTolDeg = 0.5;
    /// <summary>A direct launch puts the target this far (m) ahead of where the ascent ends, and ends DirectBelowM under its
    /// orbit. 11-05 22:33: 1 km ahead at the same height and the HLS hit the depot 2 s after MECO (0.13 s of ascent = 1 km):
    /// below it the two orbits never cross, whatever the timing; it closes from behind and below (1.7 m/s per km of height).</summary>
    /// 11-06 06:31 with 3 km / 1 km: arrived 3.18 km (0.2 km off the plan); user wants the first meeting at 400-500 m.
    /// 12-17: the user wants to arrive between 500 m and 1 km: 700 m behind and 300 m below, held by the climb itself (AscentMeet).
    public const double DirectLeadM = 700, DirectBelowM = 300;
    /// <summary>The liftoff is planned for a full-throttle climb to end this far (m) behind the target (negative: ahead of it); the ship's
    /// throttle gives the rest away on the way up.</summary>
    public const double PlanLeadM = DirectLeadM - KittenJeb.Core.Guidance.AscentGuidance.LeadBiasM;
    /// <summary>A DIRECT launch counts as the prepared one within this of the time the tanker was phased for (s).</summary>
    public const double PreparedTolS = 60;
    /// <summary>Waiting is free, the tanker's propellant is not (user 12-13: "malgasta mucho combustible"): each m/s of its
    /// phasing weighs this many hours of waiting for a window where it needs no burn at all.</summary>
    public const double TankerHoursPerMs = 12;
    /// <summary>The countdown starts at most this late (s) after the warp; later, the launch is stopped (7.7 km a second).</summary>
    public const double MaxLateS = 3;

    public static string Start(Vehicle pad, Vehicle target, int days = 4)
    {
        if (!PadLaunch.Detect(pad)) return "not on the launch mount";
        if (target.Orbit.Parent != pad.Orbit.Parent) return "the target orbits another body";
        var opts = Options(pad, target, days);
        if (opts.Count == 0) return "no launch window: " + LastWhy;
        Plan = opts[0];
        Pad = pad;
        Target = target;
        _port = Followed.Port(target);
        var a = Config.Current.Ascent;
        // the pilot's ascent settings come back after this launch (a 1068 km plan stayed there and the tanker's SET
        // ASCENT then picked 561 km, 10-20)
        _saved = (a.TargetAltitude, a.TargetInclination, a.Northbound);
        // asked so that it reaches the target's: this craft's measured shortfall added
        double di = InclOf(CraftKey(pad.Id));
        // a tanker prepared for another window would fire its return burn in the middle of this rendezvous
        if (PreparingFor(target) && !Plan.Prepared) CancelPrepare("the active ship launches on another window");
        a.TargetInclination = Math.Acos(Math.Clamp(double3.Dot(H(target), ConstellationPlanner.North(target.Orbit.Parent)), -1, 1)) * 180 / Math.PI - di;
        a.Northbound = Plan.Northbound;
        a.TargetAltitude = Plan.InsertKm * 1000;
        // a Starship stack: the booster comes home too (the per-vehicle box was left unticked on the active ship, 10-20
        // 22:18: booster released to the pilot, lost)
        if (StarshipControl.IsBooster(pad) && Config.Current.Starship.BoosterRecovery != StarshipRecovery.Ocean)
        {
            var pap = Autopilots.For(pad);
            if (!pap.Landing.RecoverBoosterOnSeparation)
            {
                pap.Landing.RecoverBoosterOnSeparation = true;
                if (!LaunchSites.TryGet(pad, out _)) LaunchSites.Record(pad);
                Log.Info($"RDVLAUNCH '{pad.Id}': booster recovery armed");
            }
        }
        State = Stage.Warping;
        NoteOthers(pad);
        WarpPilot.Reset();
        _insertAt = double.NaN;
        _siteCcf = pad.Orbit.StateVectors.PositionCci.Transform(pad.Orbit.Parent.GetCcf2Cci(Universe.GetElapsedTime()).Inverse());
        Log.Info($"RDVLAUNCH '{pad.Id}' -> '{target.Id}': {Plan.Text}; ascent {a.TargetInclination:0.000} deg, {(a.Northbound ? "north" : "south")}bound, {a.TargetAltitude / 1000:0} km");
        return Plan.Text;
    }

    private static (double Alt, double Incl, bool North)? _saved;

    /// <summary>A loaded game's launch to a depot (OrderMemo): not without its ships.</summary>
    internal static void Resumed()
    {
        if (Prep is { Tanker: null }) Prep = null;
        if (State is Stage.Off or Stage.Done) return;
        if (Plan == null || Target == null || Pad == null && State is Stage.Warping or Stage.Countdown) { Log.Warn("RDVLAUNCH: the launch of the saved game has lost its ships: dropped"); RestoreAscent(); State = Stage.Off; return; }
        Log.Info($"RDVLAUNCH: goes on after the load: {State}: {Status}");
    }

    internal static void RestoreAscent()
    {
        if (_saved is not { } sv) return;
        var a = Config.Current.Ascent;
        a.TargetAltitude = sv.Alt; a.TargetInclination = sv.Incl; a.Northbound = sv.North;
        _saved = null;
        Config.Save();
    }

    private static bool _asked;          // its GO / NO GO is open
    /// <summary>This one waits for its second on the mount, or counts down.</summary>
    public static bool LaunchOf(Vehicle v) => ReferenceEquals(Pad, v) && State is (Stage.Warping or Stage.Countdown);

    private static HashSet<string> _toDepot = new();
    /// <summary>The player chose the depot as this one's goal: LAUNCH then takes it there.</summary>
    public static bool ToDepot(Vehicle v) => _toDepot.Contains(v.Id);
    public static void SetToDepot(Vehicle v, bool on) { if (on) _toDepot.Add(v.Id); else _toDepot.Remove(v.Id); Log.Info($"'{v.Id}': goes to {(on ? "the depot" : "its own orbit")}"); }

    /// <summary>LAUNCH, whichever button it was: false, it is an ordinary flight.</summary>
    public static bool Takes(Vehicle v)
    {
        if (LaunchOf(v)) { Econ.Money.Say($"'{v.Id}' is already on its way to the depot: {Status}"); return true; }
        if (!ToDepot(v)) return false;
        string said = HlsDockFlow.Selected(v) is { } t ? HlsDockFlow.AlignAndLaunch(v, t) : "no depot is in orbit";
        if (!LaunchOf(v)) Econ.Money.Say($"'{v.Id}' does not launch to the depot: {said}", false);
        return true;
    }

    /// <summary>Those with active hardware that were up before this launch: not the one that climbs (since 404 any ship V3 may have it).</summary>
    private static HashSet<string> _before = new();
    /// <summary>It can be the ship that was launched: up after the liftoff, and not one that was up before it (01-01-2027: at T-10 a ship V3 of another flight took the meeting, and the ascent lost its plane).</summary>
    internal static bool MayMeet(double now, double t0, bool wasUp) => !wasUp && now > t0 + 120;
    /// <summary>Days to look for windows in: as far as the one the depot was aligned with.</summary>
    internal static int Reach(int days, double now, double prepared) => prepared > now ? Math.Max(days, Math.Min(20, (int)Math.Ceiling((prepared - now) / 86400) + 1)) : days;
    private static void NoteOthers(Vehicle pad)
    {
        _before.Clear();
        foreach (Vehicle v in Universe.CurrentSystem!.All.OfType<Vehicle>()) if (v != pad && !v.IsDisposed && v is not KittenEva && !KsaBridge.OnGround(v) && HasActivePort(v)) _before.Add(v.Id);
        if (_before.Count > 0) Log.Info($"RDVLAUNCH: {_before.Count} other ship(s) up with the port: {string.Join(", ", _before)}");
    }

    public static void Cancel(string why)
    {
        if (State == Stage.Off) return;
        RestoreAscent();
        Log.Info($"RDVLAUNCH: cancelled ({why})");
        if (State == Stage.Countdown && Pad != null) PadLaunch.Abort(Pad);
        State = Stage.Off;
        Status = "cancelled: " + why;
        if (Universe.GetSimulationSpeed() > 1) Universe.SetSimulationSpeed(1, false);
    }

    private static void Warp(double inSeconds)
    {
        double want = inSeconds / 3;
        double[] levels = { 1, 2, 5, 10, 25, 50, 100, 250, 1000, 10000 };
        double pick = 1;
        foreach (double l in levels) if (l <= want) pick = l;
        // the tanker's RCS burns come first: the launch warp put x10000 back every frame over its x1 and cut its return
        // burn on the 600 s limit at 1.97 of 11.30 m/s (10-22 07:02: 269 x 302 km, the ship 155 km off)
        pick = Math.Min(pick, _prepWarpCap);
        double top = 1;
        foreach (double l in levels) if (l <= inSeconds / 1.5) top = l;
        WarpPilot.Apply(pick, Math.Min(top, _prepWarpCap));
    }

    /// <summary>Every frame.</summary>
    public static void Update()
    {
        UpdatePrep();
        if (State == Stage.Off || State == Stage.Done || Plan == null) return;
        double now = KsaBridge.Now;
        if (Target == null || Target.IsDisposed) { Cancel("the target is gone"); return; }
        if (Followed.Now(Target, _port) is var piece && !ReferenceEquals(piece, Target)) { Log.Info($"RDVLAUNCH: the target's port is in '{piece.Id}' now (was '{Target.Id}')"); Target = piece; }
        switch (State)
        {
            case Stage.Warping:
            {
                if (Pad == null || Pad.IsDisposed) { Cancel("the launch vehicle is gone"); return; }
                double left = Plan.T0 - PadLaunch.CountdownSeconds - now;           // to the start of the countdown
                Status = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"countdown in {KittenJeb.Util.Dur.Of(left)} ({Plan.Text})");
                // warped down to the last second (it stopped 30-60 s out and the pilot waited a minute at x1, 10-22)
                // GO / NO GO before the wait, not in the launch second
                if (Config.Current.LaunchChecks && PadLaunch.Detect(Pad) && !Poll.LaunchPoll.Passed(Pad))
                {
                    bool asked = Poll.LaunchPoll.Running(Pad);
                    if (!asked && _asked) { _asked = false; Cancel("called off at the GO / NO GO"); return; }
                    if (!asked && left > 60) asked = _asked = Poll.LaunchPoll.Begin(Pad, true);
                    if (asked && left < 15) { _asked = false; Poll.LaunchPoll.CallOff(Pad, false); Cancel("no GO in time for the launch second"); return; }
                    if (asked) { Status = $"{Poll.LaunchPoll.Status(Pad)} ({KittenJeb.Util.Dur.Of(left)} left to say it)"; return; }
                    if (left > 60) { Cancel("it cannot be launched"); return; }
                }
                _asked = false;
                if (left > 1) { Warp(left); return; }
                if (Universe.GetSimulationSpeed() > 1) Universe.SetSimulationSpeed(1, false);
                if (left > 0) return;
                // the warp came down too late (a hitch at x1000 is a minute): a launch that late ends 7.7 km a second away
                // from the tanker (12-13: 1193 km) - stopped, the pilot plans it again
                if (-left > MaxLateS)
                {
                    Log.Warn(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"RDVLAUNCH: the countdown would start {-left:0.0} s late ({-left * 7.7:0} km off the tanker): launch stopped, plan it again"));
                    Cancel(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"missed the launch second by {-left:0} s - ALIGN AND LAUNCH again"));
                    return;
                }
                PadLaunch.Start(Pad);
                _toDepot.Remove(Pad.Id);
                State = Stage.Countdown;
                Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"RDVLAUNCH: T-10, countdown started ({-left:0.00} s after its second)"));
                return;
            }
            case Stage.Countdown:
            case Stage.Ascending:
            {
                if (now > Plan.T0) State = Stage.Ascending;
                // every stage flying ASCENT steers into the target's plane itself (no learnt inclination / node offset)
                var plane = KsaBridge.V(H(Target));
                foreach (Vehicle v in Universe.CurrentSystem!.All.OfType<Vehicle>())
                    if (!v.IsDisposed && v != Target && Autopilots.TryGet(v, out var aap) && aap != null && aap.DriverKind == DriverKind.Ascent)
                    {
                        if (aap.Ascent.Guidance.TargetPlaneNormal.LengthSquared < 0.5) Log.Info($"RDVLAUNCH '{v.Id}': ascent steers into '{Target.Id}''s plane");
                        aap.Ascent.Guidance.TargetPlaneNormal = plane;
                        // the ship, its booster gone: the throttle brings it out right behind the target
                        if (Plan.Direct && HasActivePort(v) && !StarshipControl.IsBooster(v))
                        {
                            var g = aap.Ascent.Guidance;
                            double rT = Target.Orbit.SemiMajorAxis;
                            if (g.Meet == null) { g.MeetTailM = Cfg.RdvMeetTailM; g.MeetTrimM = Cfg.RdvMeetTrimM; Log.Info($"RDVLAUNCH '{v.Id}': the climb's throttle aims at {DirectLeadM:0} m behind '{Target.Id}'"); }
                            g.Meet = new KittenJeb.Core.Guidance.AscentGuidance.MeetTarget(KsaBridge.V(Target.GetPositionCci()), now, plane, Math.Sqrt(Target.Orbit.Parent.Mu / (rT * rT * rT)), DirectLeadM);
                        }
                    }
                // the ship: free active hardware, in orbit, its ascent finished
                foreach (Vehicle v in Universe.CurrentSystem!.All.OfType<Vehicle>())
                {
                    if (v.IsDisposed || v == Target || v is KittenEva || !MayMeet(now, Plan.T0, _before.Contains(v.Id)) || !HasActivePort(v)) continue;
                    double pe = v.Orbit.Periapsis - v.Orbit.Parent.MeanRadius;
                    if (pe < 150_000) continue;
                    if (Autopilots.TryGet(v, out var ap) && ap != null && ap.DriverKind == DriverKind.Ascent) continue;
                    Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"RDVLAUNCH: '{v.Id}' in orbit ({pe / 1000:0} x {(v.Orbit.Apoapsis - v.Orbit.Parent.MeanRadius) / 1000:0} km), {(v.GetPositionCci() - Target.GetPositionCci()).Length() / 1000:0.000} km from '{Target.Id}' at {(v.GetVelocityCci() - Target.GetVelocityCci()).Length():0.0} m/s; liftoff plan {(Plan.Direct ? "DIRECT" : "phasing")}: {RendezvousMission.Start(v, Target)}"));
                    State = Stage.Rendezvous;
                    RestoreAscent();
                    return;
                }
                Status = State == Stage.Countdown ? $"T{PadLaunch.TMinus(Pad!):-0}" : "ascent";
                if (now > Plan.T0 + 4 * 3600) Cancel("no ship in orbit 4 h after the launch");
                return;
            }
            case Stage.Rendezvous:
            {
                var m = RendezvousMission.Missions().FirstOrDefault(x => x.Target == Target);
                Status = m != null ? $"rendezvous: {m.Ph}: {m.Status}" : "rendezvous over";
                if (m == null || m.Ph == RendezvousMission.Phase.Done || m.Ph == RendezvousMission.Phase.Failed) State = Stage.Done;
                return;
            }
        }
    }

    /// <summary>Every ascent that reaches orbit after a launch from the ground (PadLaunch.LastLaunch) is measured: the angle
    /// along its orbital plane from the pad at T-0 to where the ascent ended, and the time from T-0 - the insertion the
    /// planner and PREPARE MEETING use (the tanker's own launch measures the stack the active ship will fly). Replaces the
    /// guesses (25 deg, 600 s) outright: it is a measurement, not an estimate.</summary>
    public static void LearnFromAscent(Vehicle ship)
    {
        try
        {
            if (PadLaunch.LastLaunch is not { } L) return;
            double now = KsaBridge.Now;
            if (now < L.T0 || now - L.T0 > 7200 || ship.Orbit.Parent != L.Body) return;
            var parent = ship.Orbit.Parent;
            if (ship.Orbit.Periapsis - parent.MeanRadius < 120_000) return;
            // a tanker-meeting ascent only (an ascent to 1068 km overwrote the 270 km one, 10-20)
            if (ship.Orbit.Apoapsis - parent.MeanRadius > 400_000) return;
            double3 h = H(ship);
            double3 site = L.SiteCcf.Transform(parent.GetCcf2Cci(new UniverseTime(L.T0)));
            double3 inPlane = double3.Normalize(site - h * double3.Dot(site, h));
            double3 r = double3.Normalize(ship.GetPositionCci());
            double down = Math.Atan2(double3.Dot(double3.Cross(inPlane, r), h), double3.Dot(inPlane, r)) * 180 / Math.PI;
            if (down < 0) down += 360;
            double oldD = Cfg.RdvDownrangeDeg, oldT = Cfg.RdvAscentToOrbitS;
            double secs = now - L.T0;
            // a climb whose throttle was trimmed to the target: what a full-throttle one does is kept instead - the plan's own, moved by
            // what it was off by; and the little the target gained after the last estimate, for the next aim
            if (Autopilots.TryGet(ship, out var lap) && lap?.Ascent.Guidance is { } mg && double.IsFinite(mg.MeetFullM))
            {
                if (Plan == null || Target == null) return;          // throttled, and nothing to know a full one by
                double rt = Target.Orbit.SemiMajorAxis, vt = Math.Sqrt(parent.Mu / rt);
                double inclT = Math.Acos(Math.Clamp(double3.Dot(H(Target), ConstellationPlanner.North(parent)), -1, 1)) * 180 / Math.PI;
                var (pd, ps, _, _) = AscentOf(L.Craft, (rt - parent.MeanRadius) / 1000, inclT, Plan.Northbound);
                double3 rp = double3.Normalize(ship.GetPositionCci()), tp = double3.Normalize(Target.GetPositionCci()), hn = H(Target);
                double lead = Math.Atan2(double3.Dot(double3.Cross(rp, tp), hn), double3.Dot(rp, tp)) * rt, off = mg.MeetFullM - PlanLeadM;
                Log.Info(FormattableString.Invariant($"RDVLAUNCH meet: {lead:0} m behind the target ({DirectLeadM:0} asked), at full throttle {mg.MeetFullM / 1000:+0.0;-0.0} km ({PlanLeadM / 1000:+0.0;-0.0} planned), last throttle {mg.MeetThrottle:0.000}{(mg.MeetInReach ? "" : " - OUT OF ITS REACH")}"));
                if (Math.Abs(off) > 300_000) return;
                down = pd; secs = ps + off / vt;          // always: a throttled climb kept as a full one puts the next launch off as much (S92, 75 km)
                if (mg.MeetInReach && Math.Abs(lead - DirectLeadM) < 2_000) Cfg.RdvMeetTrimM = Math.Clamp(Cfg.RdvMeetTrimM + 0.6 * (lead - DirectLeadM), -800, 800);
            }
            Cfg.RdvDownrangeDeg = down;
            Cfg.RdvAscentToOrbitS = secs;
            // the node: where the orbit's plane ended against the plane of that inclination through the pad at T-0
            double incl = Math.Acos(Math.Clamp(double3.Dot(h, ConstellationPlanner.North(parent)), -1, 1)) * 180 / Math.PI;
            double raanPad = ConstellationPlanner.RaanThroughPoint(parent, site, incl, Config.Current.Ascent.Northbound);
            double dr = ConstellationPlanner.RaanDeg(ship.Orbit) - raanPad;
            dr = ((dr + 540) % 360) - 180;
            // and the inclination it really reached against the one asked (26.84 for 27.00, 10-20); a correction already
            // applied (DI) is kept in the asked one
            double asked = Config.Current.Ascent.TargetInclination;
            double di = incl - asked;
            // (the asked one carries the correction already: the reached minus the asked is the whole correction)
            double load = LoadOf(ship, L.Craft);
            if (L.Craft.Length > 0)
            {
                Cfg.RdvAscents[L.Craft] = new[] { down, secs, dr, di, load };
                // and at its height (the apoapsis it was sent to, rounded to the km)
                double km = Math.Round((ship.Orbit.Apoapsis - parent.MeanRadius) / 1000);
                // the new one replaces this craft's older ones near that height: a 270 km one from before the RVac Isp
                // change stayed next to the new 269 km ones and was the one picked for 270 (10 km off each launch, 10-21)
                foreach (var key in System.Linq.Enumerable.ToList(Cfg.RdvAscents.Keys))
                {
                    int at = key.LastIndexOf('@');
                    if (at > 0 && key.Substring(0, at) == L.Craft
                        && double.TryParse(key.Substring(at + 1), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double k)
                        && Math.Abs(k - km) <= AltMergeKm)
                        Cfg.RdvAscents.Remove(key);
                }
                Cfg.RdvAscents[string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{L.Craft}@{km:0}")] = new[] { down, secs, dr, di, load };
                // and for this plane, the way it went (replacing its own near that height and plane)
                string way = Config.Current.Ascent.Northbound ? "N" : "S";
                foreach (var key in System.Linq.Enumerable.ToList(Cfg.RdvAscents.Keys))
                {
                    var ps = key.Split('@');
                    if (ps.Length == 3 && ps[0] == L.Craft && ps[2].StartsWith(way, StringComparison.Ordinal)
                        && double.TryParse(ps[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double k2) && Math.Abs(k2 - km) <= AltMergeKm
                        && double.TryParse(ps[2].Substring(1), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double i2) && Math.Abs(i2 - incl) < 1)
                        Cfg.RdvAscents.Remove(key);
                }
                Cfg.RdvAscents[string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{L.Craft}@{km:0}@{way}{incl:0.0}")] = new[] { down, secs, dr, di, load };
            }
            Cfg.RdvLastAscent = new[] { down, secs, dr, di };
            Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"RDVLAUNCH learn: its node {dr:+0.000;-0.000} deg from the plane through the pad at T-0 ({(Config.Current.Ascent.Northbound ? "north" : "south")}bound, {incl:0.000} deg for {asked:0.000} asked)"));
            Config.Save();
            Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"RDVLAUNCH learn: '{ship.Id}' ({L.Craft}) reached orbit {down:0.000} deg along its plane from the pad, {now - L.T0:0.0} s after T-0 (were {oldD:0.000} deg, {oldT:0.0} s); orbit {(ship.Orbit.Periapsis - parent.MeanRadius) / 1000:0.0} x {(ship.Orbit.Apoapsis - parent.MeanRadius) / 1000:0.0} km"));
        }
        catch (Exception ex) { Log.Debug($"RDVLAUNCH learn: {ex.Message}"); }
    }

    /// <summary>The pad a tanker was launched from (its recorded launch site, else the last launch), on the planet (CCF).</summary>
    private static bool PadOf(Vehicle tanker, out double3 siteCcf, out string from)
    {
        var parent = tanker.Orbit.Parent;
        var now = Universe.GetElapsedTime();
        if (LaunchSites.TryGet(tanker, out var site) && site != null && site.Body == parent)
        {
            siteCcf = KsaBridge.D(KsaBridge.SiteFromLatLon(parent, site.Lat, site.Lon)).Transform(parent.GetCcf2Cci(now).Inverse());
            from = "its launch site";
            return true;
        }
        if (PadLaunch.LastLaunch is { } L && L.Body == parent) { siteCcf = L.SiteCcf; from = "the last launch's pad"; return true; }
        // after a load neither is known: a craft standing on the pad now, else the pad saved in the config
        foreach (Vehicle v in Universe.CurrentSystem!.All.OfType<Vehicle>())
        {
            if (v.IsDisposed || v == tanker || v.Orbit.Parent != parent || !PadLaunch.Detect(v)) continue;
            siteCcf = v.Orbit.StateVectors.PositionCci.Transform(parent.GetCcf2Cci(now).Inverse());
            from = $"'{v.Id}' on the pad";
            return true;
        }
        if (Cfg.RdvPadLatLon.Length >= 2 && Cfg.RdvPadBody == parent.Id)
        {
            siteCcf = KsaBridge.D(KsaBridge.SiteFromLatLon(parent, Cfg.RdvPadLatLon[0], Cfg.RdvPadLatLon[1])).Transform(parent.GetCcf2Cci(now).Inverse());
            from = "the saved pad";
            return true;
        }
        siteCcf = default;
        from = "";
        return false;
    }

    /// <summary>Saves the pad a craft lifts off from (config): PREPARE MEETING finds it after a load.</summary>
    public static void RememberPad(Vehicle v)
    {
        try
        {
            var body = v.Orbit.Parent;
            var (lat, lon) = KsaBridge.LatLonOf(body, KsaBridge.V(v.Orbit.StateVectors.PositionCci));
            Cfg.RdvPadBody = body.Id;
            Cfg.RdvPadLatLon = new[] { lat, lon };
            Config.Save();
        }
        catch (Exception ex) { Log.Debug($"RDVLAUNCH pad: {ex.Message}"); }
    }

    /// <summary>What PREPARE MEETING planned last (panel).</summary>
    public static string Prepared = "";

    /// <summary>PREPARE MEETING (the tanker, in orbit): for the launch windows of the next days, the phasing that puts the
    /// tanker exactly where the active ship's ascent will end, when it ends - an orbit slightly lower (it gains) or higher
    /// (it loses) for N whole turns, two small engine burns at the same point (out, and back to its circular orbit), the
    /// cheapest one. The active ship launched on that window (PLAN / AUTO LAUNCH: its DIRECT option) reaches orbit next
    /// to it. The two burns are maneuver nodes flown by the Maneuver autopilot on the tanker.</summary>
    public static string PrepareTanker(Vehicle tanker, int days = 16)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        if (Prep != null && !Prep.Tanker.IsDisposed) return "already prepared (CANCEL first): " + Prepared;
        var parent = tanker.Orbit.Parent;
        if (!PadOf(tanker, out double3 siteCcf, out string from)) return "no launch site known for it (launch it from a pad with KittenJeb first)";
        double mu = parent.Mu;
        double3 north = ConstellationPlanner.North(parent);
        double3 h = H(tanker);
        double incl = Math.Acos(Math.Clamp(double3.Dot(h, north), -1, 1)) * 180 / Math.PI;
        double raan = ConstellationPlanner.RaanDeg(tanker.Orbit);
        double r0 = tanker.Orbit.SemiMajorAxis, n0 = Math.Sqrt(mu / Math.Pow(r0, 3)), P0 = 2 * Math.PI / n0;
        var now = Universe.GetElapsedTime();
        double nowS = KsaBridge.Now;
        const double lead = 300, settle = 1800;                       // burn 1 in 5 min; back home 30 min before the meeting
        // not round (a return burn cut short left 269 x 302 km, 10-22): round it first at its periapsis on the RCS, then
        // this runs again by itself
        if (tanker.Orbit.Apoapsis - tanker.Orbit.Periapsis > RoundTolM)
        {
            double tPe = double.NaN, rMin = double.PositiveInfinity;
            for (int i = 0; i <= 360; i++)
            {
                double tt = lead + i * P0 / 360;
                double rr = tanker.Orbit.GetStateVectorsAt(now + tt).PositionCci.Length();
                if (rr < rMin) { rMin = rr; tPe = tt; }
            }
            var sp = tanker.Orbit.GetStateVectorsAt(now + tPe);
            var dvc = OrbitMath.CircularizeDv(KsaBridge.V(sp.PositionCci), KsaBridge.V(sp.VelocityCci), mu);
            ClearNodes(tanker);
            Prep = new TankerPrep { Tanker = tanker, Burn1At = nowS + tPe, Dv1 = KsaBridge.D(dvc), ReturnAt = nowS + tPe, RoundOnly = true };
            Cfg.RdvPreparedT0 = 0;
            Config.Save();
            Prepared = string.Create(inv, $"rounding the tanker first ({(tanker.Orbit.Periapsis - parent.MeanRadius) / 1000:0.0} x {(tanker.Orbit.Apoapsis - parent.MeanRadius) / 1000:0.0} km): {dvc.Length:0.0} m/s at its periapsis in {KittenJeb.Util.Dur.Of(tPe)}, then the meeting is prepared by itself - plan the launch after that");
            Log.Info($"RDVLAUNCH prepare '{tanker.Id}': {Prepared}");
            return Prepared;
        }
        // the active ship alone (liftoff to the second, the tanker untouched) when a window lets it: no burn at all
        var direct = Options(parent, siteCcf, tanker, days, Cfg.RdvActiveCraft).Where(o => o.Direct).OrderBy(o => o.T0).FirstOrDefault();
        // where the ACTIVE ship's ascent ends (its own craft's measurement - not the tanker's), its node shift included
        var prepAsc = AscentOf(Cfg.RdvActiveCraft, (r0 - parent.MeanRadius) / 1000, incl);
        var wins = ConstellationPlanner.Windows(parent, siteCcf, raan - prepAsc.DR, incl, 4 * days, days, 0.035);
        double bestDv = double.PositiveInfinity, bestTL = 0, bestP1 = 0, bestPhase = 0;
        int bestN = 0;
        foreach (var w in wins)
        {
            double tL = w.InSeconds, tIns = tL + prepAsc.S;
            int nMax = (int)Math.Floor((tIns - lead - settle) / P0);
            if (nMax < 2) continue;
            double3 site = siteCcf.Transform(parent.GetCcf2Cci(now + tL));
            double3 inPlane = double3.Normalize(site - h * double3.Dot(site, h));
            double3 ins = inPlane.Transform(doubleQuat.CreateFromAxisAngle(h, prepAsc.Deg * Math.PI / 180));
            double3 tp = tanker.Orbit.GetStateVectorsAt(now + tIns).PositionCci;
            double phase = Math.Atan2(double3.Dot(double3.Cross(ins, tp), h), double3.Dot(ins, tp));   // tanker ahead (rad)
            // N turns at P1: the tanker's place at the meeting moves by n0 N (P0 - P1); it must move by -phase
            for (int n = nMax; n >= 2; n--)
            {
                double p1 = P0 + phase / (n0 * n);
                if (n * p1 > tIns - lead - settle) continue;
                double a1 = Math.Pow(mu * Math.Pow(p1 / (2 * Math.PI), 2), 1.0 / 3);
                double other = 2 * a1 - r0 - parent.MeanRadius;              // the phasing orbit's other apsis (altitude)
                // within +-PhasingMaxKm of its own orbit (a 23.8 m/s node overshot by the Maneuver autopilot sent a tanker
                // to ~1000 km, 10-20; the burns are on the RCS now, and kept small)
                double cur = r0 - parent.MeanRadius;
                if (other < Math.Max(180_000, cur - PhasingMaxKm * 1000) || other > cur + PhasingMaxKm * 1000) continue;
                double dv = Math.Sqrt(mu * (2 / r0 - 1 / a1)) - Math.Sqrt(mu / r0);
                // 1 m/s is worth an hour (the pilot: not 3 days away for 5 m/s less)
                double cost = TankerHoursPerMs * 2 * Math.Abs(dv) + tL / 3600;
                if (cost < bestDv) { bestDv = cost; bestTL = tL; bestN = n; bestP1 = p1; bestPhase = phase; }
                break;                                                      // the most turns this window allows is the cheapest
            }
        }
        // same price as a phasing (1 m/s = 1 h): no burn wins unless it is much later
        if (direct != null && (bestN == 0 || (direct.T0 - nowS) / 3600 <= bestDv))
        {
            ClearNodes(tanker);
            Cfg.RdvPreparedT0 = direct.T0;
            Config.Save();
            Prepared = string.Create(inv, $"no tanker burn needed: the active ship reaches it alone - DIRECT launch in {KittenJeb.Util.Dur.Of((direct.T0 - nowS))} (liftoff {direct.SlackS:+0;-0} s off the window, ~{direct.PlaneDv:0} m/s of plane)");
            Log.Info($"RDVLAUNCH prepare '{tanker.Id}' (pad: {from}): {Prepared}");
            return Prepared;
        }
        if (bestN == 0) return string.Create(inv, $"no phasing found in {days} days ({wins.Count} window(s); its plane {incl:0.00} deg)");
        // the two burns: lead s from now along the velocity, back to circular after N turns
        var st = tanker.Orbit.GetStateVectorsAt(now + lead);
        var r1 = KsaBridge.V(st.PositionCci);
        var v1 = KsaBridge.V(st.VelocityCci);
        double a1b = Math.Pow(mu * Math.Pow(bestP1 / (2 * Math.PI), 2), 1.0 / 3);
        double dv1 = Math.Sqrt(mu * (2 / r1.Length - 1 / a1b)) - v1.Length;
        var dv1Cci = v1.Normalized() * dv1;
        var (r2, v2) = OrbitMath.Propagate(r1, v1 + dv1Cci, mu, bestN * bestP1);
        var dv2Cci = OrbitMath.CircularizeDv(r2, v2, mu);
        // only the first burn is a node now: KSA's burn plan cannot hold a node days ahead ("No patch found for burn",
        // 10-20); the return burn's node is made an orbit before it, from the orbit then (Update)
        ClearNodes(tanker);
        // both burns on the tanker's RCS (pulse-timed, measured like the docking): the Raptors give a near-empty ship
        // ~90 m/s2 and the node executor overshot 24 m/s by 130 (10-20)
        Prep = new TankerPrep { Tanker = tanker, Burn1At = nowS + lead, Dv1 = KsaBridge.D(dv1Cci), ReturnAt = nowS + lead + bestN * bestP1 };
        Cfg.RdvPreparedT0 = nowS + bestTL;
        Config.Save();
        Prepared = string.Create(inv,
            $"launch window in {KittenJeb.Util.Dur.Of(bestTL)}; the tanker is {bestPhase * r0 / 1000:+0;-0} km off the meeting point -> {bestN} turns at {(a1b - parent.MeanRadius) / 1000:0.0} km mean altitude, burns {dv1:+0.0;-0.0} m/s now and {dv2Cci.Length:0.0} m/s in {KittenJeb.Util.Dur.Of(bestN * bestP1)} (back on its orbit)");
        Log.Info($"RDVLAUNCH prepare '{tanker.Id}' (pad: {from}; active craft '{Cfg.RdvActiveCraft}' ascent {(prepAsc.Own ? "measured" : "NOT measured yet: the last ascent's")} {prepAsc.Deg:0.000} deg / {prepAsc.S:0.0} s): {Prepared}");
        return Prepared;
    }

    /// <summary>The phasing orbit stays within this (km) of the tanker's own.</summary>
    public const double PhasingMaxKm = 50;

    /// <summary>A tanker more out of round than this (m, apoapsis - periapsis) is rounded first.</summary>
    public const double RoundTolM = 3000;

    private sealed class TankerPrep
    {
        public Vehicle Tanker = null!;
        public double Burn1At, ReturnAt;
        public double3 Dv1, Dv2;
        public int Stage;                 // 0 to burn 1, 1 burn 1, 2 coast, 3 burn 2, 4 back home
        public bool RoundOnly;            // burn 1 only rounds the orbit; PREPARE MEETING then runs again
        public DockJets? Jets;
        public double3 Done, LastV, LastR;
        public double LastT = double.NaN, PlanAt = double.NegativeInfinity, StartAt;
        public string Status = "";
    }

    private static TankerPrep? Prep;

    public static bool Preparing => Prep != null;

    public static void CancelPrepare(string why)
    {
        if (Prep == null) return;
        try { if (!Prep.Tanker.IsDisposed) ClearNodes(Prep.Tanker); } catch { }
        Log.Info($"RDVLAUNCH prepare: cancelled ({why})");
        Prep = null;
        Prepared = "";
        Cfg.RdvPreparedT0 = 0;
        Config.Save();
    }

    private static void ClearNodes(Vehicle v)
    {
        try
        {
            for (int i = 0; i < 64; i++)
            {
                Burn? b = v.FlightComputer.BurnPlan.FindFirstExecutableBurn();
                if (b == null) break;
                v.FlightComputer.RemoveBurn(b);
            }
        }
        catch (Exception ex) { Log.Debug($"RDVLAUNCH prepare: clearing nodes: {ex.Message}"); }
    }

    /// <summary>Every frame: the tanker's two RCS burns - started half a burn before their time, the velocity change
    /// measured (gravity taken out) and cut on it; the return burn computed an orbit before, from the orbit then.</summary>
    /// <summary>The highest time warp the tanker's burns allow this frame (the launch warp keeps under it).</summary>
    private static double _prepWarpCap = double.PositiveInfinity;

    /// <summary>The time warp with this many seconds left to a burn of the depot: it comes down by steps and is x1 for the last ten (x10 for the last ten minutes and x1 for the last one held the whole wait for the launch, 01-01-2027).</summary>
    internal static double PrepCap(double left)
    {
        double pick = 1;
        foreach (double l in new double[] { 2, 5, 10, 25, 50, 100, 250, 1000, 10000 }) if (l <= (left - 10) / 4) pick = l;
        return pick;
    }

    private static void UpdatePrep()
    {
        _prepWarpCap = double.PositiveInfinity;
        var p = Prep;
        if (p == null) return;
        var t = p.Tanker;
        if (t.IsDisposed) { Prep = null; return; }
        // docked (the active ship came on another window, or early): no burn on the stack
        foreach (DockingPort d in t.Parts.DockingPorts.Modules)
            if (d.Docked) { CancelPrepare("the tanker is docked"); return; }
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        double now = KsaBridge.Now, mu = t.Orbit.Parent.Mu;
        switch (p.Stage)
        {
            case 0:
            case 2:
            {
                bool first = p.Stage == 0;
                double at = first ? p.Burn1At : p.ReturnAt;
                if (!first && p.Dv2.Length() < 1e-9)
                {
                    double period = 2 * Math.PI * Math.Sqrt(Math.Pow(t.Orbit.SemiMajorAxis, 3) / mu);
                    if (at - now > Math.Max(period, 1200)) { p.Status = string.Create(inv, $"phasing: back on its orbit in {KittenJeb.Util.Dur.Of((at - now))}"); return; }
                    var st = t.Orbit.GetStateVectorsAt(new UniverseTime(at));
                    p.Dv2 = KsaBridge.D(OrbitMath.CircularizeDv(KsaBridge.V(st.PositionCci), KsaBridge.V(st.VelocityCci), mu));
                    Log.Info(string.Create(inv, $"RDVLAUNCH prepare: return burn {p.Dv2.Length():0.00} m/s in {KittenJeb.Util.Dur.Of((at - now))} (RCS)"));
                }
                double3 dv = first ? p.Dv1 : p.Dv2;
                p.Jets ??= new DockJets(t);
                double acc = Math.Max(0.6 * p.Jets.AccelAlong(dv), 0.02);
                double start = at - 0.5 * dv.Length() / acc;
                p.Status = string.Create(inv, $"{(first ? "phasing burn" : "return burn")} {dv.Length():0.0} m/s in {KittenJeb.Util.Dur.Of((start - now))} (stay on the tanker)");
                _prepWarpCap = PrepCap(start - now);                                            // not jumped over; its jets work only at x1
                if (Universe.GetSimulationSpeed() > _prepWarpCap) Universe.SetSimulationSpeed(_prepWarpCap, false);
                if (now < start) return;
                p.Stage = first ? 1 : 3;
                p.Done = double3.Zero;
                p.LastT = double.NaN;
                p.StartAt = now;
                Log.Info(string.Create(inv, $"RDVLAUNCH prepare: {(first ? "phasing" : "return")} burn {dv.Length():0.00} m/s on the RCS, ~{dv.Length() / acc:0} s"));
                return;
            }
            case 1:
            case 3:
            {
                double3 dv = p.Stage == 1 ? p.Dv1 : p.Dv2;
                _prepWarpCap = 1;
                double3 r = t.GetPositionCci(), v = t.GetVelocityCci();
                if (!double.IsNaN(p.LastT))
                {
                    double dt = now - p.LastT;
                    double3 g = 0.5 * (-r * (mu / Math.Pow(r.Length(), 3)) - p.LastR * (mu / Math.Pow(p.LastR.Length(), 3)));
                    p.Done += (v - p.LastV) - g * dt;
                }
                p.LastT = now; p.LastV = v; p.LastR = r;
                double3 toGo = dv - p.Done;
                bool done = double3.Dot(toGo, double3.Normalize(dv)) < 0.03 || now - p.StartAt > 600;
                if (done)
                {
                    p.Jets!.Pulse = new double[p.Jets.Jets.Count]; p.Jets.Fire(); p.Jets.Release();
                    var (pe, ap) = (t.Orbit.Periapsis - t.Orbit.Parent.MeanRadius, t.Orbit.Apoapsis - t.Orbit.Parent.MeanRadius);
                    Log.Info(string.Create(inv, $"RDVLAUNCH prepare: {(p.RoundOnly ? "rounding" : p.Stage == 1 ? "phasing" : "return")} burn done: {p.Done.Length():0.00} of {dv.Length():0.00} m/s, orbit {pe / 1000:0.0} x {ap / 1000:0.0} km"));
                    if (p.RoundOnly)
                    {
                        Prep = null;
                        Log.Info("RDVLAUNCH prepare: tanker round, preparing the meeting");
                        PrepareTanker(t);
                        return;
                    }
                    p.Stage = p.Stage == 1 ? 2 : 4;
                    if (p.Stage == 4) { p.Status = "back on its orbit: waiting for the launch"; Prep = null; }
                    return;
                }
                if (Universe.GetSimulationSpeed() > 1) Universe.SetSimulationSpeed(1, false);
                if (now - p.PlanAt < DockJets.Period) return;
                p.PlanAt = now;
                p.Jets!.TakeControl(now);
                DockJets.Solve(p.Jets, null, toGo, 1.0, double3.Zero, double3.Zero);
                p.Jets.Fire();
                p.Status = string.Create(inv, $"{(p.Stage == 1 ? "phasing" : "return")} burn: {toGo.Length():0.00} m/s to go");
                return;
            }
        }
    }

    public static string PrepStatus => Prep?.Status ?? "";
}
