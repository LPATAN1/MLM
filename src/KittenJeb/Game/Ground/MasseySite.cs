using System;
using System.IO;
using System.IO.Compression;
using Brutal.Numerics;
using KSA;

namespace KittenJeb.Game.GroundCrew;

/// <summary>
/// Massey's, the test site up the river, at its real place (user 12-28; tools/masseys, docs/MASSEYS.md): the ground, the tank farms, the static-fire stand's trench and
/// tower, the two cryo places. Its own frame: metres east (x) and north (y) of its origin, level with the launch site.
/// </summary>
internal static class MasseySite
{
    /// <summary>How high its slab lies over the ground: the transporters' wheels run at 0.19.</summary>
    public const double Z = 0.17;
    private const double E0 = MasseyAt.E0, N0 = MasseyAt.N0;
    private const string Fire = MasseyAt.Fire;
    /// <summary>The middle of the static-fire stand; the opening that the two leaves close lies under it.</summary>
    public static Pt Mount => MasseyAt.Mount;
    private const double LeafN = -81.5, LeafHalf = 3.6, LeafRun = 10.4, SqdRun = 3.3;

    private static bool _asked;
    private static StaticObject? _road;
    private static readonly StaticObject?[] Plain = new StaticObject?[4], Full = new StaticObject?[5], Far = new StaticObject?[5];
    private static StaticObject? _scrub, _sqd, _leaf;
    public static StaticObject? FireStand, ShipStand, BoostStand;
    public static bool HasModels { get { Ask(); return Plain[0] != null && FireStand != null && ShipStand != null && BoostStand != null; } }

    private static void Ask()
    {
        if (_asked) return;
        _asked = true;
        static StaticObject? O(string n) => StaticObject.Find("KJMA_" + n);
        _road = O("ROAD2");
        string[] a = { "SLAB", "TRENCH", "SHORE", "WATER" }, b = { "TOWER", "WORKS", "NORTH", "FARM", "EXTRA" };
        for (int i = 0; i < a.Length; i++) Plain[i] = O(a[i]);
        for (int i = 0; i < b.Length; i++) { Full[i] = O(b[i]); Far[i] = O(b[i] + "_FAR"); }
        _scrub = O("SCRUB"); _sqd = O("SQD"); _leaf = O("LEAF");
        FireStand = O("FIRE"); ShipStand = O("SCRYO"); BoostStand = O("BCRYO");
    }

    // ------------------------------------------------------------------ what moves there
    /// <summary>The steel leaves over the trench: 0 closed (a transporter may go over them) .. 1 open. The quick disconnect: 0 drawn back .. 1 on the ship.</summary>
    public static double Leaves = double.NaN, Sqd = double.NaN;
    /// <summary>A ship on the stand is to be joined to the ground.</summary>
    public static bool Join;
    public static bool Closed => Leaves <= 0.001;
    public static bool Open => Leaves >= 0.999;

    /// <summary>One moment: the leaves close for whoever comes, and open when nobody is on them.</summary>
    public static void Step(GroundYard y, double dt)
    {
        bool shut = y.Rigs.Exists(r => (r.At - Mount).Len < 34 || r.Job is { } j && (j.To == Fire || y.Get(j.Stand)?.Spot == Fire)), join = Join && !shut;
        if (double.IsNaN(Leaves)) { Leaves = shut ? 0 : 1; Sqd = join ? 1 : 0; return; }
        double To(double x, double want, double s) => x + Math.Clamp(want - x, -dt / s, dt / s);
        // the arm lets go before anything else moves
        Sqd = To(Sqd, join ? 1 : 0, 14);
        Leaves = To(Leaves, shut ? 0 : 1, 25);
    }

    public static void Forget() { Leaves = Sqd = double.NaN; Join = false; }

    // ------------------------------------------------------------------ drawing
    /// <summary>Somebody looks at it, near enough to see vapour.</summary>
    public static bool Seen => Environment.TickCount64 - _seen is >= 0 and < 1500;
    private static long _seen = -10000;

    public static void Draw(IViewport viewport, int frame, Func<double, double, double, bool> near, Action<StaticObject, double, double, double, double> put)
    {
        Ask();
        _ = viewport; _ = frame;
        if (!near(E0, N0, 16000)) return;
        if (near(E0, N0, 9000)) _seen = Environment.TickCount64;
        bool close = near(E0 - 20, N0 + 20, 1100);
        foreach (StaticObject? o in Plain) if (o != null) put(o, E0, N0, Z, 0);
        if (_scrub != null && near(E0, N0, 2600)) put(_scrub, E0, N0, Z, 0);
        for (int i = 0; i < Full.Length; i++)
            if ((close ? Full[i] : Far[i] ?? Full[i]) is { } o) { if (i == 0) put(o, Mount.E, Mount.N, Z, 0); else put(o, E0, N0, Z, 0); }
        static double Soft(double x) => x * x * (3 - 2 * x);
        if (_sqd != null && near(Mount.E, Mount.N, 3000)) put(_sqd, Mount.E, Mount.N - SqdRun * (1 - Soft(double.IsNaN(Sqd) ? 0 : Sqd)), Z, 0);
        if (_leaf != null && near(Mount.E, Mount.N, 5000))
            foreach (int s in new[] { -1, 1 }) put(_leaf, Mount.E + s * LeafHalf, N0 + LeafN - LeafRun * Soft(double.IsNaN(Leaves) ? 1 : Leaves), Z - 0.03, 0);
    }

    public static StaticObject? Road { get { Ask(); return _road; } }
}
