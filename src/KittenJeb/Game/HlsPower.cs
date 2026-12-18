using System;
using System.Collections.Generic;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// The HLS's electric state for the POWER page (user 11-03): KSA's own numbers for battery, panels and consumers, grouped by array.
/// KSA has no panel temperature: Temp is an estimate from the sunlight taken in and radiated from both faces, marked EST on screen.
/// </summary>
internal static class HlsPower
{
    public sealed class Array
    {
        public double AngleDeg, ProducedW, RatedW, Efficiency, TempK = 250;
        public int Segments;
        public bool Occluded, Active;
    }

    public static readonly List<Array> Arrays = new();
    public static double ChargeJ, CapacityJ, ProducedW, RatedW, LoadW, NetW, SunAu = 1;
    public static readonly List<double> NetTrend = new();

    private const double Absorb = 0.90, Emit = 0.85, Cell = 0.30, Sigma = 5.670e-8, SolarAt1Au = 1361, Au = 1.496e11;
    private const double TempTau = 240;   // s of game time for a thin blanket to settle; only smooths the estimate
    private static double _at, _trendAt;
    private static Vehicle? _of;

    public static void Read(Vehicle v)
    {
        double now = KsaBridge.Now;
        if (_of == v && now - _at < 0.25 && Arrays.Count > 0) return;
        double dt = _of == v ? Math.Max(now - _at, 0) : 0;
        if (_of != v) { Arrays.Clear(); NetTrend.Clear(); }
        _of = v;
        _at = now;
        ChargeJ = CapacityJ = ProducedW = RatedW = LoadW = 0;
        foreach (Array a in Arrays) { a.ProducedW = a.RatedW = 0; a.Efficiency = 0; a.Segments = 0; a.Occluded = true; a.Active = false; }
        PartTree tree = v.Parts;
        try
        {
            if (tree.States.TryGetTypeList(out ModuleStateful<Battery, BatteryState, EmptyStruct, EmptyStruct>.StateList bats))
                foreach (Battery b in tree.Modules.Get<Battery>())
                {
                    CapacityJ += b.MaximumCapacity.Value();
                    ChargeJ += bats.GetModuleAndAllMutableStatesForInitialization(b).State.Charge.Value();
                }
            if (tree.States.TryGetTypeList(out ModuleStateful<PowerConsumer, PowerConsumerState, EmptyStruct, EmptyStruct>.StateList cons))
                foreach (PowerConsumer c in tree.Modules.Get<PowerConsumer>())
                    if (c.LightSwitch ? c.LightIsActive : cons.GetModuleAndAllMutableStatesForInitialization(c).State.Active)
                        LoadW += c.Consumed.Value();
            if (tree.States.TryGetTypeList(out ModuleStateful<SolarPanel, SolarPanelState, EmptyStruct, EmptyStruct>.StateList sols))
                foreach (SolarPanel p in tree.Modules.Get<SolarPanel>())
                {
                    SolarPanelState st = sols.GetModuleAndAllMutableStatesForInitialization(p).State;
                    double angle = Math.Atan2(p.Parent.PositionVehicleAsmb.Z, p.Parent.PositionVehicleAsmb.Y) * 180 / Math.PI;
                    Array a = ArrayAt(angle);
                    a.Segments++;
                    a.RatedW += p.Produced.Value();
                    a.ProducedW += st.Produced.Value();
                    a.Efficiency += st.SunEfficiency;
                    a.Occluded &= st.IsOccluded;
                    a.Active |= st.Active;
                    if (st.DistanceToSun > 1) SunAu = st.DistanceToSun / Au;
                    ProducedW += st.Produced.Value();
                    RatedW += p.Produced.Value();
                }
        }
        catch (Exception ex)
        {
            Log.Debug($"HLS power: {ex.Message}");
        }
        NetW = ProducedW - LoadW;
        double solar = SolarAt1Au / (SunAu * SunAu);
        double blend = dt > 0 ? 1 - Math.Exp(-dt / TempTau) : 1;
        foreach (Array a in Arrays)
        {
            if (a.Segments > 0) a.Efficiency /= a.Segments;
            double taken = a.Occluded ? 0 : solar * Math.Clamp(a.Efficiency, 0, 1) * Absorb * (1 - Cell);
            double eq = Math.Pow(Math.Max(taken, 1) / (2 * Emit * Sigma), 0.25);
            a.TempK += (eq - a.TempK) * blend;
        }
        if (now - _trendAt >= 5)
        {
            _trendAt = now;
            NetTrend.Add(NetW);
            if (NetTrend.Count > 120) NetTrend.RemoveAt(0);
        }
    }

    /// <summary>Takes energy out of the ship's batteries; returns what they had to give.</summary>
    public static double Draw(Vehicle v, double joules) => joules <= 0 ? 0 : -BatteryEdit.Add(v, -joules);   // (KSA 6067: BatteryEdit)

    private static double _groundAt;

    /// <summary>On the launch mount the pad feeds it: full batteries at liftoff (user 11-04).</summary>
    public static void GroundPower(Vehicle v)
    {
        double wall = Environment.TickCount64 / 1000.0;
        if (wall - _groundAt < 2) return;
        _groundAt = wall;
        if (PadLaunch.Detect(v)) FillBattery(v);
    }

    public static void FillBattery(Vehicle v, double fraction = 1.0) => BatteryEdit.Set(v, fraction);   // (KSA 6067: BatteryEdit)

    /// <summary>The array a segment belongs to: the five stand 72 degrees apart.</summary>
    private static Array ArrayAt(double angle)
    {
        foreach (Array a in Arrays)
        {
            double d = Math.Abs(((angle - a.AngleDeg + 540) % 360) - 180);
            if (d < 25) return a;
        }
        var n = new Array { AngleDeg = angle };
        Arrays.Add(n);
        Arrays.Sort((x, y) => x.AngleDeg.CompareTo(y.AngleDeg));
        return n;
    }
}
