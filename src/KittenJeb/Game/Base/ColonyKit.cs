using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Base.BaseWorld;

namespace KittenJeb.Game.Base;

/// <summary>The supply container's parts (tools/hls/blender/kit_props.py): X right, Y forward (the open side on -Y), Z up, origin on the ground at
/// the footprint's middle.</summary>
internal static class KitLayout
{
    public const double CX = 3.03, CW = 2.44, CY = 0.60, DeckY0 = -1.95, DeckZ = 0.11;
    /// <summary>The deck's four marked places, where the Optimus take the parts out of the container.</summary>
    public static readonly double3[] SlotAt = { new(-2.1, -1.27, DeckZ), new(-0.7, -1.27, DeckZ), new(0.7, -1.27, DeckZ), new(2.1, -1.27, DeckZ) };
}

/// <summary>
/// The colony starter cargo (user 11-20: "empezar con lo inicial ... al llegar solo 1 Starship Cargo lunar ... 2 cajas, Optimus, y materiales
/// suficientes para construir ... una vez construidas las stockpiles los optimus tienen que dejar todos los materiales en sus respectivas
/// stockpiles ... 2 rover prospector y 2 mineros pequeños ... 2-4 paneles solares, 1-2 baterías T1, la refinería T1 y lo que haga falta").
/// What one cargo ship brings, once: the Optimus crate (14 robots, their tools) and a supply container with every part of the first T1 base -
/// four solar arrays, two battery banks, the refinery, the 3D printer, a charging pad for the machines, plus spares (the processing lab is printed on the Moon: its three systems kits are here) and a
/// first stock of ingots for the printer; two prospector rovers and two drum excavators beside them. Nothing else ever comes from the Earth but
/// more Optimus and, later, the reactor module.
/// - The container is a site (cargo_kit), finished, its contents a count (Site.Kit). Its deck has four places: while a stockpile of the right kind
///   has room, a part's worth comes out onto a free place (what the colony's unfinished sites ask for first), and the Optimus carry it to the
///   stockpiles as they carry a plant's products (BaseJobs.Storers). With no stockpile staked out, everything stays inside.
/// - Empty, it stays as a shed: REMOVE takes it away.
/// </summary>
internal static class ColonyKit
{
    public const string BpId = "cargo_kit";

    /// <summary>The buildings whose every part the container holds.</summary>
    public static readonly string[] Builds = { "solar", "solar", "solar", "solar", "battery", "battery", "plant", "printer", "charger" };

    /// <summary>Not the processing lab (user 11-20: "no podríamos construirlo con los materiales sacados de la impresora 3d y mineros?"): its frame,
    /// plates, footing, tiles and interior are printed on the Moon; only its three rigs' systems kits come from the Earth, in the extras.
    /// On top of them: spare parts (cable for the grid, footings, structure, two more solar arrays' wings), the slowest parts to print for
    /// the next buildings (systems and airlock kits for a first habitat; printed on the Moon too since 12-23), and the printer's first ingots - so it prints while the refinery warms up.</summary>
    public static readonly (Item item, int n)[] Extras =
    {
        (Item.Cable, 20), (Item.Footing, 8), (Item.Beam, 12), (Item.Plate, 8), (Item.KitSolar, 16),
        (Item.KitSystems, 7), (Item.KitAirlock, 1), (Item.KitInterior, 2),
        (Item.MiniReactor, 1),
        (Item.IngotAl, 24), (Item.IngotFe, 12), (Item.IngotSi, 12), (Item.IngotTi, 4), (Item.FeedCrate, 6),
    };

    public static Blueprint Bp()
    {
        var b = new Blueprint
        {
            Id = BpId, Name = "Supply container (colony starter cargo)", HasPad = false,
            Info = "The first cargo ship's supply container: every part of the first base, spares and the printer's first ingots. The Optimus carry it all to the stockpiles once they are staked out.",
            PadCentre = new double2(0, -0.2), PadHalf = new double2(3.4, 2.1),
        };
        var st = new StageDef { Name = "Unloaded", Info = "set down from the cargo ship" };
        st.Elements.Add(new ElementDef { Name = "container", Model = BaseGeo.KitContainer, At = double3.Zero, Seconds = 1, Spot = new double3(0, -2.8, 0) });
        b.Stages.Add(st);
        return b;
    }

    public static bool Is(Site s) => s.Bp.Id == BpId;

    public static void MakeSlots(Site s)
    {
        s.Slots.Clear();
        foreach (double3 a in KitLayout.SlotAt) s.Slots.Add(new Slot { At = a });
    }

    /// <summary>What every container still holds of this item (not the deck: those are counted as stacked by nobody - see CountItem).</summary>
    public static int Left(Item item)
    {
        int n = 0;
        foreach (Site s in Sites)
            if (s.Kit != null && Is(s))
            {
                n += s.Kit.GetValueOrDefault(item);
                foreach (Slot sl in s.Slots) if (sl.Item == item) n += Math.Max(0, sl.Count);
            }
        return n;
    }

    public static Dictionary<Item, int> Manifest()
    {
        var need = new Dictionary<Item, int>();
        foreach (string id in Builds)
            if (BaseCatalog.Blueprints.TryGetValue(id, out Blueprint? b))
                foreach (StageDef st in b.Stages) foreach (ElementDef e in st.Elements) if (e.Needs != Item.None) need[e.Needs] = need.GetValueOrDefault(e.Needs) + 1;
        foreach (var (it, n) in Extras) need[it] = need.GetValueOrDefault(it) + n;
        return need;
    }

