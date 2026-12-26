using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Util;
using static KittenJeb.Game.Base.BaseWorld;
using L = KittenJeb.Game.Base.FarmLayout;

namespace KittenJeb.Game.Base;

/// <summary>What the farm grows: days from the seedling to the harvest, food crates of 60 meals a rack gives, and its models (half grown, grown).</summary>
internal sealed record CropDef(string Name, double Days, int Crates, int Mid, int Full, string Care, string Info);

internal sealed class Farm : Works
{
    public const int Soil = 0, Bottles = 1, Food = 2;
    public const int CrateMeals = 60, SoilCrates = 2, SoilHarvests = 6;
    public const double TankCap = 240, BottleKg = 40, WashKg = 30, WashBackKg = 24, RackKgDay = 1.3, WashMin = 30, MixMin = 20, CareDays = 2;

    public static readonly CropDef[] Crops =
    {
        new("Lettuce", 28, 1, BaseGeo.CropLettuceM, BaseGeo.CropLettuceL, "turning the lettuce heads to the light", "quick and fresh: a crate every four weeks"),
        new("Potatoes", 70, 4, BaseGeo.CropPotatoM, BaseGeo.CropPotatoL, "earthing up the potatoes", "the most food: four cases in ten weeks"),
        new("Wheat", 62, 3, BaseGeo.CropWheatM, BaseGeo.CropWheatL, "checking the ears of the wheat", "bread and pasta: three crates in nine weeks"),
        new("Tomatoes", 80, 4, BaseGeo.CropTomatoM, BaseGeo.CropTomatoL, "brushing the tomato flowers (no bees here)", "four crates in eleven weeks"),
    };

    /// <summary>Empty (no substrate), Laid, Seedlings (in somebody's hands on their way), Growing, Ripe.</summary>
    public enum BedState { Empty, Laid, Seedlings, Growing, Ripe }

    public sealed class Bed
    {
        public int Crop, Next;
        public BedState State;
        public double Grow;                  // 0..1
        public int Uses;                     // harvests its substrate has given
        public double CareD = CareDays;      // days until somebody looks at it (negative: late, it grows slower)
    }

    private static readonly double Z = L.FZ + 0.06;
    public static readonly Station[] Stations =
    {
        new("the farm's regolith shelf", StationKind.In, new[] { Item.FeedCrate }, new[] { L.P(-4.85, -2.35, 0.06), L.P(-4.45, -2.35, 0.06) }, L.IntakeSpot, L.A(-4.65, -2.35)),
        new("the farm's water cradle", StationKind.In, new[] { Item.WaterBottle }, new[] { L.P(-5.82, -2.40, 0.06), L.P(-5.36, -2.40, 0.06) }, L.BottleSpot, L.A(-5.60, -2.35)),
        new("the farm's food shelf", StationKind.Out, new[] { Item.FoodCrate },
            new[] { L.P(2.6, -2.35, 0.64), L.P(3.2, -2.35, 0.64), L.P(3.8, -2.35, 0.64), L.P(2.6, -2.35, 0.16), L.P(3.2, -2.35, 0.16), L.P(3.8, -2.35, 0.16) }, L.ShelfSpot, L.Shelf, Yaw: Math.PI),
    };

    public int Mode;                         // 0 two Optimus, 1 a kitten
    public readonly Bed[] Beds = Enumerable.Range(0, 4).Select(k => new Bed { Crop = k, Next = k }).ToArray();
    public double WaterKg;
    public int Batch;                        // 0 none, 1 loading the washer, 2 washing, 3 to the mixer, 4 mixing, 5 laying it in the trays
    public double BatchT;                    // hours the machine has run
    public int BatchBed;
    public int PackLeft;                     // crates cut and still to be packed
    public int Packed;                       // crates packed so far
    public double PipeKg;                    // water that came by pipe
    public double PipeAt = double.NegativeInfinity;
    public bool PipeOk => KsaBridge.Now - PipeAt < 120;
    public string Need = "";                 // what it lacks ("" nothing)
    public FarmHand Hand = new();
    public readonly List<(double t, string m)> Notes = new();
    private bool _unseen, _hands;

