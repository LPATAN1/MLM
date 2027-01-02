using System;
using System.Collections.Generic;
using System.Linq;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// The supply crate's own looks (user 01-01-2027: "habían 2 cajas de Optimus, pero yo solo tenía 1"): a cargo container with the Optimus crate's measures (tools/supply). Until 425 both crates
/// were drawn with the same body, OPTIMUS written on it. It is only drawn in its place (CargoLift.CratePrefix), aboard, on the lift and on the ground: no part of a ship or of a saved game changes.
/// </summary>
internal static class SupplyCrate
{
    public const string Vis = "KJ_SUPPLYVIS", BodyModel = OptimusCrateGeo.Prefix + "Body_M0_Model";
    private static PartModelDynamic? _model;
    private static bool _tried;

    /// <summary>Is the crate this model draws one of supplies? aboard: the place it travels in (0, 1), or -1: this vehicle is a crate itself.</summary>
    public static bool Wanted(string model, int down, Func<int, bool> supplies, bool itself)
    {
        if (model == CargoLiftGeo.CrateModel) return supplies(Math.Clamp(down, 0, 1));            // on the platform: the first, and once it is off, the one fetched after it
        if (model == CargoLiftGeo.ShelfModel) return supplies(1);                                 // hanging over it: always the second
        return itself && model.StartsWith(OptimusCrateGeo.Prefix, StringComparison.Ordinal);      // on its own: its body and every moving piece of the robots' crate
    }

    public static bool For(Vehicle v, string model) => Wanted(model, model == CargoLiftGeo.CrateModel ? CargoLift.CratesOut(v) : 0, n => Econ.Cargo.BayOf(v.Id, n) == Econ.Cargo.Bay.Supplies, CargoLift.IsSupply(v));

    /// <summary>Null: not in the part pack (an older one): the old looks.</summary>
    public static PartModelDynamic? Model()
    {
        if (_tried) return _model;
        _tried = true;
        try
        {
            // (Get, not TryGet: KSA's TryGet does not look among the parts and always said no, so the container was never drawn - 428)
            PartTemplate? tpl = null;
            try { tpl = ModLibrary.Get<PartTemplate>(Vis); } catch (Exception ex) { Log.Debug($"supply crate: {ex.Message}"); }
            if (tpl == null) { Log.Warn($"supply crate: {Vis} is not in the pack (tools/supply/pack.py)"); return null; }
            PartTree tree = new Part(tpl.Id, tpl).CreateOwnTree();
            tree.ReinitializeDerivedValues();
            foreach (ref PartModelDynamicModule m in tree.Modules.Get<PartModelDynamicModule>()) { _model = m.PartModelDynamic; break; }
            Log.Info($"supply crate: its model is {(_model != null ? "ready" : "MISSING")}");
        }
        catch (Exception ex) { Log.Error("supply crate: model", ex); }
        return _model;
    }
}
