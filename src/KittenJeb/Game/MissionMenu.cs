using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.UI;
using KittenJeb.Util;
using KittenJeb.Game.Payload;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// The mission menu (user 12-17, docs/MISSION_MENU.md): opened from its MISSIONS tab (never by itself with the map: user 12-25), it sets up a launch without restarting the game - a ready
/// build on each Starbase pad (or one, the other gets its tower), and a full propellant depot already in orbit, placed for the first
/// launch window so that a ship or an HLS meets it. The launches themselves stay the pilot's (AUTO LAUNCH / MEET).
/// </summary>
internal static partial class MissionMenu
{
    private sealed record Build(string Craft, string Label, bool Docks, int Sats, Econ.Fleet.Made Made = default);

    // the stock builds, in the menu's words; any other saved build with a Super Heavy and our launch mount is listed by its name
    private static readonly Dictionary<string, string> Known = new()
    {
        [StarlinkCraft] = "Starship + Starlink V3",
        ["STARLINK 50"] = "Starship + 40 Starlink V3 (34 V3 + 6 V3C)",   // the build carries 40, not 50 (12-22)
        ["STARLINK 26"] = "Starship + 26 Starlink V3",
        ["FULLSTACKACTIVE"] = "Starship tanker (fills a depot)",
        ["FULLSTACKPASIVE"] = "Starship tanker (passive port)",
        ["HLS_FULL_STACK"] = "Starship HLS (Moon lander, 4 crew)",
        [CargoStack] = "Starship Cargo (freight)",
        ["KJ_DEPOT_STACK"] = "Propellant depot",
        ["FULLSTACK"] = "Starship",
        [BayStack] = "Starship V3 Cargo (your payload)",
    };

    // our own test builds of the past, superseded by the stock ones above (12-17: HLS_STACK has no cabin and no legs)
    private static readonly HashSet<string> Old = new() { "HLS_STACK", "PADB", "FULLSTACK2", "FULL STACK", "STARSHIP", "STARSHIP40", "STARSHIPFULL", "LUNARTEST" };

    // one Starlink launch in the list, its number is chosen on it (user 12-24): the saved 58 build; the smaller stock loads are not listed beside it
    private const string StarlinkCraft = "STARLINK 58";
    private static readonly HashSet<string> SmallerLoads = new() { "STARLINK 26", "STARLINK 50" };

    private const string DepotCraft = "KJ_DEPOT", Empty = "(empty: its tower only)";
    // the cargo ship already round the Moon (user 12-22): a quick way into the colony, experimental like it
    private const string CargoCraft = "KJ_CARGO";
    // the same ship on its booster, to launch it from the pad (user 12-25; tools/hls/build_cargo_stack.py)
    private const string CargoStack = "KJ_CARGO_STACK";
    /// <summary>The ship V3 with the payload bay, on its booster (user 12-31; tools/v3cargo/build_vehicles.py); BayCraft: its nose alone, for the payload editor.</summary>
    internal const string BayStack = "KJ_V3CARGO_STACK", BayCraft = "KJ_V3CARGO_BAY";
    private const double MalapertLat = -86, MalapertLon = 2.9;
    private const double DepotKm = 300;

    public static bool Visible;
    private static object? _greeted;       // the system whose start has had its menu
    private static double _noneSince = double.NaN;
    private static readonly string[] Choice = { "", "" };
    private static bool _clear = true;
    private static float _depotFill = 1f;
    private static List<Build> _builds = new();
    private static double _scanAt = double.NegativeInfinity;
    private static readonly Queue<(string what, Func<bool> step)> Todo = new();
    private static double _stepAt;
    private static string _status = "";
    private static Vehicle? _flyFirst;
    private static string? _readyText;     // what the status says when the queue ends (null: the pads' "Ready")

    /// <summary>A setup is running: the second tower waits (StarbaseTowers.Tick).</summary>
    public static bool Busy => Todo.Count > 0;

    public static void Open() { Visible = true; _mini = false; }

    public static bool Showing(int tab) => Visible && !_mini && _tab == tab;
    public static void Toggle(int tab) { if (Showing(tab)) { Visible = false; return; } _tab = tab; Open(); }

    /// <summary>On the screen and unfolded: it takes the mouse (folded, or hidden by F2, it does not).</summary>
    public static bool NeedsMouse => Visible && !_mini && Program.DrawUI;

