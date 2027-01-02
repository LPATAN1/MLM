using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// The StarAnts and the cargo lift saved with the game (user 11-06: "si guardo la partida todo queda bien"). KSA saves the vehicles themselves (units, crates, the ship, its lift's clip,
/// the batteries); this file keeps what lives only in the mod: the teams at work and their crates (any stage, a crate on its way or half set down), each unit's wheel height and its
/// order, where crates were set down, how many units are still aboard and the lift's own sequence. Beside KSA's save, as the virtual constellation is.
/// </summary>
internal static class StarAntSave
{
    private const string SaveFile = "KittenJeb_starants.json";

    private sealed class AntRow
    {
        public string Id { get; set; } = "";
        public double Ride { get; set; }
        public double RideGoal { get; set; }
        public double[]? Order { get; set; }
    }

    private sealed class DownRow
    {
        public string Crate { get; set; } = "";
        public double[] At { get; set; } = new double[3];
        public double[] Up { get; set; } = new double[3];
        public double[] Y { get; set; } = new double[3];
    }

    private sealed class File
    {
        public CargoLift.SavedLift Lift { get; set; } = new();                  // the first ship's: all there was before 12-24
        public List<CargoLift.SavedLift>? Lifts { get; set; }                     // every cargo ship's
        public List<AntRow> Ants { get; set; } = new();
        public List<Dictionary<string, JsonElement>> Jobs { get; set; } = new();
        public List<DownRow> Down { get; set; } = new();
        public List<OptimusCrate.Saved> Crates { get; set; } = new();
        public List<Optimus.Saved> Robots { get; set; } = new();
        public global::KittenJeb.Game.Base.BaseWorld.Saved? Base { get; set; }
        public global::KittenJeb.Game.Sci.SciWorld.Saved? Sci { get; set; }
        public global::KittenJeb.Game.Rover.RoverCargo.Saved? Rovers { get; set; }
        /// <summary>The company's money (Econ.Money.Saved), written apart: whatever goes wrong with it, the colony is saved.</summary>
        public JsonElement? Econ { get; set; }
    }

    private static readonly HashSet<string> KnownIds = new();
    private static File? _pending;
    private static int _waitFrames;

    /// <summary>A unit that was in the saved game: its battery is what it was, not a new unit's full one.</summary>
    public static bool Known(string id) => KnownIds.Contains(id);

    public static void Hook(Harmony harmony)
    {
        try
        {
            var write = AccessTools.Method(typeof(UniverseData), nameof(UniverseData.WriteTo), new[] { typeof(System.IO.DirectoryInfo) });
            var load = AccessTools.Method(typeof(UncompressedSave), nameof(UncompressedSave.Load));
            if (write == null || load == null) { Log.Warn("StarAnt save: hooks not found - the teams are not saved"); return; }
            harmony.Patch(write, postfix: new HarmonyMethod(typeof(StarAntSave), nameof(WritePostfix)));
            harmony.Patch(load, prefix: new HarmonyMethod(typeof(StarAntSave), nameof(LoadPrefix)), postfix: new HarmonyMethod(typeof(StarAntSave), nameof(LoadPostfix)));
        }
        catch (Exception ex) { Log.Error("StarAnt save: hooks failed", ex); }
    }

    private static double[] A(double3 v) => new[] { v.X, v.Y, v.Z };
    private static double3 V(double[] a) => new(a[0], a[1], a[2]);

