using System;
using System.Collections.Generic;
using Brutal.Numerics;
using KittenJeb.Game.Base;
using KittenJeb.Util;
using KSA;
using KSA.Rendering.Lighting;
using static KittenJeb.Game.Base.BaseWorld;
using F = KittenJeb.Game.MarsBase.FarmGeo;
using M = KittenJeb.Game.MarsBase.MarsSite;

namespace KittenJeb.Game.MarsBase;

/// <summary>
/// What moves, glows and smokes at the fuel farm (user 01-01-2027: "todo con animaciones, movimiento, que se vea humo... algo realista y que deje a la gente flipando"). All of it follows what the farm
/// really does: the drills go down and come up for another rod, the fans turn as fast as their line works, the cells go from dark to orange as they heat, the flare burns what is left over, frost
/// drifts off the cold machines, the inspector runs along the rack. Nothing runs at a farm without power.
/// </summary>
internal static class FuelFarmFx
{
    /// <summary>One farm's moving parts. Only for the eye: nothing of it is saved.</summary>
    internal sealed class State
    {
        public readonly double[] Speed = new double[3], Fan = new double[3], Heat = new double[3], Spin = new double[3], Down = new double[3], Wait = new double[3];
        public readonly bool[] Lifting = new bool[3];
        public double Cold, ColdFan, Flare, Cart = 5.5, CartWay = 1, CartWait, T, SeenAt = -99, SimAt = double.NaN, WallAt;
        public bool Lit;
    }

    private static readonly Dictionary<int, State> States = new();
    internal static State Of(Site s) => States.TryGetValue(s.Id, out State? t) ? t : States[s.Id] = new State { Down = { [0] = 0.1, [1] = 0.45, [2] = 0.75 } };
    public static void Reset() => States.Clear();

    private const double DrillS = 240, LiftS = 14, RodS = 6, CartV = 0.45, CartStop = 7;
    private static double CartMin => F.Frames[0] + 0.6;
    private static double CartMax => F.Frames[^1] - 0.6;

    /// <summary>dt seconds of it (bench MARSWORK=1). load: 0..1 of each line that is in.</summary>
    internal static void Step(State t, double dt, int lines, double load, bool power)
    {
        if (dt <= 0) return;
        t.T += dt; t.Lit = power;
        double Near(double a, double b, double s) => a + (b - a) * (1 - Math.Exp(-dt / s));
        double any = lines > 0 && power ? load : 0;
        for (int i = 0; i < 3; i++)
        {
            double want = i < lines ? any : 0;
            t.Speed[i] = Near(t.Speed[i], want > 0.01 ? 0.35 + 0.65 * want : 0, 5);
            t.Heat[i] = Near(t.Heat[i], want > 0.01 ? 0.45 + 0.55 * want : 0, 25);
            t.Fan[i] = (t.Fan[i] + dt * t.Speed[i] * 9.0) % (2 * Math.PI);
            if (want <= 0.01) continue;
            // the drill: down with its rod turning, up quickly for the next one
            if (t.Wait[i] > 0) { t.Wait[i] -= dt; continue; }
            if (t.Lifting[i]) { t.Down[i] -= dt / LiftS; if (t.Down[i] <= 0) { t.Down[i] = 0; t.Lifting[i] = false; t.Wait[i] = RodS; } }
            else { t.Down[i] += dt * (0.4 + 0.6 * want) / DrillS; t.Spin[i] = (t.Spin[i] + dt * 2.4) % (2 * Math.PI); if (t.Down[i] >= 1) { t.Down[i] = 1; t.Lifting[i] = true; t.Wait[i] = RodS; } }
        }
        t.Cold = Near(t.Cold, any > 0.01 ? 0.35 + 0.65 * any : 0, 6);
        t.ColdFan = (t.ColdFan + dt * t.Cold * 13) % (2 * Math.PI);
        t.Flare = Near(t.Flare, any > 0.01 ? 0.30 + 0.70 * any : 0, 3);
        if (!power) return;
        if (t.CartWait > 0) { t.CartWait -= dt; return; }
        double was = t.Cart; t.Cart += t.CartWay * CartV * Math.Min(dt, 1);
        // it looks at each frame of the rack as it passes it, and turns back at the ends
        foreach (double y in F.Frames) if ((was - y) * (t.Cart - y) < 0) { t.CartWait = CartStop; break; }
        if (t.Cart > CartMax) { t.Cart = CartMax; t.CartWay = -1; t.CartWait = CartStop; } else if (t.Cart < CartMin) { t.Cart = CartMin; t.CartWay = 1; t.CartWait = CartStop; }
    }