    // ------------------------------------------------------------------ every frame
    /// <summary>Main thread, once a frame (HlsPark.Update): the setup goes on step by step. The map does not touch the menu: what the pilot closed or folded stays so (user 12-25).</summary>
    public static void Tick()
    {
        try
        {
            if (InEditor()) return;
            Greet(Universe.CurrentSystem, Program.ControlledVehicle != null, Environment.TickCount64 / 1000.0);
            double wall = Environment.TickCount64 / 1000.0;
            if (Todo.Count == 0 || wall < _stepAt) return;
            var (what, step) = Todo.Peek();
            bool done;
            try { done = step(); }
            catch (Exception ex) { Log.Error($"mission menu: {what} failed", ex); _status = $"{what}: failed ({ex.Message})"; Todo.Clear(); CloseDeal(); return; }
            if (!done) { if (Todo.Count == 0) { Log.Info($"mission menu: stopped - {_status}"); CloseDeal(); } _stepAt = wall + 0.5; return; }
            Todo.Dequeue();
            _stepAt = wall + 1.5;
            if (Todo.Count == 0)
            {
                CloseDeal();
                if (_flyFirst is { IsDisposed: false } f) try { Program.GetMainCamera().SetFollow(f, tidalLocking: true, changeControl: true); } catch { }
                _status = _readyText ?? "Ready. Launch from the STARSHIP tab (AUTO LAUNCH) or the MEET page.";
                _readyText = null;
                Log.Info("mission menu: set up");
            }
        }
        catch (Exception ex) { Log.Debug($"mission menu: {ex.Message}"); }
    }

    /// <summary>The game just started with nothing to fly: the first thing seen is the menu (user 12-17), once for that start. Never again by itself,
    /// not even when nothing is flown any more (a planet followed in the map).</summary>
    internal static void Greet(object? system, bool flown, double wall)
    {
        if (system == null) { _noneSince = double.NaN; return; }
        if (ReferenceEquals(_greeted, system)) return;
        if (flown) { _greeted = system; return; }
        if (double.IsNaN(_noneSince)) _noneSince = wall;
        if (wall - _noneSince < 1.5) return;                    // a game being loaded has no vehicle for a few frames
        _greeted = system;
        Visible = true;
    }

    private static string Label(string craft) => _builds.FirstOrDefault(b => b.Craft == craft)?.Label ?? craft;

    private static int DockingPadIndex()
    {
        for (int i = 0; i < 2; i++) if (_builds.FirstOrDefault(b => b.Craft == Choice[i]) is { Docks: true } || PortOn(i)) return i;
        return -1;
    }

    private static string? DockingPad() { int i = DockingPadIndex(); return i < 0 ? null : Choice[i]; }

    // ------------------------------------------------------------------ the builds
    private static string VehiclesDir => Path.Combine(KSA.Constants.DocumentsFolderPath, "Vehicles");
    private static readonly Dictionary<string, (DateTime at, Build? b)> ScanCache = new();

    private static void Scan()
    {
        var list = new List<Build>();
        try
        {
            foreach (string dir in Directory.GetDirectories(VehiclesDir))
            {
                string craft = Path.GetFileName(dir), file = Path.Combine(dir, "vehicle.xml");
                if (craft.StartsWith("KJTEST_", StringComparison.Ordinal) || Old.Contains(craft) || !File.Exists(file)) continue;
                DateTime at = File.GetLastWriteTimeUtc(file);
                if (!ScanCache.TryGetValue(craft, out var c) || c.at != at)
                {
                    string x = File.ReadAllText(file);
                    bool stack = x.Contains("InstanceOf=\"KJGSE_PAD\"") && x.Contains("BOOSTER_CORE\"");
                    bool docks = x.Contains("KJV3_SHIP_DOCKING_HARDWARE_M") || x.Contains("InstanceOf=\"KJHLS_DOCK\"");
                    c = (at, stack ? new Build(craft, Known.TryGetValue(craft, out string? l) ? l : craft, docks, System.Text.RegularExpressions.Regex.Matches(x, "<PartRef InstanceOf=\"KJ_STARLINK_V3C?\"").Count, MadeOf(x)) : null);
                    ScanCache[craft] = c;
                }
                if (c.b != null) list.Add(c.b);
            }
        }
        catch (Exception ex) { Log.Debug($"mission menu: builds: {ex.Message}"); }
        if (list.Any(b => b.Craft == StarlinkCraft)) list.RemoveAll(b => SmallerLoads.Contains(b.Craft));
        _builds = list.OrderBy(b => Known.ContainsKey(b.Craft) ? 0 : 1).ThenBy(b => b.Label).ToList();
    }