    // ------------------------------------------------------------------ writing
    private static void WritePostfix(System.IO.DirectoryInfo directory)
    {
        try
        {
            var lifts = CargoLift.SaveAll();
            var f = new File { Lift = lifts.FirstOrDefault() ?? new(), Lifts = lifts, Crates = OptimusCrate.SaveAll(), Robots = Optimus.SaveAll(), Base = global::KittenJeb.Game.Base.BaseWorld.Save(), Sci = global::KittenJeb.Game.Sci.SciWorld.Save(), Rovers = Rover.RoverCargo.Save() };
            if (Universe.CurrentSystem != null)
                foreach (Vehicle u in Universe.CurrentSystem.All.OfType<Vehicle>())
                {
                    if (u is KittenEva || u.IsDisposed || !StarAnt.Is(u)) continue;
                    f.Ants.Add(new AntRow { Id = u.Id, Ride = StarAnt.RideOf(u), RideGoal = StarAnt.RideGoalOf(u), Order = StarAnt.OrderOf(u) is double3 o ? A(o) : null });
                }
            foreach (StarAntCarry.Job j in StarAntCarry.Jobs) f.Jobs.Add(Pack(j));
            foreach (var (crate, d) in StarAntCarry.SetDownAt)
                if (!crate.IsDisposed) f.Down.Add(new DownRow { Crate = crate.Id, At = A(d.at), Up = A(d.up), Y = A(d.y) });
            try { f.Econ = JsonSerializer.SerializeToElement(Econ.Money.S); } catch (Exception ex) { Log.Error("money: not saved", ex); }
            System.IO.File.WriteAllText(System.IO.Path.Combine(directory.FullName, SaveFile), JsonSerializer.Serialize(f));
            Log.Info($"StarAnt save: {f.Ants.Count} unit(s), {f.Jobs.Count} team(s), {f.Down.Count} crate(s) set down, {lifts.Count} cargo ship(s), aboard {string.Join(", ", lifts.Select(l => $"{2 - l.Out} crate(s) + {l.Aboard} units"))}");
        }
        catch (Exception ex) { Log.Error("StarAnt save: writing failed", ex); }
    }

    // the Job's clocks are the wall clock (Environment.TickCount64): saved as ages, so the give-up timers carry on from where they were
    private static readonly HashSet<string> WallClock = new() { "Started", "TurnAt", "CheckAt", "LogAt" };
    private static double Now => Environment.TickCount64 / 1000.0;

