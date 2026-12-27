using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KSA;

namespace KittenPlasma;

/// <summary>
/// Hot staging on the Super Heavy's forward dome (user 12-23, with a photo of a flown booster: "un efecto para el hot staging que se vea bien
/// interactuar los motores sobre el domo superior y que incluso le metan un poco de desgaste (incluso tendrá ese toque de colorines por el
/// sobrecalentamiento) y algo de hollín (los Raptor no sueltan casi hollín pero dejan marca)").
/// Every ship Raptor burning onto a booster below it leaves a plume record on that booster: its exit and its exhaust direction kept in the
/// frame of the booster's engine-cluster part (so the marks ride with the booster after the split, through the boostback and the catch), a
/// dose (how long and how close it burned on it) and a live heat (it burns on it now). The shader then paints every surface inside each
/// plume's cone that faces the engine - the dome, the hot-staging ring's struts - no dome geometry needed:
/// live: the steel glowing where the jets hit and the flames' light on the ring; after: stainless heat tint in rings (straw, bronze, purple,
/// blue at the centre of each impact), mottled wear and faint soot streaks spreading out along the dome.
/// Kept with the booster by KittenJeb, in its saved game (Kept, Keep); without it, for this game session only.
/// </summary>
internal static class HotStageScorch
{
    /// <summary>Its gas or its fire is on screen now.</summary>
    public static bool Active { get; private set; }

    public sealed class Spot
    {
        public Vehicle Vehicle = null!;
        public double3 ExitAsmb, DirAsmb;   // on the booster's vehicle now: the engine exit and its exhaust direction (assembly frame)
        public double3 AxisAsmb;            // a point on the booster's own axis (its cluster's centre): the marks stay on the booster
        public double3 HitAsmb, UpAsmb;     // where the jet meets the dome, and the booster's axis up (the splash's flames)
        public double PlumeR;               // the jet's radius there
        public double ApexH;                // the dome's apex above AxisAsmb along the booster's axis (the marks stay on the dome)
        public double3 SideAsmb;            // across the booster, fixed to it: the marks' patterns stay on the steel
        public int Kind;                    // 0 sea level, 1 vacuum
        public double Dose, Live;   // Live: the flames now (follows the jet at once); Hot: the steel's glow (cools in seconds)
        public double ShipH;                // the ship's lowest burning exit above the apex now (0 unknown)
        public double Hot;
        public float Seed;
        /// <summary>The hot staging's phases for the splash shader: x the cold gas on (0/1), y its age, z since it stopped (-1 still on), w since the ship lit (-1 not).</summary>
        public float4 Phase;
    }

    /// <summary>Set by KittenJeb: the marks this vehicle's booster bears (ScorchText), null none; and to keep them, false: not known whose they are yet.</summary>
    public static Func<Vehicle, string?>? Kept;
    public static Func<Vehicle, string, bool>? Keep;

    /// <summary>A booster seen for the first time with marks of earlier flights: another part is made of it at every stacking (user 12-27: "no se queda con las marcas ... cuando lo reutilizo").</summary>
    private static Record? Marked(Booster b)
    {
        if (ScorchText.Read(Kept?.Invoke(b.Vehicle)) is not { } m) return null;
        var rec = new Record { Part = b.Part, ApexH = double.IsNaN(b.ApexH) ? m.Apex : b.ApexH };
        foreach (ScorchText.Jet j in m.Jets)
            if (rec.Plumes.Count < MaxPlumes) { rec.Plumes.Add(new Plume { Kind = j.Kind, ExitLocal = new double3(j.X, j.Y, j.Z), DirLocal = new double3(j.Dx, j.Dy, j.Dz), Dose = j.Dose, Seed = j.Seed }); rec.Kept += j.Dose; }
        Records.Add(rec);
        Log.Info($"HOT STAGE: '{b.Vehicle.Id}' bears {rec.Plumes.Count} marks of earlier flights");
        return rec;
    }

    private static void KeepMarks(Record rec, Vehicle v)
    {
        double sum = 0;
        foreach (Plume p in rec.Plumes) sum += p.Dose;
        if (Keep == null || Math.Abs(sum - rec.Kept) < 0.01) return;
        var l = new List<ScorchText.Jet>();
        foreach (Plume p in rec.Plumes) l.Add(new ScorchText.Jet(p.Kind, p.ExitLocal.X, p.ExitLocal.Y, p.ExitLocal.Z, p.DirLocal.X, p.DirLocal.Y, p.DirLocal.Z, p.Dose, p.Seed));
        if (Keep(v, ScorchText.Write(rec.ApexH, l))) rec.Kept = sum;
    }