    // ------------------------------------------------------------------ the setup
    /// <summary>SPAWN FULL DEPOT: a depot now, in orbit, its tanks at the bar's level.</summary>
    private static void SpawnDepot()
    {
        if (Busy || !Afford(DepotPrice)) return;
        _status = "";
        Todo.Enqueue(("the depot in orbit", PlaceDepot));
        _stepAt = 0;
    }

    private static void Start()
    {
        Todo.Clear();
        bool crossed = false;
        for (int i = 0; i < 2; i++)
            foreach (string pick in new[] { PickS[i], PickB[i] })
                if (Econ.Fleet.Named(pick) is { } c && World(c) is { } at && StarbasePad.PadOf(at) == 1 - i) crossed = true;
        if (!OpenDeal()) return;
        _readyText = null;
        Gone.Clear();
        _flyFirst = null;
        _status = "";
        string a = Choice[0], b = Choice[1];
        Log.Info($"mission menu: Pad 2 '{a}' ({SatsOn(0)} satellites), Pad 1 '{b}' ({SatsOn(1)} satellites), clear {_clear}");
        // the pad the pilot sits on goes last: by then the depot and the other pad's new build are there to hand the control to
        // (12-17: sitting in the stack on Pad 1 with Pad 2 just cleared, there was nothing left to switch to and the setup stopped)
        int mine = Program.ControlledVehicle is Vehicle cv ? StarbasePad.PadOf(cv) : -1;
        var order = mine == 0 ? new[] { 1, 0 } : new[] { 0, 1 };
        // a ship that stands on the other pad cannot be set up under its own name before it has left it: both pads cleared first
        bool cross = crossed;
        if (cross) foreach (int pad in order) { int p = pad; bool wanted = Choice[p].Length > 0; Todo.Enqueue(($"clearing {PadName(p)}", () => ClearPad(p, wanted))); }
        foreach (int pad in order)
        {
            int p = pad;
            string craft = Choice[pad];
            int sats = SatsOn(pad);
            string load = LoadOn(pad);
            if (!cross) Todo.Enqueue(($"clearing {PadName(p)}", () => ClearPad(p, craft.Length > 0)));
            if (craft.Length > 0) Todo.Enqueue(($"{Title(craft, sats)} on {PadName(p)}", () => PlaceStack(p, craft, sats, null, load)));
        }
        _stepAt = 0;
    }

    private static string PadName(int pad) => pad == 0 ? "Pad 2" : "Pad 1";

    private static readonly HashSet<Vehicle> Gone = new(ReferenceEqualityComparer.Instance);

    private static List<Vehicle> AllVehicles()
    {
        var list = new List<Vehicle>();
        if (Universe.CurrentSystem != null)
            foreach (Vehicle v in Universe.CurrentSystem.All.OfType<Vehicle>())
                if (!v.IsDisposed && v is not KittenEva) list.Add(v);
        return list;
    }

    /// <summary>The pad emptied for a new build: what stands on it (a stack, its tower, a caught booster) goes. Without "clear" only an
    /// empty tower makes room; anything else stops the setup.</summary>
    private static bool ClearPad(int pad, bool wanted, bool swap = false)
    {
        foreach (Vehicle v in AllVehicles())
        {
            if (StarbasePad.PadOf(v) != pad) continue;
            bool towerOnly = v.Parts.Parts.ToArray().All(p => p.Template.Id.StartsWith("KJGSE_", StringComparison.Ordinal));
            if (!wanted && towerOnly) continue;                      // an unused pad keeps its tower
            if (!_clear && !towerOnly) { _status = $"{PadName(pad)}: '{v.Id}' stands there. Tick \"Clear the pads first\"."; Todo.Clear(); return false; }
            if (Program.ControlledVehicle == v && !swap)
            {
                // the pilot sits in it (the usual case: the map opened from the rocket on the pad): control goes to another vehicle first
                Vehicle? other = AllVehicles().Where(o => o != v && StarbasePad.PadOf(o) != pad && !Gone.Contains(o)).OrderBy(o => StarbasePad.PadOf(o) >= 0 ? 0 : 1).FirstOrDefault();
                if (other == null) { _status = $"Nothing else to control while '{v.Id}' is cleared off {PadName(pad)}."; Todo.Clear(); return false; }
                Program.GetMainCamera().SetFollow(other, tidalLocking: true, changeControl: true);
                Log.Info($"mission menu: control to '{other.Id}' while '{v.Id}' is cleared");
                return false;                                        // again next step, from the other vehicle
            }
            Tower.LetGo(v);
            Gone.Add(v);
            InputEvents.VehicleDestroyBuffer.Add(new InputEvents.VehicleDestroyData { Vehicle = v, Recovered = true });
            Log.Info($"mission menu: '{v.Id}' cleared off {PadName(pad)}");
        }
        if (wanted) GroundCrew.GroundOps.PadCleared(pad);
        return true;
    }

