using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Virtual satellites (docs/STARLINK_CONSTELLATION.md, "10,000 Starlinks"): a Starlink far from the pilot is kept as data
/// (its orbit, part, state) instead of a KSA vehicle - KSA compares every pair of vehicles every frame (MergeBubbles), so
/// 1,000 vehicles already ran at 13 fps (legtest slscale 10-14). Seen from afar a vehicle is only a point of light: the
/// virtual ones are drawn by KSA's own distant renderer (StaticCelestialDistanceRendering) with KSA's own formula - size
/// from distance, the Earth's shadow, the glint of a real Starlink's shape at the satellite's attitude - so they look the
/// same. Close to the camera, flown, or looked through, a satellite is a real vehicle again (materialized).
/// </summary>
internal static class VirtualConstellation
{
    public sealed class VSat
    {
        public string Id = "";
        public string PartId = "KJ_STARLINK_V3";
        public Orbit Orbit = null!;
        /// <summary>Bounding radius of the real satellite (m), for its apparent size.</summary>
        public double MeanRadius = 24;
        /// <summary>Burn direction for the glint attitude: +1 prograde (as in service), -1 retrograde.</summary>
        public int Dir = 1;
        /// <summary>Argon spent (kg), carried to the real satellite and back.</summary>
        public double ArgonUsedKg;
        /// <summary>Hall thrusters firing (set by ConstellationControl): +1 prograde, -1 retrograde, 0 off; and where to stop.</summary>
        public int Burn;
        public double TargetSma = double.NaN;
        /// <summary>The orbit LineKey was computed for (a burn replaces Orbit).</summary>
        internal Orbit? LineOrbit;
        internal (int, int, int, int, int) LineKey;
        /// <summary>Position / velocity cache (VirtualFastPath): the exact state at CT for CFor, extrapolated in between.</summary>
        internal double3 CPos, CVel;
        internal double CT = double.NaN;
        internal Orbit? CFor;
    }

    // ---- the position cache (12-13: towards a million satellites, "si no funciona lo apartamos"). Every frame only a
    // share of the satellites gets the exact Kepler state, on all cores; the rest extrapolate along their velocity
    // (an eighth of a second: metres). Off (Config.Starship.VirtualFastPath false): the exact state every time, as before.

    private static int _cacheAt;
    private static readonly List<VSat> Near = new();
    private static int _scanAt;

    /// <summary>Exact states for the next share of the satellites (start of a frame).</summary>
    internal static void RefreshCache(UniverseTime now)
    {
        if (!Util.Config.Current.Starship.VirtualFastPath) return;
        int n = All.Count;
        if (n == 0) return;
        int share = Math.Max(2000, (n + 7) / 8);
        if (share > n) share = n;
        int start = _cacheAt % n;
        double ts = now.Seconds();
        System.Threading.Tasks.Parallel.For(0, (share + 4095) / 4096, chunk =>
        {
            int k0 = chunk * 4096, k1 = Math.Min(share, k0 + 4096);
            for (int k = k0; k < k1; k++)
            {
                var s = All[(start + k) % n];
                var sv = s.Orbit.GetStateVectorsAt(now);
                s.CPos = sv.PositionCci; s.CVel = sv.VelocityCci; s.CT = ts; s.CFor = s.Orbit;
            }
        });
        _cacheAt = (start + share) % n;
    }

    /// <summary>The satellite's state in its parent's inertial frame now: cached (extrapolated) or exact.</summary>
    internal static void StateCci(VSat s, UniverseTime now, out double3 pos, out double3 vel)
    {
        double ts = now.Seconds();
        if (Util.Config.Current.Starship.VirtualFastPath && ReferenceEquals(s.CFor, s.Orbit) && Math.Abs(ts - s.CT) < 2.0)
        {
            double dt = ts - s.CT;
            pos = s.CPos + s.CVel * dt; vel = s.CVel;
            return;
        }
        var sv = s.Orbit.GetStateVectorsAt(now);
        pos = sv.PositionCci; vel = sv.VelocityCci;
        if (Util.Config.Current.Starship.VirtualFastPath) { s.CPos = pos; s.CVel = vel; s.CT = ts; s.CFor = s.Orbit; }
    }

    public static readonly List<VSat> All = new();
    private static readonly Dictionary<string, VSat> ById = new();

    /// <summary>By name; one added straight to All (not through Add) is found too and registered (10-14: FLY found none of
    /// the legtest's 10,000 and did nothing).</summary>
    public static VSat? Find(string id)
    {
        if (ById.TryGetValue(id, out var s)) return s;
        s = All.Find(x => x.Id == id);
        if (s != null) ById[id] = s;
        return s;
    }

    public static void Add(VSat s)
    {
        if (ById.ContainsKey(s.Id)) return;
        ById[s.Id] = s;
        All.Add(s);
    }

    public static void Remove(VSat s)
    {
        ById.Remove(s.Id);
        All.Remove(s);
    }

    public static void Clear() { All.Clear(); ById.Clear(); Pending.Clear(); Materializing.Clear(); }

    // ---- real <-> virtual

    /// <summary>Vehicles removed because they became virtual: KSA's destroy event would log "'X' destroyed" for each,
    /// though nothing is destroyed (the satellite goes on as data) - for these the vehicle is only removed.</summary>
    private static readonly HashSet<Vehicle> Silent = new();

    /// <summary>KSA's create event also takes control and the camera (it is the one the editor's launch uses): every
    /// satellite made real near the camera took them, and the next one near it took them again - the view jumped from
    /// satellite to satellite (10-14). Ours are only created; FLY / next vehicle take them when asked.</summary>
    private static bool CreatePrefix(ref InputEvents.CreateVehicleData __instance)
    {
        if (__instance.Template != null || __instance.Id == null || !Materializing.Contains(__instance.Id)) return true;
        Vehicle vehicle = Vehicle.CreateVehicle(__instance.System, __instance.Body2Cce, __instance.BodyRates, __instance.System.HomeBody,
            __instance.Id, __instance.Root, __instance.Orbit);
        __instance.Parent.Children.Add(vehicle);
        vehicle.UpdatePerFrameData();
        return false;
    }

    private static bool DestroyPrefix(ref InputEvents.VehicleDestroyData __instance)
    {
        if (__instance.Vehicle == null || !Silent.Remove(__instance.Vehicle)) return true;
        Universe.DestroyVehicle(__instance.Vehicle, CrewDisposition.EndMission);
        return false;
    }

