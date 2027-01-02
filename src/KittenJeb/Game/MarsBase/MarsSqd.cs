using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Game.Base;
using KittenJeb.Game.Econ;
using KittenJeb.Util;
using KSA;
using M = KittenJeb.Game.MarsBase.MarsSite;
using static KittenJeb.Game.Base.BaseWorld;

namespace KittenJeb.Game.MarsBase;

/// <summary>
/// The refuelling robot (user 01-01-2027: "la ship se cargaria con un SQD movil ... seria como un mini robot que se coloca como si fuera un SQD sencillo, y se conectara al SQD de la ship").
/// From its station it drives a way worked out round the ship (and through the pad's gap), stops square before the twin plates low on the ship's side, puts its feet down, lifts its
/// head to the plates' height, whatever legs the ship stands on, and pushes the boom home. The two hoses lie behind it along the way it came. Its pieces are drawn, nothing of it is a craft.
/// </summary>
internal static class MarsSqd
{
    public enum Phase { Rest, Out, SetUp, Joined, PackUp, Back }

    public sealed class Robot
    {
        public int SiteId;
        public Phase Phase;
        public string Ship = "";
        /// <summary>Its way, over the site's own flat (x right, y ahead); how far along it its middle is.</summary>
        public List<double2> Way = new();
        public double Length, Along;
        /// <summary>Feet 0..1 on the ground, the mast's and the boom's metres; where they have to get to.</summary>
        public double Feet, Up, Boom, UpGoal, BoomGoal;
        public double SentKg, RateKgH;
        public bool Stop;                       // the propellant it was asked for is aboard
        public bool ToFull;                     // all it holds, not only what takes it home
        public string Status = "";
        internal PropTransfer.Job? Job;
        internal List<double3>? Line; internal double LineAt;
    }

    // the site: the station behind, the robot resting before it
    public const double DockY = -2.2, RestY = 2.0;
    /// <summary>The ship's own port in its core's frame: between the two mouths, on their face (KJV3_SHIP_CORE; its doors' side).</summary>
    public static readonly double3 Port = new(-15.877, 0, -4.425);
    public const double Ring = 11.5, Speed = 0.7, FeetS = 4, MastV = 0.25, BoomV = 0.2, BoomMid = 0.9, MaxWay = 130, PumpKgS = 40, IdleW = 1500, PumpJKg = 625;
    /// <summary>Its pumps take a whole ship from empty to full in this (user 01-01-2027: "unos 1h aprox para llenar a tope una ship").</summary>
    public const double FullInS = 3600;
    internal static double PumpFor(double holdsKg) => Math.Max(PumpKgS, holdsKg / FullInS);
    private const double HalfW = 1.35;

    public static readonly Dictionary<int, Robot> Robots = new();
    public static Robot? Of(Site s) => s.Bp.Id == "mars_sqd" ? Robots.TryGetValue(s.Id, out Robot? r) ? r : Robots[s.Id] = new Robot { SiteId = s.Id } : null;
    public static double DemandW(Site s) => Of(s) is { } r ? r.Phase == Phase.Joined && r.RateKgH > 1 ? IdleW + r.RateKgH / 3600 * PumpJKg : r.Phase == Phase.Rest ? IdleW : 4000 : 0;

    // ------------------------------------------------------------------ the sums (bench MARSWORK=1)
    /// <summary>The way from the station to the port: out of the station, through the gate if there is a wall, onto a ring round the ship, round it the way asked, then straight in.</summary>
    internal static List<double2> MakeWay(double2 start, double2 ahead, double2 ship, double2 port, double stand, IReadOnlyList<double2> gate, int side)
    {
        var p = new List<double2> { start, start + ahead * 2.5 };
        // what it goes to lies behind: round its own station, clear of it
        double2 right = new(ahead.Y, -ahead.X), to = (gate.Count > 0 ? gate[0] : ship + (start - ship) * (Ring / Math.Max(1, (start - ship).Length()))) - p[1];
        double fw = to.X * ahead.X + to.Y * ahead.Y, sd = to.X * right.X + to.Y * right.Y;
        if (fw < 0.35 * to.Length())
        {
            double2 o = right * (sd < 0 ? -1 : 1);
            p.Add(start + ahead * 4.2 + o * 2.2);
            p.Add(start + ahead * 2.6 + o * 5.6);
            if (fw < -2) p.Add(start - ahead * 4.5 + o * 5.8);
        }
        p.AddRange(gate);
        double2 from = p[^1] - ship;
        double a = Math.Atan2(from.Y, from.X), b = Math.Atan2(port.Y, port.X), turn = Math.IEEERemainder(b - a, 2 * Math.PI);
        if (side > 0 && turn < 0) turn += 2 * Math.PI;
        if (side < 0 && turn > 0) turn -= 2 * Math.PI;
        int n = Math.Max(1, (int)Math.Ceiling(Math.Abs(turn) / 0.26));
        // coming from outside it meets the ring a little on, not square to it
        for (int i = Math.Abs(turn) > 0.5 && from.Length() > Ring + 3 ? 1 : 0; i < n; i++) { double t = a + turn * i / n; p.Add(ship + new double2(Math.Cos(t), Math.Sin(t)) * Ring); }
        p.Add(ship + port * Ring);
        p.Add(ship + port * (stand + 2.2));
        p.Add(ship + port * stand);
        // the corners rounded; both ends stay as they are, and the last metres straight
        for (int k = 0; k < 3; k++)
        {
            var q = new List<double2> { p[0] };
            for (int i = 0; i + 1 < p.Count; i++) { double2 u = p[i + 1] - p[i]; if (i > 0) q.Add(p[i] + u * 0.25); if (i + 2 < p.Count) q.Add(p[i] + u * 0.75); }
            q.Add(p[^1]);
            p = q;
        }
        return p;
    }