    private static Dictionary<string, JsonElement> Pack(StarAntCarry.Job j)
    {
        var d = new Dictionary<string, object?>();
        foreach (FieldInfo fi in typeof(StarAntCarry.Job).GetFields(BindingFlags.Public | BindingFlags.Instance))
        {
            object? v = fi.GetValue(j);
            d[fi.Name] = v switch
            {
                double x when WallClock.Contains(fi.Name) => Now - x,
                double3 x => A(x),
                double3[] xs => xs.Select(A).ToArray(),
                Vehicle x => x.Id,
                Vehicle[] xs => xs.Select(x => x.Id).ToArray(),
                StarAntCarry.Stage s => (int)s,
                _ => v,
            };
        }
        return JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(d))!;
    }

    // ------------------------------------------------------------------ loading
    /// <summary>With the vehicle editor open the game refuses to load (UncompressedSave.Load): then nothing of ours may change either (12-25).</summary>
    internal static bool Refused(bool editorOpen) { _refused = editorOpen; return editorOpen; }
    private static bool _refused;

    private static void LoadPrefix()
    {
        if (Refused(Program.IsEditorOpen)) { Log.Info("StarAnt save: not loaded, the vehicle editor is open"); return; }
        _pending = null;
        Econ.Money.BeginLoad();
        KnownIds.Clear();
        StarAntCarry.Jobs.Clear();
        StarAntCarry.SetDownAt.Clear();
        CargoLift.ResetForLoad();
        StarAntRail.Reset();
        OptimusCrate.ResetForLoad();
        Optimus.ResetForLoad();
        Base.BaseWorld.ResetForLoad();
        Sci.SciWorld.ResetForLoad();
        Rover.RoverCargo.ResetForLoad();
    }

    private static void LoadPostfix(UncompressedSave __instance)
    {
        if (_refused) return;
        try
        {
            string path = System.IO.Path.Combine(__instance.Directory.FullName, SaveFile);
            if (!System.IO.File.Exists(path)) return;
            _pending = JsonSerializer.Deserialize<File>(System.IO.File.ReadAllText(path));
            _waitFrames = 0;
            // at once: which crate is which (Cargo.IsSupply) is asked from the vehicles' first frame
            try { if (_pending?.Econ is { ValueKind: JsonValueKind.Object } e) Econ.Money.Load(e.Deserialize<Econ.Money.Saved>()); } catch (Exception ex) { Log.Error("money: not read, starting again", ex); Econ.Money.BeginLoad(); }
            if (_pending != null) foreach (AntRow a in _pending.Ants) KnownIds.Add(a.Id);
            Log.Info($"StarAnt save: read ({_pending?.Ants.Count} unit(s), {_pending?.Jobs.Count} team(s)), applied once the vehicles are there");
        }
        catch (Exception ex) { Log.Error("StarAnt save: reading failed", ex); }
    }

    /// <summary>Once a frame: the saved state put back as soon as the game's vehicles exist (a few frames after the load; 10 s at most, then what can be found).</summary>
    public static void ApplyPending()
    {
        File? f = _pending;
        if (f == null || Universe.CurrentSystem == null) return;
        var all = new Dictionary<string, Vehicle>();
        foreach (Vehicle k in Universe.CurrentSystem.All.OfType<Vehicle>()) if (!k.IsDisposed) all[k.Id] = k;
        Vehicle? ById(string id) => all.TryGetValue(id, out Vehicle? v) ? v : null;
        bool allThere = f.Ants.All(a => all.ContainsKey(a.Id)) && f.Down.All(d => all.ContainsKey(d.Crate)) && (f.Lift.Ship == null || all.ContainsKey(f.Lift.Ship)) && (f.Lifts == null || f.Lifts.All(l => l.Id == null || all.ContainsKey(l.Id)));
        if (!allThere && ++_waitFrames < 600) return;
        _pending = null;
        try
        {
            OptimusCrate.LoadAll(f.Crates, ById);
            Optimus.LoadAll(f.Robots, ById);
            Base.BaseWorld.Load(f.Base);
            CargoLift.LoadAll(f.Lifts, f.Lift, ById);            // after the sites: the supply container is one
            Sci.SciWorld.Load(f.Sci);
            Rover.RoverCargo.Load(f.Rovers);
            foreach (AntRow a in f.Ants)
            {
                if (ById(a.Id) is not Vehicle u) continue;
                StarAnt.SetRideNow(u, a.Ride, a.RideGoal);
                if (a.Order != null) StarAnt.Order(u, V(a.Order));
            }
            foreach (DownRow d in f.Down)
                if (ById(d.Crate) is Vehicle c) StarAntCarry.SetDownAt[c] = (V(d.At), V(d.Up), V(d.Y));
            int teams = 0;
            foreach (var row in f.Jobs)
                if (Unpack(row, ById) is StarAntCarry.Job j) { StarAntCarry.Jobs.Add(j); teams++; }
            Log.Info($"StarAnt save: back as saved: {f.Ants.Count(a => all.ContainsKey(a.Id))} unit(s), {teams} of {f.Jobs.Count} team(s), {f.Down.Count} crate(s) set down, cargo ships: {string.Join(", ", CargoLift.Ships().Select(s => $"'{s.Id}' {2 - CargoLift.CratesOut(s)} crate(s) + {CargoLift.AntsAboard(s)} units aboard"))}{(allThere ? "" : " (some vehicles missing)")}");
        }
        catch (Exception ex) { Log.Error("StarAnt save: putting it back failed", ex); }
    }

    private static StarAntCarry.Job? Unpack(Dictionary<string, JsonElement> row, Func<string, Vehicle?> byId)
    {
        var j = new StarAntCarry.Job();
        foreach (FieldInfo fi in typeof(StarAntCarry.Job).GetFields(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!row.TryGetValue(fi.Name, out JsonElement e) || e.ValueKind == JsonValueKind.Null) continue;
            Type t = fi.FieldType;
            object? v;
            if (t == typeof(double)) v = WallClock.Contains(fi.Name) ? Now - e.GetDouble() : e.GetDouble();
            else if (t == typeof(bool)) v = e.GetBoolean();
            else if (t == typeof(int)) v = e.GetInt32();
            else if (t == typeof(StarAntCarry.Stage)) v = (StarAntCarry.Stage)e.GetInt32();
            else if (t == typeof(double3)) v = V(e.Deserialize<double[]>()!);
            else if (t == typeof(double[])) v = e.Deserialize<double[]>();
            else if (t == typeof(double3[])) v = e.Deserialize<double[][]>()!.Select(V).ToArray();
            else if (t == typeof(Vehicle)) { v = byId(e.GetString()!); if (v == null) return null; }
            else if (t == typeof(Vehicle[]))
            {
                var ids = e.Deserialize<string[]>()!;
                var vs = ids.Select(byId).ToArray();
                if (vs.Any(x => x == null)) return null;
                v = vs!;
            }
            else continue;
            fi.SetValue(j, v);
        }
        return j.Ants.Length > 0 ? j : null;
    }
}
