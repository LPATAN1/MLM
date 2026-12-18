using System;
using Brutal.Numerics;
using G = KittenJeb.Game.Base.BaseGeo;

namespace KittenJeb.Game.Base;

/// <summary>
/// The mini reactor (user 11-20: "enano, del tamaño de un Optimus, ya viene todo ensamblado ... que dé para 2 fundidores T1 ... 10 años"):
/// a heat-pipe fission core with closed-Brayton turbo-alternators, ~0.7 MWt -> ~175 kWe steady, day and night (two T1 refineries at full power
/// draw 2 x 85 kW). SP-100 class: the core module is Optimus-sized (1 m across, 2.1 m tall on its skid, ~6 t with its folded radiators); the
/// ~0.5 MW it cannot turn into power leaves through four radiator wings that unfold to 8 m (~58 m2 of panel, both faces at ~550 K).
/// Made and fuelled on the Earth, it comes in the starter cargo's container as one item (user: "como un item individual, se pone en el sitio y
/// ya se construye"): placed from BUILD > POWER, an Optimus brings it on a pallet jack, sets it on its footing, the crew unfolds the wings and
/// connects it. Ten full-power years of fuel (Site.StoredJ counts the energy it has given); spent, it stops.
/// Models: tools/hls/blender/kit_props.py (nm_core, nm_wing, nm_packed - the item).
/// </summary>
internal static partial class BaseCatalog
{
    public const double MiniW = 175e3;
    public static readonly double MiniLifeJ = MiniW * 10 * 365.25 * 86400;
    public const double MiniWingRoot = 0.62, MiniWingL = 8.0;

    private static Blueprint NukeMini()
    {
        var b = new Blueprint
        {
            Id = "nuke_mini", Name = "Mini reactor (fission, 175 kWe)", Power = MiniW, Steady = true, HasPad = false,
            Info = "A small fission reactor made and fuelled on the Earth, the size of an Optimus: about 175 kW day and night for ten years, enough for two T1 refineries. Its four radiator wings unfold to 8 m. Keep habitats away from it.",
            PadCentre = new double2(0, 0), PadHalf = new double2(MiniWingL * 0.72 + 0.6, MiniWingL * 0.72 + 0.6),
        };
        b.Stages.Add(Survey(b.PadCentre, new double2(2.0, 2.0)));
        var f = new StageDef { Name = "Footing", Info = "a sintered basalt footing for the skid" };
        f.Elements.Add(new ElementDef { Name = "footing", Model = -1, At = double3.Zero, Needs = Item.Footing, Work = Work.Place, Seconds = 10, Spot = new double3(0, -1.3, 0) });
        b.Stages.Add(f);
        var d = new StageDef { Name = "Set down", Info = "the reactor brought on a pallet jack from the stockpile and set on its footing" };
        d.Elements.Add(new ElementDef { Name = "reactor", Model = G.NmCore, At = double3.Zero, Needs = Item.MiniReactor, Work = Work.Place, Seconds = 20, Spot = new double3(0, -1.4, 0) });
        b.Stages.Add(d);
        var w = new StageDef { Name = "Radiators", Info = "the four radiator wings unfolded and latched (impact driver)" };
        for (int k = 0; k < 4; k++)
        {
            double a = Math.PI / 4 + k * Math.PI / 2;
            double2 u = new(Math.Cos(a), Math.Sin(a));
            w.Elements.Add(new ElementDef
            {
                Name = "radiator wing", Model = G.NmWing, At = new double3(u.X * MiniWingRoot, u.Y * MiniWingRoot, 0), Rot = doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), a),
                Tool = Tool.Driver, Work = Work.Bolt, Seconds = 30, Spot = new double3(u.X * 1.6 - u.Y * 0.9, u.Y * 1.6 + u.X * 0.9, 0),
            });
        }
        b.Stages.Add(w);
        var c = new StageDef { Name = "Connect", Info = "the power cabinet's junction bolted, the core started" };
        c.Elements.Add(new ElementDef { Name = "junction", Model = G.Junction, At = new double3(1.6, -1.4, 0), Tool = Tool.Driver, Work = Work.Bolt, Seconds = 8, Spot = new double3(1.6, -2.1, 0) });
        b.Stages.Add(c);
        return b;
    }
}