    internal static double LengthOf(List<double2> w) { double l = 0; for (int i = 1; i < w.Count; i++) l += (w[i] - w[i - 1]).Length(); return l; }

    /// <summary>The place s metres along a way, and where it heads there (looked at a metre apart: no kink where two pieces meet).</summary>
    internal static (double2 at, double2 dir) At(List<double2> w, double s)
    {
        double2 P(double x)
        {
            if (x <= 0) return w[0] + (w[0] - w[1]) * (-x / Math.Max(1e-6, (w[1] - w[0]).Length()));
            for (int i = 1; i < w.Count; i++) { double l = (w[i] - w[i - 1]).Length(); if (x <= l) return w[i - 1] + (w[i] - w[i - 1]) * (x / Math.Max(l, 1e-9)); x -= l; }
            return w[^1] + (w[^1] - w[^2]) * (x / Math.Max(1e-6, (w[^1] - w[^2]).Length()));
        }
        double2 d = P(s + 0.6) - P(s - 0.6);
        return (P(s), d / Math.Max(1e-9, d.Length()));
    }

    /// <summary>One step of it, dt seconds; port: where the plates are seen from it (how far before its middle, how high over its ground), or null if the ship is not as it was.</summary>
    internal static void Step(Robot r, double dt, (double ahead, double high)? port)
    {
        double left = dt;
        for (int guard = 0; guard < 8 && left > 1e-9; guard++)
            switch (r.Phase)
            {
                case Phase.Out:
                    if (port == null) { r.Phase = Phase.Back; break; }
                    Go(r, r.Length, ref left);
                    if (r.Along >= r.Length - 1e-6) { r.Along = r.Length; r.Phase = Phase.SetUp; }
                    break;
                case Phase.SetUp:
                    if (port is not { } q) { r.Phase = Phase.PackUp; break; }
                    r.UpGoal = q.high - M.HeadUp; r.BoomGoal = q.ahead - M.Reach;
                    if (!InReach(r.UpGoal, r.BoomGoal)) { r.Phase = Phase.PackUp; break; }
                    // feet, then the head up, then the boom
                    r.Feet = To(r.Feet, 1, 1 / FeetS, ref left);
                    if (r.Feet >= 1) r.Up = To(r.Up, r.UpGoal, MastV, ref left);
                    if (r.Feet >= 1 && Math.Abs(r.Up - r.UpGoal) < 1e-6) r.Boom = To(r.Boom, r.BoomGoal, r.BoomGoal - r.Boom < 0.25 ? BoomV / 3 : BoomV, ref left);
                    if (r.Feet >= 1 && Math.Abs(r.Up - r.UpGoal) < 1e-6 && Math.Abs(r.Boom - r.BoomGoal) < 1e-6) r.Phase = Phase.Joined;
                    break;
                case Phase.Joined:
                    if (port is not { } j || Math.Abs(j.high - M.HeadUp - r.Up) > 0.15 || Math.Abs(j.ahead - M.Reach - r.Boom) > 0.15) r.Phase = Phase.PackUp;
                    left = 0;
                    break;
                case Phase.PackUp:
                    r.Boom = To(r.Boom, 0, BoomV, ref left);
                    if (r.Boom <= 0) r.Up = To(r.Up, 0, MastV, ref left);
                    if (r.Boom <= 0 && r.Up <= 0) r.Feet = To(r.Feet, 0, 1 / FeetS, ref left);
                    if (r.Boom <= 0 && r.Up <= 0 && r.Feet <= 0) r.Phase = Phase.Back;
                    break;
                case Phase.Back:
                    Go(r, 0, ref left);
                    if (r.Along <= 1e-6) { r.Along = 0; r.Phase = Phase.Rest; r.Ship = ""; }
                    break;
                default: left = 0; break;
            }
    }

