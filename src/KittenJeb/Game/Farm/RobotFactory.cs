using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Util;
using static KittenJeb.Game.Base.BaseWorld;
using F = KittenJeb.Game.Base.FactoryLayout;

namespace KittenJeb.Game.Base;

/// <summary>
/// The robot factory (user 12-25: "como si fuera el Age of Empires, que le pones quiero 4 y te saca 4 ... con una pequeña cadena de producción"): robots are
/// ordered by number; each hangs from the overhead rail and goes down a line of four stations - FRAME (pressed and welded), JOINTS (motors wound and fitted),
/// POWER (battery and electronics), TEST (scanned, then it wakes up) - one robot a station, the next behind it. Its two Optimus bring the parts from the
/// stockpiles to the rack, feed each station and run the test; the station's machine and arm do the rest. The robot walks off the line to its own dock.
/// </summary>
internal sealed class RobotFactory : Works
{
    public const int Rack = 0;
    public const double StationMin = 45, MoveS = 14;
    public static readonly (Item item, int n)[][] Parts =
    {
        new[] { (Item.IngotFe, 2), (Item.IngotAl, 1) },
        new[] { (Item.IngotAl, 1), (Item.Cable, 1) },
        new[] { (Item.Battery, 1), (Item.KitSystems, 1), (Item.IngotSi, 1) },
        Array.Empty<(Item, int)>(),
    };

    public sealed class Unit
    {
        public int St;
        public bool Loaded;
        public double T;                     // hours worked at its station
        public double Move;                  // s of its way from the station before (MoveS: arrived)
        public double Done => Math.Clamp(T / StationHours, 0, 1);
    }

    public static double StationHours => StationMin / 60 * Research.M(Stat.PrintTime);

    private static double3 R(double dx, double deck) => new(F.Rack.X + dx, F.Rack.Y, F.FZ + deck + 0.02);
    public static readonly Station[] Stations =
    {
        new("the factory's parts rack", StationKind.In, new[] { Item.IngotFe, Item.IngotAl, Item.Cable, Item.Battery, Item.KitSystems, Item.IngotSi, Item.IngotCu },
            new[] { R(-0.75, 0.16), R(-0.25, 0.16), R(0.25, 0.16), R(0.75, 0.16), R(-0.75, 0.66), R(-0.25, 0.66), R(0.25, 0.66), R(0.75, 0.66) }, F.RackSpot, F.Rack),
    };

    public int Ordered;                      // robots still to come out (with those on the line)
    public int Made;
    public readonly List<Unit> Line = new();
    public string Need = "";
    public double[] Arm = new double[3];     // how far each station's arm is at work (0..1, FactoryFx)
    private bool _unseen;

    public RobotFactory() : base(Stations) { }

    public override bool Running => Line.Any(u => u.Loaded && u.T < StationHours);
    public override bool Staffed(Site s) => s.Complete;
    public override string RoleName(int role) => role == 0 ? "ASSEMBLER 1 (parts)" : "ASSEMBLER 2 (line)";
    public override string RoleShort(int role) => role == 0 ? "assembler 1: parts" : "assembler 2: line";
    public override double2 Post(int role) => role == 0 ? new double2(-4.6, -1.7) : F.DeskOSpot;
    public override (string name, double2 spot, double2 face)[] Panels => PanelList;
    private static readonly (string, double2, double2)[] PanelList =
    {
        ("the line's console", F.DeskOSpot, F.DeskO),
        ("the coil winder's gauges", F.LoadSpot(1), F.Winder),
        ("the battery cabinet", F.LoadSpot(2), F.Power),
        ("the scan gate", F.LoadSpot(3), F.Gate),
    };

    private string? _body;
    /// <summary>What a station takes, in the metals of its world (MarsRecipes).</summary>
    public (Item item, int n)[] Takes(int st) => MarsRecipes.Robot(Parts[st], _body ??= Sites.FirstOrDefault(s => s.Id == SiteId)?.Body ?? "");

    public int Robots => Optimus.LunarOf(SiteId).Count();
    /// <summary>How many robots it can have: one a dock, and eight more for each charging station (user 12-25: "por cada una 8 huecos más").</summary>
    public int Slots => F.Docks + Factories.ExtraFor(SiteId);
    public int CanOrder => Math.Max(0, Slots - Robots - Ordered);

    public void Order(int n)
    {
        int was = Ordered;
        Ordered = Math.Clamp(Ordered + n, Line.Count, Math.Max(Line.Count, Slots - Robots));
        if (Ordered != was) Log.Info($"Robot factory {SiteId}: {Ordered} robot(s) ordered");
    }

