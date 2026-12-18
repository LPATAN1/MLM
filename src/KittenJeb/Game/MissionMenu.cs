using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.UI;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// The mission menu (user 12-17, docs/MISSION_MENU.md): opened with the map, it sets up a launch without restarting the game - a ready
/// build on each Starbase pad (or one, the other gets its tower), and a full propellant depot already in orbit, placed for the first
/// launch window so that a ship or an HLS meets it. The launches themselves stay the pilot's (AUTO LAUNCH / MEET).
/// </summary>
internal static partial class MissionMenu
{
    private sealed record Build(string Craft, string Label, bool Docks);

    // the stock builds, in the menu's words; any other saved build with a Super Heavy and our launch mount is listed by its name
    private static readonly Dictionary<string, string> Known = new()
    {
        ["STARLINK 58"] = "Starship + 58 Starlink V3",
        ["STARLINK 50"] = "Starship + 50 Starlink V3",
        ["STARLINK 26"] = "Starship + 26 Starlink V3",
        ["FULLSTACKACTIVE"] = "Starship tanker (fills a depot)",
        ["FULLSTACKPASIVE"] = "Starship tanker (passive port)",
        ["HLS_FULL_STACK"] = "Starship HLS (Moon lander, 4 crew)",
        ["KJ_DEPOT_STACK"] = "Propellant depot",
        ["FULLSTACK"] = "Starship",
    };

    // our own test builds of the past, superseded by the stock ones above (12-17: HLS_STACK has no cabin and no legs)
    private static readonly HashSet<string> Old = new() { "HLS_STACK", "PADB", "FULLSTACK2", "FULL STACK", "STARSHIP", "STARSHIP40", "STARSHIPFULL", "LUNARTEST" };

    private const string DepotCraft = "KJ_DEPOT", Empty = "(empty: its tower only)";
    private const double DepotKm = 300;

    public static bool Visible;
    private static bool _byButton, _mapWas, _noneWas;
    private static readonly string[] Choice = { "", "" };
    private static bool _clear = true;
    private static float _depotFill = 1f;
    private static List<Build> _builds = new();
    private static double _scanAt = double.NegativeInfinity;
    private static readonly Queue<(string what, Func<bool> step)> Todo = new();
    private static double _stepAt;
    private static string _status = "";
    private static Vehicle? _flyFirst;

    /// <summary>A setup is running: the second tower waits (StarbaseTowers.Tick).</summary>
    public static bool Busy => Todo.Count > 0;

    public static void Open() { Visible = true; _byButton = true; }

    // ------------------------------------------------------------------ every frame
    /// <summary>Main thread, once a frame (HlsPark.Update): the map opens the menu, the setup goes on step by step.</summary>
    public static void Tick()
    {
        try
        {
            bool map = Program.MainViewport is IGameViewport gv && gv.Mode == CameraMode.Map;
            if (map && !_mapWas) { Visible = true; _byButton = false; }
            // the game just started (or nothing is flown): the first thing seen is the menu (user 12-17: "lo primero que veo es eso y tendría que salir ahí el menú")
            bool none = Program.ControlledVehicle == null;
            if (none && !_noneWas && Universe.CurrentSystem != null) { Visible = true; _byButton = true; }
            _noneWas = none;
            if (!map && _mapWas && !_byButton) Visible = false;
            _mapWas = map;
            double wall = Environment.TickCount64 / 1000.0;
            if (Todo.Count == 0 || wall < _stepAt) return;
            var (what, step) = Todo.Peek();
            bool done;
            try { done = step(); }
            catch (Exception ex) { Log.Error($"mission menu: {what} failed", ex); _status = $"{what}: failed ({ex.Message})"; Todo.Clear(); return; }
            if (!done) { if (Todo.Count == 0) Log.Info($"mission menu: stopped - {_status}"); _stepAt = wall + 0.5; return; }
            Todo.Dequeue();
            _stepAt = wall + 1.5;
            if (Todo.Count == 0)
            {
                if (_flyFirst is { IsDisposed: false } f) try { Program.GetMainCamera().SetFollow(f, tidalLocking: true, changeControl: true); if (Program.MainViewport is IGameViewport mv && mv.Mode == CameraMode.Map) _byButton = true; } catch { }
                _status = "Ready. Launch from the STARSHIP tab (AUTO LAUNCH) or the MEET page.";
                Log.Info("mission menu: set up");
            }
        }
        catch (Exception ex) { Log.Debug($"mission menu: {ex.Message}"); }
    }

