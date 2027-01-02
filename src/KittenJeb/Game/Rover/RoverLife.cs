using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Game.Base;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Base.BaseWorld;

namespace KittenJeb.Game.Rover;

/// <summary>
/// The rover's energy. Its wings give what the Sun gives there (on Mars less than half); what the battery cannot take splits water into hydrogen and oxygen, and the same cells give it back in the
/// dark: that is how it lives through a night. Beside a base it drinks from the base's grid. The air, the water and the food are KSA's own life support (tools/rover/pack.py), its machines on this
/// battery.
/// </summary>
internal static class RoverLife
{
    public const double CellsCapJ = 600 * 3.6e6, SplitW = 5000, GiveW = 10000, SplitKeeps = 0.80, GiveKeeps = 0.75, Cell = 0.30, AU = 1.495978707e11, Solar1 = 1361;
    public const double BaseM = 30, BaseW = 20000, DayW = 180, NightW = 420;

    internal sealed class Store
    {
        public double CellsJ = CellsCapJ, MotorJ, At = double.NaN, SunW, UseW, CellsW, BaseW, Flux, Elevation = double.NaN, MotorW;
        public double3? SunBody;
        public double Odo => OdoWas + Drove; public double OdoWas, Drove;
        public readonly HashSet<string> Ground = new(); public double GroundPts;
        public readonly List<float> Chart = new(); public double ChartAt;
    }

    /// <summary>Where the Sun is (fixed frame, a unit vector) and how strong, W/m2; nothing under the horizon.</summary>
    public static (double3 dir, double flux, double el) Sun(Celestial body, double3 ccf)
    {
        try
        {
            if (!Universe.CurrentSystem!.All.TryGet("Sol", out Astronomical? sol) || sol == null) return (double3.Normalize(ccf), Solar1, Math.PI / 2);
            double3 d = body.GetPositionCceFromEcl(sol.GetPositionEcl()).Transform(body.GetCcf2Cce().Inverse()) - ccf;
            double far = d.Length(); d /= far; double el = Math.Asin(Math.Clamp(double3.Dot(d, double3.Normalize(ccf)), -1, 1));
            return (d, el > 0.004 ? Solar1 * (AU / far) * (AU / far) : 0, el);
        }
        catch { return (double3.Normalize(ccf), 0, 0); }
    }

    /// <summary>The wings' power: each wing its half of the cells, by how squarely it looks at the Sun. s: the Sun in its own frame; the tips as posed.</summary>
    public static double WingsW(double3 s, double flux, double open, double tipL, double tipR)
    {
        if (flux <= 0 || open < 0.999) return 0;
        double One(double a) => Math.Max(0, s.X * Math.Cos(a) - s.Z * Math.Sin(a));
        return RoverGeo.CellM2 / 2 * Cell * flux * (One(tipL) + One(tipR));
    }

    /// <summary>The cells on its flanks, always out.</summary>
    public static double SidesW(double3 s, double flux) => flux <= 0 ? 0 : 1.1 * Cell * flux * Math.Max(0, Math.Abs(s.Z) * 0.9 + Math.Max(0, s.X) * 0.35);

    /// <summary>A stretch of time: what goes into the battery (+) or out of it, and the cells' level after. have: the battery's joules, cap: what it holds.</summary>
    public static (double battery, double cells, double cellsW) Balance(double sunW, double useW, double dt, double have, double cap, double cells)
    {
        double e = (sunW - useW) * dt, was = cells, now = have, can = GiveW * dt;
        if (e >= 0)
        {
            double a = Math.Min(e, cap - now); now += a;
            cells = Math.Min(CellsCapJ, cells + Math.Min(e - a, SplitW * dt) * SplitKeeps);                                 // the battery full: the rest splits water
        }
        else
        {
            double need = -e, a = Math.Min(need, Math.Max(0, now - 0.4 * cap)); now -= a; need -= a;                        // down to 40 % it is the battery's turn, then the cells'
            double b = Math.Min(Math.Min(need, can), cells * GiveKeeps); cells -= b / GiveKeeps; need -= b; can -= b;
            now -= Math.Min(need, now);
        }
        if (now < 0.4 * cap && cells > 0) { double t = Math.Min(Math.Min(can, cells * GiveKeeps), 0.5 * cap - now); cells -= t / GiveKeeps; now += t; }
        return (now - have, Math.Max(0, cells), dt > 0 ? (cells - was) / dt : 0);
    }

