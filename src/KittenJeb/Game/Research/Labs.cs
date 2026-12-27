using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Base.BaseWorld;

namespace KittenJeb.Game.Base;

/// <summary>Where the labs' rigs stand (site frame: X right, Y forward, Z up; tools/hls/blender/lab_props.py builds the models with the same
/// numbers). The process lab: an open-sided hall (18 x 8 m, roof 5.2 m) with a back row of heavy rigs and a front row of benches, the test
/// yard outside (spin pit, wear rig, robot test track), the sample rack. The science module: a 12 x 6 m pressurised module with a window band
/// on its -Y side, its airlock on +X, the telescope outside.</summary>
internal static class LabLayout
{
    // ---- the process lab
    public static readonly double2 PadC = new(0, -1.0), PadH = new(12.5, 11.0);
    public static readonly double2 Hall = new(0, 3.0);
    public const double HallHx = 9.0, HallHy = 4.0, HallH = 5.2;
    public static readonly double2 Rack = new(-10.6, 3.0), RackSpot = new(-9.2, 3.0), Junction = new(11.2, -10.6);
    public static readonly double2 TrackC = new(6.0, -6.4);
    public const double TrackR = 3.0;

    public sealed record RigPlace(Rig Rig, double2 At, double Yaw, double2 Spot, double2 Face, string Name);

    /// <summary>Each rig: where it stands, its yaw, where the operator stands to work it and what it faces.</summary>
    public static readonly RigPlace[] Rigs =
    {
        new(Rig.Furnace, new(-6.5, 5.2), 0, new(-6.5, 3.4), new(-6.5, 5.2), "the vacuum furnace"),
        new(Rig.Press, new(-2.5, 5.2), 0, new(-2.5, 3.4), new(-2.5, 5.2), "the hot press"),
        new(Rig.Tensile, new(1.5, 5.2), 0, new(1.5, 3.4), new(1.5, 5.2), "the tensile tester"),
        new(Rig.Thermal, new(6.0, 5.2), 0, new(6.0, 3.3), new(6.0, 5.2), "the thermal-vacuum chamber"),
        new(Rig.Microscope, new(-6.0, 0.8), Math.PI, new(-6.0, 2.3), new(-6.0, 0.8), "the microscope bench"),
        new(Rig.Cycler, new(-2.0, 0.8), Math.PI, new(-2.0, 2.3), new(-2.0, 0.8), "the cycler rack"),
        new(Rig.Laser, new(2.0, 0.8), Math.PI, new(2.0, 2.3), new(2.0, 0.8), "the laser bench"),
        new(Rig.Console, new(6.0, 0.8), Math.PI, new(6.0, 2.3), new(6.0, 0.8), "the lab console"),
        new(Rig.Spin, new(-7.0, -6.2), 0, new(-4.7, -6.2), new(-7.0, -6.2), "the spin pit"),
        new(Rig.Wear, new(-1.0, -6.6), 0, new(-1.0, -4.6), new(-1.0, -6.6), "the wear rig"),
        new(Rig.Track, TrackC, 0, new(TrackC.X, TrackC.Y - TrackR), TrackC, "the test track"),
    };

    public static RigPlace Place(Rig r) => Rigs.FirstOrDefault(x => x.Rig == r) ?? Rigs[7];

    // ---- the science module
    public static readonly double2 SciPadC = new(0, 0.5), SciPadH = new(10.5, 9.5);
    public static readonly double2 Module = new(0, 2.0);
    public const double ModHx = 6.0, ModHy = 3.0, ModH = 3.6, FloorZ = 0.35;
    public static readonly double2 InnerDoor = new(5.6, 2.0), OuterDoor = new(7.6, 2.0), Outside = new(9.0, 2.0);
    public static readonly double2 Telescope = new(-7.2, -5.6), SciJunction = new(9.4, -8.4);
    /// <summary>The helmet station on the front wall by the hatch (lab_props.py sci_helmet_rack, turned to face into the module), two shelves one over the other: a helmet
    /// is 0.72 m wide (user 12-26: the new suits). Kitten k's shelf (its top, at the wall) and where it stands to put its helmet on or take it off.</summary>
    public static readonly double2 HelmetRack = new(5.35, -0.68);
    public static double3 HelmetShelf(int k) => new(HelmetRack.X, HelmetRack.Y, FloorZ + (k % 2 == 0 ? 0.98 : 1.70));
    public static double2 HelmetSpot(int k) => new(HelmetRack.X + (k % 2 == 0 ? 0.0 : -0.55), HelmetRack.Y + 1.08);