    /// <summary>Along its way for what is left of the time, slower in the turns: no more than about 15 degrees a second.</summary>
    private static void Go(Robot r, double goal, ref double left)
    {
        while (left > 1e-9 && Math.Abs(goal - r.Along) > 1e-6)
        {
            double2 a = At(r.Way, r.Along - 0.5).dir, b = At(r.Way, r.Along + 0.5).dir;
            double turn = Math.Abs(Math.Atan2(a.X * b.Y - a.Y * b.X, a.X * b.X + a.Y * b.Y)), v = Math.Min(Speed, 0.26 / Math.Max(0.1, turn));
            double go = Math.Min(Math.Min(Math.Abs(goal - r.Along), 0.25), v * left);
            r.Along += Math.Sign(goal - r.Along) * go;
            left -= go / v;
        }
        if (Math.Abs(goal - r.Along) <= 1e-6) r.Along = goal;
    }

    internal static bool InReach(double up, double boom) => up >= -0.01 && up <= 2 * M.MastStep && boom >= 0 && boom <= M.BoomOut;

    private static double To(double x, double goal, double v, ref double left)
    {
        if (left <= 0) return x;
        double need = Math.Abs(goal - x) / v, t = Math.Min(need, left);
        left -= t;
        return need <= t + 1e-9 ? goal : x + Math.Sign(goal - x) * v * t;
    }

    // ------------------------------------------------------------------ the ship
    /// <summary>Its port and which way it looks (CCF), if it is a V3 ship.</summary>
    public static (double3 at, double3 look, double3 nose)? PortOf(Vehicle v)
    {
        foreach (Part p in v.Parts.Parts)
        {
            if (p.Template?.Id != RefuelPort.Core) continue;
            doubleQuat q = StarAnt.Body2Ccf(v);
            double3 Dir(double3 d) => d.Transform(p.Asmb2VehicleAsmb).Transform(q);
            return (StarAnt.CcfOf(v) + (p.PositionVehicleAsmb + Port.Transform(p.Asmb2VehicleAsmb) - v.CenterOfMassAsmb).Transform(q), Dir(new double3(0, 0, -1)), Dir(new double3(1, 0, 0)));
        }
        return null;
    }

    private static Vehicle? ShipOf(Robot r) => r.Ship.Length == 0 ? null : Vehicles().FirstOrDefault(v => v.Id == r.Ship && !v.IsDisposed);

    /// <summary>The ships standing within its hoses' reach, the nearest first.</summary>
    public static List<Vehicle> ShipsFor(Site s)
    {
        var l = new List<(double d, Vehicle v)>();
        foreach (Vehicle v in Vehicles())
            if (!v.IsDisposed && v is not KittenEva && v.Parent?.Id == s.Body && KsaBridge.OnGround(v) && (StarAnt.CcfOf(v) - s.Origin) is var d && d.Length() < MaxWay && PortOf(v) != null) l.Add((d.Length(), v));
        return l.OrderBy(x => x.d).Select(x => x.v).ToList();
    }

    /// <summary>The robot at this ship or on its way: it must not lift off.</summary>
    public static Robot? Near(Vehicle v) => Robots.Values.FirstOrDefault(r => r.Phase != Phase.Rest && r.Ship == v.Id);

    /// <summary>The benches' ground (radius under a place); null in the game.</summary>
    internal static Func<double3, double>? Flat;
    private static double Ground(Celestial b, double3 ccf) { if (Flat != null) return Flat(ccf); double3 d = double3.Normalize(ccf); return b.MeanRadius + b.GetTerrainHeightFromDirCcf(d, true); }

    /// <summary>The port from where the robot will stand, or stands: ahead of its middle, over its ground.</summary>
    internal static (double ahead, double high)? Seen(Site s, Robot r)
    {
        if (ShipOf(r) is not { } v || !KsaBridge.OnGround(v) || v.Parent?.Id != s.Body || BodyOf(s) is not { } b || PortOf(v) is not { } p || r.Way.Count < 2) return null;
        var (at, dir) = At(r.Way, r.Length);
        double3 l = s.ToLocal(p.at), look = s.ToLocal(s.Origin + p.look);
        double2 d = new double2(l.X, l.Y) - at;
        // square before it, and the ship upright
        if (Math.Abs(d.X * dir.Y - d.Y * dir.X) > 0.25 || look.X * dir.X + look.Y * dir.Y > -0.99 || double3.Dot(p.nose, double3.Normalize(p.at)) < 0.99) return null;
        double3 stand = s.ToCcf(new double3(at.X, at.Y, 0));
        return (d.X * dir.X + d.Y * dir.Y, p.at.Length() - Ground(b, stand));
    }