    private sealed class Plume
    {
        public double3 ExitLocal, DirLocal;   // in the cluster part's own frame
        public int Kind;
        public double Dose, Live, Hot, Rate;
        public float Seed;
    }

    private sealed class Record
    {
        public Part Part = null!;
        public double3 LastCce;
        public double SeenAt;
        public double FirstSplitDist = double.NaN;   // ship to booster once they are two vehicles (the plumes weaken as it grows)
        // the dome's apex above the cluster's exits: the ship's sea-level exits at the first burn sit on the hot-staging ring, whose top is
        // 0.75 m above the apex (KJ_BOOSTV2: ring top x 33.80, dome 'blanket' apex 33.05, its rim at r 3.5 m 1.35 m lower)
        public double ApexH = double.NaN;
        public double ShipExitH = double.NaN, ExitHNow = double.NaN;   // the ship's lowest burning exit above the clusters' exits: last known, this frame
        public double3 CentreLocal, UpLocal;
        public double VentAt = double.NaN, VentOff = double.NaN, LitAt = double.NaN;   // the cold gas from the chilling ship engines; the ship lit
        public readonly List<Plume> Plumes = new();
        public double Kept;   // the doses kept with the booster so far, summed
    }

    /// <summary>A booster's engine cluster this frame (EngineGlow collects them).</summary>
    public struct Booster
    {
        public Vehicle Vehicle;
        public Part Part;
        public double3 ExitCentreAsmb, UpAsmb;
        public int Lit, Count;  // engines burning now, of how many
        public bool Thin;       // almost no air around it
        public double ApexH;   // the dome's apex above ExitCentreAsmb along UpAsmb (from the booster's own body part), NaN unknown
    }

    /// <summary>A ship Raptor burning this frame.</summary>
    public struct Burning
    {
        public Vehicle Vehicle;
        public double3 ExitAsmb, UpAsmb;
        public int Kind;
        public double Frac;
        public float Seed;
    }

    private static readonly List<Record> Records = new();
    private static Spot[] _render = Array.Empty<Spot>();
    public static Spot[] Render => _render;
    public static string Status = "";
    private static double _logAt = double.NaN;
    private const int MaxPlumes = 12;

    private static double3 ToCce(Vehicle v, double3 asmb) => v.GetPositionCce() + (asmb - v.CenterOfMassAsmb).Transform(v.Body2Cce);
    private static double3 DirToCce(Vehicle v, double3 d) => d.Transform(v.Body2Cce);
    private static double3 FromCce(Vehicle v, double3 cce) => (cce - v.GetPositionCce()).Transform(doubleQuat.Inverse(v.Body2Cce)) + v.CenterOfMassAsmb;
    private static double3 DirFromCce(Vehicle v, double3 d) => d.Transform(doubleQuat.Inverse(v.Body2Cce));
    private static double3 ToPart(Part p, double3 asmb) => (asmb - p.PositionVehicleAsmb).Transform(doubleQuat.Inverse(p.Asmb2VehicleAsmb));
    private static double3 DirToPart(Part p, double3 d) => d.Transform(doubleQuat.Inverse(p.Asmb2VehicleAsmb));
    private static double3 FromPart(Part p, double3 local) => local.Transform(p.Asmb2VehicleAsmb) + p.PositionVehicleAsmb;
    private static double3 DirFromPart(Part p, double3 local) => local.Transform(p.Asmb2VehicleAsmb);

    private static double3 SideOf(double3 up)
    {
        double3 sd = double3.Cross(up, Math.Abs(up.X) < 0.9 ? new double3(1, 0, 0) : new double3(0, 1, 0));
        return double3.Normalize(sd);
    }

    public static void Update(double now, double dt, List<Booster> boosters, List<Burning> burning, List<Burning> idle)
    {
        var s = Settings.Current;
        if (!s.HotStageScorch) { _render = Array.Empty<Spot>(); Active = false; return; }
        try { UpdateInner(now, dt, boosters, burning, idle, s); }
        catch (Exception ex) { Log.Debug($"hot-stage scorch: {ex.Message}"); }
    }