    /// <summary>The parts the line wants on the rack: the stations with a robot waiting, the front ones first, then the next station of those being worked on.</summary>
    private IEnumerable<(Item it, int n)> Wanted()
    {
        for (int st = 3; st >= 0; st--)
        {
            bool here = Line.Any(u => u.St == st && !u.Loaded), next = st > 0 && !Line.Any(u => u.St == st && !u.Loaded) && Line.Any(u => u.St == st - 1 && u.Loaded),
                 first = st == 0 && !here && Line.Count < Ordered;
            if (here || next || first) foreach (var x in Takes(st)) yield return x;
        }
    }

    private IEnumerable<(Item it, int n)> Short()
    {
        foreach (var g in Wanted().GroupBy(x => x.it))
        {
            int m = g.Sum(x => x.n) - Count(Rack, g.Key) - Incoming[Rack].Count(x => x == g.Key);
            if (m > 0) yield return (g.Key, m);
        }
    }

    /// <summary>What it lacks to finish the order, past what lies on its rack (MiningWorld.AutoOrder prints it).</summary>
    public IEnumerable<(Item it, int n)> Missing()
    {
        if (Ordered <= 0 || !Sites.Any(s => s.Id == SiteId && s.Complete && !s.Demolish)) yield break;
        var all = new Dictionary<Item, int>();
        for (int st = 0; st < 3; st++)
        {
            int n = Ordered - Line.Count(u => u.St > st || u.St == st && u.Loaded);
            foreach (var (it, k) in Takes(st)) all[it] = all.GetValueOrDefault(it) + k * n;
        }
        foreach (var (it, k) in all) { int m = k - Count(Rack, it); if (m > 0) yield return (it, m); }
    }

    public override Item WantAt(int k)
    {
        if (DebugFree || k != Rack || Room(Rack) <= 0) return Item.None;
        Item first = Item.None;
        foreach (var (it, _) in Short()) { if (first == Item.None) first = it; if (CountItem(it) > 0) return it; }
        return first;
    }

    private bool Hand(string key, string name, double2 spot, double2 face, Work kind, double secs)
    {
        if (_unseen) { Acts.RemoveAll(a => a.Key == key); return Present > 0; }
        Ask(key, name, spot, face, kind, secs);
        return Finished(key);
    }

    private bool HasParts(int st) => DebugFree || Takes(st).All(x => Count(Rack, x.item) + (_unseen ? CountItem(x.item) : 0) >= x.n);

    private void UseParts(int st)
    {
        if (DebugFree) return;
        foreach (var (it, n) in Takes(st))
        {
            int here = Math.Min(n, Count(Rack, it));
            for (int i = 0; i < here; i++) TakeAt(Rack, Held[Rack].IndexOf(it));
            if (n > here) Take(it, n - here);
        }
    }

    public void Step(Site s, double clock)
    {
        if (!s.Complete) { Status = $"being built: stage {s.Stage + 1} of {s.Bp.Stages.Count}"; return; }
        _unseen = clock > 120;
        Need = "";
        double left = clock;
        for (int guard = 0; guard < 400 && (left > 0 || guard == 0); guard++)
        {
            double h = Math.Min(left, _unseen ? Math.Max(300, clock / 400) : 120);
            Tick(s, h);
            left -= h;
        }
        Status = Supply < 0.3 ? "NO POWER"
            : Present == 0 ? "NO CREW: two Optimus run it"
            : Line.Count == 0 && Robots >= Slots ? "NO ROOM FOR MORE: a robot charging station adds eight"
            : Ordered == 0 ? "ready: ORDER robots"
            : Need.Length > 0 ? Need
            : $"BUILDING: {Line.Count} on the line, {Ordered} to come out";
    }