    public Farm() : base(Stations) { }

    public override int CrewSize => Mode == 0 ? 2 : 0;
    public override string RoleName(int role) => role == 0 ? "GARDENER 1 (materials)" : "GARDENER 2 (plants)";
    public override string RoleShort(int role) => role == 0 ? "gardener 1: materials" : "gardener 2: plants";
    public override bool Running => Mode == 0 && Beds.Any(b => b.State == BedState.Growing);
    public override bool Staffed(Site s) => s.Complete;
    public override double2 Post(int role) => role == 0 ? L.A(-3.4, -0.3) : L.DeskOSpot;
    public override (string name, double2 spot, double2 face)[] Panels => PanelList;
    private static readonly (string, double2, double2)[] PanelList =
    {
        ("the farm's console", L.DeskOSpot, L.DeskO),
        ("the nutrient mixer's gauges", L.MixSpot, L.Mixer),
        ("the germination cabinet", L.GermSpot, L.Germ),
        ("the lamps of rack 3", L.RackSpot(2), L.RackFace(2)),
    };

    public bool Crewed => Mode == 0 ? Present > 0 : Habitat;
    public static bool Habitat => Sites.Any(x => x.Bp.Habitat && x.Complete && !x.Demolish);
    public double Slow => Mode == 0 ? 1.8 : 1;
    public int Growing => Beds.Count(b => b.State == BedState.Growing);
    /// <summary>Meals a day with the four racks as they are planted.</summary>
    public double MealsDay => Beds.Sum(b => Crops[b.Next].Crates * CrateMeals / (Crops[b.Next].Days / Speed));
    public double Speed => (Mode == 0 ? 0.8 : 1) * Research.M(Stat.FarmGrowth);

    public override Item WantAt(int k)
    {
        if (DebugFree) return Item.None;
        if (k == Soil && Room(Soil) > 0 && Batch <= 1 && Beds.Any(b => b.State == BedState.Empty)
            && Count(Soil, Item.FeedCrate) + Incoming[Soil].Count < SoilCrates) return Item.FeedCrate;
        if (k == Bottles && Room(Bottles) > 0 && !PipeOk && WaterKg + BottleKg * (Held[Bottles].Count + Incoming[Bottles].Count) < TankCap * 0.6) return Item.WaterBottle;
        return Item.None;
    }

    private bool Do(string key, string name, double2 spot, double2 face, Work kind, double secs)
    {
        if (_unseen)
        {
            Acts.RemoveAll(a => a.Key == key);
            return _hands;
        }
        Ask(key, name, spot, face, kind, secs * Slow);
        return Finished(key);
    }

    /// <summary>n of a thing off a station; past what anybody can see (high warp) straight out of the stockpiles.</summary>
    private bool Use(int st, Item it, int n)
    {
        if (DebugFree) return true;
        int here = Math.Min(n, Count(st, it));
        if (here < n && (!_unseen || !Take(it, n - here))) return false;
        for (int i = 0; i < here; i++) TakeAt(st, Held[st].IndexOf(it));
        return true;
    }

    private bool Has(int st, Item it, int n) => DebugFree || Count(st, it) + (_unseen ? CountItem(it) : 0) >= n;

