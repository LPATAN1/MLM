namespace KittenJeb.Core.Guidance;

/// <summary>
/// One of the tower's arms sticks as they close in on a vehicle (user 12-29: "que ni se han intentado cerrar ... una cosa es que se cierren tarde o algo vaya parcialmente mal"): the good one
/// comes in, the other starts late and stops part of the way. As soon as that is plain the vehicle stops sinking, above the height where its fins would come to the arms, the arms open
/// again, and it flies out along the open side of the arms, as far from the tower as its propellant takes it, and comes down there.
/// </summary>
public static class TowerAway
{
    /// <summary>The bad arm starts so late (s), and stops after this part of the way.</summary>
    public const double Late = 0.8, Stuck = 0.35;
    /// <summary>A lazy arm that closes all the same: this much after the other (s).</summary>
    public const double Lazy = 1.4;
    /// <summary>Out to here (m) at the most, how fast (m/s), and how fast down there.</summary>
    public const double Most = 300, Speed = 12, Down = 8;

    /// <summary>As it leaves both arms go out to here (fraction of their travel), further than they stand for a catch: 1.5 m of room for a hull 3.5 m off the middle (build/crew/face2.py).</summary>
    public const double Wide = 0.2;

    /// <summary>How far in the arms are sent, 0 open, 1 as they stand round the vehicle before they shut. t: since they were told to close.</summary>
    public static (double good, double bad) Arms(double t) => (1, System.Math.Clamp((t - Late) * 0.25, 0, Stuck));

    /// <summary>It is plain now that there is no catch. h: its bottom over the height where it would hang (m).</summary>
    public static bool Plain(bool ship, double t, double h) => t >= (ship ? 1.6 : 2.6) || h < (ship ? 9 : 13);

    /// <summary>How long it takes to come down from a height, with something to spare (s).</summary>
    private static double Lowering(double high) => high / Down + 9;

    /// <summary>How far out it can go. hover: how long its propellant holds it up (s), high: over the ground there (m).</summary>
    public static double Far(double hover, double high) => System.Math.Clamp((hover - Lowering(high) - 12) * Speed * 0.75, 45, Most);

    /// <summary>While it flies out: down now. It is there, or it has no propellant to go on.</summary>
    public static bool Lower(double off, double speed, double hover, double high) => off < 10 && speed < 2.5 || hover < Lowering(high);

    /// <summary>high: its bottom over the ground out there (m) while it flies.</summary>
    public static void Set(LandingSettings g, double high)
    {
        g.CatchEntryHeight = 0; g.SteerAhead = false; g.TouchdownSpeed = 2; g.TouchdownCushionTime = 0; g.TerminalDescentSlope = 0.22;
        g.HoverHeight = high; g.HoverMaxTime = 150; g.GateHeight = System.Math.Max(g.GateHeight, high + 10);
        g.GateSpeed = Down / 1.2; g.ApproachLateralSpeed = Speed; g.MaxLateralSpeed = 2;
    }
}