    private static string Label(string craft) => _builds.FirstOrDefault(b => b.Craft == craft)?.Label ?? craft;

    private static int DockingPadIndex()
    {
        for (int i = 0; i < 2; i++) if (_builds.FirstOrDefault(b => b.Craft == Choice[i]) is { Docks: true }) return i;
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
                    c = (at, stack ? new Build(craft, Known.TryGetValue(craft, out string? l) ? l : craft, docks) : null);
                    ScanCache[craft] = c;
                }
                if (c.b != null) list.Add(c.b);
            }
        }
        catch (Exception ex) { Log.Debug($"mission menu: builds: {ex.Message}"); }
        _builds = list.OrderBy(b => Known.ContainsKey(b.Craft) ? 0 : 1).ThenBy(b => b.Label).ToList();
    }

    // ------------------------------------------------------------------ the setup
    /// <summary>SPAWN FULL DEPOT: a depot now, in orbit, its tanks at the bar's level.</summary>
    private static void SpawnDepot()
    {
        if (Busy) return;
        _status = "";
        Todo.Enqueue(("the depot in orbit", PlaceDepot));
        _stepAt = 0;
    }

    private static void Start()
    {
        Todo.Clear();
        Gone.Clear();
        _flyFirst = null;
        _status = "";
        string a = Choice[0], b = Choice[1];
        Log.Info($"mission menu: Pad 2 '{a}', Pad 1 '{b}', clear {_clear}");
        // the pad the pilot sits on goes last: by then the depot and the other pad's new build are there to hand the control to
        // (12-17: sitting in the stack on Pad 1 with Pad 2 just cleared, there was nothing left to switch to and the setup stopped)
        int mine = Program.ControlledVehicle is Vehicle cv ? StarbasePad.PadOf(cv) : -1;
        foreach (int pad in mine == 0 ? new[] { 1, 0 } : new[] { 0, 1 })
        {
            int p = pad;
            string craft = Choice[pad];
            Todo.Enqueue(($"clearing {PadName(p)}", () => ClearPad(p, craft.Length > 0)));
            if (craft.Length > 0) Todo.Enqueue(($"{Label(craft)} on {PadName(p)}", () => PlaceStack(p, craft)));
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
    private static bool ClearPad(int pad, bool wanted)
    {
        foreach (Vehicle v in AllVehicles())
        {
            if (StarbasePad.PadOf(v) != pad) continue;
            bool towerOnly = v.Parts.Parts.ToArray().All(p => p.Template.Id.StartsWith("KJGSE_", StringComparison.Ordinal));
            if (!wanted && towerOnly) continue;                      // an unused pad keeps its tower
            if (!_clear && !towerOnly) { _status = $"{PadName(pad)}: '{v.Id}' stands there. Tick \"Clear the pads first\"."; Todo.Clear(); return false; }
            if (Program.ControlledVehicle == v)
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

    private static bool PlaceStack(int pad, string craft)
    {
        Vehicle? v = StarbaseTowers.SpawnOn(pad, craft, craft, Complete);
        if (v == null) { _status = $"'{craft}' could not be set on {PadName(pad)} (see the log)."; Todo.Clear(); return false; }
        int crew = 0;
        foreach (var kit in Universe.KittenRoster.Kittens)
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
        if (_depotFill < 0.999) PropTransfer.Fill(d, d.Parts.Modules.Get<Tank>().ToArray(), _depotFill, 200000);
        Log.Info($"mission menu: depot '{id}' in a {DepotKm:0} km orbit in the plane of the Moon, {where}, tanks {_depotFill:P0}");
        return true;
    }
}
