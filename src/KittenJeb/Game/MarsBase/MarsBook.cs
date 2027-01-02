using System;
using System.Linq;
using KittenJeb.Game.Econ;
using KittenJeb.Game.Payload;
using KittenJeb.Game.Rideshare;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.MarsBase;

/// <summary>
/// The Mars cargo lift as a payload of the list (MarsLift is how it works): any ship V3 Cargo that has it in its bay is a Martian one. What its two crates hold is chosen as the lunar ship's is
/// (Cargo.Plan) and written down by the ship's own name when it is paid for, so it goes with her from the factory to the pad and to Mars (Fleet.LoadKey).
/// </summary>
internal static class MarsBook
{
    public const string Name = "Mars cargo lift";
    public const double Usd = 18e6;

    public static bool Is(string? name) => string.Equals(name, Name, StringComparison.OrdinalIgnoreCase);
    internal static bool ForBench;
    public static bool Installed => ForBench || RideBook.Template(MarsGeo.Lift) != null;

    public static PayloadBook.Entry? Entry(string? name) => !Is(name) ? null : new PayloadBook.Entry
    {
        Name = Name, Save = "", Connector = 0, P = new[] { MarsGeo.NodeX, 0.0, 0 }, Dry = MarsGeo.Kg, Parts = 1, Height = MarsGeo.Height, Width = MarsGeo.Width, Depth = MarsGeo.Depth,
        Usd = Usd + Cargo.Price(Cargo.Plan), Front = MarsGeo.Front, Side = MarsGeo.Side,
    };

    /// <summary>A new one, its two crates on it.</summary>
    public static PartTree? Make()
    {
        if (RideBook.Template(MarsGeo.Lift) is not { } tpl) { Log.Warn($"mars lift: the part {MarsGeo.Lift} is not in the pack (tools/mars/install.py)"); return null; }
        var tree = new Part(tpl.Id, tpl).CreateOwnTree();
        tree.ResetCachedPosMatrixValues();
        tree.ReinitializeDerivedValues();
        return tree;
    }

    /// <summary>That ship's payload is paid for: what is in the crates from now on, or that there are none.</summary>
    public static void Bought(string ship, string? payload)
    {
        if (ship.Length == 0) return;
        if (Is(payload)) Money.S.Loads[ship] = Cargo.Plan.Copy(); else Money.S.Loads.Remove(ship);
    }

    /// <summary>What it is worth aboard: itself and its crates' goods.</summary>
    public static double Worth(string vehicle) => Usd + Cargo.Price(Money.S.Loads.TryGetValue(Fleet.LoadKey(vehicle), out Cargo.Load? l) ? l : Cargo.Plan);
}
