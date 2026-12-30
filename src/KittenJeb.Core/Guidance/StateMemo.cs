using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using KittenJeb.Core.Math;

namespace KittenJeb.Core.Guidance;

/// <summary>
/// All an autopilot has in its head (its own fields: numbers, vectors, phases, what it learnt), written down with a saved game and put back into a new one: the flight goes on as if nobody had saved.
/// Fields that are not plain values (settings, predictors, vehicles) are left to whoever makes the new one. A field that is not there any more, or is new, keeps what the new one has.
/// </summary>
public static class StateMemo
{
    private const BindingFlags Own = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
    /// <summary>Helpers with a memory of their own.</summary>
    private static readonly HashSet<Type> Inside = new() { typeof(LagSteering), typeof(BoosterBurn), typeof(EngineHandover), typeof(SeaCatch) };

    public static Dictionary<string, object?> Take(object o, Func<string, bool>? which = null)
    {
        var d = new Dictionary<string, object?>();
        foreach (FieldInfo f in o.GetType().GetFields(Own))
            if ((which == null || which(f.Name)) && Write(f.FieldType, f.GetValue(o), out object? v)) d[f.Name] = v;
        return d;
    }

    /// <summary>How many fields were put back.</summary>
    public static int Give(object o, JsonElement memo)
    {
        int n = 0;
        if (memo.ValueKind != JsonValueKind.Object) return 0;
        foreach (FieldInfo f in o.GetType().GetFields(Own))
        {
            if (!memo.TryGetProperty(f.Name, out JsonElement e)) continue;
            object? now = f.GetValue(o);
            if (!Read(f.FieldType, e, now, out object? v)) continue;
            if (!f.FieldType.IsClass || f.FieldType == typeof(string)) { if (f.IsInitOnly) continue; f.SetValue(o, v); }
            n++;
        }
        return n;
    }

    private static bool Plain(Type t) => t == typeof(bool) || t == typeof(int) || t == typeof(long) || t == typeof(string) || t.IsEnum;
    private static bool Ours(Type t) => t.IsValueType && !t.IsPrimitive && !t.IsEnum && t.Assembly == typeof(StateMemo).Assembly;

    private static bool Write(Type t, object? x, out object? v)
    {
        v = null;
        if (Nullable.GetUnderlyingType(t) is { } inner) return x == null ? Plain(inner) || inner == typeof(double) || inner == typeof(Vec3) : Write(inner, x, out v);
        if (t == typeof(double)) { v = Num((double)x!); return true; }
        if (t == typeof(Vec3)) { var a = (Vec3)x!; v = new[] { Num(a.X), Num(a.Y), Num(a.Z) }; return true; }
        if (t.IsEnum) { v = x!.ToString(); return true; }
        if (Plain(t)) { v = x; return true; }
        if (t == typeof(double[]) || t == typeof(double[,])) { if (x == null) return false; var l = new List<object>(); foreach (double a in (IEnumerable)x) l.Add(Num(a)); v = l; return true; }
        if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>) && Ours(t.GetGenericArguments()[0]))
        {
            var l = new List<object>(); foreach (object a in (IEnumerable)x!) l.Add(Take(a)); v = l; return true;
        }
        if (x != null && (Ours(t) || Inside.Contains(t))) { v = Take(x); return true; }
        return false;
    }

    private static bool Read(Type t, JsonElement e, object? now, out object? v)
    {
        v = null;
        if (Nullable.GetUnderlyingType(t) is { } inner) return e.ValueKind == JsonValueKind.Null || Read(inner, e, null, out v);
        if (e.ValueKind == JsonValueKind.Null) return t == typeof(string);
        if (t == typeof(double)) { v = Num(e); return true; }
        if (t == typeof(Vec3)) { if (e.GetArrayLength() != 3) return false; v = new Vec3(Num(e[0]), Num(e[1]), Num(e[2])); return true; }
        if (t.IsEnum) { if (!Enum.TryParse(t, e.GetString(), out v)) { v = null; return false; } return true; }
        if (t == typeof(bool)) { v = e.GetBoolean(); return true; }
        if (t == typeof(int)) { v = e.GetInt32(); return true; }
        if (t == typeof(long)) { v = e.GetInt64(); return true; }
        if (t == typeof(string)) { v = e.GetString(); return true; }
        if (now is double[] or double[,])
        {
            var to = (Array)now; if (to.Length != e.GetArrayLength()) return false;
            int k = 0, wide = to.Rank == 2 ? to.GetLength(1) : 1;
            foreach (JsonElement a in e.EnumerateArray()) { if (to.Rank == 2) to.SetValue(Num(a), k / wide, k % wide); else to.SetValue(Num(a), k); k++; }
            v = now; return true;
        }
        if (now is IList list && t.IsGenericType && Ours(t.GetGenericArguments()[0]))
        {
            Type of = t.GetGenericArguments()[0]; list.Clear();
            foreach (JsonElement a in e.EnumerateArray()) list.Add(Filled(of, null, a));
            v = now; return true;
        }
        if (Inside.Contains(t) && now != null) { Give(now, e); v = now; return true; }
        if (Ours(t)) { v = Filled(t, now, e); return true; }
        return false;
    }

    /// <summary>A struct with its fields put back (the read-only ones of a record too).</summary>
    private static object Filled(Type t, object? now, JsonElement e)
    {
        object box = now ?? RuntimeHelpers.GetUninitializedObject(t);
        foreach (FieldInfo f in t.GetFields(Own))
            if (e.TryGetProperty(f.Name, out JsonElement x) && Read(f.FieldType, x, f.GetValue(box), out object? v)) f.SetValue(box, v);
        return box;
    }

    // JSON has no "not a number" and no infinity
    private static object Num(double x) => double.IsFinite(x) ? x : x.ToString(CultureInfo.InvariantCulture);
    private static double Num(JsonElement e) => e.ValueKind == JsonValueKind.Number ? e.GetDouble() : double.Parse(e.GetString()!, CultureInfo.InvariantCulture);
}