    /// <summary>dt: the real step (at most a minute); clock: the whole frame's game time (days, at the highest warps).</summary>
    public void Step(Site s, double dt, double clock)
    {
        if (!s.Complete) { Status = $"being built: stage {s.Stage + 1} of {s.Bp.Stages.Count}"; DemandW = 0; return; }
        _unseen = clock > 120;
        _hands = Crewed;
        Need = "";
        Water(s, clock);
        double days = clock / 86400;
        // the plants
        foreach (Bed b in Beds)
        {
            if (b.State != BedState.Growing) continue;
            b.CareD -= days;
            double light = Supply < 0.3 ? 0 : Math.Min(1, 0.3 + 0.7 * Supply), wet = WaterKg > 0.5 ? 1 : 0;
            b.Grow += days / Crops[b.Crop].Days * Speed * light * wet * (b.CareD < -1 ? 0.7 : 1);
            WaterKg = Math.Max(0, WaterKg - RackKgDay * days * light);
            if (b.Grow >= 1) { b.Grow = 1; b.State = BedState.Ripe; Note($"rack {Array.IndexOf(Beds, b) + 1}: the {Crops[b.Crop].Name.ToLowerInvariant()} are ripe"); }
        }
        for (int i = 0; i < (_unseen ? 8 : 1); i++)
        {
            Soils(s, i == 0 ? clock : 0);
            for (int k = 0; k < Beds.Length; k++) Plant(k);
            Packing(s);
        }
        if (Mode == 1) Hand.Step(this, dt);
        Status = Supply < 0.3 ? "NO POWER: the lamps are off, the plants wait"
            : Mode == 0 && Present == 0 ? "NO CREW: two Optimus run it, or a kitten (MODE)"
            : Mode == 1 && !Habitat ? "NO HABITAT: a kitten needs a finished habitat to live in"
            : Need.Length > 0 ? Need
            : PackLeft > 0 && Room(Food) <= 0 ? "ITS FOOD SHELF IS FULL: build a cold store"
            : Acts.FirstOrDefault(a => a.By != null || a.Hand.Length > 0) is Act now ? now.Name
            : Growing > 0 ? $"GROWING: {Growing} racks" : "getting ready";
    }

    private void Water(Site s, double clock)
    {
        double room = TankCap - WaterKg;
        if (room > 1 && BaseFluids.PortConnected(s, 0))
        {
            double got = BaseFluids.Draw(s, 0, Fluid.Water, Math.Min(room, Math.Max(0.02, clock) * 1.5));
            if (got > 0) { WaterKg += got; PipeKg += got; }
            if (got > 0.001) PipeAt = KsaBridge.Now;
        }
        else if (room <= 1 && BaseFluids.PortConnected(s, 0)) PipeAt = KsaBridge.Now;
        if (WaterKg < 1 && DebugFree) WaterKg = TankCap;
        if (WaterKg + BottleKg <= TankCap && (Held[Bottles].Count > 0 || ActOf("water") != null || _unseen && WaterKg < TankCap / 3 && !PipeOk && CountItem(Item.WaterBottle) > 0))
        {
            if (Do("water", "emptying the water bottle into the tank", L.BottleSpot, L.A(-5.60, -2.35), Work.Place, 7) && Use(Bottles, Item.WaterBottle, 1)) WaterKg += BottleKg;
        }
        if (WaterKg < 2) Need = "NO WATER: connect its pipe, or water bottles in the stockpiles";
    }

