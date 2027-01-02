using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HarmonyLib;
using KittenJeb.Core.Guidance;
using KittenJeb.Modules;
using KittenJeb.Util;
using KittenJeb.Game.Payload;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Every order under way is saved with the game, whatever the moment, and goes on after the load (user 12-27: "que funcione todo guardes donde guardes", "que no pierda nada, siga por donde lo
/// dejo"): the climb, the trip to the Moon and back, a node being burnt, a meeting in orbit, a docking, a transfer, a countdown, the satellites going out, what the tower's arms hold.
/// A landing has its own file (FlightMemo). What each class remembers is listed below by name; the bench checks that no field of theirs is missing from the lists.
/// </summary>
internal static class OrderMemo
{
    private const string SaveFile = "KittenJeb_orders.json";
    private const BindingFlags Any = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    // ------------------------------------------------------------------ what is kept
    /// <summary>One of a kind: static fields. Left: those that need not be (pictures, clocks of the wall, worked out again every frame).</summary>
    internal sealed record Alone(Type Of, string Kept, string Left = "")
    {
        public string[] Names => Kept.Split(' ');
        public Dictionary<string, JsonElement> Blank = new();
        public FieldInfo Field(string name) => Of.GetField(name, Any) ?? Of.GetField($"<{name}>k__BackingField", Any) ?? throw new MissingFieldException(Of.Name, name);
    }
    /// <summary>One per vehicle: a table with the vehicle as its key.</summary>
    internal sealed record PerVehicle(Type Of, string Table)
    {
        private FieldInfo F => Of.GetField(Table, Any) ?? throw new MissingFieldException(Of.Name, Table);
        public Type Value => F.FieldType.GetGenericArguments()[1];
        public string Key => Of.Name + "." + Table;
        public object? Get(object key) { object t = F.GetValue(null)!; var a = new object?[] { key, null }; return (bool)t.GetType().GetMethod("TryGetValue")!.Invoke(t, a)! ? a[1] : null; }
        public void Set(object key, object value) { object t = F.GetValue(null)!; t.GetType().GetMethod("AddOrUpdate")!.Invoke(t, new[] { key, value }); }
    }

    internal static readonly Alone[] Singles =
    {
        new(typeof(HlsTrip), "_v _phase _sub _burnT _coastUntil _wantPeri _earliest _dv _status _detail _engineSet _brakeGo _landEngaged _asked _skipPass _liftoffGo _homeExit _homePeri _homeNormal _planeBurns", "_lastLog"),
        new(typeof(HlsPoll), "Open Title Detail Deadline Result", "Items _w _off _drag _grip Ink Line LineHi White Grey Dim Blue GoC NoC Amber"),
        new(typeof(MarsBase.MarsTrip), "Trips StraightIn Fast ZoneAt", "Working Looks LooksStraight LooksFast LooksHome _logWall _target _need _what"),
        new(typeof(RendezvousMission), "MissionList", "_passiveBusy _lowPe _atmBody _atmTop _lastWarpIn"),
        new(typeof(RendezvousLaunch), "State LastWhy Plan Pad Target _port Status _insertAt _siteCcf _saved Prepared Prep _asked _toDepot _before", "_prepWarpCap"),
        new(typeof(PadLaunch), "LastLaunch", "NoWater HoldSeconds States"),
        new(typeof(PropTransfer), "_jobs", "Recompute _failed"),
        new(typeof(Starlink), "Running Exiting _capLogAt", "Out UpdateState Releases EditorOpened PadChecked"),
        new(typeof(Payload.PayloadDeploy), "Running Exiting", "_capLogAt _scanAt UpdateState Releases"),
        new(typeof(SatelliteControl), "PendingDeploy", "Debug _dbgAt _awake SnapOpen EditQueue LightEdits WheelCount ShipWheelsOff"),
        new(typeof(ConstellationControl), "Groups DeorbitOne _diagAt _autoAt", "Diag"),
        new(typeof(ConstellationPlanner), "Planned ByGroup _warpUntil"),
        new(typeof(Separation), "_recent", "_pending _splits"),
        new(typeof(HlsLights), "CageChargeJ _lastUpdate", "Base _cageHeight _cageOut _onRopes Fresh _shown"),
    };

    internal static readonly PerVehicle[] Tables =
    {
        new(typeof(PadLaunch), "States"), new(typeof(Poll.LaunchPoll), "Runs"), new(typeof(PadFueling), "Jobs"), new(typeof(SatelliteControl), "Infos"), new(typeof(HlsRing), "Allowed"), new(typeof(HlsRing), "Unlocked"),
        new(typeof(UpperStageGuard), "Released"), new(typeof(EngineModes), "Parted"), new(typeof(EngineModes), "LastSet"), new(typeof(HlsElevator), "Drives"), new(typeof(HlsAirlock), "S"),
        new(typeof(HlsLights), "States"), new(typeof(Constellation), "ShipGroup"), new(typeof(KsaBridge), "Memories"),
    };

    /// <summary>Where it was told to land, by hand or by its stack, before anybody presses LAND.</summary>
    internal const string Targets = "TargetMode TargetLat TargetLon TargetDescription _towerId RecoverBoosterOnSeparation RecoverOptOut SeparationDelay _body";
    private static readonly HashSet<string> TargetSet = new(Targets.Split(' '));

    // ------------------------------------------------------------------ the file
    internal sealed class Row
    {
        public string Id { get; set; } = "";
        public Dictionary<string, object?> Tables { get; set; } = new();
        public string Driver { get; set; } = "";
        public object? Module { get; set; }
        public object? Staging { get; set; }
        public object? Control { get; set; }
        public object? Target { get; set; }
        /// <summary>The node being flown: KSA does not bring one back whose time has gone by (the second half of every burn).</summary>
        public object? Burn { get; set; }
        /// <summary>Engines that are out, and the sea-level ones held back while the vacuum ones burn.</summary>
        public object? Dead { get; set; }
        public bool Capped { get; set; }
        public bool Venting { get; set; }
        /// <summary>...all of it, after a catch.</summary>
        public bool Emptying { get; set; }
        /// <summary>A tower: what its arms are doing, how the vehicle in them is held.</summary>
        public object? Arms { get; set; }
        public double? Held { get; set; }
        public object? Seat { get; set; }
    }
    internal sealed class Book
    {
        public double Time { get; set; }
        public List<Row> Rows { get; set; } = new();
        public Dictionary<string, Dictionary<string, object?>> Singles { get; set; } = new();
        /// <summary>The settings a climb or a trip under way was given.</summary>
        public AscentSettings? Ascent { get; set; }
        public double[]? Site { get; set; }
    }

    private static Book? _pending;
    private static string? _raw;
    private static int _frames;
    private static bool _refused;

    public static void Hook(Harmony h)
    {
        try
        {
            foreach (Alone a in Singles) foreach (string n in a.Names) a.Blank[n] = Json(Written(a.Field(n), null));
            var write = AccessTools.Method(typeof(UniverseData), nameof(UniverseData.WriteTo), new[] { typeof(DirectoryInfo) });
            var load = AccessTools.Method(typeof(UncompressedSave), nameof(UncompressedSave.Load));
            if (write == null || load == null) { Log.Warn("orders: save hooks not found - an order under way is forgotten by a load"); return; }
            h.Patch(write, postfix: new HarmonyMethod(typeof(OrderMemo), nameof(WritePostfix)));
            h.Patch(load, prefix: new HarmonyMethod(typeof(OrderMemo), nameof(LoadPrefix)), postfix: new HarmonyMethod(typeof(OrderMemo), nameof(LoadPostfix)));
        }
        catch (Exception ex) { Log.Error("orders: hooks failed", ex); }
    }

    private static JsonElement Json(object? o) => JsonSerializer.SerializeToElement(o, Numbers);
    /// <summary>A setting may be "not a number" or without limit.</summary>
    internal static readonly JsonSerializerOptions Numbers = new() { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };
    private static bool Same(object? a, JsonElement b) => JsonElement.DeepEquals(Json(a), b);
    private static object? Written(FieldInfo f, object? o)
    {
        if (DeepMemo.Write(f.FieldType, f.GetValue(o), out object? v)) return v;
        DeepMemo.Miss?.Invoke($"{f.DeclaringType!.Name}.{f.Name}");
        return null;
    }

    // ------------------------------------------------------------------ writing
    private static void WritePostfix(DirectoryInfo directory)
    {
        try
        {
            // loaded a moment ago and saved again before it went on: as it came
            string text = _raw ?? JsonSerializer.Serialize(Read(), Numbers);
            File.WriteAllText(Path.Combine(directory.FullName, SaveFile), text);
        }
        catch (Exception ex) { Log.Error("orders: saving failed", ex); }
    }

    private static Book Read()
    {
        Separation.Update();                                         // a stage that has just let go: handed over first
        var b = new Book { Time = KsaBridge.Now };
        bool climbing = false;
        var said = new List<string>();
        if (Universe.CurrentSystem != null)
            foreach (Vehicle v in Universe.CurrentSystem.All.OfType<Vehicle>())
            {
                if (v is KittenEva || v.IsDisposed) continue;
                try
                {
                    Row r = Of(v);
                    if (r.Driver == nameof(DriverKind.Ascent)) climbing = true;
                    if (r.Driver.Length > 0) said.Add($"{v.Id} {r.Driver}");
                    if (!Same(r, Json(new Row { Id = v.Id }))) b.Rows.Add(r);
                }
                catch (Exception ex) { Log.Error($"orders: '{v.Id}' not written", ex); }
            }
        foreach (Alone a in Singles)
        {
            var d = new Dictionary<string, object?>();
            foreach (string n in a.Names)
                try { object? x = Written(a.Field(n), null); if (!Same(x, a.Blank[n])) d[n] = x; }
                catch (Exception ex) { Log.Error($"orders: {a.Of.Name}.{n} not written", ex); }
            if (d.Count > 0) b.Singles[a.Of.Name] = d;
        }
        var cfg = Config.Current;
        if (climbing || RendezvousLaunch.State is RendezvousLaunch.Stage.Warping or RendezvousLaunch.Stage.Countdown or RendezvousLaunch.Stage.Ascending) b.Ascent = cfg.Ascent;
        if (HlsTrip.Active) { b.Site = new[] { cfg.Starship.HlsSiteLat, cfg.Starship.HlsSiteLon, cfg.Starship.HlsTripLloKm }; said.Add($"trip {HlsTrip.Current}"); }
        foreach (var m in RendezvousMission.Missions()) said.Add($"{m.Chaser.Id} rendezvous {m.Ph}");
        if (said.Count > 0) Log.Info($"orders: saved under way: {string.Join(", ", said)}");
        return b;
    }

    private static Row Of(Vehicle v)
    {
        var r = new Row { Id = v.Id };
        foreach (PerVehicle t in Tables)
            if ((t.Table != "Memories" || Autopilots.TryGet(v, out var flown) && flown is { Driver: not null }) && t.Get(v) is { } x)
            {
                var taken = DeepMemo.Take(x);
                if (!Same(taken, Json(DeepMemo.Take(Activator.CreateInstance(t.Value, true)!)))) r.Tables[t.Key] = taken;
            }
        var dead = new List<Rocket>();
        foreach (EngineController e in v.Parts.Own<EngineController>()) foreach (Rocket k in EngineModes.AllOf(e)) if (EngineModes.HealthOf(k) <= 0) dead.Add(k);
        if (dead.Count > 0 && DeepMemo.Write(typeof(List<Rocket>), dead, out object? w)) r.Dead = w;
        r.Capped = HlsRing.IsCapped(v);
        r.Venting = Vent.Active(v) && !Vent.Emptying(v);
        r.Emptying = Vent.Emptying(v);
        if (Tower.SequenceOf(v) is { } seq)
        {
            r.Arms = DeepMemo.Take(seq);
        }
        if (Tower.HeldBySequence(v, out double speed, out CatchSeat? seat)) { r.Held = speed; r.Seat = seat == null ? null : DeepMemo.Take(seat); }
        if (!Autopilots.TryGet(v, out var ap) || ap == null) return r;
        var to = DeepMemo.Take(ap.Landing, TargetSet.Contains);
        if (!Same(to, Json(DeepMemo.Take(new LandingModule(ap), TargetSet.Contains)))) r.Target = to;
        if (ap.Staging.Armed || double.IsFinite(ap.Staging.LastHotStaging)) r.Staging = DeepMemo.Take(ap.Staging);
        if (ap.Control.Acquired) r.Control = DeepMemo.Take(ap.Control);
        if (ap.Driver is not { } d || FlightMemo.Keeps(v)) return r;          // a landing: in its own file
        r.Driver = d.Kind.ToString();
        r.Module = DeepMemo.Take(d);
        if (d is ManeuverModule && v.FlightComputer.Burn is { } burn) r.Burn = DeepMemo.Take(burn);
        return r;
    }

    // ------------------------------------------------------------------ loading
    private static void LoadPrefix()
    {
        _refused = Program.IsEditorOpen;                              // the game refuses to load then (StarAntSave)
        if (!_refused) Forget();
    }

    private static void LoadPostfix(UncompressedSave __instance)
    {
        if (_refused) return;
        try
        {
            string path = Path.Combine(__instance.Directory.FullName, SaveFile);
            if (!File.Exists(path)) return;
            _raw = File.ReadAllText(path);
            _pending = JsonSerializer.Deserialize<Book>(_raw, Numbers);
            _frames = 0;
        }
        catch (Exception ex) { _pending = null; _raw = null; Log.Error("orders: loading failed", ex); }
    }

    /// <summary>The orders of the game that is left behind are not those of the one that comes.</summary>
    internal static void Forget()
    {
        _pending = null; _raw = null;
        try { RendezvousLaunch.RestoreAscent(); } catch (Exception ex) { Log.Error("orders: ascent settings", ex); }          // the pilot's own, had a launch to a depot borrowed them
        foreach (Alone a in Singles) foreach (string n in a.Names)
                try { DeepMemo.Put(a.Field(n), null, a.Blank[n]); }
                catch (Exception ex) { Log.Error($"orders: {a.Of.Name}.{n} not cleared", ex); }
        HlsScreens.LiftoffAt = double.NaN;
        WarpPilot.Reset();
    }

    /// <summary>A trip that needs a landing under way waits until it is flown again (FlightMemo takes a few steps).</summary>
    public static bool Waiting => _pending != null;

    /// <summary>Main thread, before anything moves: put back as soon as every vehicle of the file is there (600 frames at most: then what can be found).</summary>
    public static void Apply(bool frame)
    {
        if (_pending is not { } b || Universe.CurrentSystem == null) return;
        var all = new Dictionary<string, Vehicle>();
        foreach (Vehicle k in Universe.CurrentSystem.All.OfType<Vehicle>()) if (!k.IsDisposed) all[k.Id] = k;
        if (!b.Rows.All(r => all.ContainsKey(r.Id)) && !(frame && ++_frames > 600)) return;
        _pending = null; _raw = null;
        DeepMemo.VehicleOf = id => all.TryGetValue(id, out Vehicle? v) ? v : null;
        DeepMemo.Lost = 0;
        var on = new List<string>();
        if (b.Ascent is { } asc) foreach (var p in typeof(AscentSettings).GetProperties()) if (p.CanWrite && p.CanRead && p.GetIndexParameters().Length == 0) p.SetValue(Config.Current.Ascent, p.GetValue(asc));
        if (b.Site is { Length: 3 } s) (Config.Current.Starship.HlsSiteLat, Config.Current.Starship.HlsSiteLon, Config.Current.Starship.HlsTripLloKm) = (s[0], s[1], s[2]);
        void Try(string what, Action a) { try { a(); } catch (Exception ex) { Log.Error($"orders: {what} not put back", ex); } }
        foreach (Row r in b.Rows)
        {
            if (!all.TryGetValue(r.Id, out Vehicle? v)) { Log.Warn($"orders: '{r.Id}' is not in this game"); continue; }
            foreach (PerVehicle t in Tables)
                if (r.Tables.TryGetValue(t.Key, out object? x) && x is JsonElement e) Try($"'{r.Id}' {t.Key}", () => { object o = t.Get(v) ?? Activator.CreateInstance(t.Value, true)!; DeepMemo.Give(o, e); t.Set(v, o); });
            Try($"'{r.Id}' engines", () => Engines(v, r));
            Try($"'{r.Id}'", () => Fly(v, r, on));
        }
        foreach (Row r in b.Rows)
            if (all.TryGetValue(r.Id, out Vehicle? v))
            {
                if (r.Arms is JsonElement a) Try($"'{r.Id}' arms", () => Tower.Resume(v, a));
                if (r.Held is { } speed) Try($"'{r.Id}' hold", () => Tower.HoldAgain(v, speed, r.Seat is JsonElement q ? q : null));
            }
        foreach (Alone a in Singles)
            if (b.Singles.TryGetValue(a.Of.Name, out var d))
                foreach (var (n, x) in d) if (a.Names.Contains(n) && x is JsonElement e) Try($"{a.Of.Name}.{n}", () => DeepMemo.Put(a.Field(n), null, e));
        Try("the rest", () => After(all.Values, on));
        Log.Info($"orders: {b.Rows.Count} vehicle(s) as they were saved, {KsaBridge.Now - b.Time:0.00} s later{(DeepMemo.Lost > 0 ? $", {DeepMemo.Lost} thing(s) not in the game any more" : "")}{(on.Count > 0 ? ": " + string.Join(", ", on) : "")}");
        foreach (string x in on) Econ.Money.Say(x + ".");
    }

    private static void Engines(Vehicle v, Row r)
    {
        if (r.Dead is JsonElement e && DeepMemo.Read(typeof(List<Rocket>), e, null, out object? l))
            foreach (Rocket k in (List<Rocket>)l!) if (EngineModes.HealthOf(k) > 0) EngineModes.Out(v, k);
        EngineModes.SetAgain(v);
        if (r.Capped) HlsRing.CapSeaLevel(v);
        if (r.Venting) Vent.Begin(v, out _);
        if (r.Emptying) Vent.Empty(v);
    }

    private static void Fly(Vehicle v, Row r, List<string> on)
    {
        if (r.Target is JsonElement t) DeepMemo.Give(Autopilots.For(v).Landing, t);
        if (r.Staging is JsonElement g) { DeepMemo.Give(Autopilots.For(v).Staging, g); Autopilots.MarkActive(Autopilots.For(v)); }
        if (r.Control is JsonElement c) DeepMemo.Give(Autopilots.For(v).Control, c);
        if (r.Driver.Length == 0 || !Enum.TryParse(r.Driver, out DriverKind kind) || kind == DriverKind.None || r.Module is not JsonElement m) return;
        var ap = Autopilots.For(v);
        if (ap.Driver != null) return;                               // the pilot was quicker
        if (kind == DriverKind.Maneuver && v.FlightComputer.Burn == null && r.Burn is JsonElement b)
        {
            var burn = new BurnTarget();
            DeepMemo.Give(burn, b);
            v.FlightComputer.Burn = burn;
            Log.Info($"'{v.Id}': the node it was burning put back, {KsaBridge.V(burn.DeltaVToGoCci).Length:0.0} m/s to go");
        }
        ap.Resume(kind, m);
        on.Add($"{v.Id} goes on with its {Name(kind)}");
    }

    private static string Name(DriverKind k) => k switch
    {
        DriverKind.Ascent or DriverKind.HlsAscent or DriverKind.MarsAscent => "ascent",
        DriverKind.Maneuver => "burn",
        DriverKind.Rendezvous => "approach",
        DriverKind.Docking => "docking",
        DriverKind.Landing => "landing",
        _ => "attitude",
    };

    /// <summary>What hangs from what: an order whose vehicle is not there is no order; lists the physics reads; the water on the pad.</summary>
    private static void After(IEnumerable<Vehicle> all, List<string> on)
    {
        HlsTrip.Resumed(on);
        MarsBase.MarsTrip.Resumed(on);
        RendezvousMission.Resumed(on);
        RendezvousLaunch.Resumed();
        PropTransfer.Resumed(on);
        Starlink.Resumed(on);
        Payload.PayloadDeploy.Resumed(on);
        foreach (Vehicle v in all)
        {
            if (PadFueling.IsOn(v)) PadFueling.Set(v, true);
            PadLaunch.Resumed(v, on);
        }
    }
}
