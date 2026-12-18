using System;
using Brutal.Numerics;
using G = KittenJeb.Game.Base.BaseGeo;
using L = KittenJeb.Game.Base.LabLayout;

namespace KittenJeb.Game.Base;

internal static partial class BaseCatalog
{
    private static double3 P3(double2 p, double z = 0) => new(p.X, p.Y, z);

    /// <summary>The process research lab (user 11-18, docs/PROGRESION.md): an open-sided hall of lunar aluminium portal frames with a regolith-
    /// filled roof (shade, dust and micrometeoroid cover), its rigs under it and in the test yard. All of it lunar but the rigs' electronics.</summary>
    private static Blueprint LabProcess()
    {
        var b = new Blueprint
        {
            Id = "lab_process", Name = "Process research lab (Optimus)", Consumer = true,
            Info = "Two Optimus run experiments on the colony's own materials and machines: a vacuum furnace with a mini MRE cell, a hot press, a tensile tester, a thermal-vacuum chamber, a cycler rack, a laser bench, a microscope bench and the console under the hall; a spin pit, a wear rig and a robot test track in the yard. Each research's cycles use its own rigs, a different sample each time. 60-300 kW.",
            PadCentre = L.PadC, PadHalf = L.PadH,
        };
        b.Stages.Add(Survey(b.PadCentre, b.PadHalf));
        b.Stages.Add(Ground(b.PadCentre, b.PadHalf));
        var f = new StageDef { Name = "Foundations", Info = "sintered footings under the hall's eight columns" };
        foreach (double x in new[] { -L.HallHx, -L.HallHx / 3, L.HallHx / 3, L.HallHx })
            foreach (double y in new[] { L.Hall.Y - L.HallHy, L.Hall.Y + L.HallHy })
                f.Elements.Add(new ElementDef { Name = "column footing", Model = -1, At = new double3(x, y, 0), Needs = Item.Footing, Work = Work.Place, Seconds = 8, Spot = new double3(x + (x < 0 ? 1.0 : -1.0), y, 0) });
        b.Stages.Add(f);
        var h = new StageDef { Name = "Hall", Info = "the portal frames welded up, the roof plates bolted on and covered with regolith" };
        h.Elements.Add(new ElementDef { Name = "portal frames", Model = G.LabHall, At = P3(L.Hall), Needs = Item.Beam, Tool = Tool.Welder, Work = Work.Weld, Seconds = 20, Spot = new double3(-L.HallHx + 1.2, L.Hall.Y - L.HallHy - 1.0, 0), High = true });
        for (int k = 0; k < 3; k++)
            h.Elements.Add(new ElementDef { Name = "portal frame", Model = -1, At = new double3(-L.HallHx / 3 + k * L.HallHx / 3, L.Hall.Y, 0), Needs = Item.Beam, Tool = Tool.Welder, Work = Work.Weld, Seconds = 16,
                Spot = new double3(-L.HallHx / 3 + k * L.HallHx / 3, L.Hall.Y - L.HallHy - 1.0, 0), Order = 1, High = true });
        for (int k = 0; k < 4; k++)
            h.Elements.Add(new ElementDef { Name = "roof plate", Model = -1, At = new double3(-L.HallHx + 2.25 + k * 4.5, L.Hall.Y, L.HallH), Needs = Item.Plate, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 12,
                Spot = new double3(-L.HallHx + 2.25 + k * 4.5, L.Hall.Y + L.HallHy + 1.0, 0), Order = 2, High = true });
        b.Stages.Add(h);
        var r = new StageDef { Name = "Rigs", Info = "the experiment rigs set up and wired: furnace, press, tensile tester, chamber, cycler, laser, microscope, console, spin pit, wear rig, test track, sample rack" };
        void AddRig(Rig rig, int model, Item need, Tool tool, Work work, double secs, double2 foot)
        {
            var p = L.Place(rig);
            r.Elements.Add(new ElementDef { Name = p.Name[4..], Model = model, At = P3(p.At), Rot = Yaw(p.Yaw), Needs = need, Tool = tool, Work = work, Seconds = secs, Spot = P3(p.Spot), Foot = foot });
        }
        AddRig(Rig.Furnace, G.LabFurnace, Item.KitSystems, Tool.Driver, Work.Bolt, 18, new double2(1.0, 0.9));
        AddRig(Rig.Press, G.LabPress, Item.Beam, Tool.Welder, Work.Weld, 16, new double2(0.9, 0.8));
        AddRig(Rig.Tensile, G.LabTensile, Item.Beam, Tool.Driver, Work.Bolt, 14, new double2(0.8, 0.6));
        AddRig(Rig.Thermal, G.LabThermal, Item.Plate, Tool.Welder, Work.Weld, 18, new double2(1.6, 1.0));
        AddRig(Rig.Microscope, G.LabMicro, Item.KitInterior, Tool.None, Work.Place, 10, new double2(1.0, 0.45));
        AddRig(Rig.Cycler, G.LabCycler, Item.Battery, Tool.Driver, Work.Bolt, 12, new double2(1.0, 0.45));
        AddRig(Rig.Laser, G.LabLaser, Item.KitSystems, Tool.Driver, Work.Bolt, 12, new double2(1.1, 0.45));
        AddRig(Rig.Console, G.LabConsole, Item.KitSystems, Tool.Driver, Work.Bolt, 12, new double2(1.1, 0.5));
        AddRig(Rig.Spin, G.LabSpin, Item.Footing, Tool.None, Work.Place, 14, new double2(1.8, 1.8));
        AddRig(Rig.Wear, G.LabWear, Item.Beam, Tool.Welder, Work.Weld, 14, new double2(1.2, 0.9));
        r.Elements.Add(new ElementDef { Name = "test track", Model = G.LabTrack, At = P3(L.TrackC), Needs = Item.PadTiles, Work = Work.Place, Seconds = 14, Spot = P3(L.TrackC + new double2(0, -L.TrackR - 1.0)) });
        r.Elements.Add(new ElementDef { Name = "sample rack", Model = G.LabRack, At = P3(L.Rack), Rot = Yaw(-Math.PI / 2), Needs = Item.Beam, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 10, Spot = P3(L.RackSpot), Foot = new double2(0.5, 1.5) });
        b.Stages.Add(r);
        var pw = new StageDef { Name = "Power", Info = "the junction to the colony's grid" };
        pw.Elements.Add(new ElementDef { Name = "junction", Model = G.Junction, At = P3(L.Junction), Tool = Tool.Driver, Work = Work.Bolt, Seconds = 6, Spot = P3(L.Junction + new double2(0.6, 0.6)) });
        b.Stages.Add(pw);
        return b;
    }