    /// <summary>Connect: why it cannot, or "" and it is on its way.</summary>
    public static string Connect(Site s, Vehicle v)
    {
        if (Of(s) is not { } r) return "no robot";
        if (!s.Complete) return "the station is not finished";
        if (r.Phase != Phase.Rest) return r.Phase == Phase.Joined ? "it is connected already" : "it is on its way";
        if (MiningWorld.SupplyOf(s) < 0.03) return "no power: cable the station to the grid";
        if (PortOf(v) is not { } p || !KsaBridge.OnGround(v)) return "that ship has no refuelling port, or it does not stand on the ground";
        if (!MarsLift.Stowed(v)) return "the ship's cargo lift is down before its port: raise it and shut the doors first";
        if (Robots.Values.Any(o => o != r && o.Ship == v.Id && o.Phase != Phase.Rest)) return "another robot is at that ship";
        double3 sl = s.ToLocal(StarAnt.CcfOf(v)), pl = s.ToLocal(p.at), lk = s.ToLocal(s.Origin + p.look);
        double2 look = new(lk.X, lk.Y);
        if (look.Length() < 0.97) return "the ship does not stand upright enough";
        look /= look.Length();
        double2 port = new(pl.X, pl.Y), axis = port - look * -Port.Z;
        double2 start = new(0, RestY), ahead = new(0, 1);
        if ((axis - start).Length() < Ring + 3.5) return "the station is too near the ship: the robot has no room to go round her";
        double stand = -Port.Z + M.Reach + BoomMid;
        // a pad with a wall: in by its gate
        var gate = new List<double2>();
        Site? pad = Sites.FirstOrDefault(x => x.Bp.LandingPad && x.Body == s.Body && (x.ToLocal(StarAnt.CcfOf(v)) is var q) && Math.Sqrt(q.X * q.X + q.Y * q.Y) < 6);
        if (pad != null && pad.Stage > pad.StageIndex(x => x.Ground))
            foreach (double y in new[] { -24.0, -14.0 }) { double3 g = s.ToLocal(pad.ToCcf(new double3(0, y, 0))); gate.Add(new double2(g.X, g.Y)); }
        string why = "";
        (List<double2> way, double len)? best = null;
        foreach (int side in new[] { 0, 1, -1 })
        {
            var w = MakeWay(start, ahead, axis, look, stand, gate, side);
            double len = LengthOf(w);
            if (best != null && len >= best.Value.len) continue;
            string no = len > MaxWay ? $"the way round is {len:0} m: its hoses reach {MaxWay:0} m" : Blocked(s, v, pad, w);
            if (no.Length > 0) { if (why.Length == 0) why = no; continue; }
            best = (w, len);
        }
        if (best == null) return why;
        r.Way = best.Value.way; r.Length = best.Value.len; r.Along = 0; r.Ship = v.Id; r.Stop = false; r.SentKg = 0;
        if (Seen(s, r) is not { } port1) { r.Ship = ""; return "it cannot stand square before the ship's port"; }
        double up = port1.high - M.HeadUp, boom = port1.ahead - M.Reach;
        if (!InReach(up, boom)) { r.Ship = ""; return up > 0 ? $"the ship's port is {port1.high:0.0} m up: its mast reaches {M.HeadUp + 2 * M.MastStep:0.0} m" : $"the ship's port is only {port1.high:0.0} m up: its head needs {M.HeadUp:0.0} m"; }
        r.Phase = Phase.Out;
        Log.Info(FormattableString.Invariant($"mars robot {s.Id}: to '{v.Id}', {r.Length:0} m of way, port {port1.high:0.00} m up, boom {boom:0.00} m"));
        return "";
    }

    public static void Disconnect(Robot r)
    {
        if (r.Phase is Phase.SetUp or Phase.Joined) r.Phase = Phase.PackUp;
        else if (r.Phase == Phase.Out) r.Phase = Phase.Back;
    }

    /// <summary>What stands in the way, or "".</summary>
    private static string Blocked(Site s, Vehicle ship, Site? pad, List<double2> way)
    {
        var others = Vehicles().Where(v => !v.IsDisposed && v != ship && v is not KittenEva && v.Parent?.Id == s.Body && (StarAnt.CcfOf(v) - s.Origin).Length() < 200).ToList();
        double len = LengthOf(way);
        for (double a = 0; a <= len; a += 1)
        {
            double2 q = At(way, a).at;
            double3 c = s.ToCcf(new double3(q.X, q.Y, 0));
            foreach (Site o in Sites)
            {
                if (o == s || o == pad || o.Body != s.Body || o.Kind is "pipe" || (o.Origin - c).Length() > 60) continue;
                double3 l = o.ToLocal(c);
                double hx = o.Kind == "zone" ? o.ZoneHx : o.Bp.PadHalf.X, hy = o.Kind == "zone" ? o.ZoneHy : o.Bp.PadHalf.Y;
                double dx = Math.Abs(l.X - o.Bp.PadCentre.X), dy = Math.Abs(l.Y - o.Bp.PadCentre.Y);
                if (o.Bp.PadRound ? dx * dx + dy * dy < (hx + HalfW) * (hx + HalfW) : dx < hx + HalfW && dy < hy + HalfW) return $"{o.Name} stands in the way of the robot";
            }
            foreach (Vehicle v in others) if ((StarAnt.CcfOf(v) - c) is var d && (d - s.Up * double3.Dot(d, s.Up)).Length() < 4.5) return $"{v.Id} stands in the way of the robot";
        }
        return "";
    }

