using System;
using System.Collections.Generic;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// The pad's water and steam drawn by KittenPlasma (its PadFx: simulated steam, ballistic water; 12-23), found by reflection like its ground
/// fire. Without that mod, or with its "pad volumes" off, the game's own particle emitters run as before.
/// </summary>
internal static class PadFxLink
{
    private static Func<bool>? _ready;
    private static Action<string, Celestial, double[]>? _steam, _jets, _lights;
    private static bool _looked;
    private static readonly double[] None = Array.Empty<double>();

    public static bool Ready
    {
        get
        {
            if (!_looked) Look();
            try { return _ready != null && _ready(); } catch { return false; }
        }
    }

    private static void Look()
    {
        _looked = true;
        try
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (asm.GetName().Name != "KittenPlasma" || asm.GetType("KittenPlasma.PadFx") is not { } t) continue;
                T Make<T>(string name) where T : Delegate => (T)Delegate.CreateDelegate(typeof(T), t.GetMethod(name)!);
                _steam = Make<Action<string, Celestial, double[]>>("SetSteam");
                _jets = Make<Action<string, Celestial, double[]>>("SetJets");
                _lights = Make<Action<string, Celestial, double[]>>("SetLights");
                _ready = Make<Func<bool>>("Ready");
                Log.Info("pad effects: KittenPlasma's steam and water found");
                return;
            }
            Log.Info("pad effects: KittenPlasma's steam and water not there - the game's particles");
        }
        catch (Exception ex) { _ready = null; Log.Warn($"pad effects: KittenPlasma's steam and water not usable: {ex.Message}"); }
    }

    public static void Steam(string key, Celestial planet, List<double>? data) => _steam?.Invoke(key, planet, data?.ToArray() ?? None);
    public static void Jets(string key, Celestial planet, List<double>? data) => _jets?.Invoke(key, planet, data?.ToArray() ?? None);
    public static void Lights(string key, Celestial planet, List<double>? data) => _lights?.Invoke(key, planet, data?.ToArray() ?? None);

    /// <summary>One steam source (KittenPlasma PadFx.SetSteam's 16 numbers).</summary>
    public static void AddSteam(List<double> to, double3 pos, double3 dir, double speed, double radius, double rate, double heat, double life, double scatter,
        double height, double density, double lift, double spread)
    {
        if (rate <= 0.001) return;
        to.Add(pos.X); to.Add(pos.Y); to.Add(pos.Z); to.Add(dir.X); to.Add(dir.Y); to.Add(dir.Z);
        to.Add(speed); to.Add(radius); to.Add(rate); to.Add(heat); to.Add(life); to.Add(scatter); to.Add(height); to.Add(density); to.Add(lift); to.Add(spread);
    }

    /// <summary>A part's own frame to the planet's (CCF).</summary>
    public readonly struct Frame
    {
        private readonly double4x4 _m;
        private readonly double3 _com, _pos, _zero;
        private readonly doubleQuat _b2c, _c2f;
        public Frame(Vehicle v, Celestial planet, double4x4 partToVehicle)
        {
            _m = partToVehicle; _com = v.CenterOfMassAsmb; _pos = v.Orbit.StateVectors.PositionCci;
            _b2c = v.GetBody2Cci(); _c2f = planet.GetCcf2Cci().Inverse();
            _zero = new double3(0, 0, 0).Transform(_m);
        }
        public double3 Pos(double3 p) => (_pos + (p.Transform(_m) - _com).Transform(_b2c)).Transform(_c2f);
        public double3 Dir(double3 d) => double3.Normalize((d.Transform(_m) - _zero).Transform(_b2c).Transform(_c2f));
    }
}