    /// <summary>Whatever the build left out (12-17: an old HLS_STACK came out with no cabin): the cabins its parts carry, and an HLS's four legs.</summary>
    private static void Complete(PartTree tree)
    {
        LegTest.AddInternals(tree);
        bool hls = false, legs = false;
        foreach (Part p in tree.Parts) { if (p.Template.Id == "KJHLS_TANK") hls = true; if (p.Template.Id == "KJHLS_LEG") legs = true; }
        if (hls && !legs) LegTest.AddHlsLegs(tree);
    }

    private static bool PlaceStack(int pad, string craft, int sats, PartTree? ready = null, string? payload = null)
    {
        string kind = CraftName(craft, sats), name = ShipFor(pad) is { Length: > 0 } own ? own : NextName(kind);
        Econ.Craft? flies = _deal?.Fly[pad].FirstOrDefault(c => !c.Booster); bool port = flies is { Port: true }, legs = flies is { Legs: true };
        Vehicle? v = StarbaseTowers.SpawnOn(pad, craft, name, tree => { Complete(tree); if (port && RefuelPort.Fit(tree) is { Length: > 0 } bare) throw new InvalidOperationException(bare); if (legs && MarsBase.MarsLegs.Fit(tree) is { Length: > 0 } lame) throw new InvalidOperationException(lame); if (ready == null && payload is { Length: > 0 } && Payload.PayloadBook.Into(tree, payload) is { Length: > 0 } no) throw new InvalidOperationException(no); }, () => ready ?? LoadBuild(craft, sats));
        if (v == null) { _status = $"'{craft}' could not be set on {PadName(pad)} (see the log)."; Todo.Clear(); return false; }
        NumberUsed(v.Id, kind);
        DealDone(pad, v.Id, payload);
        int crew = 0;
        if (!CrewByRoad(pad, v, ready == null)) foreach (var kit in Universe.KittenRoster.Kittens)
        {
            if (kit.Kia || !string.IsNullOrEmpty(kit.AssignedVehicleId)) continue;
            if (v.AddCrewToFirstAvailableSeat(kit.NameHash) != CrewSeatResult.Seated) break;
            kit.StartMission(v.Id);
            crew++;
        }
        if (crew > 0) Log.Info($"mission menu: {crew} kitten(s) aboard '{v.Id}'");
        if (_flyFirst == null || pad == DockingPadIndex()) _flyFirst = v;
        return true;
    }

    // ------------------------------------------------------------------ the cargo ship at the Moon (user 12-22)
    /// <summary>CARGO TO MALAPERT: a Starship Cargo in a low lunar orbit over the poles, a quarter turn before Malapert, flown at
    /// once; the trip's landing (HlsTrip.StartLanding) then deorbits it to the site, the deorbit burn through the GO / NO-GO
    /// as always. Once down: UNLOAD twice, the Optimus crate and then the supply container. Experimental, like the colony.</summary>
    private static void SpawnCargoMoon()
    {
        if (Busy || !Afford(CargoPrice)) return;
        _status = "";
        _flyFirst = null;
        _readyText = null;
        Vehicle? placed = null;
        double readyAt = 0;
        Todo.Enqueue(("the cargo ship round the Moon", () => { placed = PlaceCargoMoon(); readyAt = Environment.TickCount64 / 1000.0 + 3; return true; }));
        Todo.Enqueue(("the landing at Malapert", () =>
        {
            if (placed == null || placed.IsDisposed) return true;
            if (Program.ControlledVehicle != placed || Environment.TickCount64 / 1000.0 < readyAt) return false;
            string why = HlsTrip.StartLanding(placed);
            _readyText = why.Length == 0 ? "Colony cargo round the Moon, going for Malapert: answer GO for the deorbit burn. Once down: UNLOAD twice - first the Optimus crate, then the supply container with the base's parts."
                                      : $"Cargo ship round the Moon; the landing did not start ({why}): STARSHIP tab, LAND.";
            Log.Info($"mission menu: cargo landing at Malapert - {(why.Length == 0 ? "started" : why)}");
            return true;
        }));
        _stepAt = 0;
    }

