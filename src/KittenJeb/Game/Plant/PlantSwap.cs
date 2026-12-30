using System;
using System.Collections.Generic;
using System.Linq;

namespace KittenJeb.Game.Starfactory;

/// <summary>
/// Engines changed by hand on a vehicle that stands in the Gigabay (user 12-27: "llevar la ship o booster a la Bay y cambiar manualmente los motores, con el
/// layout"): the lift comes in empty, takes the old one down, and brings the new one from the store. One after another, as they were chosen. No KSA in here.
/// </summary>
internal sealed partial class PlantWorks
{
    public const double OutS = 22, InS = 26;
    /// <summary>The part of the lift's trip (PlantSite.Engine) on which the engine rides on it: to there.</summary>
    public const double Held = 0.72;

    /// <summary>The old engine of this place is out: its number if it still works and goes back to the store, 0 if it is broken.</summary>
    public Func<PJob, int, int> Pulled = (_, _) => 0;
    /// <summary>There is no engine in this place: nothing to take out.</summary>
    public Func<PJob, int, bool> Empty = (_, _) => false;
    /// <summary>The new one is in: the place, its number.</summary>
    public Action<PJob, int, int> Fitted = (_, _, _) => { };

    /// <summary>What has to be bought for so many engines of a kind.</summary>
    public int Short(int n, bool vac) => Math.Max(0, n - Math.Max(0, Free(vac)));

    /// <summary>Engines of the vehicle in this place to be changed. Null: something else is done there.</summary>
    public PJob? Change(int place, string name, int kind, IEnumerable<int> which, double paid, bool strip = false)
    {
        var l = which.Distinct().Where(i => i >= 0 && i < EnginesOf(kind == 0)).ToList();
        if (l.Count == 0 || Berths[place].Length == 0 || Moves.Exists(m => m.Place == place) || Jobs.Exists(j => j.Slot == place)) return null;
        if (!strip) foreach (bool vac in new[] { false, true }) if (Short(l.Count(i => VacAt(kind, i) == vac), vac) is > 0 and var n) Buy(n, vac);
        var j = new PJob { Id = NextJob++, Name = name, Kind = kind, Paid = paid, Slot = place, Bay = "eout", Real = Berths[place], Secs = SectionsOf(kind == 0), Swap = l, Strip = strip };
        foreach (PSection s in j.Secs) { s.Where = "done"; s.At = LastStop(s); s.P = 1; }
        j.Stacked = j.Secs.Count;
        Jobs.Add(j);
        Tell($"{name}: {l.Count} engine(s) to {(strip ? "come out" : "be changed")} in {PlaceName(place)}");
        return j;
    }

    /// <summary>The engine place that is being worked on, -1 none.</summary>
    public static int At(PJob j) => j.Bay is "eout" or "ein" && j.K < j.Swap.Count ? j.Swap[j.K] : -1;
    /// <summary>The place that has no engine now, as the lift holds it or none is there: -1 every one is in.</summary>
    public static int Bare(PJob j) => At(j) is >= 0 and var i && (j.Bay == "eout" ? j.P > 1 - Held : j.P < Held) ? i : -1;

    private void Changes(PJob j, double dt)
    {
        int i = At(j);
        if (i < 0) { if (HandOver(j) is { Length: > 0 }) { j.Slot = -1; j.Out = true; Next(j, "gone"); } return; }
        if (j.Bay == "eout")
        {
            if (!j.Strip && j.P <= 0 && Empty(j, i)) { j.New = 0; Next(j, "ein"); return; }
            j.P = Math.Min(1, j.P + dt / OutS);
            if (j.P < 1) return;
            if (Pulled(j, i) is > 0 and var old) { Store.Add(new PEngine { No = old, Vac = VacAt(j.Kind, i) }); j.Olds.Add(old); }
            j.New = 0;
            if (j.Strip) { j.K++; Next(j, j.K < j.Swap.Count ? "eout" : "out"); return; }
            Next(j, "ein");
            return;
        }
        if (j.New == 0)
        {
            bool vac = VacAt(j.Kind, i);
            int k = Store.FindIndex(e => e.Vac == vac && !j.Olds.Contains(e.No));          // not one it has just given back
            if (k < 0)
            {
                int come = Road.Count(q => q.Vac == vac) + Tug.Count(q => q.Vac == vac);
                if (come == 0) { Buy(1, vac); come = 1; }                        // nobody waits for ever
                j.Why = $"waits for a {(vac ? "vacuum " : "")}Raptor: {come} on {(come == 1 ? "its" : "their")} way";
                return;
            }
            j.New = Store[k].No;
            Store.RemoveAt(k);
            j.Why = "";
        }
        j.P = Math.Min(1, j.P + dt / InS);
        if (j.P < 1) return;
        Fitted(j, i, j.New);
        j.New = 0;
        j.K++;
        Next(j, j.K < j.Swap.Count ? "eout" : "out");
    }

    private static double Changed(PJob j) => j.Swap.Count == 0 ? 0 : j.Strip ? Math.Min(1, (j.K + (j.Bay == "eout" ? j.P : 0)) / j.Swap.Count) : Math.Min(1, (j.K + (j.Bay == "eout" ? j.P * OutS / (OutS + InS) : j.Bay == "ein" ? (OutS + j.P * InS) / (OutS + InS) : 0)) / j.Swap.Count);

    private static string SaysChange(PJob j)
    {
        string of = j.Swap.Count > 1 ? $", {Math.Min(j.K + 1, j.Swap.Count)} of {j.Swap.Count}" : "";
        return j.Bay == "eout" ? (j.Strip ? "an engine comes out" : "an old engine comes out") + of : j.Bay == "ein" ? j.New == 0 ? j.Why.Length > 0 ? j.Why : "a new engine is fetched" + of : $"Raptor {j.New} goes in" + of : j.Strip ? "the engines are out" : "the engines are in";
    }
}