    /// <summary>The cargo set down: the container beside the Optimus crate, the four machines on its other side. Once per colony.</summary>
    public static string Land() => Land(out _);

    public static string Land(out bool ok)
    {
        ok = false;
        if (Sites.Any(Is)) return "the colony's starter cargo is already here";
        Vehicle? crate = Vehicles().FirstOrDefault(v => !v.IsDisposed && OptimusCrate.Is(v));
        if (crate == null || crate.Parent is not Celestial body) return "no Optimus crate on the ground: the starter cargo is set down beside it";
        double3 c = Optimus.CcfOf(crate);
        double3 up = double3.Normalize(c);
        double3 e = double3.Normalize(double3.Cross(new double3(0, 0, 1), up));
        double3 n = double3.Cross(up, e);
        // the container 11 m to the crate's west, its open side toward the crate's south (where the stockpiles will likely go)
        return Place(body, c - e * 11 - n * 1.5, -n, crate.Id, false, out ok);
    }

    /// <summary>The colony cargo ship's second load (user 12-22: "2 tipos de caja, una con materiales ... y la Optimus"): the container let go
    /// off the cargo lift, set down at <paramref name="atCcf"/>, its open side toward <paramref name="openToward"/>.</summary>
    public static string LandAt(Celestial body, double3 atCcf, double3 openToward, string near, out bool ok)
    {
        // a second cargo ship brings its own supplies (12-24: "20 HLS 20 Cargo en una base"); only the button's free one is once per colony
        return Place(body, atCcf, -openToward, near, true, out ok);
    }

    private static string Place(Celestial body, double3 atCcf, double3 fwd, string near, bool crate, out bool ok)
    {
        Site s = NewSite(BaseCatalog.Blueprints[BpId], body, atCcf, fwd);
        CompleteNow(s);
        MakeSlots(s);
        // what its ship was loaded with (user 12-25); the button's and a ship from before: the first base's
        var (parts, machines, modules) = Econ.Cargo.Open(crate ? near : "");
        s.Kit = parts;
        // the machines (MiningMachines.Deliver: east of the Optimus crate, or of this one if there is none)
        foreach (string kind in machines) MiningMachines.Deliver(kind, (body, atCcf));
        Econ.Money.S.Modules += modules;
        double kg = s.Kit.Sum(kv => kv.Value * BaseCatalog.Of(kv.Key).MassKg);
        ok = true;
        Log.Info($"ColonyKit: starter cargo set down beside {near}: {s.Name}, {s.Kit.Values.Sum()} parts, {kg / 1000:0.0} t: " +
                 string.Join(", ", s.Kit.OrderByDescending(kv => kv.Value * BaseCatalog.Of(kv.Key).MassKg).Select(kv => $"{kv.Value} {BaseCatalog.Of(kv.Key).Name}")));
        _logged.Clear();
        string with = string.Join(", ", machines.GroupBy(m => m).Select(g => $"{g.Count()} x {(Econ.Cargo.Of(g.Key)?.Name ?? g.Key).ToLowerInvariant()}")) + (modules > 0 ? (machines.Count > 0 ? ", " : "") + "a T4 reactor module (POWER, Reactor module sets it on its cradle)" : "");
        return $"cargo set down: {s.Name} ({s.Kit.Values.Sum()} parts, {kg / 1000:0.0} t){(with.Length > 0 ? ", " + with : "")} - stake out the stockpiles";
    }

    private static double _nextWall;
    private static readonly HashSet<int> _logged = new();

    /// <summary>Every frame: free places on the deck get the next part's worth, while a stockpile of its kind has room for it.</summary>
    public static void Update()
    {
        double wall = Environment.TickCount64 / 1000.0;
        if (wall < _nextWall) return;
        _nextWall = wall + 0.5;
        foreach (Site s in Sites)
        {
            if (!Is(s) || s.Kit == null) continue;
            if (s.Slots.Count == 0) MakeSlots(s);
            if (s.Kit.Values.All(v => v <= 0))
            {
                if (s.Slots.All(x => x.Count <= 0) && _logged.Add(s.Id)) Log.Info($"ColonyKit: {s.Name} is empty - everything is in the stockpiles");
                continue;
            }
            // what the unfinished sites ask for first, then the rest by the container's order
            var wanted = new Dictionary<Item, int>();
            foreach (Site o in Sites)
            {
                if (!o.Building || o.Kind == "zone" || o.Current == null) continue;
                for (int i = 0; i < o.Current.Elements.Count; i++)
                {
                    ElementDef el = o.Current.Elements[i];
                    if (el.Needs != Item.None && !o.Elements[o.Stage][i].Done) wanted[el.Needs] = wanted.GetValueOrDefault(el.Needs) + 1;
                }
            }
            foreach (Slot sl in s.Slots)
            {
                if (sl.Count > 0 || sl.Incoming > 0 || sl.Reserved > 0) continue;
                sl.Item = Item.None;
                double3 at = s.ToCcf(sl.At);
                Item pick = Item.None;
                foreach (Item it in s.Kit.Where(kv => kv.Value > 0).Select(kv => kv.Key)
                             .OrderByDescending(it => wanted.GetValueOrDefault(it) > 0 ? 1 : 0)
                             .ThenBy(it => s.Slots.Count(x => x.Item == it)))
                {
                    if (FindRoom(it, at) == null) continue;
                    pick = it;
                    break;
                }
                if (pick == Item.None) continue;
                int k = Math.Min(s.Kit[pick], BaseCatalog.Of(pick).PerSlot);
                s.Kit[pick] -= k;
                sl.Item = pick;
                sl.Count = k;
            }
        }
    }
}
