using System;
using KittenJeb.Core.Guidance;
using KittenJeb.Game.Econ;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.MarsBase;

/// <summary>
/// The landing legs of a Martian ship (user 01-01-2027: "las patas seran una cosa como el puerto de combustible activo, una cosa que añadir"): six that live inside the engine bay,
/// one part on the core of a ship V3 Cargo (tools/mars/packlegs.py). They come out by the part's own clip and stand on solid soles, so the game itself keeps the ship up, in a warp and after a load too.
/// It is written with the ship (Craft.Legs) and goes on again whenever she is made again.
/// </summary>
internal static class MarsLegs
{
    public const double Usd = 6e6;
    public static bool Takes(Fleet.Upper u) => u is Fleet.Upper.Bay;
    public static bool Has(PartTree tree) { foreach (Part p in tree.Parts) if (p.Template?.Id == LegGeo.Part) return true; return false; }
    public static bool Has(Vehicle? v) { try { return v != null && Has(v.Parts); } catch { return false; } }

    /// <summary>Onto the ship's core, in its own frame. "": they are there (or were).</summary>
    public static string Fit(PartTree tree)
    {
        if (Has(tree)) return "";
        Part? core = null;
        foreach (Part p in tree.Parts) if (p.Template?.Id == RefuelPort.Core) { core = p; break; }
        if (core == null) return "only a ship V3 takes the landing legs";
        PartTemplate? tpl = Rideshare.RideBook.Template(LegGeo.Part);
        if (tpl == null) return $"the part {LegGeo.Part} is not in the pack";
        var part = new Part(tpl.Id, tpl);
        part.CreateOwnTree();
        part.Asmb2ParentAsmb = core.Asmb2ParentAsmb;
        part.PositionParentAsmb = core.PositionParentAsmb;
        part.ResetCachedPosMatrixValues();
        if (!core.AddChild(part, true)) return "KSA did not join the legs to the ship";
        try { if (part.Connectors[0].Connection == null) Part.Connection.Connect(part.Connectors[0], core); }
        catch (Exception ex) { Log.Warn($"Mars legs: joint: {ex.Message}"); }
        part.SetStage(core.Stage);
        tree.ResetCachedPosMatrixValues();
        tree.ReinitializeDerivedValues();
        Log.Info("Mars legs: fitted to the ship's core");
        return "";
    }

    /// <summary>Time for them, in a landing: not for a tower's arms nor for the sea, and late (ThinAir.LegsOut).</summary>
    internal static bool Out(bool tower, bool sea, LandingPhase phase, double toTouch, double height) => !tower && !sea && ThinAir.LegsOut(phase, toTouch, LegGeo.Seconds, height);

    /// <summary>It stands on the ground with them. The springs' word is not enough: down to the end of their stroke (a heavy landing, a loaded game) the ship
    /// rests on KSA's own contact and they feel nothing. S93, 01-01-2027: never parked, and the whole Mars base ran in full physics at any warp.</summary>
    public static bool Standing(Vehicle v) => Has(v) && (LegSuspension.InContact(v) || v.Situation.HasTerrainContact());

    /// <summary>In again once it is well off the ground.</summary>
    public static void AfterLiftOff(Vehicle v)
    {
        if (!Has(v) || LandingLegs.State(v) is not ("EXTENDED" or "EXTENDING") || KsaBridge.OnGround(v) || v.GetRadarAltitude() < 150) return;
        LandingLegs.Retract(v);
    }
}