    public static void Step(Vehicle v, RoverOps.State s)
    {
        Store l = s.Life; double now = KsaBridge.Now;
        if (double.IsNaN(l.At) || now < l.At) { l.At = now; return; }
        double dt = now - l.At;
        if (dt < 0.25) return;
        l.At = now; dt = Math.Min(dt, 20 * 86400);
        if (v.Parent is not Celestial body) return;
        double3 ccf = RoverOps.CcfOf(v); var (dir, flux, el) = Sun(body, ccf);
        double3 sb = dir.Transform(RoverOps.Body2Ccf(v).Inverse());
        l.SunBody = sb; l.Flux = flux; l.Elevation = el;
        l.SunW = WingsW(sb, flux, s.Clips["sun"].T, s.TiltL, s.TiltR) + SidesW(sb, flux);
        l.MotorW = l.MotorJ / dt; l.UseW = (flux > 0 ? DayW : NightW) + (s.Cabin ? 60 : 0) + (s.Light.Beam == RoverLamps.High ? 420 : s.Lamps ? 160 : 0) + (s.Light.Work ? 360 : 0) + (s.Air.Moving ? 900 : 0) + l.MotorW; l.MotorJ = 0;
        l.Drove = s.Drive.Travelled;
        l.BaseW = 0;
        var (have, cap) = BatteryEdit.Of(v);
        if (cap <= 0) return;
        if (!s.Drive.Busy && (have < cap * 0.999 || l.CellsJ < CellsCapJ * 0.999)) l.BaseW = FromBase(body, ccf, Math.Min(BaseW * dt, cap - have + Math.Min(SplitW * dt, (CellsCapJ - l.CellsJ) / SplitKeeps))) / dt;
        var (into, cells, cw) = Balance(l.SunW + l.BaseW, l.UseW, dt, have, cap, l.CellsJ);
        l.CellsJ = cells; l.CellsW = cw;
        if (into != 0) BatteryEdit.Add(v, into);
        if (now - l.ChartAt > 60 || now < l.ChartAt) { l.ChartAt = now; l.Chart.Add((float)(have / cap)); if (l.Chart.Count > 120) l.Chart.RemoveAt(0); }
        Survey(v, s, body, ccf);
    }

    /// <summary>Beside a building of a base with power (30 m): a cable's worth from its grid, never its last quarter.</summary>
    private static double FromBase(Celestial body, double3 ccf, double joules)
    {
        foreach (BasePower.Net n in BasePower.Nets)
        {
            if (n.CapJ <= 0 || n.StoredJ < 0.25 * n.CapJ) continue;
            if (!n.Sites.Any(x => x.Complete && x.Body == body.Id && (x.Origin - ccf).Length() < BaseM)) continue;
            double want = Math.Min(joules, n.StoredJ - 0.25 * n.CapJ), got = 0;
            foreach (Site x in n.Sites.Where(x => x.Complete))
            {
                if (got >= want) break;
                if (x.Hab is Hab h) { double t = Math.Min(h.BatteryJ * 0.5, want - got); h.BatteryJ -= t; got += t; }
                else if (x.Bp.StorageJ > 0 && !x.Bp.Reserve) { double t = Math.Min(x.StoredJ, want - got); x.StoredJ -= t; got += t; }
            }
            n.StoredJ -= got;
            return got;
        }
        return 0;
    }

    public const double GroundM = 150;
    /// <summary>Its ground radar listens as it drives: every new 150 m of a world is science.</summary>
    private static void Survey(Vehicle v, RoverOps.State s, Celestial body, double3 ccf)
    {
        if (Math.Abs(s.Drive.V) < 0.3) return;
        string key = CellOf(body.Id, body.MeanRadius, ccf);
        if (!s.Life.Ground.Add(key)) return;
        if (RoverOps.All().Any(o => o != v && RoverOps.Of(o).Life.Ground.Contains(key))) return;
        s.Life.GroundPts += 0.5;
        Sci.SciLedger.Add(0.5, "ground radar");
    }
    internal static string CellOf(string body, double radius, double3 ccf)
    {
        double3 u = double3.Normalize(ccf); double lat = Math.Asin(Math.Clamp(u.Z, -1, 1)), step = GroundM / radius; long i = (long)Math.Floor(lat / step);
        double c = Math.Max(Math.Cos(i * step), 1e-4); return $"{body}:{i}:{(long)Math.Floor(Math.Atan2(u.Y, u.X) * c / step)}";
    }

    /// <summary>How far it goes with what it has: about 0.6 kWh a kilometre on the Moon.</summary>
    public static double RangeM(Vehicle v, RoverOps.State s) { var (have, _) = BatteryEdit.Of(v); double per = new RoverDrive { V = 4 }.Watts(v.TotalMass, s.G, 0) / 4; return (have + s.Life.CellsJ * GiveKeeps) / Math.Max(per, 1); }
}