    /// <summary>Removes a vehicle that goes on as data, without KSA's "destroyed" (StarAnts too: VirtualAnts).</summary>
    public static void DestroySilently(Vehicle v)
    {
        Silent.Add(v);
        InputEvents.VehicleDestroyBuffer.Add(new InputEvents.VehicleDestroyData { Vehicle = v, Recovered = true });
    }

    /// <summary>A real satellite becomes data (far from everything the pilot sees or uses).</summary>
    public static VSat? Virtualize(Vehicle v)
    {
        try
        {
            CaptureTemplate(v);
            string part = "KJ_STARLINK_V3";
            foreach (Part p in v.Parts.Parts) if (!p.IsSubPart && (p.Template?.Id ?? "").StartsWith("KJ_STARLINK", StringComparison.Ordinal)) part = p.Template!.Id;
            var sv = v.Orbit.StateVectors;
            var vs = new VSat
            {
                Id = v.Id, PartId = part, MeanRadius = v.MeanRadius,
                Orbit = Orbit.CreateFromStateCci(v.Orbit.Parent, sv.StateTime, sv.PositionCci, sv.VelocityCci, v.Orbit.OrbitLineColor),
                ArgonUsedKg = SatelliteControl.ArgonUsedKg(v),
                Dir = SatelliteControl.DirOf(v) == SatelliteControl.BurnDir.Retrograde ? -1 : 1,
            };
            Silent.Add(v);
            InputEvents.VehicleDestroyBuffer.Add(new InputEvents.VehicleDestroyData { Vehicle = v, Recovered = true });
            Add(vs);
            return vs;
        }
        catch (Exception ex)
        {
            Log.Debug($"virtual constellation: '{v.Id}' could not be made virtual ({ex.Message})");
            return null;
        }
    }

    /// <summary>Names of satellites made real, still being created by KSA (not yet in the system).</summary>
    public static readonly HashSet<string> Materializing = new();
    private static readonly Dictionary<string, VSat> Pending = new();

