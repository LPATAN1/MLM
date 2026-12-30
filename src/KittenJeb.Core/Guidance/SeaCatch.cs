using KittenJeb.Core.Math;

namespace KittenJeb.Core.Guidance;

/// <summary>
/// NO GO for the catch (user 12-27: "hace un divert hacia el agua, hace un falso atrapado"): the vehicle comes to a stop over the sea as if the arms were there, stands for the
/// moments they would take to close, and lets itself down onto the water.
/// </summary>
public sealed class SeaCatch
{
    /// <summary>Its bottom stands this high over the water (m), for so long (s), and never longer than so long; then down this fast (m/s).</summary>
    public const double Height = 14, Hold = 3, Most = 12, Down = 2;
    private double _still = double.NaN, _near = double.NaN;
    private bool _down;

    public void Again() { _still = _near = double.NaN; _down = false; }

    /// <summary>coming, holding, down.</summary>
    public string Stage => _down ? "down" : !double.IsNaN(_still) ? "holding" : "coming";

    /// <summary>
    /// While it hovers. True once: it has stood there long enough, down now. bottom: how high its bottom is over the water, off: how far from its place, speed: how fast it goes, any way,
    /// seconds: how long its propellant would hold it up.
    /// </summary>
    public bool Enough(double now, double bottom, double off, double speed, double seconds)
    {
        if (_down || !(bottom < Height + 6)) return false;
        if (double.IsNaN(_near)) _near = now;
        if (double.IsNaN(_still) && System.Math.Abs(bottom - Height) < 3 && off < 8 && speed < 2) _still = now;
        return _down = !double.IsNaN(_still) && now - _still >= Hold || now - _near > Most || seconds < 10;
    }

    /// <summary>
    /// A place on the sea. sample(bearing, distance): is that the sea, deep enough, with nothing about? The nearest one beyond `least`, rather on the side the vehicle comes to by itself
    /// (toward, rad): each radian off that way counts as 700 m. NaN: no sea there.
    /// </summary>
    public static (double bearing, double distance) Find(System.Func<double, double, bool> sample, double toward, double least = 700, double most = 3600)
    {
        double best = double.PositiveInfinity, bb = double.NaN, bd = double.NaN;
        for (int i = 0; i < 24; i++)
        {
            double b = toward + (i % 2 == 0 ? 1 : -1) * ((i + 1) / 2) * System.Math.PI / 12, off = System.Math.Abs(System.Math.IEEERemainder(b - toward, 2 * System.Math.PI)) * 700;
            for (double d = least; d <= most && d + off < best; d += 100)
                if (sample(b, d) && sample(b, d + 150) && sample(b, d - 120) && sample(b + 120 / d, d) && sample(b - 120 / d, d)) { best = d + off; bb = b; bd = d; break; }
        }
        return (bb, bd);
    }

    /// <summary>
    /// The false tower's place (user 12-27: "simular en algun sitio de ahi del agua que es la zona de aterrizaje falsa"). ground: how high the REAL ground lies over the sea there (m), never the height
    /// map's: KSA lays hills of up to 150 m on it, and where the map has sea 2.5 km east of the tower there are 50 m of land (B32, 12-27 22:30); the water began 5.5 km out, and with StarbasePad.Sea 3 km.
    /// Good deep water all round, else water all round, else water at that very place. NaN: none.
    /// </summary>
    public static (double bearing, double distance, int how) Place(System.Func<double, double, double> ground, System.Func<double, double, bool> clear, double toward, double least, double most)
    {
        int how = 0;
        foreach (double deep in new[] { 4.0, 1.5 })
        {
            how++;
            var a = Find((b, d) => ground(b, d) < -deep && clear(b, d), toward, least, most);
            if (!double.IsNaN(a.distance)) return (a.bearing, a.distance, how);
        }
        double best = double.PositiveInfinity, bb = double.NaN, bd = double.NaN;
        for (int i = -12; i < 12; i++)
        {
            double b = toward + i * System.Math.PI / 12, off = System.Math.Abs(i) * System.Math.PI / 12 * 700;
            for (double d = least; d <= most && d + off < best; d += 100)
                if (ground(b, d) < -1 && clear(b, d)) { best = d + off; bb = b; bd = d; break; }
        }
        return (bb, bd, double.IsNaN(bd) ? 0 : 3);
    }

    // measured in the simulator (DivertTests.Reach, 12-27): how far aside each still gets, told at a height, on fins or flaps alone. The booster at 25 deg of lean with the side force
    // of the weakest of 11 flights in the game (B33 12-27 17:34: 2 m/s2 per rad and kPa at 1-2 kPa, 0.29 at 32): 3.4 km told at 50 km, 3.1 at 40, 2.8 at 30, 2 at 20; LastCall keeps a tenth of the table
    private static readonly (double h, double d)[] Booster = { (7_000, 500), (10_000, 900), (15_000, 1500), (20_000, 2100), (25_000, 2700), (30_000, 3000), (40_000, 3500), (60_000, 4000) };
    private static readonly (double h, double d)[] Ship = { (15_000, 1000), (25_000, 1200), (35_000, 1800), (46_000, 2500), (52_000, 3400), (59_500, 4000), (60_000, 7500) };

    /// <summary>How hard the booster leans to get there (LandingSettings.FinGlideSlopeGain; 2 for a catch). It glides, it never lights its engines a second time for it (user 12-27: "tiene que hacer gliding hasta el agua").</summary>
    public const double Slope = 4;

    /// <summary>How far from the tower it still gets when it is told at this height (m); 0: too low for any of it.</summary>
    public static double Reach(bool ship, double height)
    {
        var t = ship ? Ship : Booster;
        if (!(height >= t[0].h)) return 0;
        for (int i = 1; i < t.Length; i++) if (height < t[i].h) return t[i - 1].d + (t[i].d - t[i - 1].d) * (height - t[i - 1].h) / (t[i].h - t[i - 1].h);
        return t[^1].d;
    }

    /// <summary>The lowest height at which it can still be sent to a place that far off, with a tenth to spare. NaN: never.</summary>
    public static double LastCall(bool ship, double distance)
    {
        var t = ship ? Ship : Booster;
        double want = distance * 1.1;
        if (want <= t[0].d) return t[0].h;
        for (int i = 1; i < t.Length; i++) if (want <= t[i].d) return t[i - 1].h + (t[i].h - t[i - 1].h) * (want - t[i - 1].d) / (t[i].d - t[i - 1].d);
        return double.NaN;
    }
}
