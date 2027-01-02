using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using KSA;

namespace KittenIce;

/// <summary>
/// Which Starships are worn and how much (WearShader draws it). Who a ship is and how much heat it has taken is kept by KittenJeb with its fleet, in
/// the saved game; it hands us <see cref="Of"/>. Without KittenJeb every ship is new.
/// </summary>
public static class Wear
{
    /// <summary>Set by KittenJeb: for a ship's hull, its wear 0..127 and its own number 0..127 above it (bits 7..13); below 0: not known.</summary>
    public static Func<Part, int>? Of;

    internal readonly record struct Code(int Kind, int Dose, int Seed);

    /// <summary>Replaced, never changed: the render hook reads it from any thread.</summary>
    internal static volatile Dictionary<Part, Code> Map = new();
    internal static string Status = "no ship";
    /// <summary>An ice part without any ice, to carry the wear alone.</summary>
    internal static readonly (float t, float f, float w, int flags) Bare = IceShader.Pack(0, -40, 0, -40, -40, -40, 1, 1, 0, 0, false, 0);

    private static long _next, _logAt;
    private static readonly List<Part> Cores = new();

    internal static int KindOf(string id) => id switch
    {
        "KJV3_SHIP_CORE" => 0,
        "KJV3_SHIP_PEZ" or "KJV3_SHIP_CARGO" => 1,
        "KJV3_SHIP_FWD_LEFT_FLAP" or "KJV3_SHIP_FWD_RIGHT_FLAP" => 2,
        "KJV3_SHIP_AFT_LEFT_FLAP" or "KJV3_SHIP_AFT_RIGHT_FLAP" => 3,
        _ => -1,
    };

    /// <summary>The nose section's moving door has a frame of its own.</summary>
    internal static int Piece(Part p, int kind) => kind == 1 ? PieceOf(p.Template?.Id ?? "") : kind;
    /// <summary>... and each of the V3 Cargo's two big doors has its hinge's: drawn as the nose section, a whole door took the colours of the shield's edge (user 01-01-2027).</summary>
    internal static int PieceOf(string id) => id.StartsWith("KJV3_SHIP_CARGO_DoorR", StringComparison.Ordinal) ? 5 : id.StartsWith("KJV3_SHIP_CARGO_DoorL", StringComparison.Ordinal) ? 6 : id.Contains("_Anim", StringComparison.Ordinal) ? 4 : 1;

    private static readonly ConditionalWeakTable<PartModelDynamic, StrongBox<int>> Surfaces = new();

    /// <summary>1 the shield's tiles, 2 bare steel, 0 what stays as it is.</summary>
    internal static int Surface(PartModelDynamic m)
    {
        if (Surfaces.TryGetValue(m, out var box)) return box.Value;
        string id = m.Template?.Material?.Value?.Id ?? "";
        int surf = id.Contains("_TILES", StringComparison.Ordinal) ? 1 : id.Contains("_STEEL", StringComparison.Ordinal) ? 2 : 0;
        Surfaces.AddOrUpdate(m, new StrongBox<int>(surf));
        return surf;
    }

    internal static void Update()
    {
        long now = Environment.TickCount64;
        if (now < _next) return;
        _next = now + 250;
        var s = Settings.Current;
        var map = new Dictionary<Part, Code>();
        string say = "";
        try
        {
            if (s.Wear && (Of != null || s.ForceWear >= 0) && Universe.CurrentSystem is { } system)
                foreach (Vehicle v in system.All.OfType<Vehicle>())
                {
                    if (v is KittenEva || v.Parts is not { } tree) continue;
                    Cores.Clear();
                    foreach (Part p in tree.Parts) if (!p.IsSubPart && KindOf(p.Template.Id) == 0) Cores.Add(p);
                    if (Cores.Count == 0) continue;
                    foreach (Part p in tree.Parts)
                    {
                        if (p.IsSubPart) continue;
                        int kind = KindOf(p.Template.Id);
                        if (kind < 0) continue;
                        // two ships docked: each piece is of the nearer hull
                        Part core = Cores[0];
                        for (int i = 1; i < Cores.Count; i++)
                            if ((Cores[i].PositionVehicleAsmb - p.PositionVehicleAsmb).LengthSquared() < (core.PositionVehicleAsmb - p.PositionVehicleAsmb).LengthSquared()) core = Cores[i];
                        int code = Of?.Invoke(core) ?? -1;
                        if (s.ForceWear >= 0) code = (int)(Math.Clamp(s.ForceWear, 0, 1) * 127) | (code >= 0 ? code & ~127 : 42 << 7);
                        if (code < 0 || (code & 127) == 0) continue;
                        map[p] = new Code(kind, code & 127, code >> 7 & 127);
                        if (kind == 0) say += $"{(say.Length > 0 ? ", " : "")}'{v.Id}' {(code & 127) / 1.27:0} % (marks no. {code >> 7 & 127})";
                    }
                }
        }
        catch (Exception ex) { Log.Debug($"wear: {ex.Message}"); return; }
        Status = say.Length > 0 ? say : "no ship has re-entered yet";
        if (map.Count > 0 || Map.Count > 0) Map = map;
        if (map.Count == 0 || now < _logAt) return;
        _logAt = now + 30000;
        Log.Info("WEAR " + say);
    }

    internal static void Clear() => Map = new();
}