    private static Vehicle? PlaceCargoMoon()
    {
        if (!Universe.CurrentSystem!.All.TryGet("Luna", out Astronomical? lm) || lm is not Celestial moon) { _status = "No Moon in this system."; Todo.Clear(); return null; }
        var saves = AccessTools.Property(typeof(VehicleSaves), "Saves")?.GetValue(null) as LookupCollection<VehicleSave>;
        if (saves == null || !saves.TryGet(CargoCraft, out VehicleSave save)) { _status = $"No saved '{CargoCraft}' build: no cargo ship."; Todo.Clear(); return null; }
        PartTree? tree = save.Load(Program.MainViewport);
        if (tree == null) { _status = $"'{CargoCraft}' did not load."; Todo.Clear(); return null; }
        tree.ApplyTankAssignments();
        Complete(tree);
        // the trip's own low orbit, its plane through the site and the Moon's spin axis, a quarter turn before the site (as LegTest orbit=)
        var now = Universe.GetElapsedTime();
        IParentBody mb = moon;
        double3 site = double3.Normalize(moon.GetDirCcfFromLatLon(MalapertLat, MalapertLon).Transform(moon.GetCcf2Cci(now)));
        double3 spin = mb.GetAngularVelocityCci();
        double3 n = double3.Cross(spin.Length() > 0 ? double3.Normalize(spin) : new double3(0, 0, 1), site);
        if (n.Length() < 1e-6) n = double3.Cross(new double3(1, 0, 0), site);
        n = double3.Normalize(n);
        double3 d = double3.Cross(n, site);
        double r = moon.MeanRadius + Math.Max(15, Config.Current.Starship.HlsTripLloKm) * 1000, vc = Math.Sqrt(mb.Mu / r);
        var orbit = Orbit.CreateFromStateCci(moon, now, -d * r, site * vc, new byte4(120, 200, 255, 255));
        // named as the colony's starter ship: two loads, the Optimus crate and the supply container (CargoLift.ReleaseKit)
        string id = CargoLift.StarterId;
        // not one whose crates are still about: they are told apart by their ship's name (Econ.Cargo)
        for (int i = 2; new[] { "", " crate", " crate 2" }.Any(x => Universe.CurrentSystem.All.TryGet(id + x, out Astronomical _)); i++) id = $"{CargoLift.StarterId} {i}";
        Econ.Cargo.Load load = Econ.Cargo.Plan.Copy();
        Econ.Money.S.Loads[id] = load;
        Vehicle v = Vehicle.CreateVehicle(Universe.CurrentSystem, doubleQuat.Identity, double3.Zero, moon, id, tree.Root, orbit);
        moon.Children.Add(v);
        v.UpdatePerFrameData();
        Econ.Money.Pay(CargoPrice, $"Cargo ship '{id}' and its load");
        try { HlsPower.FillBattery(v); } catch (Exception ex) { Log.Debug($"mission menu: cargo battery: {ex.Message}"); }
        Config.Current.Starship.HlsSiteLat = MalapertLat;
        Config.Current.Starship.HlsSiteLon = MalapertLon;
        Program.GetMainCamera().SetFollow(v, tidalLocking: true, changeControl: true);
       
        Log.Info(FormattableString.Invariant($"mission menu: cargo ship '{id}' in a {(r - moon.MeanRadius) / 1000:0} km lunar orbit over the poles, a quarter turn before Malapert ({MalapertLat}, {MalapertLon})"));
        return v;
    }

