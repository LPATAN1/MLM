using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using HarmonyLib;
using KittenJeb.Core.Guidance;
using KittenJeb.Modules;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// The landings under way, saved with the game in a file of their own beside it, and gone on with by themselves after the load (user 12-27: "cuando cargo una partida con un vehiculo que
/// tenia ordes como aterrizar los pierde"). What the guidance and its module had in their heads goes with it (StateMemo), so it flies on as if nobody had saved; and where each vehicle
/// was launched from, which a load forgot too.
/// </summary>
internal static class FlightMemo
{
    private const string SaveFile = "KittenJeb_flights.json";
    /// <summary>A memory this old (s of the game) is of another moment: only its target counts.</summary>
    private const double Stale = 5;

    internal sealed class Row
    {
        public string Id { get; set; } = "";
        public double Time { get; set; }
        public double[]? Site { get; set; }
        public bool Landing { get; set; }
        public double? StartsAt { get; set; }
        public string Mode { get; set; } = "";
        public double Lat { get; set; }
        public double Lon { get; set; }
        public string Target { get; set; } = "";
        public string Picked { get; set; } = "";
        public string Tower { get; set; } = "";
        public int Pad { get; set; } = -1;
        /// <summary>An HLS on its landing thrusters, its Raptors out.</summary>
        public bool Ring { get; set; }
        /// <summary>NO GO for the catch: it goes to the sea, or down below a tower that did not close.</summary>
        public bool Sea { get; set; }
        public JsonElement? Guidance { get; set; }
        public JsonElement? Module { get; set; }
        internal bool Fresh(double now) => Math.Abs(now - Time) < Stale;
    }

    private static readonly Dictionary<string, (Row row, int ticks)> _waiting = new();
    private static bool _refused;

    public static void Hook(Harmony h)
    {
        try
        {
            var write = AccessTools.Method(typeof(UniverseData), nameof(UniverseData.WriteTo), new[] { typeof(DirectoryInfo) });
            var load = AccessTools.Method(typeof(UncompressedSave), nameof(UncompressedSave.Load));
            if (write == null || load == null) { Log.Warn("flight memory: save hooks not found - a landing is forgotten by a load"); return; }
            h.Patch(write, postfix: new HarmonyMethod(typeof(FlightMemo), nameof(WritePostfix)));
            h.Patch(load, prefix: new HarmonyMethod(typeof(FlightMemo), nameof(LoadPrefix)), postfix: new HarmonyMethod(typeof(FlightMemo), nameof(LoadPostfix)));
        }
        catch (Exception ex) { Log.Error("flight memory: hooks failed", ex); }
    }

    private static void WritePostfix(DirectoryInfo directory)
    {
        try
        {
            var rows = new List<Row>();
            if (Universe.CurrentSystem != null)
                foreach (Vehicle v in Universe.CurrentSystem.All.OfType<Vehicle>())
                {
                    if (v is KittenEva || v.IsDisposed) continue;
                    // loaded a moment ago and saved again before it went on: as it came
                    if (_waiting.TryGetValue(v.Id, out var w)) { rows.Add(w.row); continue; }
                    var r = new Row { Id = v.Id, Time = KsaBridge.Now };
                    if (LaunchSites.TryGet(v, out var site) && site != null && site.Body == v.Orbit.Parent) r.Site = new[] { site.Lat, site.Lon };
                    if (Autopilots.TryGet(v, out var ap) && ap != null)
                    {
                        if (double.IsFinite(ap.Landing.PendingEngageAt)) r.StartsAt = ap.Landing.PendingEngageAt;
                        try { if (ap.DriverKind == DriverKind.Landing) ap.Landing.Remember(r); }
                        catch (Exception ex) { r.Landing = false; Log.Error($"flight memory: '{v.Id}' not written", ex); }
                    }
                    if (r.Landing || r.Site != null || r.StartsAt != null) rows.Add(r);
                }
            File.WriteAllText(Path.Combine(directory.FullName, SaveFile), JsonSerializer.Serialize(rows));
            var down = rows.Where(r => r.Landing).Select(r => r.Id).ToList();
            if (down.Count > 0) Log.Info($"flight memory: saved while landing: {string.Join(", ", down)}");
        }
        catch (Exception ex) { Log.Error("flight memory: saving failed", ex); }
    }

    private static void LoadPrefix()
    {
        // with the vehicle editor open the game refuses to load (StarAntSave)
        _refused = Program.IsEditorOpen;
        if (!_refused) _waiting.Clear();
    }

    private static void LoadPostfix(UncompressedSave __instance)
    {
        if (_refused) return;
        try { Read(Path.Combine(__instance.Directory.FullName, SaveFile)); }
        catch (Exception ex) { Log.Error("flight memory: loading failed", ex); }
    }

    internal static int Read(string path)
    {
        _waiting.Clear();
        if (!File.Exists(path)) return 0;
        foreach (Row r in JsonSerializer.Deserialize<List<Row>>(File.ReadAllText(path)) ?? new()) if (r.Id.Length > 0) _waiting[r.Id] = (r, 0);
        return _waiting.Count;
    }

    /// <summary>This vehicle's landing is saved here (OrderMemo has all other orders).</summary>
    internal static bool Keeps(Vehicle v) => _waiting.ContainsKey(v.Id) || Autopilots.TryGet(v, out var ap) && ap is { DriverKind: DriverKind.Landing } && ap.Landing.UnderWay;

    /// <summary>Loaded, and its landing not flown again yet: a few steps.</summary>
    internal static bool Waits(Vehicle v) => _waiting.TryGetValue(v.Id, out var w) && w.row.Landing;

    /// <summary>LAND begins on this vehicle: what it was doing when the game was saved, once. Null: nothing.</summary>
    public static Row? Claim(Vehicle v)
    {
        if (_waiting.Count == 0 || !_waiting.Remove(v.Id, out var w)) return null;
        Launched(v, w.row);
        return w.row.Landing ? w.row : null;
    }

    private static void Launched(Vehicle v, Row r)
    {
        if (r.Site is { Length: 2 } && !LaunchSites.TryGet(v, out _)) LaunchSites.Set(v, v.Orbit.Parent, r.Site[0], r.Site[1]);
    }

    /// <summary>Main thread, before every step of every vehicle: a landing goes on as soon as the loaded game runs, a few steps in (the towers are known by then).</summary>
    public static void Tick(Vehicle v)
    {
        if (_waiting.Count == 0 || !_waiting.TryGetValue(v.Id, out var w)) return;
        Row r = w.row;
        double now = KsaBridge.Now;
        if (Math.Abs(now - r.Time) < 1e-6) return;          // still paused
        if (w.ticks < 3) { _waiting[v.Id] = (r, w.ticks + 1); return; }
        if (!r.Landing)
        {
            _waiting.Remove(v.Id);
            Launched(v, r);
            if (r.StartsAt is { } at) Autopilots.For(v).Landing.PendingEngageAt = at;
            return;
        }
        var ap = Autopilots.For(v);
        if (ap.Driver != null) { _waiting.Remove(v.Id); Launched(v, r); return; }          // the pilot was quicker, with something else
        bool on = ap.Engage(DriverKind.Landing);          // claims it
        _waiting.Remove(v.Id);
        Log.Info($"flight memory: '{v.Id}' {(on ? "goes on with its landing" : "could not go on with its landing: " + ap.Landing.Status)}");
        if (on) Econ.Money.Say($"{v.Id} goes on with its landing.");
    }
}
