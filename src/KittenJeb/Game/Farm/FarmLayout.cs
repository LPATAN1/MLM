using Brutal.Numerics;

namespace KittenJeb.Game.Base;

/// <summary>The hydroponic farm (user 12-25, docs/FARM.md): where everything stands, in the site's frame. The module's own frame (tools/hls/blender/
/// farm_props.py, the same numbers) sits at M. Floor at FZ. The door is on +X through the airlock.</summary>
internal static class FarmLayout
{
    public static readonly double2 M = new(0, 1.5), PadC = new(0.8, 1.0), PadH = new(11.5, 6.5);
    public const double FZ = 0.06, WallH = 2.2, Crown = 3.45, HalfX = 8.0, HalfY = 2.9, AirX = 9.9, Bench = 0.62;
    public static double2 A(double x, double y) => new(M.X + x, M.Y + y);
    public static double3 P(double x, double y, double z) => new(M.X + x, M.Y + y, z + FZ);

    // the four racks along the back wall, three tiers each
    public static readonly double[] RackX = { -1.9, 0.7, 3.3, 5.9 }, Tier = { 0.34, 0.92, 1.50 };
    public const double RackY = 2.35, AisleY = 1.40;
    public static double2 RackSpot(int k, double dx = 0) => A(RackX[k] + dx, AisleY);
    public static double2 RackFace(int k, double dx = 0) => A(RackX[k] + dx, RackY);

    // the back row's far end: the regolith washer and the nutrient mixer; the front row: tank, intake, bench, packing table, food shelf, germination cabinet
    public static readonly double2 Wash = A(-6.45, 2.15), WashSpot = A(-6.45, 1.30), Mixer = A(-4.45, 2.2), MixSpot = A(-4.45, 1.35),
        Tank = A(-7.0, -2.25), Intake = A(-5.1, -2.35), IntakeSpot = A(-4.65, -1.45), BottleSpot = A(-5.60, -1.45),
        BenchAt = A(-2.3, -2.35), BenchSpot = A(-2.3, -1.55), Pack = A(0.6, -2.35), PackSpot = A(0.6, -1.55), Shelf = A(3.2, -2.35), ShelfSpot = A(3.2, -1.45),
        Germ = A(5.5, -2.38), GermSpot = A(5.5, -1.45), DeskK = A(-7.45, -0.75), DeskKSpot = A(-6.80, -1.20), DeskO = A(-7.45, 0.8), DeskOSpot = A(-6.80, 0.8);
    public static readonly double2 InnerDoor = A(8.12, 0), OuterDoor = A(9.9, 0), Outside = A(11.2, 0), Junction = new(10.6, -4.2);
    public static readonly double3 WaterPort = new(M.X - 8.32, M.Y - 2.62, 0);
}

/// <summary>The cold store: a cabinet, its two glass doors on its front (-Y).</summary>
internal static class FridgeLayout
{
    public static readonly double2 PadC = new(0, -0.6), PadH = new(2.7, 2.5), Deliver = new(-2.05, -1.55), Junction = new(-2.2, -0.4);
    public static readonly double3 Glass = new(1.80, -1.09, 1.18);
}

/// <summary>The robot factory (factory_props.py, the same numbers): an open hall 16 x 8 m, its line along X, eight charging docks in front.</summary>
internal static class FactoryLayout
{
    public static readonly double2 PadC = new(0, -1.2), PadH = new(10.5, 7.5), Junction = new(9.6, -7.6);
    public const double FZ = 0.05, HalfX = 8.0, HalfY = 4.0, LineY = 0.4, RailZ = 2.75, ArmDx = -1.15, ArmY = 0.75;
    public static readonly double[] StationX = { -5.4, -1.8, 1.8, 5.4 };
    public static readonly string[] StationName = { "FRAME", "JOINTS", "POWER", "TEST" };
    public static readonly double2 Press = new(-5.4, 2.3), Winder = new(-1.8, 2.4), Power = new(1.8, 2.5), Gate = new(5.4, 0.4), Rack = new(-6.6, -2.7), RackSpot = new(-6.6, -1.80),
        DeskK = new(-2.2, -3.25), DeskKSpot = new(-2.64, -3.90), DeskO = new(0.4, -3.25), DeskOSpot = new(0.62, -3.95);
    /// <summary>Where an operator stands to feed a station, and what it faces.</summary>
    public static double2 LoadSpot(int st) => new(StationX[st] + (st < 3 ? 0.95 : 0), st < 3 ? 1.30 : -0.95);
    public static double2 LoadFace(int st) => st == 0 ? Press : st == 1 ? Winder : st == 2 ? Power : Gate;
    /// <summary>A finished robot's way: off the line's end, out, to its dock.</summary>
    public static readonly double3 Exit = new(7.2, LineY, FZ);
    public const int Docks = 8;
    public static double2 Dock(int k) => new(-5.25 + 1.5 * k, -6.2);
}