    // ------------------------------------------------------------------ every frame
    public static void Update(double clock)
    {
        foreach (Site s in Sites)
        {
            if (Of(s) is not { } r) continue;
            if (!s.Complete) { r.Status = s.Demolish ? "being taken apart" : "being built"; if (r.Phase == Phase.Rest) continue; Disconnect(r); }
            double sup = MiningWorld.SupplyOf(s);
            Phase was = r.Phase;
            if (r.Phase != Phase.Rest)
            {
                var port = Seen(s, r);
                // on its own battery if the grid is gone: it never stays out at a ship about to leave
                Step(r, clock, port);
                if (r.Phase != was) Log.Info(FormattableString.Invariant($"mars robot {s.Id}: {was} -> {r.Phase}{(port is { } q ? $", port {q.ahead:0.00} m ahead {q.high:0.00} m up" : ", no port")}"));
                if (was == Phase.Out && r.Phase == Phase.Back && ShipOf(r) is null) BaseUi.Say("The refuelling robot turns back: the ship is gone");
                if (r.Phase == Phase.Joined && was != Phase.Joined) BaseUi.Say($"The refuelling robot is plugged into {r.Ship}");
            }
            if (r.Phase != Phase.Joined) EndPump(s, r);
            r.Status = r.Phase switch
            {
                Phase.Rest => sup < 0.03 ? "NO POWER: cable the station to the grid" : "at its station",
                Phase.Out => $"on its way to {r.Ship}: {r.Length - r.Along:0} m",
                Phase.SetUp => r.Feet < 1 ? "feet down" : Math.Abs(r.Up - r.UpGoal) > 1e-3 ? $"lifting its head to the port: {M.HeadUp + r.Up:0.0} m" : "plugging in",
                Phase.Joined => r.Stop ? $"{r.Ship} has what was asked for: {r.SentKg / 1000:#,0.0} t sent" : r.RateKgH > 1 ? $"PUMPING into {r.Ship}: {r.RateKgH:#,0} kg/h" : !MarsWorks.Fed(s).Any() && MarsWorks.InPipes(s) < 1 ? $"plugged into {r.Ship}, but no propellant plant within {MarsWorks.Reach:0} m" : $"plugged into {r.Ship}, waiting for the plant",
                Phase.PackUp => "unplugging",
                _ => $"on its way back: {r.Along:0} m",
            };
        }
    }

    // ------------------------------------------------------------------ the propellant
    /// <summary>What a ship still wants of each (kg): to the brim of both her tanks, or her share of each in what takes her home. has: aboard and in the hose.</summary>
    internal static (double lox, double ch4) Wants(double capO, double capC, double hasO, double hasC, double goalKg)
    {
        bool brim = goalKg >= capO + capC - 1;
        double o = brim ? capO : Math.Min(capO, goalKg * MarsWorks.Mix / (1 + MarsWorks.Mix)), c = brim ? capC : Math.Min(capC, goalKg / (1 + MarsWorks.Mix));
        return (Math.Max(0, o - hasO), Math.Max(0, c - hasC));
    }

    /// <summary>What the pumps move of each: no more than most in all, shared as it is wanted, and what one lacks at the plants the other may use.</summary>
    internal static (double lox, double ch4) Portion(double wantO, double wantC, double thereO, double thereC, double most)
    {
        double o = Math.Min(wantO, thereO), c = Math.Min(wantC, thereC), all = wantO + wantC;
        if (o + c <= most || all <= 0) return (Math.Max(0, o), Math.Max(0, c));
        double co = Math.Min(o, most * wantO / all), cc = Math.Min(c, most - co);
        return (Math.Min(o, most - cc), cc);
    }