    /// <summary>The science module's stations: where the kitten stands and what it faces (local; inside ones on the raised floor).</summary>
    public static (double2 at, double2 face, bool inside, string name) Station(Rig r, int k) => r switch
    {
        Rig.Glovebox => (new(-3.6, 3.7), new(-3.6, 4.6), true, "the glovebox"),
        Rig.Scope => (new(-0.6, 3.7), new(-0.6, 4.6), true, "the microscope desk"),
        Rig.Greenhouse => (new(2.4 + (k % 2) * 1.2, 3.6), new(2.4 + (k % 2) * 1.2, 4.6), true, "the greenhouse racks"),
        Rig.Board => (new(-4.4, 1.2 + (k % 2) * 1.0), new(-5.6, 1.7), true, "the screen wall"),
        Rig.Telescope => (new(-5.9, -5.6), new(-7.2, -5.6), false, "the telescope"),
        _ => (new(0, 1.8), new(0, 4.6), true, "the module"),
    };
}

// ====================================================================================================== the process lab
/// <summary>
/// The process research lab (user 11-18: "que se les vea hacer el experimento que tengan que hacer, a poder ser algo diferente cada vez"): two
/// Optimus run its experiments. Operator 1 (technician) brings the research's materials from the stockpiles to the sample rack and helps;
/// operator 2 (experimenter) runs the cycles: each cycle one of the research's rigs (in turn), a different sample and run time each time -
/// the sample taken from the rack, loaded into the rig, the rig started (it runs: the furnace glows, the press comes down, the rotor spins...),
/// the specimen taken out, looked at under the microscope or logged at the console; the field: walked out to sample the ground; the track:
/// laps carrying a load. The research advances while a rig runs.
/// </summary>
internal sealed class ProcessLab : Works
{
    public const int SampleRack = 0;
    private static readonly Item[] RackItems = { Item.IngotFe, Item.IngotAl, Item.IngotTi, Item.IngotSi, Item.IngotAlSi, Item.FeedCrate, Item.AnorthiteCrate, Item.IronCrate,
                                                 Item.AnodeSet, Item.BatteryT2, Item.Refractory, Item.PadTiles };

    public static readonly Station[] Stations =
    {
        new("the sample rack", StationKind.In, RackItems,
            new[] { new double3(LabLayout.Rack.X, LabLayout.Rack.Y - 0.9, 0.35), new double3(LabLayout.Rack.X, LabLayout.Rack.Y, 0.35), new double3(LabLayout.Rack.X, LabLayout.Rack.Y + 0.9, 0.35),
                    new double3(LabLayout.Rack.X, LabLayout.Rack.Y - 0.9, 1.15), new double3(LabLayout.Rack.X, LabLayout.Rack.Y, 1.15), new double3(LabLayout.Rack.X, LabLayout.Rack.Y + 0.9, 1.15) },
            LabLayout.RackSpot, LabLayout.Rack),
    };

    public string Project = "";
    /// <summary>11-20: the repeatable line's level it started (a level done: it picks again from the queue).</summary>
    public int ProjLevel = -1;
    public bool Manual;                  // the player chose its research (else: the queue)
    public int Cycle, Phase;             // 0 next cycle, 1 sample, 2 load, 3 start, 4 run, 5 unload, 6 results
    public Rig Rig = Rig.Console;
    public double RunH, RunT;
    public int Variant;
    public double2 FieldAt;
    public int TrackPt;
    public double Share = 1;             // several labs on one research: each counts a little less
    public double RigOn;                 // the rig's run 0..1 (its animation)
    public string Sample = "";
    private readonly Random _rng = new();

    public ProcessLab() : base(Stations) { }

    public override int CrewSize => 2;
    public override string RoleName(int role) => role == 0 ? "TECHNICIAN (samples)" : "EXPERIMENTER";
    public override string RoleShort(int role) => role == 0 ? "technician: samples" : "experimenter";
    public override bool Running => Phase == 4;
    public override bool Staffed(Site s) => s.Complete;
    public override double2 Post(int role) => role == 0 ? new double2(-8.6, 1.4) : new double2(6.0, 2.6);

