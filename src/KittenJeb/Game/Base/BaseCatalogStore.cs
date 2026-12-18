using System;
using Brutal.Numerics;
using G = KittenJeb.Game.Base.BaseGeo;
using L = KittenJeb.Game.Base.WarehouseLayout;

namespace KittenJeb.Game.Base;

internal static partial class BaseCatalog
{
    /// <summary>The colony store's shaft head (user 11-19, Game/Base/Warehouse.cs): the headhouse over the shaft, its headframe and hoist, the lift
    /// and its roller door. What the Optimus set on its deck goes down into the store under the ground; what the colony needs comes up.</summary>
    private static Blueprint Warehouse()
    {
        var b = new Blueprint
        {
            Id = "warehouse", Name = "Colony store (lift shaft)",
            Info = "The door to the colony store under the ground: the Optimus set the materials on the lift's deck, the roller door rolls down and the lift takes them down; what the colony needs comes back up. No limit below: the plants never stop for room, and the stockpiles stay small (fewer items drawn: more fps).",
            PadCentre = L.PadC, PadHalf = L.PadH,
        };
        b.Stages.Add(Survey(b.PadCentre, b.PadHalf));
        b.Stages.Add(Ground(b.PadCentre, b.PadHalf));
        var sh = new StageDef { Name = "Shaft collar", Info = "the shaft's collar cast round its mouth, the lining's top ring welded in" };
        foreach (double x in new[] { -L.ShaftHx - 0.5, L.ShaftHx + 0.5 })
            foreach (double y in new[] { L.ShaftY0 + 0.6, L.ShaftY1 - 0.6 })
                sh.Elements.Add(new ElementDef { Name = "collar block", Model = -1, At = new double3(x, y, 0), Needs = Item.Footing, Work = Work.Place, Seconds = 8, Spot = new double3(x + (x < 0 ? -0.9 : 0.9), y, 0) });
        sh.Elements.Add(new ElementDef { Name = "lining ring", Model = -1, At = new double3(0, L.ShaftY0, 0), Needs = Item.Plate, Tool = Tool.Welder, Work = Work.Weld, Seconds = 16, Spot = new double3(0, L.ShaftY0 - 1.2, 0), Order = 1 });
        b.Stages.Add(sh);
        var h = new StageDef { Name = "Headhouse", Info = "the shed's frames and walls, the headframe on its roof, the hoist house behind" };
        h.Elements.Add(new ElementDef { Name = "headhouse frames", Model = G.WhHouse, At = new double3(0, 0, 0), Needs = Item.Beam, Tool = Tool.Welder, Work = Work.Weld, Seconds = 20, Spot = new double3(-L.HouseHx - 1.0, -L.HouseHy - 0.8, 0), High = true });
        for (int k = 0; k < 3; k++)
            h.Elements.Add(new ElementDef { Name = "wall panels", Model = -1, At = new double3(-2.2 + k * 2.2, L.HouseHy, 2.0), Needs = Item.Plate, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 12, Spot = new double3(-L.HouseHx - 0.9, -1.5 + k * 1.5, 0), Order = 1, High = true });
        h.Elements.Add(new ElementDef { Name = "headframe", Model = -1, At = new double3(0, 0, 6.0), Needs = Item.Beam, Tool = Tool.Welder, Work = Work.Weld, Seconds = 18, Spot = new double3(L.HouseHx + 1.0, 0, 0), Order = 2, High = true });
        b.Stages.Add(h);
        var lf = new StageDef { Name = "Lift", Info = "the hoist and its drum, the deck and its cage, the roller door, the controls" };
        lf.Elements.Add(new ElementDef { Name = "hoist", Model = -1, At = new double3(0, L.HouseHy + 1.35, 1.2), Needs = Item.KitSystems, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 16, Spot = new double3(1.8, L.HouseHy + 1.35, 0) });
        lf.Elements.Add(new ElementDef { Name = "lift deck", Model = -1, At = new double3(0, 0, 0), Needs = Item.Plate, Tool = Tool.Welder, Work = Work.Weld, Seconds = 16, Spot = new double3(0, L.ShaftY0 - 1.1, 0), Order = 1 });
        lf.Elements.Add(new ElementDef { Name = "roller door", Model = -1, At = new double3(0, -L.HouseHy, 3.0), Needs = Item.Plate, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 12, Spot = new double3(1.2, -L.HouseHy - 1.0, 0), Order = 2 });
        lf.Elements.Add(new ElementDef { Name = "controls", Model = -1, At = new double3(-L.HouseHx + 0.3, -L.HouseHy + 0.9, 1.4), Needs = Item.KitSystems, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 10, Spot = new double3(-L.HouseHx + 1.0, -L.HouseHy + 0.9, 0), Order = 2 });
        b.Stages.Add(lf);
        return b;
    }
}