    /// <summary>h seconds of pumping: out of the plants' tanks, into the ship's as fast as physics takes it (PropTransfer.Pour).</summary>
    internal static void Flow(double h)
    {
        foreach (Site s in Sites)
        {
            if (Of(s) is not { Phase: Phase.Joined } r) continue;
            if (ShipOf(r) is not { } v || MiningWorld.SupplyOf(s) < 0.03) { r.RateKgH = 0; continue; }
            if (r.Job is not { Done: false })
            {
                Tank[] tanks = PropTransfer.Propellant(v);
                if (tanks.Length == 0) continue;
                r.Job = PropTransfer.PourInto(v, tanks, 4000);
            }
            var (lox, ch4, loxT, ch4T) = PropTransfer.Load(v, r.Job.To); var (capO, capC) = PropTransfer.Caps(v, r.Job.To);
            double hoseO, hoseC; lock (r.Job) { hoseO = r.Job.HoseO; hoseC = r.Job.HoseC; }
            double onWay = hoseO + hoseC; var (wantO, wantC) = Wants(capO, capC, loxT * 1000 + hoseO, ch4T * 1000 + hoseC, Goal(v, r) * 1000);
            r.Stop = wantO + wantC < 200 || lox > 0.9995 && ch4 > 0.9995;
            if (r.Stop) { r.RateKgH = 0; continue; }
            var fed = MarsWorks.Fed(s).Select(p => MarsWorks.Of(p)!).ToList(); double got = 0;
            var (giveO, giveC) = Portion(wantO, wantC, fed.Sum(p => p.LoxKg) + BaseFluids.Stock(s, 0, Fluid.LOX), fed.Sum(p => p.Ch4Kg) + BaseFluids.Stock(s, 1, Fluid.LCH4), Math.Min(PumpFor(capO + capC) * h, Math.Max(0, 60000 - onWay)));
            foreach (var p in fed)
            {
                var (o, c) = MarsWorks.Give(p, giveO, giveC);
                PropTransfer.Feed(r.Job, o, c);
                giveO -= o; giveC -= c; got += o + c;
            }
            // and the big tanks on its pipes (428)
            if (giveO + giveC > 0.01) { double o = BaseFluids.Draw(s, 0, Fluid.LOX, giveO), c = BaseFluids.Draw(s, 1, Fluid.LCH4, giveC); PropTransfer.Feed(r.Job, o, c); got += o + c; }
            r.SentKg += got;
            r.RateKgH = h > 0 ? 0.9 * r.RateKgH + 0.1 * got / h * 3600 : r.RateKgH;
        }
    }

    /// <summary>Tonnes aboard when it is enough: all her tanks hold, or what takes her home.</summary>
    public static double Goal(Vehicle v, Robot r)
    {
        double all = PropTransfer.Capacity(v, PropTransfer.Propellant(v)) / 1000;
        return r.ToFull ? all : Math.Min(all, MarsAscent.Needs(v) / 1000);
    }

    private static void EndPump(Site s, Robot r)
    {
        r.RateKgH = 0;
        if (r.Job is not { } j) return;
        r.Job = null;
        var (o, c) = PropTransfer.Left(j);
        // what was still in the hoses goes back to the plant's tanks
        if (MarsWorks.Fed(s).FirstOrDefault() is { } p && MarsWorks.Of(p) is { } q) { q.LoxKg += o; q.Ch4Kg += c; q.GivenKg -= o + c; }
        else { BaseFluids.Offer(s, 0, Fluid.LOX, o, 1e6); BaseFluids.Offer(s, 1, Fluid.LCH4, c, 1e6); }
        r.SentKg -= o + c;
        if (!j.Done) PropTransfer.Stop(j, $"robot unplugged, {r.SentKg / 1000:0.0} t sent");
    }

    // ------------------------------------------------------------------ drawn
    private static readonly double3 One = new(1, 1, 1), Za = new(0, 0, 1);
    private static doubleQuat Yaw(double a) => doubleQuat.CreateFromAxisAngle(Za, a);

    /// <summary>The robot's pieces in its own frame, tools/mars/msite.py robot() (x right, y ahead, z up).</summary>
    internal static IEnumerable<(int model, double3 at, doubleQuat rot, double3 scale)> Pieces(Robot r)
    {
        yield return (M.Crawl, double3.Zero, doubleQuat.Identity, One);
        foreach (var (y, x) in M.Wheels)
        {
            // rolled by the way it has gone; the outer side of its wheel is at -x in its own frame
            doubleQuat roll = doubleQuat.CreateFromAxisAngle(new double3(1, 0, 0), -Math.IEEERemainder(r.Along / M.WheelR, 2 * Math.PI));
            yield return (M.Wheel, new double3(x, y, M.WheelR), x < 0 ? roll : doubleQuat.Concatenate(Yaw(Math.PI), roll), One);
        }
        double up = r.Up;
        yield return (M.Mast2, new double3(0, 0, up / 2), doubleQuat.Identity, One);
        yield return (M.Mast3, new double3(0, 0, up), doubleQuat.Identity, One);
        yield return (M.Carr, new double3(0, 0, up), doubleQuat.Identity, One);
        yield return (M.Boom, new double3(0, r.Boom, up), doubleQuat.Identity, One);
        foreach (var (y, x) in M.Feet) yield return (M.Foot, new double3(x, y, M.FootUp * (1 - r.Feet)), doubleQuat.Identity, One);
        for (int i = -1; i <= 1; i += 2) yield return (M.Rise, new double3(i * M.RiseX, M.RiseY, M.RiseFrom), doubleQuat.Identity, new double3(1, 1, M.RiseTop + up - M.RiseFrom));
    }