    /// <summary>The height of a well's top drive.</summary>
    internal static double TopAt(double down) => F.TopHigh + (F.TopLow - F.TopHigh) * Math.Clamp(down, 0, 1);

    /// <summary>A machine of it stands already.</summary>
    internal static bool Up(Site s, in F.Unit u)
    {
        if (s.Complete) return true;
        for (int i = 0; i < s.Bp.Stages.Count && i <= s.Stage; i++)
            for (int k = 0; k < s.Bp.Stages[i].Elements.Count; k++)
            {
                ElementDef e = s.Bp.Stages[i].Elements[k];
                if (e.Model == u.Model && Math.Abs(e.At.X - u.X) < 0.01 && Math.Abs(e.At.Y - u.Y) < 0.01) return s.Stage > i || s.Elements[i][k].Done;
            }
        return false;
    }

    private static readonly double3 One = new(1, 1, 1);
    private static doubleQuat Yaw(double a) => doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), a);
    /// <summary>A place on a machine, in the site's frame.</summary>
    internal static double3 On(in F.Unit u, double x, double y, double z) => u.Turned ? new double3(u.X - x, u.Y - y, z) : new double3(u.X + x, u.Y + y, z);

    private static readonly float3 Hot = new(1f, 0.36f, 0.06f), Window = new(1f, 0.83f, 0.58f), Lamp = new(1f, 0.96f, 0.88f), RedC = new(1f, 0.06f, 0.03f), FlameC = new(1f, 0.55f, 0.20f);
    internal static bool Blink(double t) => t % 1.6 < 0.28;

    /// <summary>Everything that moves: model, place, turn, scale; and what shines: its colour and how much (col null: it does not).</summary>
    internal static IEnumerable<(int model, double3 at, doubleQuat rot, double3 scale, float3? col, double k)> Pieces(Site s, State t)
    {
        foreach (F.Unit u in F.Units)
        {
            if (!Up(s, u)) continue;
            int i = u.Line - 1; double y0 = u.Turned ? Math.PI : 0;
            if (u.Model == M.Fwell)
            {
                double h = TopAt(t.Down[i]); double3 at = On(u, F.DrillX, 0, h);
                yield return (M.Ftopd, at, Yaw(y0), One, null, 0);
                yield return (M.Frod, at, Yaw(y0 + t.Spin[i]), One, null, 0);
                yield return (M.Frope, at + new double3(0, 0, F.RopeGap), Yaw(y0), new double3(1, 1, F.RopeTop - h - F.RopeGap), null, 0);
            }
            else if (u.Model == M.Fairr)
                for (int k = 0; k < F.AirFans.Length; k++) yield return (M.Ffan, On(u, F.AirFans[k], 0, F.AirFanZ), Yaw(y0 + t.Fan[i] + k * 0.7), One, null, 0);
            else if (u.Model == M.Fcold)
                for (int k = 0; k < F.ColdFans.Length; k++) yield return (M.Ffan, On(u, F.ColdFanX, F.ColdFans[k], F.ColdFanZ), Yaw(y0 + t.ColdFan + k * 0.5), new double3(F.ColdFanK, F.ColdFanK, F.ColdFanK), null, 0);
            else if (u.Model == M.Felec) yield return (M.Fcells, new double3(u.X, u.Y, 0), Yaw(y0), One, Hot, t.Heat[i] * (0.97 + 0.03 * Math.Sin(t.T * 1.7 + i * 2)));
            else if (u.Model == M.Fctrl) yield return (M.Fpanes, new double3(u.X, u.Y, 0), Yaw(y0), One, Window, t.Lit ? 0.9 : 0);
            foreach (var (unit, at) in F.Beacons) if (unit == u.Id) yield return (M.Fbeac, at, doubleQuat.Identity, One, RedC, t.Lit && Blink(t.T) ? 1 : 0);
        }
        int rack = s.StageIndex(st => st.Name == "Pipe rack");
        for (int k = 0; k < F.Frames.Length; k++)
            if (s.Stage > rack || s.Stage == rack && s.Elements[rack][k].Done) yield return (M.Fheads, new double3(0, F.Frames[k], 0), doubleQuat.Identity, One, Lamp, t.Lit ? 0.95 : 0);
        if (s.Stage > rack) yield return (M.Ftrol, new double3(0, t.Cart, 0), doubleQuat.Identity, One, null, 0);
    }

    public static void Draw(Camera cam, IViewport vp, int frame)
    {
        foreach (Site s in Sites)
            if (s.Bp.Id == MarsWorks.FarmId && BodyOf(s) is { } b && BaseDraw.SiteToEgo(cam, s, b) is { } w)
            {
                State t = Of(s);
                Advance(s, t, new double3(w.M41, w.M42, w.M43).Length());
                DrawAt(s, t, w, vp, frame);
            }
    }

    private static readonly State Still = new();
    /// <summary>A farm not yet placed (the ghost): its loose parts too.</summary>
    internal static void DrawGhost(Site s, double4x4 w, IViewport vp, int frame) => DrawAt(s, Still, w, vp, frame);

    private static void DrawAt(Site s, State t, double4x4 w, IViewport vp, int frame)
    {
        foreach (var (model, at, rot, sc, col, k) in Pieces(s, t))
            if (col is { } c) BaseDraw.PutGlow(model, BaseDraw.Local(at, rot, sc) * w, c, k, vp, frame); else BaseDraw.PutModel(model, BaseDraw.Local(at, rot, sc) * w, vp, frame);
    }

    /// <summary>Once a picture, whichever camera asks first: as much time as the game's went by, never faster than three times the eye's (a warp).</summary>
    private static void Advance(Site s, State t, double far)
    {
        double sim = Universe.GetElapsedSeconds(), wall = Environment.TickCount64 / 1000.0;
        if (sim == t.SimAt && wall - t.WallAt < 0.5) return;
        double real = Math.Clamp(wall - t.WallAt, 0, 0.1), dt = double.IsNaN(t.SimAt) ? 0 : Math.Clamp(sim - t.SimAt, 0, real * 3);
        t.SimAt = sim; t.WallAt = wall; t.SeenAt = wall;
        MarsWorks.Plant p = MarsWorks.Of(s)!; bool ready = MarsWorks.Ready(s);
        Step(t, dt, ready ? p.Lines : 0, p.Load, ready && MiningWorld.SupplyOf(s) > 0.005);
        Smoke(s, t, far);
    }

    // ------------------------------------------------------------------ steam, frost and the flame
    private static readonly HashSet<int> Smoking = new();
    private static string Key(Site s) => "farm" + s.Id;
    private static void Smoke(Site s, State t, double far)
    {
        if (!PadFxLink.Ready || BodyOf(s) is not { } b) return;
        var l = new List<double>();
        if (far < 900)
            foreach (var j in Plumes(s, t)) PadFxLink.AddSteam(l, s.ToCcf(j.At), s.Up, j.Speed, j.R, j.Rate, j.Heat, j.Life, 0.1, Math.Max(0.5, j.At.Z), j.Density, j.Lift, j.Spread);
        if (l.Count == 0) { if (Smoking.Remove(s.Id)) PadFxLink.Steam(Key(s), b, null); return; }
        Smoking.Add(s.Id);
        PadFxLink.Steam(Key(s), b, l);
    }

    internal readonly record struct Plume(double3 At, double Speed, double R, double Rate, double Heat, double Life, double Density, double Lift, double Spread);

    /// <summary>Where it smokes now, and how much.</summary>
    internal static IEnumerable<Plume> Plumes(Site s, State t)
    {
        foreach (F.Unit u in F.Units)
        {
            if (!Up(s, u)) continue;
            int i = u.Line - 1;
            // vapour at the mouth of a well that is drilling: the ice boils in this air
            if (u.Model == M.Fwell && t.Speed[i] > 0.05) yield return new(On(u, F.DrillX, 0, 0.7), 1.6, 0.35, (t.Lifting[i] ? 2.2 : 1.1) * t.Speed[i], 0, 4, 0.34, 0.8, 0.22);
            // a little frost thrown up by the fans
            else if (u.Model == M.Fairr && t.Speed[i] > 0.05) yield return new(On(u, F.AirFans[(int)(t.T / 5) % 3], 0, F.AirFanZ + 1.0), 7, 1.2, 0.9 * t.Speed[i], 0, 3, 0.10, 0.3, 0.12);
            // the cold box breathes at its top, the reactors' tower lets a puff go now and then
            else if (u.Model == M.Fcold && t.Cold > 0.05) yield return new(On(u, -2.2, 1.9, 11.9), 5, 0.40, 2.4 * t.Cold, 0, 6, 0.55, 0.9, 0.12);
            else if (u.Model == M.Freact && t.Cold > 0.05 && t.T % 26 < 5) yield return new(On(u, 0, 0, 12.4), 14, 0.45, 3.6 * t.Cold, 0, 5, 0.70, 1.2, 0.09);
            else if (u.Model == M.Fflare && t.Flare > 0.05)
            {
                double f = 0.85 + 0.15 * Math.Sin(t.T * 11) * Math.Sin(t.T * 6.3);
                yield return new(On(u, 0, 0, F.FlareTop + 0.1), 11 * t.Flare, 0.26, 9 * t.Flare * f, 1, 0.55, 0.95, 3.0, 0.16);
                yield return new(On(u, 0, 0, F.FlareTop + 3.4), 6, 0.55, 1.3 * t.Flare, 0.12, 5, 0.22, 2.0, 0.18);
            }
        }
    }

    // ------------------------------------------------------------------ the light it throws
    public static void Lights(Camera camera, IViewport viewport)
    {
        foreach (Site s in Sites)
        {
            if (s.Bp.Id != MarsWorks.FarmId || !States.TryGetValue(s.Id, out State? t) || BodyOf(s) is not { } b || BaseDraw.SiteToEgo(camera, s, b) is not { } w) continue;
            if (new double3(w.M41, w.M42, w.M43).Length() > 600) continue;
            void L(double3 at, float range, double power, float3 col) { if (power > 0.02) Program.LightSystem.CreateLightInstance(Light.CreatePointLight(double3.Transform(at, w), range, col, (float)power, ELightFlags.None), viewport); }
            foreach (F.Unit u in F.Units)
            {
                if (!Up(s, u)) continue;
                if (u.Model == M.Felec) L(On(u, 0, -0.2, 2.0) + new double3(0, 0, 0.4), 9, 9 * t.Heat[u.Line - 1] * t.Heat[u.Line - 1], Hot);
                else if (u.Model == M.Fflare) L(On(u, 0, 0, F.FlareTop + 1.6), 60, 420 * t.Flare * (0.88 + 0.12 * Math.Sin(t.T * 13) * Math.Sin(t.T * 7.1)), FlameC);
            }
        }
    }

    /// <summary>The rack's own lamps, for the ground too (BaseLights).</summary>
    internal static readonly double3[] Poles = { new(0, F.Frames[1], 4.4), new(0, F.Frames[3], 4.4), new(0, F.Frames[5], 4.4), new(0, F.Frames[7], 4.4) };
}
