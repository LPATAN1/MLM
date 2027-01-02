using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.Payload;

/// <summary>
/// The payloads the player has built for the Starship V3 Cargo: what each weighs, measures and costs, and how it stands in the bay. The parts themselves are a KSA vehicle save ("NAME (payload)"),
/// so KSA's own editor opens them too. Kept beside config.json, for every game.
/// </summary>
internal static class PayloadBook
{
    internal sealed class Entry
    {
        public string Name { get; set; } = "";
        public string Save { get; set; } = "";
        /// <summary>The connector of its first part that is on the adapter, -1: by its surface.</summary>
        public int Connector { get; set; } = -1;
        public double[] P { get; set; } = new double[3];
        public double[] Q { get; set; } = { 0, 0, 0, 1 };
        public double Dry { get; set; }
        public double Prop { get; set; }
        public double Height { get; set; }
        public double Width { get; set; }
        public double Depth { get; set; }
        public double Usd { get; set; }
        public int Parts { get; set; }
        /// <summary>Why it cannot fly, "": it can.</summary>
        public string Wrong { get; set; } = "";
        public DateTime Date { get; set; }
        /// <summary>Its outline in the bay (PayloadRoom.Front, Side), cm.</summary>
        public int[] Front { get; set; } = Array.Empty<int>();
        public int[] Side { get; set; } = Array.Empty<int>();
        [System.Text.Json.Serialization.JsonIgnore] public double Kg => Dry + Prop;
        [System.Text.Json.Serialization.JsonIgnore] public bool Good => Wrong.Length == 0;
        [System.Text.Json.Serialization.JsonIgnore] public string Size => $"{Height:0.0} m tall, {Math.Max(Width, Depth):0.0} m wide";
    }

