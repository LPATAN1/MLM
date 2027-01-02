using System;
using System.Linq;
using System.Text.Json.Serialization;

namespace KittenJeb.Game.Starfactory;

/// <summary>Everything the payload lift moves, at a moment: 0 in, 1 out, or metres.</summary>
internal struct LiftPos
{
    public double Bump, Gang, Ramp, Tilt, Grip, Boom;
    /// <summary>The payload's axis (or where it would be on the mast), m out of the ship's; how high it is over its place.</summary>
    public double Way, Up;
    /// <summary>The payload hangs on the mini crane; else it is in the ship, or there is none.</summary>
    public bool Held;
}

/// <summary>
/// The payload lift of the ship V3 Cargo (user 12-31): it comes on a transporter, the Gigabay's crane hangs it before the ship's doors, its gangway and ramp go in, and its mini crane sets the payload on the
/// adapter, or takes it out. Stages: lbox (drives in), llift (up and to the ship), ldock (bumpers, the doors, gangway, ramp), lin (the mast goes to the ship), lswap (the real ship with or without it),
/// lout (the mast comes back), lshut, ldown, lexit.
/// </summary>
internal sealed partial class PlantWorks
{
    /// <summary>Payloads still to be put in: ship (its id) and payload. The lift comes for them by itself.</summary>
    public System.Collections.Generic.Dictionary<string, string> Wants { get; set; } = new();
    /// <summary>How far the real doors are open, 0..1. The bench: at once as they are told.</summary>
    [JsonIgnore] public Func<PJob, double> DoorNow = j => DoorsOpen(j) ? 1 : 0;
    /// <summary>The real ship is made with, or without, its payload. True: it stands there.</summary>
    [JsonIgnore] public Func<PJob, bool> Exchange = _ => true;
    /// <summary>What the mini crane holds it by.</summary>
    [JsonIgnore] public Func<PJob, LiftHold> HoldOf = _ => new LiftHold();

    private static readonly string[] LiftStages = { "lbox", "llift", "ldock", "lin", "lswap", "lout", "lshut", "ldown", "lexit" };
    /// <summary>Where the cage's underside is at the ship.</summary>
    public const double LiftZ = PlaceZ + LiftGeo.NoseH + LiftGeo.FloorX - LiftGeo.FloorU;

    public static bool LiftBusy(PJob j) => j.Lift && (j.Bay != "lbox" || j.P > 0) && j.Bay is not ("out" or "gone");

    /// <summary>A payload into the ship of a place, or out of it. next: what goes in after it.</summary>
    public PJob? Lift(int place, string name, int kind, string payload, bool take, double paid, string next = "")
    {
        if (Berths[place].Length == 0 || Moves.Exists(m => m.Place == place) || Jobs.Exists(j => j.Slot == place)) return null;
        var j = new PJob { Id = NextJob++, Name = name, Kind = kind, Paid = paid, Slot = place, Bay = "lbox", Real = Berths[place], Secs = SectionsOf(false), Lift = true, Load = payload, Take = take, Next = next };
        foreach (PSection s in j.Secs) { s.Where = "done"; s.At = LastStop(s); s.P = 1; }
        j.Stacked = j.Secs.Count;
        Jobs.Add(j);
        Tell(take ? $"{payload} is taken out of {name} in {PlaceName(place)}" : $"{payload} goes into {name} in {PlaceName(place)}");
        return j;
    }

    private void MendLift()
    {
        Wants ??= new();
        foreach (PJob j in Jobs)
        {
            j.Load ??= ""; j.Next ??= "";
            if (j.Lift && Array.IndexOf(LiftStages, j.Bay) < 0 && j.Bay is not ("out" or "gone")) { j.Bay = "lbox"; j.P = 0; }
        }
        foreach (string k in Wants.Where(w => string.IsNullOrEmpty(w.Value) || Array.IndexOf(Berths, w.Key) < 0).Select(w => w.Key).ToArray()) Wants.Remove(k);
    }

    private double LiftTime(PJob j, string stage) => stage switch
    {
        "lbox" or "lexit" => 70, "llift" or "ldown" => 100 + 1.9 * Math.Abs(Map.Slots[j.Slot].L - LoaderL), "ldock" => 46, "lin" => j.Take ? 62 : 84, "lout" => j.Take ? 84 : 58, "lshut" => 40, _ => 1,
    };