    public override (string name, double2 spot, double2 face)[] Panels => PanelList;
    private static readonly (string, double2, double2)[] PanelList =
    {
        ("the lab console", LabLayout.Place(Rig.Console).Spot, LabLayout.Place(Rig.Console).Face),
        ("the cycler rack", LabLayout.Place(Rig.Cycler).Spot, LabLayout.Place(Rig.Cycler).Face),
        ("the thermal-vacuum chamber", LabLayout.Place(Rig.Thermal).Spot, LabLayout.Place(Rig.Thermal).Face),
    };

    public ResearchNode? Node => ResearchTree.All.TryGetValue(Project, out ResearchNode? n) ? n : null;

    /// <summary>The rack wants the research's next material while it still has some to use up (two kept in hand).</summary>
    public override Item WantAt(int k)
    {
        if (k != SampleRack || Node is not ResearchNode n || DebugFree) return Item.None;
        // the materials still to use, in order; the next two not already on the rack or on their way
        var left = new List<Item>();
        int used = Research.Of(n.Id).Used;
        foreach (var (it, c) in n.Cost) for (int i = 0; i < c; i++) { if (used > 0) used--; else left.Add(it); }
        var have = Held[k].Concat(Incoming[k]).ToList();
        foreach (Item it in left.Take(2))
        {
            if (have.Remove(it)) continue;
            return Room(k) > 0 ? it : Item.None;
        }
        return Item.None;
    }

    private bool NeedsMaterial(ResearchNode n)
    {
        if (DebugFree) return false;
        int total = Research.CostItems(n), used = Research.Of(n.Id).Used;
        return used < total && Research.Fraction(n) >= (double)used / total - 1e-9;
    }

    private void UseMaterial(ResearchNode n)
    {
        Item it = Research.NextCost(n);
        int i = Held[SampleRack].IndexOf(it);
        if (i < 0) i = Held[SampleRack].Count > 0 ? 0 : -1;
        if (i >= 0) TakeAt(SampleRack, i);
        Research.Of(n.Id).Used++;
    }

    private static string SampleName(Rig r, int v) => r switch
    {
        Rig.Furnace => new[] { "a regolith melt sample", "an anode coupon", "a slag sample", "a metal button", "a glass charge" }[v % 5],
        Rig.Press => new[] { "a sinter brick", "a test joint", "a powder compact", "an anode blank" }[v % 4],
        Rig.Tensile => new[] { "a printed coupon", "a welded joint", "a cast bar", "an axle specimen" }[v % 4],
        Rig.Thermal => new[] { "a PV coupon", "a radiator coupon", "a battery pack", "a test vessel" }[v % 4],
        Rig.Cycler => new[] { "a cell string", "a battery module", "a test pack" }[v % 3],
        Rig.Laser => new[] { "a silicon wafer", "a PV coupon", "an encoder disc", "a grain sample" }[v % 4],
        Rig.Spin => new[] { "a turbine rotor", "a wheel segment", "a motor", "a compressor wheel" }[v % 4],
        Rig.Wear => new[] { "a bucket tooth", "a screw flight", "a gearbox", "a drum blade" }[v % 4],
        Rig.Microscope => new[] { "a polished section", "a thin section", "a fracture face" }[v % 3],
        Rig.Field => new[] { "a scoop of regolith", "a core sample", "a test-pit sample" }[v % 3],
        Rig.Track => new[] { "a 40 kg load", "a crate", "a dummy pallet" }[v % 3],
        _ => "a data set",
    };