    /// <summary>A virtual satellite becomes a real vehicle again, open (its animation set to the end before KSA builds it:
    /// no unfolding, nothing to load), in its service attitude.</summary>
    public static bool Materialize(VSat s)
    {
        try
        {
            PartTemplate? tpl = ModLibrary.Get<PartTemplate>(s.PartId) ?? ModLibrary.Get<PartTemplate>("KJ_STARLINK_V3");
            if (tpl == null) { Log.Warn($"virtual constellation: part '{s.PartId}' not found"); return false; }
            var part = new Part(tpl.Id, tpl);
            PartTree tree = part.CreateOwnTree();
            tree.ReinitializeDerivedValues();
            foreach (KeyframeAnimationModule an in tree.Modules.Get<KeyframeAnimationModule>())
            {
                float d = an.Shared.Duration;
                an.ApplySaveData(new KeyframeAnimationModule.SaveData { TimeGoal = d, TimeCurrent = d }, tree.States);
            }
            var parent = s.Orbit.Parent;
            var now = Universe.GetElapsedTime();
            var sv = s.Orbit.GetStateVectorsAt(now);
            var orbit = Orbit.CreateFromStateCci(parent, now, sv.PositionCci, sv.VelocityCci, s.Orbit.OrbitLineColor);
            var (b2cce, rates) = ServiceAttitude(parent, sv.PositionCci, sv.VelocityCci, s.Dir);
            Remove(s);
            Materializing.Add(s.Id);
            Pending[s.Id] = s;
            InputEvents.CreateVehicleBuffer.Add(new InputEvents.CreateVehicleData
            {
                System = Universe.CurrentSystem, Parent = parent, Id = s.Id, Body2Cce = b2cce, BodyRates = rates, Orbit = orbit, Root = tree.Root,
            });
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"virtual constellation: '{s.Id}' could not be made real ({ex.Message})");
            return false;
        }
    }

    /// <summary>Satellites to be flown as soon as KSA has made them real (FLY on a virtual one).</summary>
    private static readonly HashSet<string> FlyWhenReal = new();

    /// <summary>FLY: a real satellite is taken at once; a virtual one is made real first, and taken when KSA has it.</summary>
    public static void Fly(string id)
    {
        var v = Constellation.Real(id);
        if (v != null) { Control(v.Id); Universe.FollowInHoveredViewport(v); return; }
        var s = Find(id);
        if (s == null) { Log.Info($"virtual constellation: '{id}' not found to fly it"); return; }
        FlyWhenReal.Add(id);
        Materialize(s);
        Log.Info($"virtual constellation: '{id}' made real to fly it");
    }

    /// <summary>Satellites the camera goes to as soon as KSA has made them real (next vehicle, double click in the map).</summary>
    private static readonly HashSet<string> FocusWhenReal = new();

    /// <summary>As KSA's next vehicle / double click: the camera follows it (and takes control, as KSA does in the main
    /// view); a virtual one is made real first.</summary>
    public static void Focus(string id)
    {
        var v = Constellation.Real(id);
        if (v != null) { Universe.FollowInHoveredViewport(v); return; }
        var s = Find(id);
        if (s == null) return;
        FocusWhenReal.Add(id);
        Materialize(s);
    }

    /// <summary>KSA's next/previous vehicle only knows real vehicles: the order is the other vehicles as KSA has them, then
    /// every Starlink of the constellation, real or virtual, by name.</summary>
    private static List<string> _seekSats = new();
    private static Dictionary<string, int> _seekIndex = new();
    private static int _seekCount = -1;

    private static bool SeekPrefix(SeekDirection direction)
    {
        if (All.Count == 0) return true;
        try
        {
            var system = Universe.CurrentSystem;
            if (system == null) return true;
            // the sorted names are kept until the satellite count changes (12-13: a million names sorted on every key
            // press froze the game ~1 s each time)
            var order = new List<string>();
            foreach (Vehicle v in system.All.OfType<Vehicle>())
                if (!v.IsDisposed && !Constellation.TryParse(v.Id, out _, out _)) order.Add(v.Id);
            int satCount = All.Count + Materializing.Count;
            if (satCount != _seekCount || _seekSats.Count == 0)
            {
                _seekSats = Constellation.AllIds().Distinct().ToList();
                _seekSats.Sort(StringComparer.Ordinal);
                _seekIndex = new Dictionary<string, int>(_seekSats.Count);
                for (int k = 0; k < _seekSats.Count; k++) _seekIndex[_seekSats[k]] = k;
                _seekCount = satCount;
            }
            int others = order.Count;
            int total = others + _seekSats.Count;
            if (total == 0) return true;
            string? current = (Program.HoveredViewport.BaseCamera.Following as Vehicle)?.Id;
            int i = -1;
            if (current != null)
            {
                i = order.IndexOf(current);
                if (i < 0 && _seekIndex.TryGetValue(current, out int si)) i = others + si;
            }
            int step = direction == SeekDirection.Forward ? 1 : -1;
            int next = ((i < 0 ? 0 : i) + step + total) % total;
            string id = next < others ? order[next] : _seekSats[next - others];
            if (Constellation.TryParse(id, out _, out _)) Focus(id);
            else if (system.All.TryGet(id, out Astronomical? a)) Universe.FollowInHoveredViewport(a);
            return false;
        }
        catch (Exception ex) { Log.Debug($"virtual constellation: next vehicle failed ({ex.Message})"); return true; }
    }

    private static void Control(string id) =>
        AccessTools.Method(typeof(Universe), "ControlVehicle")?.Invoke(null, new object[] { id });

    /// <summary>Every frame: satellites KSA has just created get their virtual state back (open, settled, argon).</summary>
    public static void HandOver()
    {
        if (Pending.Count == 0) return;
        var system = Universe.CurrentSystem;
        if (system == null) return;
        foreach (var kv in new List<KeyValuePair<string, VSat>>(Pending))
        {
            if (!system.All.TryGet(kv.Key, out Astronomical? a) || a is not Vehicle v) continue;
            SatelliteControl.Restore(v, kv.Value.ArgonUsedKg, kv.Value.Dir < 0);
            if (FlyWhenReal.Remove(kv.Key)) { Control(kv.Key); Universe.FollowInHoveredViewport(v); }
            else if (FocusWhenReal.Remove(kv.Key)) Universe.FollowInHoveredViewport(v);
            Pending.Remove(kv.Key);
            Materializing.Remove(kv.Key);
        }
    }

    /// <summary>The service attitude (antenna face to the Earth, +Y along the track) as KSA's Body2Cce, turning with the orbit.</summary>
    public static (doubleQuat body2Cce, double3 rates) ServiceAttitude(IParentBody parent, double3 r, double3 v, int dir)
    {
        double3 rHat = double3.Normalize(r), hHat = double3.Normalize(double3.Cross(r, v));
        double3 yB = double3.Cross(hHat, rHat) * dir, zB = rHat, xB = double3.Cross(yB, zB);
        doubleQuat body2Cci = doubleQuat.CreateFromRotationMatrix(new double4x4(
            xB.X, xB.Y, xB.Z, 0.0, yB.X, yB.Y, yB.Z, 0.0, zB.X, zB.Y, zB.Z, 0.0, 0.0, 0.0, 0.0, 1.0));
        doubleQuat body2Cce = doubleQuat.Concatenate(body2Cci, doubleQuat.Inverse(parent.GetCce2Cci()));
        double n = v.Length() / r.Length();
        double3 w = hHat * n;
        return (body2Cce, new double3(double3.Dot(w, xB), double3.Dot(w, yB), double3.Dot(w, zB)));
    }

    // ---- when a satellite is real and when virtual

    /// <summary>Made real within this distance of the camera or the vehicle flown, made virtual beyond VirtualizeM (the
    /// gap stops one at the edge from switching back and forth). Beyond ~11 km a satellite is a few pixels anyway.</summary>
    public const double MaterializeM = 30_000, VirtualizeM = 50_000;
    /// <summary>Switches per frame at most (each is one vehicle created or removed by KSA).</summary>
    private const int MaxSwitchesPerFrame = 8;
    public static bool Enabled = true;
    private static double _policyAt;

    /// <summary>Kept real whatever the distance (a KittenCam feed looking through it...): name -> until (wall s).</summary>
    public static readonly Dictionary<string, double> KeepReal = new();

    /// <summary>For KittenCam (by reflection): the virtual satellites that carry cameras (the V3C part).</summary>
    public static List<string> CameraSatellites()
    {
        var list = new List<string>();
        foreach (var s in All) if (s.PartId.EndsWith("V3C", StringComparison.Ordinal)) list.Add(s.Id);
        list.Sort(StringComparer.Ordinal);
        return list;
    }

    /// <summary>For KittenCam (by reflection): keep this satellite real for that long - made real now if it is virtual
    /// (a feed or the main view looks through it).</summary>
    public static void Keep(string id, double seconds)
    {
        double until = Environment.TickCount64 / 1000.0 + seconds;
        KeepReal[id] = KeepReal.TryGetValue(id, out double u) ? Math.Max(u, until) : until;
        var s = Find(id);
        if (s != null) Materialize(s);
    }

    private static double3 CameraEcl()
    {
        try { return Program.GetCamera().PositionEcl; } catch { return double3.Zero; }
    }

    /// <summary>Every frame: hand over the ones KSA has just made real, thrust the virtual ones, and twice a second decide
    /// which satellites are real and which virtual.</summary>
    public static void Update()
    {
        using var __sw = new SlowWatch("virtual.update");
        HandOver();
        Thrust();
        if (!Enabled) return;
        double wall = Environment.TickCount64 / 1000.0;
        if (wall - _policyAt < 0.5) return;
        _policyAt = wall;
        var system = Universe.CurrentSystem;
        if (system == null) return;
        Vehicle? flown = Program.ControlledVehicle;
        double3 cam = CameraEcl();
        double3 flownEcl = flown != null && !flown.IsDisposed ? flown.GetPositionEcl() : cam;
        var now = Universe.GetElapsedTime();
        int switches = 0;
        // virtual -> real: near the camera or the vehicle flown. Found on all cores from the cached positions (12-13: a
        // million copied and worked out on one core twice a second was a ~120 ms hitch), made real here on the main thread
        Near.Clear();
        int count = All.Count;
        if (count > 20000 && Util.Config.Current.Starship.VirtualFastPath)
        {
            // a quarter of them each time (every 0.5 s): a satellite closing on the camera is found within 2 s (a million
            // at once was 20-29 ms twice a second)
            int quarter = (count + 3) / 4, q0 = _scanAt % count;
            _scanAt = (q0 + quarter) % count;
            var bag = new System.Collections.Concurrent.ConcurrentBag<VSat>();
            System.Threading.Tasks.Parallel.For(0, (quarter + 8191) / 8192, bi =>
            {
                int k1 = Math.Min(quarter, (bi + 1) * 8192);
                for (int k = bi * 8192; k < k1; k++)
                {
                    int i = (q0 + k) % count;
                    var s = All[i];
                    var parent = s.Orbit.Parent;
                    StateCci(s, now, out double3 pCciU, out _);
                    double3 ecl = pCciU.Transform(parent.GetCci2Cce()) + parent.GetPositionEcl();
                    double d = Math.Min((ecl - cam).Length(), (ecl - flownEcl).Length());
                    if (d < MaterializeM || KeepReal.TryGetValue(s.Id, out double keep) && keep > wall) bag.Add(s);
                }
            });
            Near.AddRange(bag);
        }
        else
        {
            foreach (var s in All)
            {
                var parent = s.Orbit.Parent;
                StateCci(s, now, out double3 pCciU, out _);
                double3 ecl = pCciU.Transform(parent.GetCci2Cce()) + parent.GetPositionEcl();
                double d = Math.Min((ecl - cam).Length(), (ecl - flownEcl).Length());
                if (d < MaterializeM || KeepReal.TryGetValue(s.Id, out double keep) && keep > wall) Near.Add(s);
            }
        }
        foreach (var s in Near)
        {
            if (switches >= MaxSwitchesPerFrame) break;
            if (Materialize(s)) switches++;
        }
        // real -> virtual: open and settled, not flown, not looked through, not being released, far from both
        foreach (Vehicle v in system.All.OfType<Vehicle>())
        {
            if (switches >= MaxSwitchesPerFrame) break;
            if (v.IsDisposed || v == flown || !Constellation.TryParse(v.Id, out _, out _)) continue;
            if (!SatelliteControl.IsReady(v) || SatelliteControl.KeptAwake(v)) continue;
            if (KeepReal.TryGetValue(v.Id, out double until)) { if (until > wall) continue; KeepReal.Remove(v.Id); }
            double3 ecl = v.GetPositionEcl();
            double d = Math.Min((ecl - cam).Length(), (ecl - flownEcl).Length());
            if (d < VirtualizeM) continue;
            if (Virtualize(v) != null) switches++;
        }
    }

    // ---- saved with the game (a reverted or reloaded game gets its own constellation back)

    private const string SaveFile = "KittenJeb_constellation.json";

    private sealed class Saved
    {
        public string Id { get; set; } = "";
        public string Part { get; set; } = "";
        public string Parent { get; set; } = "";
        public double T { get; set; }
        public double[] R { get; set; } = new double[3];
        public double[] V { get; set; } = new double[3];
        public double Argon { get; set; }
        public int Dir { get; set; } = 1;
    }

    public static void HookSaves(Harmony harmony)
    {
        try
        {
            var write = AccessTools.Method(typeof(UniverseData), nameof(UniverseData.WriteTo), new[] { typeof(System.IO.DirectoryInfo) });
            var load = AccessTools.Method(typeof(UncompressedSave), nameof(UncompressedSave.Load));
            if (write == null || load == null) { Log.Warn("virtual constellation: save hooks not found - virtual satellites are not saved"); return; }
            harmony.Patch(write, postfix: new HarmonyMethod(typeof(VirtualConstellation), nameof(WritePostfix)));
            harmony.Patch(load, prefix: new HarmonyMethod(typeof(VirtualConstellation), nameof(LoadPrefix)),
                postfix: new HarmonyMethod(typeof(VirtualConstellation), nameof(LoadPostfix)));
        }
        catch (Exception ex) { Log.Error("virtual constellation: save hooks failed", ex); }
    }

    private static void WritePostfix(System.IO.DirectoryInfo directory)
    {
        try
        {
            var list = new List<Saved>();
            var now = Universe.GetElapsedTime();
            // being made real (KSA has not created the vehicle yet): not in All and not in KSA's save - saved here
            var system = Universe.CurrentSystem;
            var pending = Pending.Values.Where(p => system == null || !system.All.TryGet(p.Id, out Astronomical _));
            foreach (var s in All.Concat(pending))
            {
                var sv = s.Orbit.GetStateVectorsAt(now);
                list.Add(new Saved
                {
                    Id = s.Id, Part = s.PartId, Parent = s.Orbit.Parent.Id, T = now.Seconds(),
                    R = new[] { sv.PositionCci.X, sv.PositionCci.Y, sv.PositionCci.Z },
                    V = new[] { sv.VelocityCci.X, sv.VelocityCci.Y, sv.VelocityCci.Z },
                    Argon = s.ArgonUsedKg, Dir = s.Dir,
                });
            }
            System.IO.File.WriteAllText(System.IO.Path.Combine(directory.FullName, SaveFile), System.Text.Json.JsonSerializer.Serialize(list));
            Log.Info($"virtual constellation: {list.Count} virtual satellite(s) saved with the game");
        }
        catch (Exception ex) { Log.Error("virtual constellation: saving failed", ex); }
    }

    private static void LoadPrefix() => Clear();

    private static void LoadPostfix(UncompressedSave __instance)
    {
        try
        {
            string path = System.IO.Path.Combine(__instance.Directory.FullName, SaveFile);
            if (!System.IO.File.Exists(path)) return;
            var list = System.Text.Json.JsonSerializer.Deserialize<List<Saved>>(System.IO.File.ReadAllText(path)) ?? new();
            var system = Universe.CurrentSystem;
            int n = 0;
            foreach (var x in list)
            {
                if (system == null || !system.All.TryGet(x.Parent, out Astronomical? a) || a is not IParentBody parent) continue;
                var t = UniverseTime.Zero + x.T;
                Add(new VSat
                {
                    Id = x.Id, PartId = x.Part, ArgonUsedKg = x.Argon, Dir = x.Dir,
                    Orbit = Orbit.CreateFromStateCci(parent, t, new double3(x.R[0], x.R[1], x.R[2]), new double3(x.V[0], x.V[1], x.V[2]), new byte4(255, 255, 255, 255)),
                });
                n++;
            }
            Log.Info($"virtual constellation: {n} virtual satellite(s) loaded with the game");
        }
        catch (Exception ex) { Log.Error("virtual constellation: loading failed", ex); }
    }

    // ---- thrust of virtual satellites (no vehicle, no teleport: the orbit itself changes)

    private static double _thrustAt = double.NaN;

    /// <summary>Every frame: virtual satellites firing climb or descend as the Hall spiral (as SatelliteControl.Spiral).</summary>
    public static void Thrust()
    {
        double now = KsaBridge.Now;
        double dt = double.IsNaN(_thrustAt) ? 0 : Math.Clamp(now - _thrustAt, 0, 86400);
        _thrustAt = now;
        if (dt <= 0) return;
        double acc = SatelliteControl.ThrustN * SatelliteControl.Thrusters / 2000.0;
        double burnKg = SatelliteControl.ThrustN * SatelliteControl.Thrusters / (SatelliteControl.IspS * 9.80665) * dt;
        var t = Universe.GetElapsedTime();
        foreach (var s in All)
        {
            if (s.Burn == 0) continue;
            if (s.ArgonUsedKg >= SatelliteControl.ArgonCapacityKg) { s.Burn = 0; continue; }
            s.Dir = s.Burn;
            var o = s.Orbit;
            double mu = o.Parent.Mu, a1 = o.SemiMajorAxis, v1 = Math.Sqrt(mu / a1);
            // only the push that is of use is made and paid for (12-25: a day of argon for every frame at x86400)
            double dv = Math.Min(acc * dt, SatelliteControl.DvTo(a1, s.TargetSma, s.Burn, mu));
            if (dv <= 0) continue;
            double v2 = s.Burn < 0 ? v1 + dv : v1 - dv;
            double a2 = mu / (v2 * v2);
            if (!double.IsNaN(s.TargetSma))
            {
                if (s.Burn > 0 && a2 > s.TargetSma) a2 = Math.Max(a1, s.TargetSma);
                if (s.Burn < 0 && a2 < s.TargetSma) a2 = Math.Min(a1, s.TargetSma);
            }
            var sv = o.GetStateVectorsAt(t);
            double3 rHat = double3.Normalize(sv.PositionCci), hHat = double3.Normalize(double3.Cross(sv.PositionCci, sv.VelocityCci));
            s.Orbit = Orbit.CreateFromStateCci(o.Parent, t, rHat * a2, double3.Cross(hHat, rHat) * Math.Sqrt(mu / a2), o.OrbitLineColor);
            s.ArgonUsedKg += burnKg * dv / (acc * dt);
        }
    }


    /// <summary>The glint profile of a real Starlink (KSA builds it from the vehicle's shape), shared by all virtual ones.</summary>
    public static DistantGlintReference? Glint;
    public static double TemplateRadius = double.NaN;

    // ---- KSA's distant renderer, private parts
    private static MethodInfo? _getViewportData, _glintMul, _glintAtm, _shadowExp;
    private static FieldInfo? _instances, _glints;
    private static bool _hooked;
    private static Func<DistantGlintReference, double, double3, double3, double, double, double, double>? GlintMul;
    private static Func<Camera, double3, double>? GlintAtm;
    private static Func<double, float>? ShadowExp;

    public static void Apply(Harmony harmony)
    {
        try
        {
            var t = typeof(StaticCelestialDistanceRendering);
            _getViewportData = AccessTools.Method(t, "GetViewportData");
            _glintMul = AccessTools.Method(t, "ComputeGlintMultiplier");
            _glintAtm = AccessTools.Method(t, "ComputeGlintAtmosphereTransmittance");
            _shadowExp = AccessTools.Method(t, "GetShadowExponent");
            _glints = AccessTools.Field(t, "DistantGlints");
            var vd = t.GetNestedType("ViewportData", BindingFlags.NonPublic);
            _instances = vd != null ? AccessTools.Field(vd, "InstancesDevice") : null;
            var upd = AccessTools.Method(t, nameof(StaticCelestialDistanceRendering.UpdateRenderData));
            if (_getViewportData == null || _glintMul == null || _glintAtm == null || _shadowExp == null || _instances == null || upd == null)
            {
                Log.Warn("virtual constellation: KSA distant renderer not found - virtual satellites are not drawn");
                return;
            }
            GlintMul = _glintMul.CreateDelegate<Func<DistantGlintReference, double, double3, double3, double, double, double, double>>();
            GlintAtm = _glintAtm.CreateDelegate<Func<Camera, double3, double>>();
            ShadowExp = _shadowExp.CreateDelegate<Func<double, float>>();
            harmony.Patch(upd, postfix: new HarmonyMethod(typeof(VirtualConstellation), nameof(RenderPostfix)));
            _hooked = true;
            var seek = AccessTools.Method(typeof(Universe), nameof(Universe.SeekNextVehicle));
            if (seek != null) harmony.Patch(seek, prefix: new HarmonyMethod(typeof(VirtualConstellation), nameof(SeekPrefix)));
            var create = AccessTools.Method(typeof(InputEvents.CreateVehicleData), nameof(InputEvents.CreateVehicleData.Apply));
            if (create != null) harmony.Patch(create, prefix: new HarmonyMethod(typeof(VirtualConstellation), nameof(CreatePrefix)));
            else Log.Warn("virtual constellation: CreateVehicleData.Apply not found - satellites made real will take the camera");
            var destroy = AccessTools.Method(typeof(InputEvents.VehicleDestroyData), nameof(InputEvents.VehicleDestroyData.Apply));
            if (destroy != null) harmony.Patch(destroy, prefix: new HarmonyMethod(typeof(VirtualConstellation), nameof(DestroyPrefix)));
            var lines = AccessTools.Method(typeof(Celestial), nameof(Celestial.OnPreRender), new[] { typeof(IViewport) });
            var ui = AccessTools.Method(typeof(CelestialSystem), nameof(CelestialSystem.OnDrawUi), new[] { typeof(IGameViewport) });
            if (lines != null) harmony.Patch(lines, postfix: new HarmonyMethod(typeof(VirtualConstellation), nameof(LinesPostfix)));
            else Log.Warn("virtual constellation: Celestial.OnPreRender not found - no orbit lines for virtual satellites");
            if (ui != null) harmony.Patch(ui, postfix: new HarmonyMethod(typeof(VirtualConstellation), nameof(MarkersPostfix)));
            else Log.Warn("virtual constellation: CelestialSystem.OnDrawUi not found - no map markers for virtual satellites");
            Log.Info("virtual constellation: drawing hooked");
        }
        catch (Exception ex)
        {
            Log.Error("virtual constellation: hooking failed", ex);
        }
    }

    /// <summary>Takes the glint profile and size of a real Starlink (once one exists).</summary>
    public static void CaptureTemplate(Vehicle real)
    {
        if (Glint != null) return;
        try
        {
            var coll = _glints?.GetValue(null);
            var find = coll?.GetType().GetMethod("Find", new[] { typeof(KeyHash) });
            if (real.DistantGlintHash is KeyHash h && find?.Invoke(coll, new object[] { h }) is DistantGlintReference g)
            {
                Glint = g;
                TemplateRadius = real.MeanRadius;
                Log.Info($"virtual constellation: glint and size ({real.MeanRadius:0.0} m) taken from '{real.Id}'");
            }
        }
        catch (Exception ex) { Log.Debug($"virtual constellation: glint capture failed ({ex.Message})"); }
    }

    // ---- drawing

    private static readonly List<StaticCelestialDistanceRendering.InstanceData> Batch = new();
    private static readonly List<List<StaticCelestialDistanceRendering.InstanceData>> BlockLists = new();
    private static bool _parallelFailed;

    /// <summary>
    /// After KSA's own pass: the virtual satellites, with KSA's formula (UpdateRenderData): only in front of the camera and
    /// under 6 px (bigger, a real model would be expected - those are materialized), shadow factor from the Sun direction,
    /// apparent size x3 (KSA's vehicle minimum), the glint multiplier, nothing in the Earth's shadow.
    /// </summary>
    private static void RenderPostfix(IViewport viewport, int frameIndex)
    {
        try { VirtualComms.DrawLaserTubes(viewport, frameIndex); } catch { }   // the beams as tubes in the scene (real satellites too)
        if (!_hooked || All.Count == 0) return;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        LogTimes();
        try
        {
            Camera camera = viewport.GetCamera();
            double3 fwd = camera.GetForwardEcl(), right = camera.GetRightEcl(), up = camera.GetUpEcl(), camPos = camera.PositionEcl;
            bool glints = GameSettings.ShowDistantGlints() && Glint != null;
            bool shadows = GameSettings.ShowSkyboxShadows();
            var sun = Universe.WorldSun;
            double3 sunEgo = sun != null ? camera.GetPositionEgo(sun) : double3.Zero;
            double3 sunEcl = sun != null ? sun.GetPositionEcl() : double3.Zero;
            var now = Universe.GetElapsedTime();
            Batch.Clear();
            double r0 = double.IsNaN(TemplateRadius) ? 24 : TemplateRadius;
            float shadowExp = ShadowExp!(r0);
            double sizeScale = Math.Clamp(10.0 * Math.Pow(r0 / 6371000.0, Math.Log(10.0) / Math.Log(11.209)), 3, 30);
            RefreshCache(now);
            int count = All.Count;
            // one satellite -> its sprite, or nothing
            bool Sprite(VSat s, out StaticCelestialDistanceRendering.InstanceData inst)
            {
                inst = default;
                var parent = s.Orbit.Parent;
                StateCci(s, now, out double3 pCci, out double3 vCci);
                doubleQuat cci2cce = parent.GetCci2Cce();
                double3 parentEcl = parent.GetPositionEcl();
                double3 posEcl = pCci.Transform(cci2cce) + parentEcl;
                double3 ego = posEcl - camPos;
                if (double3.Dot(ego, fwd) < 0) return false;
                // off the screen: nothing more to work out (the glint is the dearest part; a million, 12-13)
                if (!camera.IsPointWithinFov(ego)) return false;
                double dist = ego.Length();
                // far ones thinned (a million: the sky stays as full, each kept one a little brighter)
                int thin = count <= 200_000 ? 0 : dist > 3_000_000 ? 3 : dist > 1_000_000 ? 1 : 0;
                if (thin != 0 && (s.Id.GetHashCode() & thin) != 0) return false;
                double px = camera.GetObjectDiameterPixels(2 * r0, dist);
                if (px > 6) return false;
                double spriteMul = StaticCelestialDistanceRendering.SpriteSphereBlend(px).spriteMul;
                px = Math.Max(px, 1.0) * sizeScale * spriteMul;
                double3 dirN = posEcl.NormalizeOrZero();
                float shade = 1f - (float)Math.Clamp(double3.Dot(fwd, -dirN), 0.0, 1.0);
                shade = MathF.Pow(shade, shadowExp);
                if (glints)
                {
                    // the attitude in service: antenna face (-Z) to the Earth, the push (+Y) along the track
                    double3 rHat = double3.Normalize(pCci), hHat = double3.Normalize(double3.Cross(pCci, vCci));
                    double3 yB = double3.Cross(hHat, rHat) * s.Dir, zB = rHat, xB = double3.Cross(yB, zB);
                    double3 bx = xB.Transform(cci2cce), by = yB.Transform(cci2cce);
                    double a1 = Math.Atan2(double3.Dot(right, bx), double3.Dot(fwd, bx)), a2 = Math.Atan2(double3.Dot(right, by), double3.Dot(up, by));
                    double ang = (a1 + a2) % (2 * Math.PI);
                    if (ang < 0) ang += 2 * Math.PI;
                    double atm = GlintAtm!(camera, ego);
                    px *= GlintMul!(Glint!, ang * 180 / Math.PI, ego, sunEgo, shade, dist, atm);
                }
                if (px <= 0) return false;
                if (thin == 1) px *= 1.41; else if (thin == 3) px *= 2.0;
                if (shadows && InEarthShadow(posEcl, sunEcl, parentEcl, parent.MeanRadius)) return false;
                inst = new StaticCelestialDistanceRendering.InstanceData { PositionEgo = float3.Pack(in ego), Color = new float3(shade, shade, shade), ScalePixel = (float)px };
                return true;
            }
            if (Util.Config.Current.Starship.VirtualFastPath && count > 20000 && !_parallelFailed)
            {
                // on all cores: one list per block, joined in order
                int blocks = (count + 8191) / 8192;
                while (BlockLists.Count < blocks) BlockLists.Add(new List<StaticCelestialDistanceRendering.InstanceData>());
                try
                {
                    System.Threading.Tasks.Parallel.For(0, blocks, bi =>
                    {
                        var l = BlockLists[bi]; l.Clear();
                        int i1 = Math.Min(count, (bi + 1) * 8192);
                        for (int i = bi * 8192; i < i1; i++)
                            if (Sprite(All[i], out var inst)) l.Add(inst);
                    });
                    for (int bi = 0; bi < blocks; bi++) Batch.AddRange(BlockLists[bi]);
                }
                catch (Exception ex)
                {
                    _parallelFailed = true;
                    Log.Warn($"virtual constellation: parallel drawing failed ({ex.InnerException?.Message ?? ex.Message}) - one core from now on");
                    Batch.Clear();
                    foreach (var s in All) if (Sprite(s, out var inst)) Batch.Add(inst);
                }
            }
            else
            {
                foreach (var s in All) if (Sprite(s, out var inst)) Batch.Add(inst);
            }
            if (Batch.Count == 0) return;
            var vd = _getViewportData!.Invoke(null, new object[] { viewport });
            var arr = (Array)_instances!.GetValue(vd)!;
            var dv = arr.GetValue(frameIndex) as KSA.Rendering.DeviceVector;
            dv?.Add(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(Batch)));
        }
        catch (Exception ex)
        {
            Log.Debug($"virtual constellation: drawing failed ({ex.Message})");
        }
        finally { Timed(ref _msRender, t0); }
    }

    /// <summary>A far point of somebody else's (the rideshare satellites), as those above but without the glint. null: too faint.</summary>
    internal static StaticCelestialDistanceRendering.InstanceData? Point(Camera camera, double3 ego, double3 ecl, double3 fwd, double radius, double px)
    {
        if (!_hooked) return null;
        double k = Math.Clamp(10.0 * Math.Pow(radius / 6371000.0, Math.Log(10.0) / Math.Log(11.209)), 3, 30), q = Math.Max(px, 1.0) * k * StaticCelestialDistanceRendering.SpriteSphereBlend(px).spriteMul;
        if (q <= 0) return null;
        float shade = MathF.Pow(1f - (float)Math.Clamp(double3.Dot(fwd, -ecl.NormalizeOrZero()), 0.0, 1.0), ShadowExp!(radius));
        return new StaticCelestialDistanceRendering.InstanceData { PositionEgo = float3.Pack(in ego), Color = new float3(shade, shade, shade), ScalePixel = (float)q };
    }
    internal static void AddPoints(IViewport viewport, int frameIndex, List<StaticCelestialDistanceRendering.InstanceData> l)
    {
        if (!_hooked || l.Count == 0) return;
        var arr = (Array)_instances!.GetValue(_getViewportData!.Invoke(null, new object[] { viewport }))!;
        (arr.GetValue(frameIndex) as KSA.Rendering.DeviceVector)?.Add(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(l)));
    }

    // ---- the map: orbit lines and markers, as KSA draws them for a vehicle that is not flown

    private sealed class Line
    {
        public Orbit Orbit = null!;
        public double SeenAt;
    }

    /// <summary>One line per distinct orbit: satellites in the same plane at the same height draw the same ellipse (a
    /// train of 58 is one line), so it is drawn once. Key: orbit normal to ~0.1 deg, semi-major axis to 2 km,
    /// eccentricity to 0.002.</summary>
    private static readonly Dictionary<(int, int, int, int, int), Line> Lines = new();
    private static readonly HashSet<Line> DrawnLines = new();
    private static readonly Dictionary<(int, int, int, int, int), int> PerLineCopy = new();
    private static double _perLineAt;
    private static readonly Dictionary<object, (List<Line> Lines, double At, int Count)> LineSets = new();
    private static double _linesPrunedAt, _parentsAt;
    private static readonly HashSet<object> Parents = new();
    /// <summary>Time spent (ms) in the drawing of the virtual ones, logged every 5 s (PERF VIRT).</summary>
    private static double _msRender, _msLines, _msMarkers, _timedAt;
    private static int _timedFrames;

    private static void Timed(ref double acc, long t0)
    {
        acc += (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
    }

    private static void LogTimes()
    {
        _timedFrames++;
        double wall = Environment.TickCount64 / 1000.0;
        if (wall - _timedAt < 5) return;
        if (_timedFrames > 0 && _timedAt > 0)
            Log.Info($"PERF VIRT {All.Count} sats: render {_msRender / _timedFrames:0.00} ms, lines {_msLines / _timedFrames:0.00} ms ({Lines.Count} lines), markers {_msMarkers / _timedFrames:0.00} ms per frame");
        _timedAt = wall; _timedFrames = 0; _msRender = _msLines = _msMarkers = 0;
    }

    private static (int, int, int, int, int) KeyOf(Orbit o)
    {
        var sv = o.GetStateVectorsAt(Universe.GetElapsedTime());
        double3 h = double3.Normalize(double3.Cross(sv.PositionCci, sv.VelocityCci));
        return ((int)Math.Round(h.X * 500), (int)Math.Round(h.Y * 500), (int)Math.Round(h.Z * 500),
            (int)Math.Round(o.SemiMajorAxis / 2000), (int)Math.Round(o.Eccentricity * 500));
    }

    /// <summary>After a body's own lines (Celestial.OnPreRender): the orbits of its virtual satellites, with the rules and
    /// colour of a vehicle not flown (FlightPlan.AddLineInstances: ShouldDrawUiOrLines on the body, InactiveColor).</summary>
    private static void LinesPostfix(Celestial __instance, IViewport inViewport)
    {
        if (Program.DrawUI) try { Rideshare.RideDraw.Lines(__instance, inViewport); } catch (Exception ex) { Log.Debug($"rideshare lines: {ex.Message}"); }
        if (All.Count == 0 || !Program.DrawUI) return;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            double wall = Environment.TickCount64 / 1000.0;
            if (wall - _parentsAt > 1)
            {
                _parentsAt = wall;
                Parents.Clear();
                foreach (var x in All) Parents.Add(x.Orbit.Parent);
            }
            if (!Parents.Contains(__instance)) return;
            DrawnLines.Clear();
            byte4 color = FlightPlan.InactiveColor;
            // the distinct lines of this body: gathered from every satellite every 2 s (a million: every frame was 25-39 ms)
            if (!LineSets.TryGetValue(__instance, out var set) || wall - set.At > 2 || set.Count != All.Count)
            {
                var list = new List<Line>();
                var seen = new HashSet<Line>();
                foreach (var s in All)
                {
                    if (!ReferenceEquals(s.Orbit.Parent, __instance)) continue;
                    if (!ReferenceEquals(s.LineOrbit, s.Orbit)) { s.LineKey = KeyOf(s.Orbit); s.LineOrbit = s.Orbit; }
                    if (!Lines.TryGetValue(s.LineKey, out var l0))
                    {
                        s.Orbit.UpdateCachedPoints(UpdateTaskUtils.GenerateSpacedPoints(s.Orbit));
                        Lines[s.LineKey] = l0 = new Line { Orbit = s.Orbit };
                    }
                    if (seen.Add(l0)) list.Add(l0);
                }
                LineSets[__instance] = set = (list, wall, All.Count);
            }
            // at most ~600 lines drawn (an even share of them): more is a solid sheet anyway
            int lstep = Math.Max(1, (set.Lines.Count + 599) / 600);
            for (int li = 0; li < set.Lines.Count; li++)
            {
                var line = set.Lines[li];
                line.SeenAt = wall;
                if (li % lstep != 0 || !DrawnLines.Add(line)) continue;
                if (!Astronomical.ShouldDrawUiOrLines((Astronomical)__instance, inViewport, line.Orbit)) continue;
                line.Orbit.DrawLines(inViewport, Double3Ex.NaN, UniverseTime.Zero, color, TrueAnomaly.NaN, TrueAnomaly.NaN,
                    joinEnds: true, bypassVisibilityCheck: false, fadeOpacity: true, Orbit.DangerDisplay.None);
            }
            if (wall - _linesPrunedAt > 5)
            {
                _linesPrunedAt = wall;
                foreach (var kv in Lines.Where(kv => wall - kv.Value.SeenAt > 5).ToList())
                {
                    kv.Value.Orbit.ReleaseCachedPoints();
                    Lines.Remove(kv.Key);
                }
            }
        }
        catch (Exception ex) { Log.Debug($"virtual constellation: orbit lines failed ({ex.Message})"); }
        finally { Timed(ref _msLines, t0); }
    }

    private static readonly Dictionary<(int, int, int, int, int), int> PerLine = new();
    private static readonly HashSet<(int, int, int, int, int)> Labelled = new();

    /// <summary>After KSA's labels (CelestialSystem.OnDrawUi), in the map. Thousands of names hid the planet, so: each
    /// virtual satellite is a dot (none behind the planet), each orbit gets one label at its first satellite in view
    /// ("Starlink3-91 x140": group and how many share that orbit), and the satellite under the mouse gets KSA's square and
    /// its full name.</summary>
    private static void MarkersPostfix(IGameViewport inViewport)
    {
        if (inViewport.Mode != CameraMode.Map || !GameSettings.ShowCelestialNames()) return;
        try { Rideshare.RideDraw.Markers(inViewport); } catch (Exception ex) { Log.Debug($"rideshare markers: {ex.Message}"); }
        if (All.Count == 0) return;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            var drawList = ImGuiHelper.GetOverlayDrawList(inViewport);
            Camera camera = inViewport.GetCamera();
            float2 origin = inViewport.Position;
            double3 camPos = camera.PositionEcl;
            float pad = MathF.Max(inViewport.Size.Y * 0.005f, 8f);
            float2 mouse = ImGui.GetMousePos();
            var now = Universe.GetElapsedTime();
            PerLine.Clear();
            Labelled.Clear();
            double wallM = Environment.TickCount64 / 1000.0;
            if (All.Count <= 100_000 || wallM - _perLineAt > 2 || PerLineCopy.Count == 0)
            {
                _perLineAt = wallM;
                foreach (var s in All)
                {
                    if (!ReferenceEquals(s.LineOrbit, s.Orbit)) { s.LineKey = KeyOf(s.Orbit); s.LineOrbit = s.Orbit; }
                    PerLine[s.LineKey] = PerLine.TryGetValue(s.LineKey, out int n) ? n + 1 : 1;
                }
                PerLineCopy.Clear();
                foreach (var kv in PerLine) PerLineCopy[kv.Key] = kv.Value;
            }
            else foreach (var kv in PerLineCopy) PerLine[kv.Key] = kv.Value;
            int mstep = Math.Max(1, (All.Count + 99_999) / 100_000);
            byte4 dot = byte4.Pack(new float4(255f, 255f, 255f, 200f), Pack.Float.Round);
            byte4 label = byte4.Pack(new float4(200f, 200f, 200f, 255f), Pack.Float.Round);
            VSat? hovered = null;
            float2 hoveredAt = default;
            float best = pad * pad;
            for (int mi = 0; mi < All.Count; mi += mstep)
            {
                var s = All[mi];
                var parent = s.Orbit.Parent;
                double3 parentEcl = parent.GetPositionEcl();
                StateCci(s, now, out double3 pCciM, out _);
                double3 posEcl = pCciM.Transform(parent.GetCci2Cce()) + parentEcl;
                double3 ego = posEcl - camPos;
                if (!camera.IsPointWithinFov(ego)) continue;
                if (InEarthShadow(posEcl, camPos, parentEcl, parent.MeanRadius)) continue;     // behind the planet
                float2 screen = origin + camera.EgoToScreen(ego);
                if (float.IsNaN(screen.X) || float.IsNaN(screen.Y)) continue;
                drawList.AddRectFilled(screen - new float2(1.5f), screen + new float2(1.5f), dot);
                if (Labelled.Add(s.LineKey))
                {
                    int dash = s.Id.LastIndexOf('-');
                    string group = dash > 0 ? s.Id.Substring(0, dash) : s.Id;
                    ImGuiHelper.DrawTextOnScreen(drawList, screen + new float2(8f, -7f), $"{group} x{PerLine[s.LineKey]}", label);
                }
                float dx = screen.X - mouse.X, dy = screen.Y - mouse.Y, d2 = dx * dx + dy * dy;
                if (d2 < best) { best = d2; hovered = s; hoveredAt = screen; }
            }
            if (hovered != null)
            {
                byte4 c = byte4.Pack(new float4(255f, 255f, 0f, 255f), Pack.Float.Round);
                drawList.AddRect(hoveredAt - new float2(pad), hoveredAt + new float2(pad), c);
                ImGuiHelper.DrawTextOnScreen(drawList, hoveredAt + new float2(15f, 0f), hovered.Id, c);
                ImGuiHelper.DrawTextOnScreen(drawList, hoveredAt + new float2(15f, 15f), "Double click to focus camera", label);
                if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) Focus(hovered.Id);
            }
        }
        catch (Exception ex) { Log.Debug($"virtual constellation: map markers failed ({ex.Message})"); }
        finally { Timed(ref _msMarkers, t0); }
    }

    /// <summary>As KSA's IsOccluded: the ray from the Sun (or the camera) to the satellite passes through the planet first.</summary>
    internal static bool InEarthShadow(double3 posEcl, double3 sunEcl, double3 parentEcl, double parentRadius)
    {
        double3 d = posEcl - sunEcl;
        double len = d.Length();
        if (len < 1) return false;
        double3 u = d / len;
        double3 oc = parentEcl - sunEcl;
        double tc = double3.Dot(oc, u);
        if (tc < 0 || tc > len) return false;
        double3 closest = sunEcl + u * tc;
        double miss2 = (parentEcl - closest).LengthSquared();
        if (miss2 > parentRadius * parentRadius) return false;
        double th = Math.Sqrt(parentRadius * parentRadius - miss2);
        return tc - th < len;
    }
}