    private void Tick(Site s, double dt)
    {
        for (int st = 3; st >= 0; st--)
        {
            if (Line.FirstOrDefault(x => x.St == st) is not Unit u) continue;
            if (u.Move < MoveS) { u.Move += dt * Math.Max(0.2, Supply); continue; }
            if (!u.Loaded)
            {
                if (!HasParts(st))
                {
                    if (Need.Length == 0 && Short().Where(x => CountItem(x.it) == 0).Select(x => HudKit.Short(BaseCatalog.Of(x.it).Name)).ToList() is { Count: > 0 } none) Need = "WAITING FOR " + string.Join(", ", none).ToUpperInvariant();
                    continue;
                }
                string name = st switch { 0 => "feeding the frame press", 1 => "fitting the coils and the joints", 2 => "fitting the battery and the electronics", _ => "starting the test of the new robot" };
                double2 spot = st == 3 ? F.DeskOSpot : F.LoadSpot(st), face = st == 3 ? F.DeskO : F.LoadFace(st);
                if (!Hand($"st{st}", name, spot, face, st == 3 ? Work.Test : Work.Place, st == 3 ? 8 : 14)) continue;
                UseParts(st);
                u.Loaded = true;
                u.T = 0;
                continue;
            }
            u.T = Math.Min(StationHours, u.T + dt / 3600 * Supply * (Present > 0 ? 1 : 0.4) * MiningWorld.Speed);
            if (u.T < StationHours) continue;
            if (st < 3)
            {
                if (Line.Any(x => x.St == st + 1)) continue;
                u.St++; u.Loaded = false; u.T = 0; u.Move = 0;
                continue;
            }
            if (Optimus.AddLunar(s, F.Exit, new double3(1, 0, 0)) is not Optimus.Bot b) { Need = "ITS DOCKS ARE FULL"; continue; }
            Line.Remove(u);
            Ordered = Math.Max(0, Ordered - 1);
            Made++;
            BaseUi.Say($"{s.Name}: lunar robot {b.Name} is ready");
            Log.Info($"Robot factory {SiteId}: robot {b.Name} finished ({Made} made, {Ordered} to come)");
        }
        if (Line.Count < Ordered && !Line.Any(x => x.St == 0) && Robots + Line.Count < Slots) Line.Add(new Unit());
    }

    public double Demand(Site s)
    {
        if (!s.Complete) return DemandW = 0;
        int charging = Optimus.LunarOf(SiteId).Count(b => b.Task == "CHARGING (PORT)" && b.ChargeSite == 0);
        return DemandW = 400 + 6000 * Line.Count(u => u.Loaded && u.T < StationHours) + Optimus.DockW * charging;
    }

    /// <summary>Hours until the whole order is out, from what is on the line.</summary>
    public double HoursLeft()
    {
        if (Ordered == 0) return 0;
        double front = Line.Count > 0 ? (4 - Line.Max(u => u.St)) * StationHours - Line.OrderByDescending(u => u.St).First().T : 4 * StationHours;
        return front + (Ordered - 1) * StationHours;
    }

    // ------------------------------------------------------------------ saved
    public sealed class Saved
    {
        public int Site { get; set; }
        public int Ordered { get; set; }
        public int Made { get; set; }
        public List<double[]> Line { get; set; } = new();
        public Works.SavedWorks? W { get; set; }
    }

    public Saved Save() => new() { Site = SiteId, Ordered = Ordered, Made = Made, W = SaveWorks(), Line = Line.Select(u => new[] { u.St, u.Loaded ? 1 : 0, u.T, u.Move }).ToList() };

    public static RobotFactory Load(Saved r)
    {
        var f = new RobotFactory { SiteId = r.Site, Ordered = Math.Clamp(r.Ordered, 0, Optimus.MaxLunar), Made = r.Made };
        foreach (double[] u in r.Line ?? new()) if (u.Length >= 4) f.Line.Add(new Unit { St = Math.Clamp((int)u[0], 0, 3), Loaded = u[1] > 0.5, T = u[2], Move = u[3] });
        f.LoadWorks(r.W, KsaBridge.Now);
        return f;
    }
}

/// <summary>The robot factories of the colony.</summary>
internal static class Factories
{
    public static readonly Dictionary<int, RobotFactory> All = new();
    public static RobotFactory? Of(Site s) => s.Bp.Id == "robot_factory" ? (All.TryGetValue(s.Id, out RobotFactory? f) ? f : All[s.Id] = new RobotFactory { SiteId = s.Id }) : null;

    public const int PerCharger = 8;
    public const double ChargerReach = 5000;         // as far as a robot walks to charge (Optimus.GoCharge)

    /// <summary>Robots a factory can have over its own docks: eight for each charging station of its base, less those the base's other factories use.</summary>
    public static int ExtraFor(int siteId)
    {
        if (Sites.FirstOrDefault(s => s.Id == siteId) is not Site me) return 0;
        bool Near(Site s) => s.Body == me.Body && (s.Origin - me.Origin).Length() < ChargerReach;
        int room = PerCharger * Sites.Count(s => RobotChargers.Ready(s) && Near(s));
        if (room == 0) return 0;
        foreach (Site s in Sites)
            if (s != me && Of(s) is RobotFactory o && Near(s)) room -= Math.Max(0, o.Robots + o.Ordered - F.Docks);
        return Math.Max(0, room);
    }

    public static void Update(double dt, double clock)
    {
        foreach (Site s in Sites)
            if (Of(s) is RobotFactory f)
                try { f.Step(s, clock); } catch (Exception ex) { Log.Debug($"robot factory {s.Name}: {ex.Message}"); }
    }
}