    /// <summary>The lab's work for dt seconds (dt the frame's game time; frames longer than 2 min: the acts done unseen, the research by the clock).</summary>
    public void Step(Site s, double dt, double clock)
    {
        RigOn = Math.Max(0, RigOn - dt / 20);
        if (!s.Complete) { Status = $"being built: stage {s.Stage + 1} of {s.Bp.Stages.Count}"; return; }
        ResearchNode? n = Node;
        if (n != null && ProjLevel < 0) ProjLevel = Research.Level(n.Id);
        if (n == null || Research.Done(n.Id) || !Research.Available(n) || n.Repeat && Research.Level(n.Id) != ProjLevel)
        {
            if (n != null && Research.Done(n.Id)) Log.Info($"Research: {s.Name} finished {n.Name}");
            Project = ""; Manual = false; Phase = 0; Acts.Clear();
            Project = Research.Pick(LabKind.Process);
            n = Node;
            if (n == null) { Status = "IDLE: nothing to research (RESEARCH panel: queue something)"; return; }
            ProjLevel = Research.Level(n.Id);
            Log.Info($"Research: {s.Name} starts {n.Name}");
        }
        if (Supply < 0.3) { Status = "NO POWER: the rigs are off"; return; }
        if (Present == 0) { Status = "NO CREW: two Optimus run the lab"; return; }
        double rate = Research.M(Stat.LabSpeed) * Supply * Share * (Research.DebugFast ? 100 : 1) * (Present >= 2 ? 1 : 0.6);
        bool unseen = clock > 120;
        if (!unseen && _wasUnseen) { Phase = 0; RunT = 0; }      // back from a high warp: a fresh cycle, seen
        _wasUnseen = unseen;
        if (unseen)
        {
            // high warp: the cycles run unseen (the rig shown running), the research by the clock, its materials used as it goes
            Acts.Clear();
            if (NeedsMaterial(n))
            {
                if (Held[SampleRack].Count == 0) { Status = $"WAITING FOR {BaseCatalog.Of(Research.NextCost(n)).Name.ToUpperInvariant()} (sample rack)"; Phase = 0; return; }
                UseMaterial(n);
            }
            if (Phase != 4) { Phase = 4; Rig = n.Rigs[Cycle % n.Rigs.Length]; RunH = 1; RunT = 0; }
            RigOn = 1;
            Research.Add(n.Id, clock / 86400 * rate);
            Status = $"{n.Name}: {Research.Fraction(n) * 100:0} %  (cycles run at high warp)";
            return;
        }
        RigLabel = LabLayout.Place(Rig).Name;
        switch (Phase)
        {
            case 0:     // the next cycle: its rig (the research's in turn), a sample, a run time, a place in the field
            {
                Rig = n.Rigs[Cycle % n.Rigs.Length];
                Variant = _rng.Next(1000);
                Sample = SampleName(Rig, Variant);
                double warp = Math.Max(1, Universe.GetSimulationSpeed());
                RunH = Math.Clamp(warp * 75 / 3600, 0.05, 6) * (0.7 + 0.6 * _rng.NextDouble());
                RunT = 0;
                double ang = -Math.PI / 2 + (_rng.NextDouble() - 0.5) * 2.2, d = 18 + _rng.NextDouble() * 22;
                FieldAt = new double2(Math.Cos(ang) * d, LabLayout.PadC.Y + Math.Sin(ang) * d - 6);
                TrackPt = 0;
                Phase = 1;
                break;
            }
            case 1:     // a material from the rack (while the research still has some to use up)
                if (NeedsMaterial(n))
                {
                    Item want = Research.NextCost(n);
                    if (Held[SampleRack].Count == 0) { Status = $"WAITING FOR {BaseCatalog.Of(want).Name.ToUpperInvariant()} (the technician brings it)"; break; }
                    Ask($"c{Cycle}m", $"take {BaseCatalog.Of(want).Name.ToLowerInvariant()} from the sample rack", LabLayout.RackSpot, LabLayout.Rack, Work.Place, 6);
                    if (!Finished($"c{Cycle}m")) { Status = $"{n.Name}: taking the material from the rack"; break; }
                    UseMaterial(n);
                }
                Phase = 2;
                break;
            case 2:     // to the rig (the field: walked out; the track: to its start)
            {
                var p = LabLayout.Place(Rig);
                if (Rig == Rig.Field) Ask($"c{Cycle}l", $"sample the ground out in the field ({Sample})", FieldAt, FieldAt + new double2(0, -1), Work.Survey, 14);
                else if (Rig == Rig.Track) Ask($"c{Cycle}l", $"pick up {Sample} for the track run", p.Spot, p.Face, Work.Place, 5);
                else Ask($"c{Cycle}l", $"load {Sample} into {p.Name}", p.Spot, p.Face, Work.Place, 8 + Variant % 6);
                if (!Finished($"c{Cycle}l")) { Status = $"{n.Name}: {(Rig == Rig.Field ? "out in the field" : "loading " + p.Name)}"; break; }
                Phase = Rig is Rig.Field or Rig.Track ? 4 : 3;
                break;
            }
            case 3:     // started at its panel
            {
                var p = LabLayout.Place(Rig);
                Ask($"c{Cycle}s", $"start {p.Name}", p.Spot + new double2(0.6, 0), p.Face + new double2(0.6, 0), Work.Test, 5);
                if (!Finished($"c{Cycle}s")) { Status = $"{n.Name}: starting {p.Name}"; break; }
                Phase = 4;
                Log.Info($"Research: {s.Name} cycle {Cycle + 1} of {n.Name}: {p.Name}, {Sample}, {RunH * 60:0} min");
                break;
            }
            case 4:     // running: the research advances; the track: laps; the field: the sample looked at; midway the readings logged
            {
                RunT += dt / 3600;
                RigOn = 1;
                Research.Add(n.Id, dt / 86400 * rate);
                if (Rig == Rig.Track)
                {
                    double a = -Math.PI / 2 + TrackPt * Math.PI / 3;
                    double2 at = LabLayout.TrackC + new double2(Math.Cos(a), Math.Sin(a)) * LabLayout.TrackR;
                    double2 nx = LabLayout.TrackC + new double2(Math.Cos(a + 0.5), Math.Sin(a + 0.5)) * LabLayout.TrackR;
                    string key = $"c{Cycle}t{TrackPt}";
                    Ask(key, $"lap of the test track carrying {Sample}", at, nx, Work.None, 0.5);
                    if (Finished(key)) TrackPt++;
                }
                else if (Rig == Rig.Field)
                {
                    var mp = LabLayout.Place(Rig.Microscope);
                    Once($"c{Cycle}f", $"look at {Sample} under the microscope", mp.Spot, mp.Face, Work.Place, 14);
                }
                else if (RunT > RunH * 0.4)
                {
                    var cp = LabLayout.Place(Rig.Console);
                    Once($"c{Cycle}r", $"log the readings of {LabLayout.Place(Rig).Name}", cp.Spot, cp.Face, Work.Test, 8);
                }
                Status = $"{n.Name}: {LabLayout.Place(Rig).Name} running ({Sample})  {Research.Fraction(n) * 100:0} %";
                if (RunT < RunH) break;
                Acts.RemoveAll(a => a.Key.StartsWith($"c{Cycle}") && !a.Done && a.By == null);
                Phase = Rig is Rig.Field or Rig.Track ? 6 : 5;
                break;
            }
            case 5:     // the specimen out
            {
                var p = LabLayout.Place(Rig);
                Ask($"c{Cycle}u", $"take {Sample} out of {p.Name}", p.Spot, p.Face, Work.Place, 7);
                if (!Finished($"c{Cycle}u")) { Status = $"{n.Name}: unloading {p.Name}"; break; }
                Phase = 6;
                break;
            }
            case 6:     // the results: under the microscope or at the console, in turn
            {
                var p = LabLayout.Place(Cycle % 2 == 0 ? Rig.Microscope : Rig.Console);
                string what = Cycle % 2 == 0 ? $"examine {Sample} under the microscope" : "write up the results at the console";
                Ask($"c{Cycle}x", what, p.Spot, p.Face, Cycle % 2 == 0 ? Work.Place : Work.Test, 9);
                if (!Finished($"c{Cycle}x")) { Status = $"{n.Name}: {what}"; break; }
                Cycle++;
                Phase = 0;
                _once.Clear();
                break;
            }
        }
    }