    /// <summary>The science module (user 11-18): a pressurised 12 x 6 m module of lunar aluminium under a regolith berm on its back, a window
    /// band on its front, its airlock on +X; inside the glovebox, the microscope desk, the greenhouse racks and the screen wall; the telescope
    /// on its pier outside. Two kittens of the crew work in it.</summary>
    private static Blueprint LabScience()
    {
        var b = new Blueprint
        {
            Id = "lab_science", Name = "Science module (Kittens)", Consumer = true,
            Info = "A pressurised lab for two kittens of the crew: a glovebox, a microscope desk, greenhouse racks under pink LEDs and a screen wall inside; a telescope on its pier outside. They put their helmets on in the airlock for the field work: geology on the rim, instruments set out round the colony. Needs a finished habitat in the colony. 40-75 kW.",
            PadCentre = L.SciPadC, PadHalf = L.SciPadH,
        };
        b.Stages.Add(Survey(b.PadCentre, b.PadHalf));
        b.Stages.Add(Ground(b.PadCentre, b.PadHalf));
        var f = new StageDef { Name = "Foundations", Info = "six sintered footings under the module" };
        foreach (double x in new[] { -4.5, 0.0, 4.5 })
            foreach (double y in new[] { L.Module.Y - 2.2, L.Module.Y + 2.2 })
                f.Elements.Add(new ElementDef { Name = "footing", Model = -1, At = new double3(x, y, 0), Needs = Item.Footing, Work = Work.Place, Seconds = 8, Spot = new double3(x + 0.9, y < L.Module.Y ? y - 1.4 : y + 1.4, 0) });
        b.Stages.Add(f);
        var sh = new StageDef { Name = "Shell", Info = "the pressure shell's frames and panels, the window band, sealed and tested" };
        sh.Elements.Add(new ElementDef { Name = "module frame", Model = G.SciModule, At = P3(L.Module), Needs = Item.Beam, Tool = Tool.Welder, Work = Work.Weld, Seconds = 20, Spot = new double3(-L.ModHx - 1.2, L.Module.Y, 0), High = true });
        for (int k = 0; k < 4; k++)
            sh.Elements.Add(new ElementDef { Name = "shell panel", Model = -1, At = new double3(-4.5 + k * 3.0, L.Module.Y, 1.8), Needs = Item.Plate, Tool = Tool.Welder, Work = Work.Weld, Seconds = 14,
                Spot = new double3(-4.5 + k * 3.0, L.Module.Y - L.ModHy - 1.0, 0), Order = 1, High = true });
        sh.Elements.Add(new ElementDef { Name = "airlock", Model = -1, At = P3(L.OuterDoor), Needs = Item.KitAirlock, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 16, Spot = P3(L.OuterDoor + new double2(1.2, -1.2)), Order = 2 });
        b.Stages.Add(sh);
        var o = new StageDef { Name = "Outfitting", Info = "the glovebox, the microscope desk, the greenhouse racks, the screen wall, the life support" };
        o.Elements.Add(new ElementDef { Name = "glovebox", Model = G.SciGlovebox, At = new double3(-3.6, 4.4, L.FloorZ), Needs = Item.KitInterior, Work = Work.Place, Seconds = 10, Spot = new double3(-3.6, -2.2, 0) });
        o.Elements.Add(new ElementDef { Name = "microscope desk", Model = G.SciDesk, At = new double3(-0.6, 4.4, L.FloorZ), Needs = Item.KitInterior, Work = Work.Place, Seconds = 10, Spot = new double3(-0.6, -2.2, 0) });
        o.Elements.Add(new ElementDef { Name = "greenhouse racks", Model = G.SciGreen, At = new double3(3.0, 4.4, L.FloorZ), Needs = Item.KitInterior, Work = Work.Place, Seconds = 10, Spot = new double3(3.0, -2.2, 0) });
        o.Elements.Add(new ElementDef { Name = "screen wall", Model = G.SciBoard, At = new double3(-5.7, 1.7, L.FloorZ), Rot = Yaw(Math.PI / 2), Needs = Item.KitSystems, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 12, Spot = new double3(-7.4, 1.7, 0) });
        o.Elements.Add(new ElementDef { Name = "lab benches and cabinets", Model = G.SciBench, At = new double3(L.Module.X, L.Module.Y, L.FloorZ), Needs = Item.KitInterior, Work = Work.Place, Seconds = 14, Spot = new double3(1.0, -2.2, 0), Order = 1 });
        o.Elements.Add(new ElementDef { Name = "helmet station", Model = G.SciHelmetRack, At = new double3(L.HelmetRack.X, L.HelmetRack.Y, L.FloorZ), Rot = Yaw(Math.PI), Needs = Item.KitInterior, Work = Work.Place, Seconds = 10, Spot = new double3(L.HelmetRack.X, -2.2, 0), Order = 1 });
        o.Elements.Add(new ElementDef { Name = "life support", Model = -1, At = new double3(4.6, 1.0, L.FloorZ), Needs = Item.KitSystems, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 12, Spot = new double3(4.6, -2.2, 0) });
        b.Stages.Add(o);
        var t = new StageDef { Name = "Telescope", Info = "the telescope's pier cast, its mount and tube set up" };
        t.Elements.Add(new ElementDef { Name = "telescope", Model = G.SciTelescope, At = P3(L.Telescope), Needs = Item.KitSystems, Tool = Tool.Driver, Work = Work.Bolt, Seconds = 14, Spot = P3(L.Telescope + new double2(1.4, 0)), Foot = new double2(0.7, 0.7) });
        b.Stages.Add(t);
        var pw = new StageDef { Name = "Power", Info = "the junction to the colony's grid" };
        pw.Elements.Add(new ElementDef { Name = "junction", Model = G.Junction, At = P3(L.SciJunction), Tool = Tool.Driver, Work = Work.Bolt, Seconds = 6, Spot = P3(L.SciJunction + new double2(0.6, 0.6)) });
        b.Stages.Add(pw);
        return b;
    }
}
