using System;
using System.Collections.Generic;
using System.Linq;

namespace KittenJeb.Game.Econ;

/// <summary>Results waiting to be sent to NASA (user 12-25: "hacer x experimentos y compartirlos con la nasa desde ... la central station (HLS) o desde laboratorio o
/// habitat (pantallas)"): what the instruments, the samples, the labs and the habitat's experiments find is worth money once somebody sends it.</summary>
internal static class Findings
{
    public const double PerPoint = 2000, PerLabDay = 1.5e6, PerTest = 2.5e6, TestAgainS = 10 * Money.Day;

    public static double Waiting => Money.S.Results.Values.Sum();

    public static void Add(string what, double usd)
    {
        if (!Money.On || !(usd > 0) || !double.IsFinite(usd)) return;
        Money.S.Results[what] = Money.S.Results.GetValueOrDefault(what) + usd;
    }

    /// <summary>A habitat experiment: when it can be run again (game s; 0: now).</summary>
    public static double TestReadyIn(string id) => Money.S.Tests.TryGetValue(id, out double t) ? Math.Max(0, t + TestAgainS - Money.Now) : 0;

    public static void TestDone(string id)
    {
        Money.S.Tests[id] = Money.Now;
        Money.S.TestsRun++;
        Add("Habitat experiments", PerTest);
    }

    /// <summary>All of it sent. The dollars it paid (0: nothing was waiting).</summary>
    public static double Send(string from)
    {
        double usd = Waiting;
        if (!Money.On || usd < 1) return 0;
        Money.S.Results.Clear();
        Money.S.ResultsSent++;
        Money.Gain(usd, $"Results sent from the {from}");
        Money.Say($"NASA has the results: +{Money.Str(usd)}");
        return usd;
    }

    /// <summary>A screen's button text, "" when the economy is off.</summary>
    public static string Label => !Money.On ? "" : Waiting >= 1 ? $"SEND TO NASA  {Money.Str(Waiting).ToUpperInvariant()}" : "NO NEW RESULTS FOR NASA";
}