    public string RigLabel = "";
    private bool _wasUnseen;
    private readonly HashSet<string> _once = new();

    /// <summary>An act asked once in a cycle: true once it is done (not asked again after).</summary>
    private bool Once(string key, string name, double2 spot, double2 face, Work kind, double secs)
    {
        if (_once.Contains(key)) return true;
        Ask(key, name, spot, face, kind, secs);
        if (!Finished(key)) return false;
        _once.Add(key);
        return true;
    }
}

// ====================================================================================================== the science module
/// <summary>
/// The science module (user 11-18: "algunas las podrán hacer los Optimus y otras lo tendrán que hacer los Kittens"): two kittens of the crew
/// live and work in it. They walk between its stations (the glovebox, the microscope desk, the greenhouse racks, the screen wall) and, for the
/// field work, put their helmets on in the airlock and walk out: to the telescope, to set an instrument down (it stays there), far out to the
/// rim for samples. Drawn with KSA's own kitten (KittenRenderable) by LabFx; their routine follows the research being done. The research
/// advances with the module built, powered, a habitat in the colony and its crew in.
/// </summary>
internal sealed class ScienceLab
{
    public int SiteId;
    public string Project = "";
    /// <summary>11-20: the repeatable line's level it started (a level done: it picks again from the queue).</summary>
    public int ProjLevel = -1;
    public bool Manual;
    public double Supply = 1, DemandW;
    public string Status = "";
    public double Share = 1;
    public readonly List<Sci> Crew = new();
    /// <summary>Instruments the kittens set out (local), kept.</summary>
    public readonly List<double3> Deployed = new();