    /// <summary>The depot in a 300 km orbit in the plane of the Moon, where it already is at the docking build's first launch window
    /// (DIRECT: the climb ends beside it, RendezvousLaunch.PlanLeadM). As the tests' rdvlaunch=..., rdvmoon=1 (LegTestDock).</summary>
    private static bool PlaceDepot()
    {
        if (!Universe.CurrentSystem!.All.TryGet("Earth", out Astronomical? ea) || ea is not Celestial earth) return true;
        var saves = AccessTools.Property(typeof(VehicleSaves), "Saves")?.GetValue(null) as LookupCollection<VehicleSave>;
        if (saves == null || !saves.TryGet(DepotCraft, out VehicleSave save)) { _status = $"No saved '{DepotCraft}': no depot."; return true; }
        PartTree? tree = save.Load(Program.MainViewport);
        if (tree == null) { _status = $"'{DepotCraft}' did not load."; return true; }
        tree.ApplyTankAssignments();
        double rm = earth.MeanRadius + DepotKm * 1000, vcm = Math.Sqrt(((IParentBody)earth).Mu / rm), nm = vcm / rm;
        var now = Universe.GetElapsedTime();
        double3 posM, pn;
        string where = "anywhere along the orbit";
        if (Universe.CurrentSystem.All.TryGet("Luna", out Astronomical? lm) && lm is IOrbiter lo && lo.Parent == (IParentBody)earth)
        {
            double3 mp = lo.GetPositionCci(), mv = lo.GetVelocityCci();
            pn = double3.Normalize(double3.Cross(mp, mv));
            posM = double3.Normalize(mp) * rm;
            int dp = DockingPadIndex();
            if (dp >= 0)
            {
                string craft = Choice[dp];
                var o0 = Orbit.CreateFromStateCci(earth, now, posM, double3.Cross(pn, double3.Normalize(posM)) * vcm, new byte4(120, 200, 255, 255));
                double raanM = ConstellationPlanner.RaanDeg(o0);
                double inclM = Math.Acos(Math.Clamp(double3.Dot(pn, ConstellationPlanner.North(earth)), -1, 1)) * 180 / Math.PI;
                var a0 = RendezvousLaunch.AscentOf(craft, DepotKm, inclM);
                var (la, lon) = StarbasePad.PadLatLon(dp);
                double3 siteM = earth.GetDirCcfFromLatLon(la, lon) * earth.MeanRadius;
                var wm = ConstellationPlanner.Windows(earth, siteM, raanM - a0.DR, inclM, 8, 2, 0.035).Find(w => w.Northbound && w.InSeconds > PadLaunch.CountdownSeconds + 600);
                if (wm != null)
                {
                    var am = RendezvousLaunch.AscentOf(craft, DepotKm, inclM, wm.Northbound);
                    double3 sAt = siteM.Transform(earth.GetCcf2Cci(now + wm.InSeconds));
                    double3 inP = double3.Normalize(sAt - pn * double3.Dot(sAt, pn));
                    double3 ins = inP.Transform(doubleQuat.CreateFromAxisAngle(pn, am.Deg * Math.PI / 180));
                    double angM = RendezvousLaunch.PlanLeadM / rm - nm * (wm.InSeconds + am.S);
                    posM = ins.Transform(doubleQuat.CreateFromAxisAngle(pn, angM)) * rm;
                    where = $"for {PadName(dp)}'s window in {Dur.Of(wm.InSeconds)}";
                }
            }
        }
        else { pn = ConstellationPlanner.North(earth); posM = double3.Normalize(double3.Cross(pn, new double3(1, 0, 0))) * rm; }
        var orbit = Orbit.CreateFromStateCci(earth, now, posM, double3.Normalize(double3.Cross(pn, posM)) * vcm, new byte4(120, 200, 255, 255));
        string id = DepotCraft;
        for (int i = 2; Universe.CurrentSystem.All.TryGet(id, out Astronomical _); i++) id = $"{DepotCraft}_{i}";
        Vehicle d = Vehicle.CreateVehicle(Universe.CurrentSystem, doubleQuat.Identity, double3.Zero, earth, id, tree.Root, orbit);
        earth.Children.Add(d);
        d.UpdatePerFrameData();
        if (_depotFill < 0.999) PropTransfer.Fill(d, d.Parts.Own<Tank>().ToArray(), _depotFill, 200000);
        Econ.Money.Pay(DepotPrice, "Depot in orbit and its propellant");
        Log.Info($"mission menu: depot '{id}' in a {DepotKm:0} km orbit in the plane of the Moon, {where}, tanks {_depotFill:P0}");
        return true;
    }
}
