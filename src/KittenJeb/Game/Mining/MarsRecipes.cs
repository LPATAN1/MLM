using System;
using System.Collections.Generic;
using System.Linq;
using KittenJeb.Game.MarsBase;

namespace KittenJeb.Game.Base;

/// <summary>
/// What the same parts are made of on Mars (434, user 01-01-2027: "sustituir por cobre o parecidos... solo cambian los minerales de como se hace cada pieza, pero se ven exactamente igual"). Its ground has a
/// third of the Moon's aluminium, three times its iron, and copper: sulphides that come along with the iron. So each part takes as many ingots as on the Moon, with copper where the aluminium carried
/// current and iron where it only held. And what came only from the Earth can be copied there once one of its kind is at work: the plant, the big farm's machines, the refuelling robot.
/// </summary>
internal static class MarsRecipes
{
    public const double CuIngotKg = 20;
    /// <summary>kg of copper that come with a kg of FeO: ~1 % of the ground round AP-1, twice that in the rich spots (raised, as the Moon's scarce ores are; Curiosity measured up to 0.06 %). By the iron, so
    /// that it needs no map of its own, nor anything new in the trucks, the hoppers and the saves.</summary>
    public const double CuPerFeO = 0.06;
    public static bool Here(string body) => body == "Mars";
    public static bool Here(BaseWorld.Site s) => Here(s.Body);

    /// <summary>The same number of ingots as on the Moon, part by part.</summary>
    private static readonly Dictionary<Item, (Item item, int n)[]> Swap = new()
    {
        [Item.Cable] = new[] { (Item.IngotCu, 2) },
        [Item.Battery] = new[] { (Item.IngotFe, 3), (Item.IngotCu, 1) },
        [Item.KitSolar] = new[] { (Item.IngotSi, 2), (Item.IngotCu, 1), (Item.FeedCrate, 1) },
        [Item.SodiumLamp] = new[] { (Item.IngotCu, 1), (Item.IngotFe, 1), (Item.FeedCrate, 1) },
        [Item.KitInterior] = new[] { (Item.IngotFe, 2), (Item.IngotSi, 1) },
        [Item.PvModule] = new[] { (Item.IngotSi, 1), (Item.IngotCu, 1), (Item.FeedCrate, 1) },
        [Item.BatteryT2] = new[] { (Item.IngotFe, 4), (Item.IngotCu, 2), (Item.IngotSi, 1) },
        [Item.BatteryT3] = new[] { (Item.IngotFe, 16), (Item.IngotCu, 8), (Item.IngotSi, 4) },
        [Item.Hauler] = new[] { (Item.IngotFe, 4), (Item.IngotCu, 1) },
        [Item.PipeSection] = new[] { (Item.IngotFe, 2), (Item.FeedCrate, 1) },
        [Item.AnodeSet] = new[] { (Item.IngotFe, 6), (Item.IngotCu, 1) },
        [Item.PvCassette] = new[] { (Item.IngotSi, 4), (Item.IngotCu, 3), (Item.FeedCrate, 2) },
        [Item.KitSystems] = new[] { (Item.IngotSi, 4), (Item.IngotCu, 2), (Item.IngotFe, 1) },
        [Item.KitAirlock] = new[] { (Item.IngotFe, 5), (Item.IngotCu, 1), (Item.IngotSi, 1) },
    };
    /// <summary>What needs one of its kind there first: the building it is part of.</summary>
    public static readonly (Recipe r, string bp)[] Machines =
    {
        (new Recipe(Item.MarsModule, new[] { (Item.IngotFe, 14), (Item.IngotCu, 5), (Item.IngotTi, 2) }, 150, false, 9000), "mars_plant"),
        (new Recipe(Item.FarmModule, new[] { (Item.IngotFe, 16), (Item.IngotCu, 6), (Item.IngotSi, 3) }, 180, false, 9000), MarsWorks.FarmId),
        (new Recipe(Item.MarsSqd, new[] { (Item.IngotFe, 16), (Item.IngotCu, 6), (Item.IngotTi, 3) }, 240, false, 9000), "mars_sqd"),
    };

    public static readonly Recipe[] Parts = Printer.Recipes.Select(r => Swap.TryGetValue(r.Out, out var q) ? r with { In = q } : r).ToArray();

    private static Recipe[] _all = Parts;
    private static int _known = -1;
    private static long _at;

    private static bool Works(string bp)
    {
        foreach (BaseWorld.Site s in BaseWorld.Sites)
            if (s.Bp.Id == bp && Here(s) && !s.Demolish && (s.Complete || bp == MarsWorks.FarmId && MarsWorks.LinesUp(s) > 0)) return true;
        return false;
    }

    /// <summary>What a printer there makes (looked at again each second: what stands changes seldom).</summary>
    public static Recipe[] All()
    {
        long now = Environment.TickCount64;
        if (_known >= 0 && now - _at < 1000 && now >= _at) return _all;
        _at = now;
        int k = 0;
        for (int i = 0; i < Machines.Length; i++) if (Works(Machines[i].bp)) k |= 1 << i;
        if (k != _known) { _known = k; _all = Parts.Concat(Machines.Where((_, i) => (k >> i & 1) != 0).Select(m => m.r)).ToArray(); }
        return _all;
    }

    public static void Forget() => _known = -1;

    public static Recipe[] For(string body) => Here(body) ? All() : Printer.Recipes;
    public static Recipe? Of(Item i, string body)
    {
        foreach (Recipe r in For(body)) if (r.Out == i) return r;
        return null;
    }

    /// <summary>What a robot of the factory takes there.</summary>
    public static (Item item, int n)[] Robot((Item item, int n)[] parts, string body) => Here(body) ? RobotParts.GetValueOrDefault(parts, parts) : parts;
    private static readonly Dictionary<(Item item, int n)[], (Item item, int n)[]> RobotParts =
        RobotFactory.Parts.Where(p => p.Length > 0).ToDictionary(p => p, p => p.Select(x => x.item == Item.IngotAl ? (Item.IngotCu, x.n) : x).ToArray());
}