    public sealed class Sci
    {
        public string Name = "", Character = "";
        public double3 Pos;              // local; z on the floor / ground
        public double Yaw, Speed;
        public readonly List<double3> Path = new();
        public bool Helmet, Out;
        public double WorkLeft;          // wall s
        public string Task = "IDLE";
        public Rig At = Rig.Board;
        /// <summary>What it does next: walk there, work there (wall s), then put its helmet on (1) / off (0) or set an instrument down.</summary>
        public readonly Queue<KStep> Steps = new();
        public KStep? Now;
        public int Turn;
        public double3 Face;
        public bool Deploying;
        public object? Renderable;       // KittenRenderable (LabFx)
        public float FootFix;            // feet height correction (LabFx, measured from the skeleton)
        public bool Measured;
    }

    public sealed record KStep(double2 To, double2 Face, double Secs, string Task, int Helmet = -1, bool Deploy = false);

    public ResearchNode? Node => ResearchTree.All.TryGetValue(Project, out ResearchNode? n) ? n : null;

    public static readonly (string name, string character)[] Names = { ("Selene", "PolarisKitten"), ("Tycho", "BanjoKitten"), ("Mira", "HunterKitten"), ("Kepler", "PolarisKitten") };

    public bool Habitat => Sites.Any(x => x.Bp.Habitat && x.Complete);

    public void Step(Site s, double clock)
    {
        if (!s.Complete) { Status = $"being built: stage {s.Stage + 1} of {s.Bp.Stages.Count}"; DemandW = 0; return; }
        // the crew moves in (two kittens out of the airlock)
        while (Crew.Count < 2)
        {
            var (nm, ch) = Names[Crew.Count % Names.Length];          // Selene and Tycho: their names on the helmet station's hooks
            Crew.Add(new Sci { Name = nm, Character = ch, Pos = new double3(LabLayout.InnerDoor.X - 0.6 - Crew.Count, LabLayout.InnerDoor.Y, LabLayout.FloorZ), Turn = Crew.Count });
            Log.Info($"Research: {nm} moves into {s.Name}");
        }
        ResearchNode? n = Node;
        if (n != null && ProjLevel < 0) ProjLevel = Research.Level(n.Id);
        if (n == null || Research.Done(n.Id) || !Research.Available(n) || n.Repeat && Research.Level(n.Id) != ProjLevel)
        {
            Project = ""; Manual = false;
            Project = Research.Pick(LabKind.Science);
            n = Node;
            if (n != null) { ProjLevel = Research.Level(n.Id); Log.Info($"Research: {s.Name} starts {n.Name}"); }
        }
        DemandW = 40000 + (n != null ? 35000 : 0);
        if (n == null) { Status = "IDLE: nothing to research (RESEARCH panel: queue something for the kittens)"; return; }
        if (!Habitat) { Status = "NO HABITAT: the crew needs a finished habitat in the colony"; return; }
        if (Supply < 0.3) { Status = "NO POWER"; return; }
        double rate = Research.M(Stat.LabSpeed) * Supply * Share * (Research.DebugFast ? 100 : 1);
        Research.Add(n.Id, clock / 86400 * rate);
        Status = $"{n.Name}: {Research.Fraction(n) * 100:0} %";
    }
}

// ====================================================================================================== the registry
internal static class Labs
{
    public static readonly Dictionary<int, ProcessLab> Process = new();
    public static readonly Dictionary<int, ScienceLab> Science = new();

    public static ProcessLab? ProcOf(Site s) => s.Bp.Id == "lab_process" ? (Process.TryGetValue(s.Id, out ProcessLab? l) ? l : Process[s.Id] = new ProcessLab { SiteId = s.Id }) : null;
    public static ScienceLab? SciOf(Site s) => s.Bp.Id == "lab_science" ? (Science.TryGetValue(s.Id, out ScienceLab? l) ? l : Science[s.Id] = new ScienceLab { SiteId = s.Id }) : null;

