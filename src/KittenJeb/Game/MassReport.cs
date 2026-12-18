using System;
using System.Collections.Generic;
using System.Linq;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Dry-mass audit (2026-10-08: the Starlink ship weighs 146 t empty in flight, its parts' XML only ~115 t): once per
/// controlled vehicle (and again when its part count changes), logs KSA's own inert mass of every part - the sum of its
/// InertMass modules, i.e. the authored solid masses plus the walls of its tanks, with the part's scale - grouped by
/// stage, and the vehicle's total, propellant and static mass, so the log shows where the dry mass really is.
/// </summary>
public static class MassReport
{
    private static readonly Dictionary<string, int> Done = new();

    public static void Update()
    {
        Vehicle? v = Program.ControlledVehicle;
        if (v?.Parts == null) return;
        int count = v.Parts.Count;
        if (Done.TryGetValue(v.Id, out int c) && c == count) return;
        Done[v.Id] = count;
        Report(v);
    }

    public static void Report(Vehicle v)
    {
        PartTree tree = v.Parts;
        var byPart = new Dictionary<Part, double>();
        foreach (InertMass im in tree.Modules.Get<InertMass>())
        {
            Part full = im.Parent.FullPart;
            byPart[full] = byPart.GetValueOrDefault(full) + im.MassPropertiesAsmb.Props.Mass;
        }
        double sum = byPart.Values.Sum();
        Log.Info($"MASS '{v.Id}': total {v.TotalMass / 1000:0.0} t = static {tree.StaticMassPropsAsmb.Props.Mass / 1000:0.0} t + propellant {v.PropellantMass / 1000:0.0} t; inert modules sum {sum / 1000:0.0} t over {byPart.Count} parts");
        foreach (var g in byPart.GroupBy(kv => Stage(kv.Key)).OrderBy(g => g.Key))
        {
            Log.Info($"MASS '{v.Id}': stage {g.Key}: {g.Sum(kv => kv.Value) / 1000:0.0} t");
            foreach (var kv in g.GroupBy(kv => kv.Key.Template.Id).OrderByDescending(x => x.Sum(y => y.Value)))
            {
                Part p = kv.First().Key;
                var sc = p.ScaleTotal;
                int tanks = 0;
                try { tanks = p.Modules.Get<Tank>().Length; } catch { }
                Log.Info($"MASS '{v.Id}':   {kv.Key} x{kv.Count()} {kv.Sum(y => y.Value) / 1000:0.00} t (each {kv.First().Value / 1000:0.00} t, scale {sc.X:0.###}, {tanks} tank(s))");
            }
        }
    }

    private static int Stage(Part p)
    {
        try { return p.Stage; } catch { return -1; }
    }
}
