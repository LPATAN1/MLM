using System;
using System.Collections.Generic;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.GroundCrew;

/// <summary>The tests as they are seen: TestPlume's sources given to KittenPlasma each frame. The fire itself follows the real engines (PlumeGround hands a ship over the trench to Feed).</summary>
internal static class TestFx
{
    private const string Cold = "KJ:massey:cold", WaterKey = "KJ:massey:water";
    private static bool _cold, _water;
    private static double _onAt = double.NaN, _offAt = double.NaN;

    public static void Clear() { _cold = _water = false; _onAt = _offAt = double.NaN; }

    private static double3 Pos(double x, double y, double z) => GroundSite.Point(MasseyAt.E0 + x, MasseyAt.N0 + y, MasseySite.Z + z);
    private static double3 Dir(double x, double y, double z)
    {
        GroundSite.Axes(MasseyAt.E0, MasseyAt.N0, 0, out double3 up, out double3 east, out double3 north);
        return double3.Normalize(east * x + north * y + up * z);
    }
    private static void Put(List<double> to, List<TestPlume.Src> l, double share = 1)
    {
        foreach (var s in l) PadFxLink.AddSteam(to, Pos(s.X, s.Y, s.Z), Dir(s.Dx, s.Dy, s.Dz), s.Speed, s.R, s.Rate * share, s.Heat, s.Life, s.Scatter, s.Height, s.Density, s.Lift, s.Spread);
    }

    /// <summary>Main thread, once a frame: the cold and the water. Nothing while Massey's is not in view.</summary>
    public static void Tick(double dt)
    {
        if (!GroundSite.Ready(out Celestial earth)) return;
        var l = new List<TestPlume.Src>();
        bool water = false;
        if (MasseySite.Seen && PadFxLink.Ready)
            foreach (TestJob j in TestOps.All)
            {
                if (j.Pad >= 0) continue;
                water |= TestOps.Watered(j);
                if (!j.Live || GroundOps.Yard?.With(j.Vehicle) is not { } s) continue;
                double x = s.E - MasseyAt.E0, y = s.N - MasseyAt.N0, full = TestOps.LevelOf(j) / (j.Fire ? TestLogic.FireLevel(j) : 1), tall = j.Booster ? 67 : 49;
                string on = j.Stage switch { TestStage.Load => "load", TestStage.Hold or TestStage.Count => "hold", TestStage.Drain => "drain", _ => "" };
                if (on.Length > 0) TestPlume.Cold(l, x, y, s.Seat, tall, full, on, j.T, j.Fire ? 0.6 : 2.2);
                if (j.Stage == TestStage.Load) TestPlume.Farm(l, x, y);
                if (j.Leaks && j.Stage == TestStage.Drain) TestPlume.Leak(l, x, y, s.Seat + tall * 0.31, -2.3, Math.Clamp(full * 3, 0, 1) * Math.Min(1, 0.2 + j.T));
            }
        if (l.Count > 0) { var d = new List<double>(); Put(d, l); PadFxLink.Steam(Cold, earth, d); _cold = true; }
        else if (_cold) { PadFxLink.Steam(Cold, earth, null); _cold = false; }
        Deluge(earth, water);
    }

    private static void Deluge(Celestial earth, bool on)
    {
        double now = KsaBridge.Now;
        if (on && (double.IsNaN(_onAt) || !double.IsNaN(_offAt))) { _onAt = now; _offAt = double.NaN; }
        if (!on && !double.IsNaN(_onAt) && double.IsNaN(_offAt)) _offAt = now;
        if (double.IsNaN(_onAt) || !double.IsNaN(_offAt) && now - _offAt > 5 || now < _onAt - 1)
        {
            if (_water) { PadFxLink.Jets(WaterKey, earth, null); _water = false; }
            _onAt = _offAt = double.NaN;
            return;
        }
        var l = new List<TestPlume.Jet>();
        TestPlume.Water(l);
        var d = new List<double>();
        double share = Math.Clamp((now - _onAt) / 1.5, 0, 1);
        foreach (var j in l)
        {
            double3 p = Pos(j.X, j.Y, j.Z), v = Dir(j.Dx, j.Dy, j.Dz), a = Dir(j.Ax, j.Ay, j.Az);
            d.AddRange(new[] { p.X, p.Y, p.Z, v.X, v.Y, v.Z, j.Speed, share, j.Drop, j.Half, now - _onAt, double.IsNaN(_offAt) ? -1 : now - _offAt, a.X, a.Y, a.Z, j.Kind });
        }
        PadFxLink.Jets(WaterKey, earth, d);
        _water = true;
    }

    // ------------------------------------------------------------------ the fire (PlumeGround)
    /// <summary>This one stands over Massey's trench, held for its static fire.</summary>
    public static bool Over(Vehicle v) => TestOps.For(v.Id) is { Fire: true, Pad: < 0 };

    /// <summary>One engine 0.42 .. six 1.</summary>
    public static double Size(double thrust) => Math.Clamp(Math.Sqrt(thrust / 14e6), 0.42, 1);

    /// <summary>The burning river out of the mouth: KittenPlasma's ground fire, 10 numbers a jet.</summary>
    public static double[] River(double size)
    {
        double3 p = Pos(TestPlume.MidX, TestPlume.MouthY + 6, -TestPlume.Deep + 2.6), d = Dir(0, TestPlume.RampY, TestPlume.RampZ * 0.8);
        return new[] { p.X, p.Y, p.Z, d.X, d.Y, d.Z, 13.0, 34 + 34 * size, 0.0, 5 };
    }
    /// <summary>Where its light falls from.</summary>
    public static double3[] Glow() => new[] { Pos(TestPlume.MidX, TestPlume.MouthY - 10, 5), Pos(TestPlume.StandX, TestPlume.StandY, 3), Pos(TestPlume.MidX, TestPlume.EndY - 12, 10) };
    public static double3 Hit => Pos(TestPlume.StandX, TestPlume.StandY, 0);

    public static void Feed(string key, Celestial planet, double k, double size, double age, double wet, double share)
    {
        var l = new List<TestPlume.Src>();
        var lamps = new List<TestPlume.Lamp>();
        if (MasseySite.Seen) TestPlume.Fire(l, lamps, k, size, age, wet);
        var d = new List<double>();
        Put(d, l, share);
        PadFxLink.Steam(key, planet, d.Count > 0 ? d : null);
        var f = new List<double>();
        foreach (var a in lamps) { double3 p = Pos(a.X, a.Y, a.Z); f.Add(p.X); f.Add(p.Y); f.Add(p.Z); f.Add(a.Strength); }
        PadFxLink.Lights(key, planet, f.Count > 0 ? f : null);
    }
}