    /// <summary>The substrate: washed, mixed with minerals, laid in the trays of an empty rack.</summary>
    private void Soils(Site s, double clock)
    {
        switch (Batch)
        {
            case 0:
                BatchBed = Array.FindIndex(Beds, b => b.State == BedState.Empty);
                if (BatchBed < 0) return;
                Batch = 1;
                goto case 1;
            case 1:
                if (!Has(Soil, Item.FeedCrate, SoilCrates)) { if (Growing == 0 && Need.Length == 0) Need = "WAITING FOR REGOLITH (sinter feedstock crates)"; return; }
                if (WaterKg < WashKg) { if (Need.Length == 0) Need = "WAITING FOR WATER to wash the regolith"; return; }
                if (!Do("load", "tipping the regolith into the washer", L.WashSpot, L.Wash, Work.Place, 14)) return;
                if (!Use(Soil, Item.FeedCrate, SoilCrates)) return;
                WaterKg -= WashKg;
                Batch = 2; BatchT = 0;
                return;
            case 2:
                BatchT += clock / 3600 * (Supply < 0.3 ? 0 : 1);
                if (BatchT < WashMin / 60) return;
                WaterKg = Math.Min(TankCap, WaterKg + WashBackKg);
                Batch = 3;
                Note("the regolith is washed: no salts, no glass dust");
                return;
            case 3:
                if (!Do("tomix", "carrying the washed regolith to the mixer", L.MixSpot, L.Mixer, Work.Place, 12)) return;
                Batch = 4; BatchT = 0;
                return;
            case 4:
                BatchT += clock / 3600 * (Supply < 0.3 ? 0 : 1);
                if (BatchT < MixMin / 60) return;
                Batch = 5;
                Note("the minerals are mixed in: nitrogen, potassium, phosphorus, iron");
                return;
            case 5:
                if (Beds[BatchBed].State != BedState.Empty) { Batch = 0; return; }
                if (!Do($"lay{BatchBed}", $"laying the substrate in the trays of rack {BatchBed + 1}", L.RackSpot(BatchBed), L.RackFace(BatchBed), Work.Place, 18)) return;
                Beds[BatchBed].State = BedState.Laid;
                Beds[BatchBed].Uses = 0;
                Batch = 0;
                return;
        }
    }

    private void Plant(int k)
    {
        Bed b = Beds[k];
        CropDef c = Crops[b.State is BedState.Empty or BedState.Laid ? b.Next : b.Crop];
        string crop = c.Name.ToLowerInvariant();
        switch (b.State)
        {
            case BedState.Laid:
                b.Crop = b.Next;
                if (Beds.Any(o => o.State == BedState.Seedlings)) return;                 // one tray of seedlings at a time out of the cabinet
                if (!Do($"seed{k}", $"taking the {crop} seedlings out of the germination cabinet", L.GermSpot, L.Germ, Work.Place, 8)) return;
                b.State = BedState.Seedlings;
                return;
            case BedState.Seedlings:
                if (!Do($"sow{k}", $"planting the {crop} in rack {k + 1}", L.RackSpot(k), L.RackFace(k), Work.Place, 22)) return;
                b.State = BedState.Growing;
                b.Grow = 0;
                b.CareD = CareDays;
                Log.Info($"Farm {SiteId}: {crop} planted in rack {k + 1}");
                return;
            case BedState.Growing:
                if (b.CareD > 0) return;
                double dx = ((int)(b.Grow * 40) % 3 - 1) * 0.55;
                if (!Do($"care{k}", (int)(b.Grow * 40) % 2 == 0 ? $"measuring salt and acidity in rack {k + 1}" : c.Care, L.RackSpot(k, dx), L.RackFace(k, dx), Work.Test, 10)) return;
                b.CareD = CareDays;
                return;
            case BedState.Ripe:
                if (PackLeft > 0) return;                                                  // one harvest at a time over the packing table
                if (!Do($"cut{k}", $"harvesting the {crop} of rack {k + 1}", L.RackSpot(k), L.RackFace(k), Work.Place, 20)) return;
                PackLeft = c.Crates;
                b.Uses++;
                b.Grow = 0;
                b.State = b.Uses >= SoilHarvests ? BedState.Empty : BedState.Laid;
                Note($"rack {k + 1}: {c.Crates} crate(s) of {crop}");
                Log.Info($"Farm {SiteId}: rack {k + 1} harvested, {c.Crates} crate(s) of {crop}{(b.State == BedState.Empty ? ", its substrate is worn out" : "")}");
                return;
        }
    }