    /// <summary>Where the robot is on its site: its frame as a matrix (level once its feet are down, else as the ground lies).</summary>
    private static double4x4 Frame(Site s, Celestial b, Robot r)
    {
        double2 at = new(0, RestY), dir = new(0, 1);
        if (r.Way.Count > 1) (at, dir) = At(r.Way, r.Along);
        double2 right = new(dir.Y, -dir.X);
        double H(double x, double y) { double3 c = s.ToCcf(new double3(at.X + right.X * x + dir.X * y, at.Y + right.Y * x + dir.Y * y, 0)); return Ground(b, c) - c.Length(); }
        double fl = H(-1.1, 1.3), fr = H(1.1, 1.3), bl = H(-1.1, -1.3), br = H(1.1, -1.3), mid = H(0, 0), flat = 1 - r.Feet;
        double z = mid * r.Feet + (fl + fr + bl + br) / 4 * flat, pitch = Math.Atan2(fl + fr - bl - br, 5.2) * flat, roll = Math.Atan2(fr + br - fl - bl, 4.4) * flat;
        doubleQuat q = doubleQuat.Concatenate(doubleQuat.Concatenate(doubleQuat.CreateFromAxisAngle(new double3(0, 1, 0), -roll), doubleQuat.CreateFromAxisAngle(new double3(1, 0, 0), pitch)), Yaw(Math.Atan2(-dir.X, dir.Y)));
        return BaseDraw.Local(new double3(at.X, at.Y, z), q, One);
    }

    public static void Draw(Camera cam, IViewport vp, int frame)
    {
        foreach (Site s in Sites)
        {
            if (s.Bp.Id != "mars_sqd" || BodyOf(s) is not { } b || BaseDraw.SiteToEgo(cam, s, b) is not { } w) continue;
            int st = s.StageIndex(x => x.Name == "Robot");
            if (!(s.Stage > st || s.Stage == st && s.Elements[st][0].Done) || Of(s) is not { } r) continue;
            DrawRobot(s, b, r, w, vp, frame);
            if (s.Complete) foreach (Site p in MarsWorks.Near(s)) if (!MarsWorks.Piped(s, p)) DrawFeed(s, b, p, w, vp, frame);
        }
    }

    /// <summary>The finished robot of a station not yet placed (the ghost).</summary>
    internal static void DrawGhost(Site s, Celestial b, double4x4 w, IViewport vp, int frame) => DrawRobot(s, b, new Robot(), w, vp, frame);

    internal static void DrawRobot(Site s, Celestial b, Robot r, double4x4 w, IViewport vp, int frame)
    {
        double4x4 f = Frame(s, b, r) * w;
        foreach (var (model, at, rot, sc) in Pieces(r)) BaseDraw.PutModel(model, BaseDraw.Local(at, rot, sc) * f, vp, frame);
        // the hoses: from the station's mouths to its tail, along the way it came. Worked out again only as it moves
        if (r.Line == null || Math.Abs(r.Along - r.LineAt) > 0.02)
        {
            double tail = r.Along - 2.9;
            double4x4 rf = Frame(s, b, r);
            var pts = new List<double3> { new(0, -0.95, 0.42), new(0, -0.60, 0.16) };
            if (r.Way.Count > 1 && tail > 0.5) for (double a = -2.2; a < tail; a += 0.8) pts.Add(Lie(s, b, At(r.Way, a).at));
            pts.Add(new double3(0, -2.55, 0.10).Transform(rf));
            pts.Add(new double3(0, -2.10, 0.34).Transform(rf));
            pts.Add(new double3(0, -1.72, 0.72).Transform(rf));
            r.Line = Soft(pts); r.LineAt = r.Along;
        }
        Hose(r.Line, w, vp, frame);
    }

    /// <summary>A hose does not bend at a point: its corners rounded, its ends where they were.</summary>
    internal static List<double3> Soft(List<double3> p)
    {
        for (int pass = 0; pass < 3; pass++)
        {
            var q = new List<double3>(p);
            for (int i = 1; i + 1 < p.Count; i++) q[i] = p[i - 1] * 0.25 + p[i] * 0.5 + p[i + 1] * 0.25;
            p = q;
        }
        var l = new List<double3> { p[0] };
        for (int i = 0; i + 1 < p.Count; i++) { double3 d = p[i + 1] - p[i]; if (i > 0) l.Add(p[i] + d * 0.25); if (i + 2 < p.Count) l.Add(p[i] + d * 0.75); }
        l.Add(p[^1]);
        return l;
    }

    private static double3 Lie(Site s, Celestial b, double2 q) { double3 c = s.ToCcf(new double3(q.X, q.Y, 0)); return new double3(q.X, q.Y, Ground(b, c) - c.Length()); }