    private static List<Entry>? _all;
    internal static string? PathForBench;
    private static string FilePath => PathForBench ?? Path.Combine(Path.GetDirectoryName(typeof(PayloadBook).Assembly.Location) ?? ".", "payloads.json");
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static List<Entry> All
    {
        get
        {
            if (_all != null) return _all;
            try { _all = File.Exists(FilePath) ? JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(FilePath), Options) : null; }
            catch (Exception ex)
            {
                Log.Error("payloads: the list could not be read, a copy of it is kept", ex);
                try { File.Copy(FilePath, FilePath + $".bad_{DateTime.Now:yyyyMMdd_HHmmss}"); } catch { }
            }
            return _all ??= new();
        }
    }
    internal static void Forget() => _all = null;

    public static Entry? Find(string? name) => string.IsNullOrEmpty(name) ? null : All.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)) ?? Rideshare.RideBook.Entry(name) ?? BigSats.BigBook.Entry(name) ?? MarsBase.MarsBook.Entry(name);

    public static void Write()
    {
        try
        {
            string tmp = FilePath + ".new";
            File.WriteAllText(tmp, JsonSerializer.Serialize(All, Options));
            File.Move(tmp, FilePath, true);
        }
        catch (Exception ex) { Log.Error("payloads: the list was not written", ex); }
    }

    public static void Put(Entry e)
    {
        int i = All.FindIndex(x => string.Equals(x.Name, e.Name, StringComparison.OrdinalIgnoreCase));
        if (i >= 0) All[i] = e; else All.Add(e);
        Write();
    }

    /// <summary>A name that can be a folder's, 40 letters at most.</summary>
    public static string Clean(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        string s = new string((name ?? "").Where(c => !bad.Contains(c) && !char.IsControl(c)).ToArray()).Trim().TrimEnd('.', ' ');
        return s.Length > 40 ? s[..40].TrimEnd('.', ' ') : s;
    }
    public static string NextName() { for (int i = 1; ; i++) if (Find($"Payload {i}") == null) return $"Payload {i}"; }
    public static string SaveName(string name) => $"{name} (payload)";

    private static LookupCollection<VehicleSave>? Saves => AccessTools.Property(typeof(VehicleSaves), "Saves")?.GetValue(null) as LookupCollection<VehicleSave>;
    public static bool Has(Entry e) => e.Save.Length == 0 && MarsBase.MarsBook.Is(e.Name) ? MarsBase.MarsBook.Installed : e.Save.Length == 0 && BigSats.BigBook.Is(e.Name) ? BigSats.BigBook.Installed : e.Save.Length == 0 && Rideshare.RideBook.Is(e.Name) ? Rideshare.RideBook.Installed : Saves is { } s && s.TryGet(e.Save, out VehicleSave _);

    /// <summary>The parts of a payload, new ones.</summary>
    public static PartTree? Load(Entry e)
    {
        if (e.Save.Length == 0 && Rideshare.RideBook.Of(e.Name) is { } ride) return Rideshare.RideBook.Make(ride);
        if (e.Save.Length == 0 && BigSats.BigBook.Of(e.Name) is { } big) return BigSats.BigBook.Make(big);
        if (e.Save.Length == 0 && MarsBase.MarsBook.Is(e.Name)) return MarsBase.MarsBook.Make();
        if (Saves is not { } s || !s.TryGet(e.Save, out VehicleSave save)) { Log.Warn($"payloads: '{e.Save}' is not among the saved vehicles"); return null; }
        PartTree? tree = save.Load(Program.MainViewport);
        if (tree == null) Log.Warn($"payloads: '{e.Save}' did not load");
        return tree;
    }

    /// <summary>The list's payload into the bay of a ship that is being made. "": it is in.</summary>
    public static string Into(PartTree ship, string name, bool sleep = true)
    {
        if (Find(name) is not { } e) return $"no payload is called {name}";
        if (Load(e) is not { } load) return $"{e.Name} did not load (see the log)";
        string no = PayloadBay.PutOn(ship, load, e.Connector, (new double3(e.P[0], e.P[1], e.P[2]), new doubleQuat(e.Q[0], e.Q[1], e.Q[2], e.Q[3])));
        if (no.Length > 0) { Log.Warn($"payloads: {e.Name}: {no}"); return no; }
        if (sleep) PayloadBay.Sleep(ship, null);
        Log.Info($"payloads: {e.Name} ({e.Parts} parts, {e.Kg / 1000:0.0} t) in the bay");
        return "";
    }

    /// <summary>Why a payload cannot fly: its mass, its size.</summary>
    public static string Verdict(PayloadRoom room, double kg) =>
        kg > PayloadRoom.MaxKg ? $"It weighs {kg / 1000:0.0} t: the ship takes {PayloadRoom.MaxKg / 1000:0} t." : room.Say().FirstOrDefault() ?? "";

    /// <summary>The payload in the bay of that tree, kept under a name: its parts as a saved vehicle, itself in the list.</summary>
    public static string Keep(PartTree tree, string name, out Entry? kept)
    {
        kept = null;
        name = Clean(name);
        if (name.Length == 0) return "Give it a name first.";
        if (Rideshare.RideBook.Is(name)) return "That is the name of a rideshare mission: choose another.";
        if (MarsBase.MarsBook.Is(name)) return "That is the name of the Mars lift: choose another.";
        if (BigSats.BigBook.Is(name)) return "That is the name of a big satellite's mission: choose another.";
        if (PayloadBay.NoseOf(tree) is not { } nose || PayloadBay.Payload(tree) is not { } root) return "Nothing stands on the adapter yet.";
        var (p, q) = PayloadBay.Rel(nose, root);
        var room = PayloadBay.Measure(nose, root);
        var mass = PayloadBay.MassOf(root);
        var e = new Entry
        {
            Name = name, Save = SaveName(name), Connector = PayloadBay.Joint(nose, root), P = new[] { p.X, p.Y, p.Z }, Q = new[] { q.X, q.Y, q.Z, q.W }, Dry = mass.Dry, Prop = mass.Prop,
            Height = room.Height, Width = room.Width, Depth = room.Depth, Usd = PayloadBay.Cost(root).Usd, Parts = PayloadBay.PartsOf(root).Count, Wrong = Verdict(room, mass.Kg), Date = DateTime.Now, Front = Flat(room.Front), Side = Flat(room.Side),
        };
        // a vehicle of the player's own that happens to have that name is never written over
        if (Saves is { } had && had.TryGet(e.Save, out VehicleSave _) && All.All(x => x.Save != e.Save)) return $"A saved vehicle is already called \"{e.Save}\": choose another name.";
        PartTree copy = PartCloner.CloneSubtreeAsTree(root, 1u, false);
        var asleep = PayloadBay.Sequenced(copy.Root).Where(s => PayloadBay.Sleeps(s.Sequence)).ToList(); int back = PayloadBay.Back(asleep.Select(s => s.Sequence)); foreach (ISequenced s in asleep) s.Sequence -= back;
        copy.SetRootPose(double3.Zero, doubleQuat.Identity);
        copy.SequenceList.ResetCaches();
        if (UncompressedVehicleSave.FromRootPart(copy, e.Save) == null) return "KSA did not write the saved vehicle (see the log).";
        Put(e);
        kept = e;
        Log.Info($"payloads: '{name}' kept: {e.Parts} parts, {e.Kg / 1000:0.00} t, {e.Size}, {e.Usd / 1e6:0.0} M$, joint {e.Connector}{(e.Good ? "" : $" - {e.Wrong}")}");
        return "";
    }

    private static int[] Flat(double[,] t) { var l = new int[t.GetLength(0) * 2]; for (int i = 0; i < l.Length; i++) l[i] = double.IsNaN(t[i / 2, i % 2]) ? int.MinValue : (int)Math.Round(t[i / 2, i % 2] * 100); return l; }
    internal static double[,]? Outline(int[] l) { if (l.Length != PayloadRoom.N * 2) return null; var t = new double[PayloadRoom.N, 2]; for (int i = 0; i < l.Length; i++) t[i / 2, i % 2] = l[i] == int.MinValue ? double.NaN : l[i] / 100.0; return t; }

    /// <summary>Out of the list; its saved vehicle too (KSA's own delete).</summary>
    public static void Drop(string name)
    {
        if (Find(name) is not { } e) return;
        try { if (Saves is { } s && s.TryGet(e.Save, out VehicleSave save)) save.Delete(); } catch (Exception ex) { Log.Error($"payloads: '{e.Save}' not deleted", ex); }
        All.Remove(e);
        Write();
        Log.Info($"payloads: '{name}' deleted");
    }

    /// <summary>What the payload aboard that vehicle is worth, 0: none.</summary>
    public static double Aboard(string vehicle)
    {
        try { return Universe.CurrentSystem != null && Universe.CurrentSystem.All.TryGet(vehicle, out Astronomical a) && a is Vehicle v && PayloadBay.Payload(v) is { } root ? MarsBase.MarsLift.IsKit(root) ? MarsBase.MarsBook.Worth(vehicle) : Rideshare.RideOps.KindOf(root) < 0 && BigSats.BigOps.KindOf(root) < 0 ? PayloadBay.Cost(root).Usd : 0 : 0; }
        catch (Exception ex) { Log.Debug($"payload price: {ex.Message}"); return 0; }
    }

    /// <summary>What the payload aboard is called: by the books of its ship, or its first part.</summary>
    public static string NameOf(Vehicle v)
    {
        string s = Econ.Fleet.In(v.Id).FirstOrDefault(c => c.Payload.Length > 0)?.Payload ?? "";
        if (s.Length > 0 || PayloadBay.Payload(v) is not { } root) return s;
        if (Rideshare.RideOps.Aboard(v) is { } ride) return ride.Name;
        if (BigSats.BigOps.Aboard(v) is { } big) return big.Name;
        if (MarsBase.MarsLift.IsKit(root)) return MarsBase.MarsBook.Name;
        // no books for it (a ship from the VAB): the one of the list that has its parts and its mass
        int n = PayloadBay.PartsOf(root).Count; double dry = PayloadBay.MassOf(root).Dry;
        return All.FirstOrDefault(e => e.Parts == n && Math.Abs(e.Dry - dry) < 0.5)?.Name ?? "Payload";
    }
}
