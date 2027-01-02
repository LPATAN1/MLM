using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using KittenJeb.Core.Guidance;
using KittenJeb.Modules;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Anything one of our orders remembers, written down with a saved game and put back after the load: numbers, vectors, lists, and what it points at in the game (a vehicle by its name, a part
/// by its place in the vehicle, a tank, a port or an engine by its place in the part). What it does not know how to write is left out and told to Miss (the bench looks at that list).
/// </summary>
internal static class DeepMemo
{
    private const BindingFlags Own = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    /// <summary>The classes that are part of an order's memory, written field by field.</summary>
    internal static readonly HashSet<Type> Inside = new()
    {
        typeof(AscentGuidance), typeof(ManeuverLogic), typeof(RendezvousLogic), typeof(DockingLogic), typeof(EngineRisk.Ascent), typeof(BurnTarget), typeof(CatchSeat), typeof(KsaBridge.Memory),
        typeof(BoosterBurn), typeof(EngineHandover), typeof(SeaCatch), typeof(LagSteering),
        typeof(AscentModule), typeof(StagingModule), typeof(AttitudeModule), typeof(ManeuverModule), typeof(RendezvousModule), typeof(DockingModule), typeof(HlsAscentModule), typeof(MarsAscentModule), typeof(ThinAirAscent), typeof(LandingModule),
        typeof(VehicleControl), typeof(KittenJeb.Core.Orbital.PlanetTrip),
    };

    /// <summary>...and the small ones inside our own (a mission, a countdown, a transfer).</summary>
    private static bool Known(Type t) => Inside.Contains(t) || t is { IsClass: true, IsNested: true, IsAbstract: false } && t.Assembly == typeof(DeepMemo).Assembly && !typeof(Delegate).IsAssignableFrom(t)
        || t.IsGenericType && t.GetGenericTypeDefinition() == typeof(System.Runtime.CompilerServices.StrongBox<>);

    /// <summary>Fields left out on purpose: clocks of the wall, files, pictures, what is looked up or worked out again by itself.</summary>
    internal static readonly Dictionary<Type, string> Left = new()
    {
        [typeof(AscentModule)] = "_telemetry",
        [typeof(ManeuverModule)] = "_current",                              // the node KSA brought back, or the saved one (Resumed)
        [typeof(LandingModule)] = "_telemetry _previewPredictor _guard Preview PreviewValid _slowLogAt _stepSummaryAt _stepMaxMs",
        [typeof(VehicleControl)] = "_vehicle",
        [typeof(StagingModule)] = "_owner",
        [typeof(AscentGuidance)] = "Settings Events",
        [typeof(ManeuverLogic)] = "Settings",
        [typeof(RendezvousLogic)] = "Settings",
        [typeof(DockingLogic)] = "Settings",
        [typeof(PropTransfer.Job)] = "LastStep HasStep RailsLast",
        [typeof(ConstellationControl.Group)] = "LogWall",
    };

    /// <summary>Told of every field that could not be written: its class and name.</summary>
    internal static Action<string>? Miss;
    /// <summary>Things pointed at that are not in the game any more, since the last look.</summary>
    [ThreadStatic] internal static int Lost;
    private static object? Found(object? x) { if (x == null) Lost++; return x; }

    // ------------------------------------------------------------------ the game, as the writer sees it (the bench has its own)
    internal static Func<Vehicle, string> NameOf = static v => v.Id;
    internal static Func<string, Vehicle?> VehicleOf = static id => null;
    internal static Func<string, object?> BodyOf = static id => Universe.CurrentSystem != null && Universe.CurrentSystem.All.TryGet(id, out Astronomical? a) ? a : null;
    internal static Func<Vehicle, IEnumerable<Part>> PartsOf = AllParts;

    /// <summary>Full parts in the order in which KSA itself writes and reads them.</summary>
    private static IEnumerable<Part> AllParts(Vehicle v)
    {
        var l = new List<Part>();
        var it = new PartTreeIterator(v.Parts.Root);
        while (it.GetNextNode() is { } p) l.Add(p);
        return l;
    }

    // ------------------------------------------------------------------ an object, field by field
    private static string Plain(FieldInfo f) => f.Name.Length > 0 && f.Name[0] == '<' ? f.Name[1..f.Name.IndexOf('>')] : f.Name;
    private static readonly Dictionary<Type, (FieldInfo f, string name)[]> Lists = new();

    internal static (FieldInfo f, string name)[] Fields(Type t)
    {
        lock (Lists)
        {
            if (Lists.TryGetValue(t, out var l)) return l;
            var skip = new HashSet<string>(Left.TryGetValue(t, out string? s) ? s.Split(' ') : Array.Empty<string>());
            return Lists[t] = t.GetFields(Own).Select(f => (f, Plain(f))).Where(x => !skip.Contains(x.Item2) && !x.Item2.Contains("Wall", StringComparison.Ordinal)).ToArray();
        }
    }

    public static Dictionary<string, object?> Take(object o, Func<string, bool>? which = null)
    {
        var d = new Dictionary<string, object?>();
        foreach (var (f, name) in Fields(o.GetType()))
        {
            if (which != null && !which(name)) continue;
            if (Write(f.FieldType, f.GetValue(o), out object? v)) d[name] = v; else Miss?.Invoke($"{o.GetType().Name}.{name}");
        }
        return d;
    }

    /// <summary>How many fields were put back.</summary>
    public static int Give(object o, JsonElement memo)
    {
        int n = 0;
        if (memo.ValueKind != JsonValueKind.Object) return 0;
        foreach (var (f, name) in Fields(o.GetType()))
            if (memo.TryGetProperty(name, out JsonElement e) && Put(f, o, e)) n++;
        return n;
    }

    /// <summary>One field, also a static one (o null).</summary>
    internal static bool Put(FieldInfo f, object? o, JsonElement e)
    {
        object? now = f.GetValue(o);
        if (!Read(f.FieldType, e, now, out object? v)) return false;
        if (ReferenceEquals(v, now) && !f.FieldType.IsValueType) return true;
        if (f.IsInitOnly && f.IsStatic) return false;
        f.SetValue(o, v);
        return true;
    }

    // ------------------------------------------------------------------ a part, and what is in it
    private static readonly (Type t, Func<object, Part?> of, Func<Part, object[]> list)[] Modules =
    {
        Kind<Tank>(), Kind<DockingPort>(), Kind<EngineController>(), Kind<KeyframeAnimationModule>(), Kind<Decoupler>(), Kind<Rocket>(),
    };
    private static (Type, Func<object, Part?>, Func<Part, object[]>) Kind<T>() where T : Module<T>, IDisposable =>
        (typeof(T), static m => ((T)m).Parent, static p => p.SubtreeModules.Get<T>().ToArray());
    private static int KindOf(Type t) => Array.FindIndex(Modules, k => k.t.IsAssignableFrom(t));

    private static Dictionary<string, object?>? At(Part p)
    {
        Part full = p.FullPart ?? p;
        if (full.Tree?.OwningVehicle is not { } v) return null;
        int i = 0;
        foreach (Part q in PartsOf(v))
        {
            if (ReferenceEquals(q, full)) return new() { ["v"] = NameOf(v), ["p"] = i, ["t"] = full.Template?.Id ?? "" };
            i++;
        }
        return null;
    }

    private static Part? PartAt(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("v", out var id) || VehicleOf(id.GetString() ?? "") is not { } v) return null;
        string t = e.GetProperty("t").GetString() ?? "";
        int at = e.GetProperty("p").GetInt32();
        Part? p = PartsOf(v).Skip(at).FirstOrDefault();
        if (p != null && (p.Template?.Id ?? "") == t) return p;
        // another order of the parts: the only one of its kind will do
        var same = PartsOf(v).Where(q => (q.Template?.Id ?? "") == t).Take(2).ToList();
        return same.Count == 1 ? same[0] : null;
    }

    // ------------------------------------------------------------------ one value
    private static bool Simple(Type t) => t == typeof(bool) || t == typeof(int) || t == typeof(uint) || t == typeof(long) || t == typeof(string) || t == typeof(byte);
    private static bool Listed(Type t, out Type of)
    {
        of = typeof(object);
        if (t.IsArray && t.GetArrayRank() == 1) { of = t.GetElementType()!; return true; }
        if (!t.IsGenericType || t.GetGenericTypeDefinition() is var g && g != typeof(List<>) && g != typeof(HashSet<>)) return false;
        of = t.GetGenericArguments()[0];
        return true;
    }
    private static bool Struct(Type t) => t is { IsValueType: true, IsPrimitive: false, IsEnum: false } && !t.IsByRefLike;

    /// <summary>What it is, in things JSON knows. False: not a thing that can be kept.</summary>
    internal static bool Write(Type t, object? x, out object? v)
    {
        v = null;
        if (Nullable.GetUnderlyingType(t) is { } inner) { if (x == null) return true; if (!Write(inner, x, out object? w)) return false; v = new[] { w }; return true; }
        if (t == typeof(double)) { v = Num((double)x!); return true; }
        if (t == typeof(float)) { v = Num((float)x!); return true; }
        if (t.IsEnum) { v = x!.ToString(); return true; }
        if (Simple(t)) { v = x; return true; }
        if (t == typeof(Int128) || t == typeof(ulong)) { v = Convert.ToString(x, CultureInfo.InvariantCulture); return true; }
        if (typeof(Vehicle).IsAssignableFrom(t)) { v = x is Vehicle { IsDisposed: false } y ? NameOf(y) : null; return true; }
        if (t == typeof(IParentBody)) { v = (x as Astronomical)?.Id; return true; }
        if (t == typeof(Part)) { v = x is Part p ? At(p) : null; return true; }
        if (t == typeof(DockJets)) { v = x is DockJets j && !j.V.IsDisposed ? NameOf(j.V) : null; return true; }
        if (KindOf(t) is >= 0 and var k)
        {
            if (x == null || Modules[k].of(x) is not { } on || At(on) is not { } at) return true;
            at["m"] = Array.FindIndex(Modules[k].list(on.FullPart ?? on), q => ReferenceEquals(q, x));
            v = at;
            return true;
        }
        if (Listed(t, out Type of))
        {
            if (x == null) return true;
            var l = new List<object?>();
            foreach (object? a in (IEnumerable)x) { if (!Write(of, a, out object? w)) return false; l.Add(w); }
            v = l;
            return true;
        }
        if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Dictionary<,>))
        {
            if (x == null) return true;
            var a = t.GetGenericArguments();
            var l = new List<object?>();
            foreach (DictionaryEntry e in (IDictionary)x) { if (!Write(a[0], e.Key, out object? w0) || !Write(a[1], e.Value, out object? w1)) return false; if (w0 != null) l.Add(new[] { w0, w1 }); }
            v = l;
            return true;
        }
        if (t == typeof(LandingGuidance)) { v = x == null ? null : StateMemo.Take(x); return true; }
        if (Struct(t))
        {
            var d = new Dictionary<string, object?>();
            foreach (var (f, name) in Fields(t)) { if (!Write(f.FieldType, f.GetValue(x), out object? w)) return false; d[name] = w; }
            v = d;
            return true;
        }
        if (Known(t)) { v = x == null ? null : Take(x); return true; }
        return false;
    }

    /// <summary>The value again. `now`: what is there, filled in place when it is a thing of ours or a collection. False: leave it as it is.</summary>
    internal static bool Read(Type t, JsonElement e, object? now, out object? v)
    {
        v = null;
        bool none = e.ValueKind == JsonValueKind.Null;
        if (Nullable.GetUnderlyingType(t) is { } inner) return none || e.ValueKind == JsonValueKind.Array && e.GetArrayLength() == 1 && Read(inner, e[0], null, out v);
        if (t == typeof(double) || t == typeof(float))
        {
            if (none) return false;
            double x = e.ValueKind == JsonValueKind.Number ? e.GetDouble() : double.Parse(e.GetString()!, CultureInfo.InvariantCulture);
            v = t == typeof(float) ? (object)(float)x : x;
            return true;
        }
        if (t.IsEnum) return !none && Enum.TryParse(t, e.GetString(), out v);
        if (t == typeof(string)) { v = none ? null : e.GetString(); return true; }
        if (Simple(t))
        {
            if (none) return false;
            v = t == typeof(bool) ? (object)e.GetBoolean() : t == typeof(int) ? (object)e.GetInt32() : t == typeof(uint) ? (object)e.GetUInt32() : t == typeof(byte) ? (object)e.GetByte() : e.GetInt64();
            return true;
        }
        if (t == typeof(Int128)) { if (none) return false; v = Int128.Parse(e.GetString()!, CultureInfo.InvariantCulture); return true; }
        if (t == typeof(ulong)) { if (none) return false; v = ulong.Parse(e.GetString()!, CultureInfo.InvariantCulture); return true; }
        if (typeof(Vehicle).IsAssignableFrom(t)) { v = none ? null : Found(VehicleOf(e.GetString() ?? "")); return true; }
        if (t == typeof(IParentBody)) { v = none ? null : Found(BodyOf(e.GetString() ?? "") as IParentBody); return true; }
        if (t == typeof(Part)) { v = none ? null : Found(PartAt(e)); return true; }
        if (t == typeof(DockJets)) { v = !none && VehicleOf(e.GetString() ?? "") is { } jv ? new DockJets(jv) : null; return true; }
        if (KindOf(t) is >= 0 and var k)
        {
            if (none) return true;
            if (PartAt(e) is not { } p) { Lost++; return true; }
            object[] all = Modules[k].list(p);
            if (e.GetProperty("m").GetInt32() is >= 0 and var m && m < all.Length) v = all[m]; else Lost++;
            return true;
        }
        if (Listed(t, out Type of))
        {
            if (none) return true;                                // nothing then, nothing now
            var got = new List<object?>();
            // what is gone from the game is gone from the list
            foreach (JsonElement a in e.EnumerateArray()) { int was = Lost; if (Read(of, a, null, out object? w) && (w != null || of.IsValueType) && !(Struct(of) && Lost > was)) got.Add(w); }
            if (t.IsArray) { var to = Array.CreateInstance(of, got.Count); for (int i = 0; i < got.Count; i++) to.SetValue(got[i], i); v = to; return true; }
            object into = now ?? Activator.CreateInstance(t)!;
            t.GetMethod("Clear")!.Invoke(into, null);
            var add = t.GetMethod("Add")!;
            foreach (object? w in got) add.Invoke(into, new[] { w });
            v = into;
            return true;
        }
        if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Dictionary<,>))
        {
            if (none) return true;
            var a = t.GetGenericArguments();
            var into = (IDictionary)(now ?? Activator.CreateInstance(t)!);
            into.Clear();
            foreach (JsonElement x in e.EnumerateArray())
                if (Read(a[0], x[0], null, out object? k0) && k0 != null && Read(a[1], x[1], null, out object? v0) && (v0 != null || a[1].IsValueType)) into[k0] = v0;
            v = into;
            return true;
        }
        if (t == typeof(LandingGuidance)) { if (none || now == null) return false; StateMemo.Give(now, e); v = now; return true; }
        if (Struct(t))
        {
            if (none) return false;
            object box = now ?? System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(t);
            foreach (var (f, name) in Fields(t)) if (e.TryGetProperty(name, out JsonElement x) && Read(f.FieldType, x, f.GetValue(box), out object? w)) f.SetValue(box, w);
            v = box;
            return true;
        }
        if (Known(t))
        {
            if (none) return true;
            object into = now ?? Activator.CreateInstance(t, nonPublic: true)!;
            Give(into, e);
            v = into;
            return true;
        }
        return false;
    }

    // JSON has no "not a number" and no infinity
    private static object Num(double x) => double.IsFinite(x) ? x : x.ToString(CultureInfo.InvariantCulture);
    private static object Num(float x) => float.IsFinite(x) ? x : x.ToString(CultureInfo.InvariantCulture);
}