    private void Packing(Site s)
    {
        if (PackLeft <= 0) return;
        if (!_unseen && Room(Food) <= 0) return;
        if (!Do("pack", $"packing a sealed food case ({PackLeft} to go)", L.PackSpot, L.Pack, Work.Place, 10)) return;
        PackLeft--;
        Packed++;
        if (_unseen) { if (!Fridges.Deliver(s, CrateMeals) && !Lay(Food, Item.FoodCrate, KsaBridge.Now)) ToStore(Item.FoodCrate, 1); }
        else Lay(Food, Item.FoodCrate, KsaBridge.Now);
    }

    private void Note(string m) { Notes.Insert(0, (KsaBridge.Now, m)); if (Notes.Count > 8) Notes.RemoveAt(8); }

    /// <summary>Who runs it (the screens, the HUD).</summary>
    public void SetMode(int mode)
    {
        if (mode == Mode) return;
        foreach (string n in Crew.ToList())
            if (Optimus.AllBots().FirstOrDefault(b => b.Name == n) is Optimus.Bot b)
            {
                BaseJobs.Release(b, "the farm is run by a kitten now");
                b.Goal = null; b.Task = "IDLE"; b.FaceCcf = null;
            }
        Crew.Clear();
        Crews.Forget();
        foreach (Act a in Acts) { a.By = null; a.Hand = ""; a.T = 0; }
        Hand = new FarmHand();
        Mode = mode;
        Present = 0;
        Log.Info($"Farm {SiteId}: run by {(mode == 0 ? "two Optimus" : "a kitten")}");
    }

    public double Demand()
    {
        DemandW = 1500 + 3000 * Growing + (Batch == 2 ? 2500 : 0) + (Batch == 4 ? 800 : 0);
        return DemandW;
    }

    // ------------------------------------------------------------------ saved
    public sealed class Saved
    {
        public int Site { get; set; }
        public int Mode { get; set; }
        public double[] V { get; set; } = Array.Empty<double>();
        public List<double[]> Beds { get; set; } = new();
        public Works.SavedWorks? W { get; set; }
    }

    public Saved Save() => new()
    {
        Site = SiteId, Mode = Mode, V = new[] { WaterKg, Batch, BatchT, BatchBed, PackLeft, Packed, PipeKg },
        Beds = Beds.Select(b => new[] { b.Crop, b.Next, (double)b.State, b.Grow, b.Uses, b.CareD }).ToList(), W = SaveWorks(),
    };

    public static Farm Load(Saved r)
    {
        var f = new Farm { SiteId = r.Site, Mode = r.Mode };
        if (r.V is { Length: >= 7 } v)
        {
            f.WaterKg = v[0]; f.Batch = (int)v[1]; f.BatchT = v[2]; f.BatchBed = Math.Clamp((int)v[3], 0, 3); f.PackLeft = (int)v[4]; f.Packed = (int)v[5]; f.PipeKg = v[6];
        }
        for (int k = 0; k < f.Beds.Length && k < (r.Beds?.Count ?? 0); k++)
            if (r.Beds![k] is { Length: >= 6 } b)
                (f.Beds[k].Crop, f.Beds[k].Next, f.Beds[k].State, f.Beds[k].Grow, f.Beds[k].Uses, f.Beds[k].CareD) =
                    (Math.Clamp((int)b[0], 0, Crops.Length - 1), Math.Clamp((int)b[1], 0, Crops.Length - 1), (BedState)(int)b[2], b[3], (int)b[4], b[5]);
        f.LoadWorks(r.W, KsaBridge.Now);
        return f;
    }
}

/// <summary>The farm's kitten: walks the aisle and does the next step by hand, with its paws (FarmFx draws it). Game time, like the robots.</summary>
internal sealed class FarmHand
{
    public static readonly (string name, string character)[] Names = { ("Ceres", "HunterKitten"), ("Basil", "BanjoKitten"), ("Clover", "PolarisKitten"), ("Barley", "HunterKitten") };
    public double2 Pos = L.A(-6.0, -0.4);
    public double Yaw, Speed, T;
    public Act? Doing;
    public readonly List<double2> Path = new();
    public string Task = "";
    public double2 Face;
    public bool Working;
    public double IdleT;
    public int Stroll;
    public object? Renderable;
    public float FootFix;
    public bool Measured;

