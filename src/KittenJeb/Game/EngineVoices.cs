using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Only 9 of the 33 nozzles of a Super Heavy have a sound (each one is a source of its own): the centre three, two of the inner ring, four of the outer. When we choose the engines, the ones
/// that burn may be none of those: with a centre one broken the three for the catch are of the inner ring, and it landed in silence (user 12-27 18:04, B33 with Raptor 3 out: "hay 3 motores
/// encendidos pero no se escucha ningun sonido"). So some of the burning ones are lent the sound, up to three that sound, and keep it until they are out.
/// </summary>
internal static class EngineVoices
{
    internal const int Least = 3;
    /// <summary>One engine: it burns, it has a sound of its own, it was lent one.</summary>
    internal record struct Voice(bool Lit, bool Own, bool Lent);

    /// <summary>Lends the sound to as many burning ones as it takes.</summary>
    internal static void Lend(List<Voice> all)
    {
        int heard = 0, lit = 0;
        foreach (var e in all) if (e.Lit) { lit++; if (e.Own || e.Lent) heard++; }
        for (int i = 0; i < all.Count && heard < Math.Min(Least, lit); i++)
            if (all[i] is { Lit: true, Own: false, Lent: false } e) { all[i] = e with { Lent = true }; heard++; }
    }

    private static readonly ConditionalWeakTable<RocketNozzle, StrongBox<bool>> InCluster = new();
    private static readonly ConditionalWeakTable<Vehicle, object> Lending = new();
    private static readonly List<Voice> _all = new();

    private static bool Cluster(RocketNozzle n) => InCluster.GetValue(n, static x =>
    {
        try { foreach (EngineController e in x.Parent.FullPart.SubtreeModules.Get<EngineController>()) if (EngineModes.IsCluster(e)) return new StrongBox<bool>(true); }
        catch { }
        return new StrongBox<bool>(false);
    }).Value;

    /// <summary>Every frame, game thread, before KSA plays them.</summary>
    public static void Update(Vehicle v, bool burning)
    {
        bool had = Lending.TryGetValue(v, out _);
        if (!burning && !had) return;
        _all.Clear();
        SoundEvent? sound = null;
        var a = v.Parts.RocketNozzles.ModulesAndAllStates.GetEnumerator();
        while (a.MoveNext())
        {
            var c = a.Current;
            if (!Cluster(c.Module)) continue;
            sound ??= c.Module.SoundEvent;
            _all.Add(new Voice(c.State.DutyCycle > 0, c.Module.SoundEvent != null, c.Module.SoundEvent == null && c.FxState.SoundEvent != null));
        }
        if (sound == null) return;
        Lend(_all);
        int i = 0, lent = 0;
        var b = v.Parts.RocketNozzles.ModulesAndAllStates.GetEnumerator();
        while (b.MoveNext())
        {
            var c = b.Current;
            if (!Cluster(c.Module)) continue;
            Voice e = _all[i++];
            if (!e.Lent) continue;
            lent++;
            if (e.Lit) c.FxState.SoundEvent ??= sound;
            else if (c.FxState.SoundChannel == null) { c.FxState.SoundEvent = null; lent--; }          // KSA has stopped it: given back
        }
        if (lent > 0 && !had) { Lending.AddOrUpdate(v, new object()); Log.Info($"'{v.Id}': the engines that burn have no sound of their own, {lent} lent one"); }
        else if (lent == 0 && had) Lending.Remove(v);
    }
}