    /// <summary>The two lines from a plant's tanks to the station, on the ground.</summary>
    private static readonly Dictionary<(int, int, int), List<double3>> Feeds = new();
    internal static void DrawFeed(Site s, Celestial b, Site p, double4x4 w, IViewport vp, int frame)
    {
        // the farm's two tanks stand apart: hoses from the outlet of each (431)
        if (p.Bp.Id == MarsWorks.FarmId) { DrawFeed(s, b, p, w, vp, frame, 1, FarmGeo.LoxPort.X); DrawFeed(s, b, p, w, vp, frame, 2, FarmGeo.Ch4Port.X); }
        else DrawFeed(s, b, p, w, vp, frame, 0, -M.UnitOff);
    }

    private static void DrawFeed(Site s, Celestial b, Site p, double4x4 w, IViewport vp, int frame, int which, double x)
    {
        if (!Feeds.TryGetValue((s.Id, p.Id, which), out var pts))
        {
            double3 from = p.ToCcf(new double3(x, p.Bp.PadCentre.Y - p.Bp.PadHalf.Y - 0.6, 0)), to = s.ToCcf(new double3(0, DockY - 2.6, 0));
            var way = Nav.PlanPoints(from, to) ?? new List<double3> { to };
            pts = new List<double3>();
            void L(double3 c) { double3 l = s.ToLocal(c); pts!.Add(Lie(s, b, new double2(l.X, l.Y))); }
            double3 mouth = s.ToLocal(p.ToCcf(which == 0 ? new double3(x, -6.15, 0.52) : new double3(x, FarmGeo.LoxPort.Y - 0.35, 0.45)));
            pts.Add(mouth);
            double3 last = from;
            L(from);
            foreach (double3 c in way) { double d = (c - last).Length(); int n = Math.Max(1, (int)Math.Ceiling(d)); for (int i = 1; i <= n; i++) L(last + (c - last) * ((double)i / n)); last = c; }
            pts.Add(new double3(0, DockY - 1.80, 0.50));
            pts = Soft(pts);
            if (Feeds.Count > 40) Feeds.Clear();
            Feeds[(s.Id, p.Id, which)] = pts;
        }
        Hose(pts, w, vp, frame);
    }

    private static void Hose(List<double3> pts, double4x4 w, IViewport vp, int frame)
    {
        for (int i = 1; i < pts.Count; i++)
        {
            double3 d = pts[i] - pts[i - 1];
            double l = d.Length();
            if (l < 0.02) continue;
            doubleQuat q = doubleQuat.Concatenate(doubleQuat.CreateFromAxisAngle(new double3(1, 0, 0), Math.Asin(Math.Clamp(d.Z / l, -1, 1))), Yaw(Math.Atan2(-d.X, d.Y)));
            BaseDraw.PutModel(M.Hose, BaseDraw.Local(pts[i - 1], q, new double3(1, l * 1.01, 1)) * w, vp, frame);
        }
    }

    // ------------------------------------------------------------------ saved
    public sealed class SavedRobot { public int Site { get; set; } public string Ship { get; set; } = ""; public double[] V { get; set; } = Array.Empty<double>(); public double[] Way { get; set; } = Array.Empty<double>(); }

    public static List<SavedRobot> Save() => Robots.Values.Select(r => new SavedRobot
    {
        Site = r.SiteId, Ship = r.Ship, Way = r.Way.SelectMany(p => new[] { Math.Round(p.X, 3), Math.Round(p.Y, 3) }).ToArray(),
        V = new[] { (int)r.Phase, r.Along, r.Feet, r.Up, r.Boom, r.UpGoal, r.BoomGoal, r.SentKg, r.ToFull ? 1 : 0 },
    }).ToList();

    public static void Load(List<SavedRobot>? rows)
    {
        foreach (SavedRobot q in rows ?? new())
        {
            if (q.V is not { Length: >= 9 } v) continue;
            var r = new Robot { SiteId = q.Site, Ship = q.Ship, Phase = (Phase)(int)v[0], Feet = v[2], Up = v[3], Boom = v[4], UpGoal = v[5], BoomGoal = v[6], SentKg = v[7], ToFull = v[8] > 0 };
            for (int i = 0; i + 1 < q.Way.Length; i += 2) r.Way.Add(new double2(q.Way[i], q.Way[i + 1]));
            if (r.Way.Count < 2) { r.Way.Clear(); r.Phase = Phase.Rest; r.Ship = ""; r.Feet = r.Up = r.Boom = 0; }
            else { r.Length = LengthOf(r.Way); r.Along = Math.Clamp(v[1], 0, r.Length); }
            Robots[q.Site] = r;
        }
    }

    public static void Reset() { Robots.Clear(); Feeds.Clear(); }
}