    private void Go(double2 to)
    {
        double aisle = L.M.Y;
        Path.Clear();
        if (Math.Abs(to.X - Pos.X) > 0.6) { Path.Add(new double2(Pos.X + Math.Sign(to.X - Pos.X) * 0.25, aisle)); Path.Add(new double2(to.X - Math.Sign(to.X - Pos.X) * 0.25, aisle)); }
        Path.Add(to);
    }

    public void Step(Farm f, double dt)
    {
        if (dt <= 0) return;
        if (!Farm.Habitat) { Speed = 0; Working = false; Task = "WAITS FOR A HABITAT"; return; }
        double left = dt;
        for (int guard = 0; guard < 20 && left > 1e-6; guard++)
        {
            if (Doing != null && (!f.Acts.Contains(Doing) || Doing.Done)) { Doing = null; Working = false; Path.Clear(); }
            if (Doing == null && f.Acts.FirstOrDefault(a => a.By == null && !a.Done && a.Hand.Length == 0) is Act next)
            {
                Doing = next; next.Hand = "kitten"; T = 0; Working = false; IdleT = 0;
                Task = next.Name; Face = next.Face;
                Go(next.Spot);
            }
            // on its way
            if (Path.Count > 0)
            {
                Working = false;
                double2 d = Path[0] - Pos;
                double len = Math.Sqrt(d.X * d.X + d.Y * d.Y), v = 0.85;
                if (len > 0.03) Turn(Math.Atan2(-d.X, d.Y), left);
                if (len <= v * left) { Pos = Path[0]; Path.RemoveAt(0); left -= len / v; }
                else { Pos += d * (v * left / len); left = 0; }
                Speed = Path.Count > 0 ? v : 0;
                continue;
            }
            Speed = 0;
            Turn(Math.Atan2(-(Face.X - Pos.X), Face.Y - Pos.Y), left);
            if (Doing is Act a)
            {
                Working = true;
                double need = Math.Max(0, a.Secs + 0.5 - T), use = Math.Min(need, left);
                T += use; left -= use;
                a.T = Math.Clamp((T - 0.5) / a.Secs, 0, 1);
                if (T >= a.Secs + 0.5 - 1e-9) { a.Done = true; Doing = null; Working = false; return; }       // the farm goes on from here next frame
                continue;
            }
            // nothing to do: along the racks, and back to its desk
            Working = false;
            IdleT += left;
            left = 0;
            if (IdleT < 25) { if (Task.Length == 0) Task = "at its desk"; return; }
            IdleT = 0;
            Stroll++;
            if (Stroll % 3 == 0) { Go(L.DeskKSpot); Face = L.DeskK; Task = "at its desk"; }
            else { int k = Stroll * 7 % 4; Go(L.RackSpot(k, 0.4)); Face = L.RackFace(k, 0.4); Task = $"looking at the plants of rack {k + 1}"; }
        }
    }

    private void Turn(double want, double dt) => Yaw += Math.Clamp(Math.IEEERemainder(want - Yaw, 2 * Math.PI), -4 * dt, 4 * dt);
}

/// <summary>The farms of the colony.</summary>
internal static class Farms
{
    public static readonly Dictionary<int, Farm> All = new();
    public static Farm? Of(Site s) => s.Bp.Id == "farm" ? (All.TryGetValue(s.Id, out Farm? f) ? f : All[s.Id] = new Farm { SiteId = s.Id }) : null;

    public static void Update(double dt, double clock)
    {
        Sci.SciInteract.HandCheck();
        foreach (Site s in Sites)
            if (Of(s) is Farm f)
                try { f.Step(s, dt, clock); } catch (Exception ex) { Log.Debug($"farm {s.Name}: {ex.Message}"); }
    }
}