    private static void UpdateInner(double now, double dt, List<Booster> boosters, List<Burning> burning, List<Burning> idle, Settings s)
    {
        var list = new List<Spot>();
        int exposed = 0;
        foreach (Booster b in boosters)
        {
            double3 clusterCce = ToCce(b.Vehicle, b.ExitCentreAsmb);
            double3 upCce = double3.Normalize(DirToCce(b.Vehicle, b.UpAsmb));
            // the record of this cluster part; KSA may give the booster new part objects at the split: then the one left behind here
            Record? rec = Records.FirstOrDefault(r => ReferenceEquals(r.Part, b.Part));
            if (rec == null)
            {
                rec = Records.FirstOrDefault(r => r.SeenAt < now && (r.LastCce - clusterCce).Length() < 25 && !boosters.Any(o => ReferenceEquals(o.Part, r.Part)));
                if (rec != null) rec.Part = b.Part;
                else rec = Marked(b);
            }
            // the boost ring shut down with the ship still on, its engines about to light: they chill and spin up, cold gas out of the ring
            bool vent = b.Thin && b.Count >= 20 && b.Lit is >= 1 and <= 5 && !burning.Any(n => n.Vehicle == b.Vehicle) && idle.Any(n => n.Vehicle == b.Vehicle);
            bool lit = false;
            foreach (Burning n in vent ? burning.Concat(idle.Where(n => n.Vehicle == b.Vehicle)).ToList() : burning)
            {
                // a ship Raptor above this booster, its plume down along it, close to its axis
                double3 exitCce = ToCce(n.Vehicle, n.ExitAsmb);
                double3 dirCce = -double3.Normalize(DirToCce(n.Vehicle, n.UpAsmb));
                if (double3.Dot(dirCce, upCce) > -0.85) continue;
                double3 rel = exitCce - clusterCce;
                double h = double3.Dot(rel, upCce);
                double radial = (rel - upCce * h).Length();
                if (h < 40 || h > 150 || radial > 8) continue;
                // how strong on the dome: full attached and the first metres apart, gone 12 m out (the jets open wide in vacuum)
                double away = 0;
                if (rec != null && n.Vehicle != b.Vehicle)
                {
                    double dist = (n.Vehicle.GetPositionCce() - b.Vehicle.GetPositionCce()).Length();
                    if (double.IsNaN(rec.FirstSplitDist)) rec.FirstSplitDist = dist;
                    away = Math.Max(0, dist - rec.FirstSplitDist);
                }
                double reach = Math.Pow(Math.Clamp(1 - away / 22.0, 0, 1), 2);
                if (reach <= 0) continue;
                if (rec == null)
                {
                    rec = new Record { Part = b.Part };
                    Records.Add(rec);
                    if (n.Vehicle != b.Vehicle) rec.FirstSplitDist = (n.Vehicle.GetPositionCce() - b.Vehicle.GetPositionCce()).Length();
                }
                if (n.Frac > 0) { exposed++; lit = true; }
                rec.ExitHNow = double.IsNaN(rec.ExitHNow) ? h : Math.Min(rec.ExitHNow, h);
                if (double.IsNaN(rec.ApexH) && n.Kind == 0 && n.Vehicle == b.Vehicle) rec.ApexH = h - 1.0;
                if (!double.IsNaN(b.ApexH)) rec.ApexH = b.ApexH;
                double3 exitLocal = ToPart(b.Part, FromCce(b.Vehicle, exitCce));
                double3 dirLocal = double3.Normalize(DirToPart(b.Part, DirFromCce(b.Vehicle, dirCce)));
                // the same engine burning on: one plume (the ship rises along its own axis, the impact stays where it was)
                Plume? pl = null;
                foreach (Plume o in rec.Plumes)
                {
                    // (the same engine by its number: the ship leaning as it left made new plumes, and the flames jumped, 12-23)
                    if (o.Seed == n.Seed && o.Kind == n.Kind) { pl = o; break; }
                    if (o.Kind != n.Kind || double3.Dot(o.DirLocal, dirLocal) < 0.98) continue;
                    double3 d = exitLocal - o.ExitLocal;
                    if ((d - o.DirLocal * double3.Dot(d, o.DirLocal)).Length() < 1.2) { pl = o; break; }
                }
                if (pl == null && rec.Plumes.Count < MaxPlumes)
                {
                    pl = new Plume { ExitLocal = exitLocal, DirLocal = dirLocal, Kind = n.Kind, Seed = n.Seed };
                    rec.Plumes.Add(pl);
                }
                if (pl == null) continue;
                double rate = Math.Clamp(n.Frac, 0, 1) * reach;
                // a few seconds of a full Raptor on it marks it for good
                pl.Dose = Math.Min(1, pl.Dose + rate * dt / 2.5);
                pl.Rate = Math.Max(pl.Rate, rate);
            }
            if (rec == null) continue;
            if (!lit) KeepMarks(rec, b.Vehicle);
            rec.LastCce = clusterCce;
            rec.SeenAt = now;
            if (vent && (double.IsNaN(rec.VentAt) || now - rec.VentAt > 30)) { rec.VentAt = now; rec.VentOff = rec.LitAt = double.NaN; Log.Info($"HOT STAGE: '{b.Vehicle.Id}' at {b.Lit} engines, the ship's chilling: cold gas"); }
            if (lit && b.Thin && double.IsNaN(rec.LitAt)) { rec.LitAt = now; Log.Info($"HOT STAGE: the ship lit{(double.IsNaN(rec.VentAt) ? "" : $" {now - rec.VentAt:0.0} s after the cold gas")}"); }
            if (!vent && double.IsNaN(rec.VentOff) && !double.IsNaN(rec.VentAt)) rec.VentOff = now;
            bool gas = !double.IsNaN(rec.VentAt) && (double.IsNaN(rec.VentOff) || now - rec.VentOff < 5);
            var phase = new float4(gas ? 1 : 0, gas ? (float)(now - rec.VentAt) : 0, gas && !double.IsNaN(rec.VentOff) ? (float)(now - rec.VentOff) : -1,
                !double.IsNaN(rec.LitAt) && now - rec.LitAt < 6 ? (float)(now - rec.LitAt) : -1);
            if (!double.IsNaN(rec.ExitHNow)) rec.ShipExitH = rec.ExitHNow;
            rec.ExitHNow = double.NaN;
            rec.CentreLocal = ToPart(b.Part, b.ExitCentreAsmb);
            rec.UpLocal = double3.Normalize(DirToPart(b.Part, b.UpAsmb));
            foreach (Plume pl in rec.Plumes)
            {
                // the flames follow the jet at once (12-23 user: 'el efecto se queda cuando ya los motores no están dando ... es como una
                // animación'); the steel cools in seconds (vacuum, thin wall, the propellant behind it)
                pl.Live += (pl.Rate - pl.Live) * (1 - Math.Exp(-dt / 0.08));
                if (pl.Rate <= 0 && pl.Live < 0.02) pl.Live = 0;
                pl.Hot = Math.Max(pl.Rate, pl.Hot * Math.Exp(-dt / 3.0));
                if (pl.Hot < 0.003) pl.Hot = 0;
                pl.Rate = 0;
                if (s.SplashTest >= 0) { pl.Live = s.SplashTest; pl.Hot = Math.Max(pl.Hot, s.SplashTest); }
                double dose = s.ScorchTest >= 0 ? s.ScorchTest : pl.Dose;
                // where the jet meets the dome (a shallow cap: 0.11 m lower per m^2 off the axis)
                double3 rel = pl.ExitLocal - rec.CentreLocal;
                double hExit = double3.Dot(rel, rec.UpLocal);
                double rr = (rel - rec.UpLocal * hExit).Length();
                double apex = double.IsNaN(rec.ApexH) ? hExit - 1.0 : rec.ApexH;
                double gap = Math.Clamp(hExit - (apex - 0.11 * rr * rr), 0.3, 12);
                double3 hitLocal = pl.ExitLocal + pl.DirLocal * gap;
                list.Add(new Spot
                {
                    Vehicle = b.Vehicle, ExitAsmb = FromPart(b.Part, pl.ExitLocal), DirAsmb = DirFromPart(b.Part, pl.DirLocal), AxisAsmb = b.ExitCentreAsmb,
                    ShipH = double.IsNaN(rec.ShipExitH) ? 0 : Math.Max(rec.ShipExitH - apex, 0.3),
                    Kind = pl.Kind, Dose = dose, Live = pl.Live, Hot = pl.Hot, Seed = pl.Seed, Phase = phase,
                    ApexH = apex, HitAsmb = FromPart(b.Part, hitLocal), SideAsmb = DirFromPart(b.Part, SideOf(rec.UpLocal)), UpAsmb = DirFromPart(b.Part, rec.UpLocal), PlumeR = (pl.Kind == 1 ? 1.148 : 0.641) + gap * 0.42,
                });
            }
        }
        // boosters gone for good (recovered, destroyed): their records go after a while
        Records.RemoveAll(r => now - r.SeenAt > 600 || now < r.SeenAt - 1);
        _render = list.ToArray();
        Active = list.Any(p => p.Live > 0.02 || p.Phase.X > 0.01f);
        Status = $"{Records.Count} booster(s) marked, {_render.Length} plume mark(s), {exposed} burning on one now";
        if (exposed > 0 && (double.IsNaN(_logAt) || now - _logAt > 1 || now < _logAt))
        {
            _logAt = now;
            Log.Info("HOT STAGE SCORCH " + Status + " | " + string.Join(", ", _render.Select(p => $"{(p.Kind == 1 ? "VAC" : "SL")} dose {p.Dose:0.00} live {p.Live:0.00}")));
        }
    }
}
