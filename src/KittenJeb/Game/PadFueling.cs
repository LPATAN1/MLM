using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// the launch tower set launch mount fueling (the old part format ModuleGenerator "Start Fueling": LqdMethane 1000/s, Oxidizer 1000/s,
/// MonoPropellant 10/s, i.e. about 0.42 + 5.0 + 0.04 t/s with CryoTanks' densities): while it runs, every storable
/// substance in the tanks of the vehicle standing on the mount is filled, each in proportion to its room so they finish
/// together, at that total mass rate. Written in Tank.UpdateTransfers (physics step) like the propellant vent.
/// </summary>
internal static class PadFueling
{
    public const double RateKgS = 5460;

    private sealed class Job
    {
        public bool On;
        public double FilledKg;
        public string Status = "";
    }

    private static readonly ConditionalWeakTable<Vehicle, Job> Jobs = new();
    private static volatile Vehicle[] _active = Array.Empty<Vehicle>();
    private static bool _failed;

    public static void Apply(Harmony harmony)
    {
        try
        {
            var tr = AccessTools.Method(typeof(Tank), "UpdateTransfers");
            if (tr == null) { Log.Warn("fueling: Tank.UpdateTransfers not found"); return; }
            harmony.Patch(tr, postfix: new HarmonyMethod(typeof(PadFueling), nameof(Postfix)));
        }
        catch (Exception ex)
        {
            Log.Error("fueling: hook failed", ex);
        }
    }

    /// <summary>The vehicle has a launch mount that can fuel it (the old tower set OLM-B2).</summary>
    public static bool HasMount(Vehicle v)
    {
        try
        {
            foreach (Part p in v.Parts.Parts)
                if (p.Template.Id.StartsWith("KJGSE_PAD", StringComparison.Ordinal)) return true;
        }
        catch
        {
        }
        return false;
    }

    public static bool IsOn(Vehicle v) => Jobs.TryGetValue(v, out var j) && j.On;

    public static string Status(Vehicle v) => Jobs.TryGetValue(v, out var j) ? j.Status : "";

    public static void Set(Vehicle v, bool on)
    {
        var j = Jobs.GetOrCreateValue(v);
        j.On = on;
        j.Status = on ? "fueling" : "";
        var list = new List<Vehicle>(_active);
        list.Remove(v);
        if (on) list.Add(v);
        _active = list.ToArray();
        Log.Info($"fueling '{v.Id}': {(on ? "started" : "stopped")}");
    }

    private static void Postfix(in ModuleUpdateContext context)
    {
        var active = _active;
        if (active.Length == 0 || _failed) return;
        try
        {
            foreach (Vehicle v in active)
            {
                if (!ReferenceEquals(v.Parts?.Modules, context.Modules)) continue;
                if (!Jobs.TryGetValue(v, out var j) || !j.On) return;
                if (!ModuleStateful<Mole, MoleState, MoleGlobalState, EmptyStruct>.TryGetOrCreateFrom(context.Updaters,
                        out ModuleStateful<Mole, MoleState, MoleGlobalState, EmptyStruct>.StateUpdater moles)) return;
                Span<MoleState> states = moles.GetNewStates();
                // room left per substance (kg)
                double room = 0;
                foreach (Tank t in v.Parts.Modules.Get<Tank>())
                    foreach (Mole m in t.Moles)
                    {
                        if (!(m.IsLiquid || m.IsSolid) || m.StatesIdx < 0 || m.StatesIdx >= states.Length) continue;
                        double cap = m.GetStoredMass(m.ContainerVolume);
                        room += System.Math.Max(cap - states[m.StatesIdx].Mass, 0);
                    }
                if (!(room > 1))
                {
                    j.On = false;
                    j.Status = "tanks full";
                    _active = Array.FindAll(_active, x => !ReferenceEquals(x, v));
                    return;
                }
                double dm = System.Math.Min(RateKgS * context.DeltaTime, room);
                double put = 0;
                foreach (Tank t in v.Parts.Modules.Get<Tank>())
                    foreach (Mole m in t.Moles)
                    {
                        if (!(m.IsLiquid || m.IsSolid) || m.StatesIdx < 0 || m.StatesIdx >= states.Length) continue;
                        ref MoleState st = ref states[m.StatesIdx];
                        double free = System.Math.Max(m.GetStoredMass(m.ContainerVolume) - st.Mass, 0);
                        if (free <= 0) continue;
                        put += m.ProduceStored(ref st, (float)(dm * free / room));
                    }
                moles.GlobalState.ValuesUpdated = true;
                j.FilledKg += put;
                j.Status = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"fueling: {j.FilledKg / 1000:0.0} t loaded, {(room - put) / 1000:0.0} t to go");
                return;
            }
        }
        catch (Exception ex)
        {
            _failed = true;
            Log.Error("fueling: tank writes failed", ex);
        }
    }
}