    /// <summary>The doors are told to be open now.</summary>
    public static bool DoorsOpen(PJob j) => j.Bay switch { "ldock" => j.P >= DockDoors - 1e-9, "lin" or "lswap" or "lout" => true, "lshut" => j.P < ShutDoors - 1e-9, _ => false };
    private const double DockDoors = 0.26, DockGo = 0.40, ShutDoors = 0.44, ShutGo = 0.56;

    private void Lifts(PJob j, double dt)
    {
        PBridge b = Bridges[j.Hall];
        j.Why = "";
        switch (j.Bay)
        {
            case "lbox":
                if (j.P <= 0)
                {
                    j.Why = j.Hall == 0 && NoseInAisle ? "the payload lift waits: a nose is in the aisle" : Crane(j.Hall, j);
                    if (j.Why.Length == 0) j.Why = RigIn(j.Hall) is { Length: > 0 } r ? $"{r} is in the Gigabay's aisle" : Passes(j.Hall, LoaderL, Map.Slots[j.Slot].L);
                    if (j.Why.Length > 0) return;
                }
                Go(b, AisleOf(j.Hall), LoaderL, LiftHook(0.10 + BoxDeck), dt);
                break;
            case "llift": if (j.P <= 0 && !Go(b, AisleOf(j.Hall), LoaderL, LiftHook(0.10 + BoxDeck), dt)) return; break;
            // nothing goes in before the real doors are all open, nothing comes near them before they are shut
            case "ldock": if (j.P >= DockGo && DoorNow(j) < 0.999) { j.P = DockGo; j.Why = "the doors open"; return; } break;
            case "lshut": if (j.P >= ShutGo && DoorNow(j) > 0.001) { j.P = ShutGo; j.Why = "the doors shut"; return; } break;
            case "lswap": if (!Exchange(j)) return; j.P = 1; break;
            case "out": if (HandOver(j) is { Length: > 0 } id) { Berths[j.Slot] = id; j.Slot = -1; j.Out = true; j.Cell = -1; Next(j, "gone"); } return;
            case "gone": return;
        }
        if (j.P < 1)
        {
            double was = j.P;
            j.P = Math.Min(1, j.P + dt / LiftTime(j, j.Bay));
            if (j.Bay == "ldock" && was < DockGo && j.P > DockGo || j.Bay == "lshut" && was < ShutGo && j.P > ShutGo) j.P = j.Bay == "ldock" ? DockGo : ShutGo;
            if (j.P < 1) return;
        }
        int k = Array.IndexOf(LiftStages, j.Bay);
        if (j.Bay == "lswap") Tell(j.Take ? $"{j.Name}: {j.Load} is on the lift" : $"{j.Name}: {j.Load} stands on its adapter");
        Next(j, k + 1 < LiftStages.Length ? LiftStages[k + 1] : "out");
    }

    // ------------------------------------------------------------------ where it all is
    /// <summary>The cage: on its transporter, up at the crane's hook, along the aisle, turned to the ship, before its doors.</summary>
    public PHung LiftPose(PJob j)
    {
        double p = j.Bay switch { "lbox" or "lexit" or "out" or "gone" => 0, "llift" => j.P, "ldown" => 1 - j.P, _ => 1 };
        double up = Soft(Between(p, 0.03, 0.42)), along = Soft(Between(p, 0.36, 0.74)), turn = Soft(Between(p, 0.70, 0.86)), near = Soft(Between(p, 0.84, 1));
        FL s = Map.Slots[j.Slot];
        int side = Side(Map, j.Slot);
        return new(Mix(AisleOf(j.Hall), s.F + LiftGeo.Mid * side, near), Mix(LoaderL, s.L, along), Mix(0.10 + BoxDeck, LiftZ, up), Mix(Math.PI / 2, side > 0 ? Math.PI : 0, turn));
    }
    public static double LiftHook(double z) => Math.Min(z + LiftGeo.High + 5.4, HookTop);