    public static bool IsLab(Site s) => s.Bp.Id is "lab_process" or "lab_science";

    /// <summary>Every frame (MiningWorld.Update): dt the real step, clock the whole frame's game time.</summary>
    public static void Update(double dt, double clock)
    {
        // several labs on one research: each counts labs^-0.3 (two labs 1.6 x as fast, four 2.6 x)
        var count = new Dictionary<string, int>();
        foreach (Site s in Sites)
        {
            string p = ProcOf(s)?.Project ?? SciOf(s)?.Project ?? "";
            if (p.Length > 0 && s.Complete) count[p] = count.GetValueOrDefault(p) + 1;
        }
        foreach (Site s in Sites)
        {
            try
            {
                if (ProcOf(s) is ProcessLab pl) { pl.Share = Math.Pow(Math.Max(1, count.GetValueOrDefault(pl.Project)), -0.3); pl.Step(s, dt, clock); }
                else if (SciOf(s) is ScienceLab sl) { sl.Share = Math.Pow(Math.Max(1, count.GetValueOrDefault(sl.Project)), -0.3); sl.Step(s, clock); }
            }
            catch (Exception ex) { Log.Debug($"lab {s.Name}: {ex.Message}"); }
        }
        Research.Update();
    }

    public static double DemandW(Site s)
    {
        if (ProcOf(s) is ProcessLab pl) { pl.DemandW = !s.Complete ? 0 : 60000 + (pl.Running ? 240000 : 0); return pl.DemandW; }
        if (SciOf(s) is ScienceLab sl) return s.Complete ? sl.DemandW : 0;
        return 0;
    }

    public static void SetSupply(Site s, double r)
    {
        if (ProcOf(s) is ProcessLab pl) pl.Supply = r;
        if (SciOf(s) is ScienceLab sl) sl.Supply = r;
    }

    /// <summary>The player picks what a lab works on (RESEARCH panel).</summary>
    public static void Assign(Site s, string id)
    {
        if (ProcOf(s) is ProcessLab pl) { pl.Project = id; pl.ProjLevel = -1; pl.Manual = id.Length > 0; pl.Phase = 0; pl.Acts.Clear(); }
        if (SciOf(s) is ScienceLab sl) { sl.Project = id; sl.ProjLevel = -1; sl.Manual = id.Length > 0; }
    }

    public static string ProjectOf(Site s) => ProcOf(s)?.Project ?? SciOf(s)?.Project ?? "";

    // ------------------------------------------------------------------ saved
    public sealed class SavedLab
    {
        public int Site { get; set; }
        public int Kind { get; set; }
        public string Project { get; set; } = "";
        public bool Manual { get; set; }
        public int Cycle { get; set; }
        public Works.SavedWorks? W { get; set; }
        public List<double[]> Deployed { get; set; } = new();
    }

    public static List<SavedLab> Save()
    {
        var l = new List<SavedLab>();
        foreach (ProcessLab p in Process.Values) l.Add(new SavedLab { Site = p.SiteId, Kind = 0, Project = p.Project, Manual = p.Manual, Cycle = p.Cycle, W = p.SaveWorks() });
        foreach (ScienceLab x in Science.Values) l.Add(new SavedLab { Site = x.SiteId, Kind = 1, Project = x.Project, Manual = x.Manual, Deployed = x.Deployed.Select(d => new[] { d.X, d.Y, d.Z }).ToList() });
        return l;
    }

    public static void Reset() { Process.Clear(); Science.Clear(); }

    public static void Load(List<SavedLab>? l)
    {
        if (l == null) return;
        foreach (SavedLab r in l)
        {
            if (r.Kind == 0)
            {
                var p = new ProcessLab { SiteId = r.Site, Project = r.Project ?? "", Manual = r.Manual, Cycle = r.Cycle };
                p.LoadWorks(r.W, KsaBridge.Now);
                Process[p.SiteId] = p;
            }
            else
            {
                var x = new ScienceLab { SiteId = r.Site, Project = r.Project ?? "", Manual = r.Manual };
                foreach (double[] d in r.Deployed ?? new()) if (d.Length >= 3) x.Deployed.Add(new double3(d[0], d[1], d[2]));
                Science[x.SiteId] = x;
            }
        }
    }
}
