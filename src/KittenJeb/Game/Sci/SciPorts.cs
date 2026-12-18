using System.Linq;
using Brutal.Numerics;
using KSA;

namespace KittenJeb.Game.Sci;

/// <summary>
/// Where each instrument's cable socket is (its deployed model's frame, tools/hls/blender/sci_props.py: the red bayonet sockets) and which of
/// the central station's sockets a cable takes: six experiment sockets along the bottom of its panel and the red power input.
/// </summary>
internal static class SciPorts
{
    public const int StationPorts = 7;

    public static double3? Local(Kind k) => k switch
    {
        Kind.Rtg => new double3(0, -0.214, 0.14),
        Kind.Battery => new double3(0.10, -0.118, 0.06),
        Kind.Solar => new double3(0.05, -0.214, 0.03),
        Kind.Seismo => new double3(0, -0.168, 0.10),
        Kind.HeatFlow => new double3(0.09, -0.124, 0.05),
        Kind.Magneto => new double3(0, -0.130, 0.15),
        Kind.SolarWind => new double3(0.07, -0.139, 0.12),
        Kind.Dust => new double3(0, -0.053, 0.06),
        Kind.Leaf => new double3(0.14, -0.220, 0.05),
        Kind.LdaBox => new double3(-0.06, -0.089, 0.035),
        Kind.Lamp => new double3(0.065, -0.133, 0.20),
        Kind.Flood => new double3(0, 0.084, 0.134),            // on its back
        _ => null,
    };

    public static double3 StationPort(int i) => i >= 6 ? new double3(0.19, -0.206, 0.24) : new double3(-0.165 + i * 0.066, -0.205, 0.105);

    public static bool HasPort(Thing t) => t.K == Kind.Station || Local(t.K) != null;

    /// <summary>The station's next free socket (power sources to the red input first), or -1: all taken.</summary>
    public static int FreeStationPort(Thing station, Kind other)
    {
        var used = SciWorld.Cables.Where(c => (c.A == station.Id || c.B == station.Id) && c.Port >= 0).Select(c => c.Port).ToHashSet();
        bool power = other is Kind.Rtg or Kind.Solar or Kind.Battery;
        if (power && !used.Contains(6)) return 6;
        for (int i = 0; i < 6; i++) if (!used.Contains(i)) return i;
        return used.Contains(6) ? -1 : 6;
    }

    /// <summary>A socket's place in the thing's own frame (the station's: the given socket).</summary>
    public static double3 LocalOf(Thing t, int port) => t.K == Kind.Station ? StationPort(port < 0 ? 0 : port) : Local(t.K) ?? new double3(0, -0.1, 0.05);

    /// <summary>A socket in CCF (the thing on the ground).</summary>
    public static double3 Ccf(Thing t, int port) => t.At + (LocalOf(t, port) * SciCatalog.KS).Transform(SciFrames.GroundRot(t.At, t.Yaw));

    /// <summary>The ground under a socket, a hand's width out in front of it: where its cable lies down.</summary>
    public static double3 Foot(Thing t, int port)
    {
        double3 l = LocalOf(t, port);
        return t.At + (new double3(l.X, l.Y + (l.Y > 0.03 ? 0.10 : -0.10), 0) * SciCatalog.KS).Transform(SciFrames.GroundRot(t.At, t.Yaw));
    }
}