    public LiftPos PosOf(PJob j)
    {
        LiftHold h = HoldOf(j);
        double p = j.P, raise = h.Raise;
        var q = new LiftPos { Way = LiftGeo.Way };
        int k = Array.IndexOf(LiftStages, j.Bay), swap = Array.IndexOf(LiftStages, "lswap");
        bool after = k > swap || j.Bay is "out" or "gone";
        q.Bump = j.Bay switch { "ldock" => Soft(Between(p, 0, 0.24)), "lin" or "lswap" or "lout" => 1, "lshut" => 1 - Soft(Between(p, 0.74, 1)), _ => 0 };
        q.Gang = j.Bay switch { "ldock" => Between(p, DockGo + 0.02, 0.72), "lin" or "lswap" or "lout" => 1, "lshut" => 1 - Between(p, 0, 0.40), _ => 0 };
        if (h.Ramp)
        {
            // over the gangway level into the bay, then its end goes down to the deck
            double r = j.Bay switch { "ldock" => Between(p, 0.72, 1), "lin" or "lswap" => 1, "lout" => 1 - Between(p, 0.80, 1), _ => 0 };
            q.Ramp = Soft(Between(r, 0, 0.75)); q.Tilt = Soft(Between(r, 0.75, 1));
        }
        bool aboard = j.Take == after;                                    // on the mini crane: before the change when it goes in, after it when it comes out
        q.Held = aboard;
        q.Grip = q.Boom = aboard ? 1 : 0;
        q.Up = aboard ? raise : 0;
        switch (j.Bay)
        {
            case "lin" when !j.Take:
                q.Way = LiftGeo.Way * (1 - Soft(Between(p, 0.02, 0.80)));
                q.Up = raise * (1 - Soft(Between(p, 0.83, 0.96)));
                break;
            case "lin":
                q.Way = LiftGeo.Way * (1 - Soft(Between(p, 0.02, 0.66)));
                q.Boom = Soft(Between(p, 0.68, 0.86)); q.Grip = Soft(Between(p, 0.80, 0.98));
                break;
            case "lswap": q.Way = 0; q.Up = 0; q.Grip = q.Boom = 1; break;
            case "lout" when !j.Take:
                q.Grip = 1 - Soft(Between(p, 0.02, 0.18)); q.Boom = 1 - Soft(Between(p, 0.10, 0.28));
                q.Way = LiftGeo.Way * Soft(Between(p, 0.30, 0.79));
                break;
            case "lout":
                q.Up = raise * Soft(Between(p, 0.03, 0.14));
                q.Way = LiftGeo.Way * Soft(Between(p, 0.16, 0.79));
                break;
        }
        return q;
    }

    private double LiftDone(PJob j)
    {
        double all = 0, got = 0;
        int now = Array.IndexOf(LiftStages, j.Bay);
        for (int i = 0; i < LiftStages.Length; i++) { double t = j.Slot >= 0 ? LiftTime(j, LiftStages[i]) : 1; all += t; got += now < 0 || i < now ? t : i == now ? t * Math.Min(1, j.P) : 0; }
        return Math.Clamp(got / all, 0, 1);
    }
    /// <summary>Seconds of it all at x1.</summary>
    public double LiftWhole(PJob j) { double t = 0; if (j.Slot >= 0) foreach (string s in LiftStages) t += LiftTime(j, s); return t; }

    private static string LiftSays(PJob j)
    {
        if (j.Bay is "out" or "gone") return "finished";
        if (j.Why.Length > 0) return j.Why;
        return j.Bay switch
        {
            "lbox" => j.Take ? "the payload lift drives in" : $"the lift brings {j.Load}", "llift" => "the lift goes up to the ship", "ldock" => j.P < DockDoors ? "the lift leans on the hull" : j.P < 0.72 ? "its gangway goes to the doors" : "its ramp goes in",
            "lin" => j.Take ? j.P < 0.68 ? "the mini crane goes in" : $"the mini crane takes hold of {j.Load}" : j.P < 0.80 ? $"{j.Load} goes in through the doors" : $"{j.Load} is let down on the adapter",
            "lswap" => j.Take ? "the clamps open" : "the clamps shut", "lout" => j.Take ? $"{j.Load} comes out" : "the mini crane lets go and comes back", "lshut" => "the lift makes way for the doors", "ldown" => "the lift goes down", _ => j.Take ? $"the lift takes {j.Load} away" : "the lift leaves",
        };
    }
}
