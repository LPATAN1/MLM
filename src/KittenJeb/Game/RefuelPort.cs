using System;
using KittenJeb.Game.Econ;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// The refuelling port (user 01-01: "poder elegir o instalar el modulo activo de repostaje" on the Starship V3 with Starlinks and on the V3 Cargo): the tanker's active docking hardware on any ship V3,
/// so that a depot fills her for the Moon, Mars or a high orbit. It is written with the ship (Craft.Port) and goes on again whenever she is made again.
/// </summary>
internal static class RefuelPort
{
    public const string Part = ShipParts.V3 + "SHIP_DOCKING_HARDWARE_M", Passive = ShipParts.V3 + "SHIP_DOCKING_HARDWARE_F", Core = ShipParts.V3 + "SHIP_CORE";
    public const double Usd = 3e6;

    /// <summary>The Moon's ships and the depot have their own.</summary>
    public static bool Takes(Fleet.Upper u) => u is Fleet.Upper.Ship or Fleet.Upper.Bay;

    public static bool Has(PartTree tree) { foreach (Part p in tree.Parts) if (p.Template?.Id is Part or Passive) return true; return false; }

    /// <summary>On the ship's core, by its own node. "": it is there (or was).</summary>
    public static string Fit(PartTree tree)
    {
        if (Has(tree)) return "";
        Part? core = null;
        foreach (Part p in tree.Parts) if (p.Template?.Id == Core) { core = p; break; }
        if (core == null) return "only a ship V3 takes the refuelling port";
        string no = Attach(core, Part);
        if (no.Length > 0) { Log.Warn($"refuelling port: {no}"); return no; }
        tree.ResetCachedPosMatrixValues();
        tree.ReinitializeDerivedValues();
        Log.Info("refuelling port: fitted to the ship's core");
        return "";
    }

    internal static string Attach(Part core, string id)
    {
        PartTemplate? tpl = Rideshare.RideBook.Template(id);
        if (tpl == null) return $"the part {id} is not in the pack";
        var part = new Part(tpl.Id, tpl);
        part.CreateOwnTree();
        part.Asmb2ParentAsmb = core.Asmb2ParentAsmb;
        part.PositionParentAsmb = core.PositionParentAsmb;
        part.ResetCachedPosMatrixValues();
        if (!core.AddChild(part, true)) return "KSA did not join it to the ship";
        try { core.GetConnectorInstance("_c5_node_Docking").Connect(part.GetConnectorInstance("_c1_node_Docking")); }
        catch (Exception ex) { Log.Warn($"refuelling port: connectors: {ex.Message}"); }
        part.SetStage(core.Stage);
        return "";
    }
}
