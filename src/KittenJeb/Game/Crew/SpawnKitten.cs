using System;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Game.Rover;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.Crew;

/// <summary>
/// A kitten where the player clicks in the RTS view (428, user 01-01-2027: "alguna opcion para spawnear cerca kerbals ... para probar bien el rover"): TRANSPORT, Kitten. On the ground it stands there; on a rover it goes
/// straight into its first free seat. One of the roster with nothing to do, or a new one. Free, and once placed it is who is controlled on leaving the view.
/// </summary>
internal static class SpawnKitten
{
    public const string Id = "spawn:kitten";
    private const double RoverNear = 4.5;
    internal static readonly System.Reflection.MethodInfo? SuitMaker = HarmonyLib.AccessTools.Method(typeof(EVADoor), "GetBackPackPart");

    /// <summary>The rover under the mouse: on the ground, this near its middle.</summary>
    public static Vehicle? RoverAt(Celestial body, double3 at) => RoverOps.Vehicles().Where(v => v is not KittenEva && !v.IsDisposed && v.Parent == body && RoverOps.Is(v) && RoverOps.Grounded(v))
        .Select(v => (v, d: (StarAnt.CcfOf(v) - at).Length())).Where(x => x.d < RoverNear).OrderBy(x => x.d).Select(x => x.v).FirstOrDefault();

    public static int FreeSeats(Vehicle rover) => RoverCrew.Seats(rover).Count(s => s.AssignedKittenHash == KeyHash.Zero);

    public static string Hint(Celestial body, double3 at) => RoverAt(body, at) is not { } r ? "click: a kitten here   -   on a rover: into its seats   -   right click: done"
        : FreeSeats(r) is > 0 and var n ? $"click: a kitten into {r.Id} ({n} seat{(n == 1 ? "" : "s")} free)" : $"{r.Id} is full";

    /// <summary>The click. What to tell the player.</summary>
    public static string Click(Celestial body, double3 at, double3 fwd)
    {
        try
        {
            Vehicle? rover = RoverAt(body, at);
            if (rover != null && FreeSeats(rover) == 0) return $"{rover.Id} is full";
            // never while KSA's physics steps on its own thread (SafeCreate)
            JobSystems.WaitAll();
            KittenRosterEntryData kit = BoardOps.Free().FirstOrDefault() ?? Universe.KittenRoster.CreateKitten();
            if (rover != null)
            {
                IVASeat seat = RoverCrew.Seats(rover).First(s => s.AssignedKittenHash == KeyHash.Zero);
                seat.AssignedKittenHash = kit.NameHash;
                kit.StartMission(rover.Id);
                StarAntRts.BackTo(rover);
                Log.Info($"spawn: {kit.Name} into '{rover.Id}', seat {RoverCrew.KeyOf(seat)}");
                return $"{kit.Name} is in {rover.Id}. RTS off to drive it";
            }
            KittenEva k = Stand(body, at, fwd, kit);
            StarAntRts.BackTo(k);
            return $"{kit.Name} is here. RTS off to walk with it";
        }
        catch (Exception ex) { Log.Error("spawn: a kitten could not be made", ex); return "The kitten could not be placed (see the log)"; }
    }

    private static KittenEva Stand(Celestial body, double3 at, double3 fwd, KittenRosterEntryData kit)
    {
        // its suit as KSA makes it at a door, full: that method uses nothing of the door itself
        Part root = SuitMaker?.Invoke(System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(EVADoor)), null) as Part ?? throw new InvalidOperationException("no suit part");
        double3 up = double3.Normalize(at); fwd = double3.Normalize(fwd - up * double3.Dot(fwd, up));
        double r = body.MeanRadius + body.GetTerrainHeightFromDirCcf(up, true) + Config.Current.Starship.HlsElevatorKittenHeight + 0.04;
        doubleQuat toCci = doubleQuat.Concatenate(body.GetCcf2Cce(), body.GetCci2Cce().Inverse());
        double3 pos = (up * r).Transform(toCci), vel = double3.Cross(((IParentBody)body).GetAngularVelocityCci(), pos);
        // a kitten's body: x where it looks, z to its feet
        doubleQuat ccf = KittenJeb.Modules.DockJets.FromAxes(fwd, double3.Cross(-up, fwd), -up), cce = doubleQuat.Concatenate(ccf, body.GetCcf2Cce());
        Vehicle like = Program.ControlledVehicle ?? RoverOps.Vehicles().First(v => v.Parent == body);
        Orbit orbit = Orbit.CreateFromStateCci(body, like.Orbit.StateVectors.StateTime, pos, vel, like.OrbitColor);
        var k = new KittenEva(Universe.CurrentSystem!, kit.Character, cce, double3.Zero, body, kit.Name, root, orbit);
        k.Teleport(orbit, cce, double3.Zero);
        body.Children.Add(k);
        kit.StartMission(KittenRosterEntryData.EvaAssignmentId);
        k.UpdatePerFrameData();
        if (EvaSuit.FindSuit(k.Parts) is { } suit) EvaSuit.Load(k.Parts, suit, EvaSuit.ComputeCapacity(k.Parts, suit));
        k.UpdateAfterPartTreeModification();
        if (Universe.GetSimulationSpeed() > 1.5)
        {
            // made under warp: on rails where it stands, as the Optimus are
            PhysicsStates st = k.GetPhysicsStatesMutable();
            st.UpdateFromSurface(st.Origin.Time, body, up * r, ccf, Situation.Landed);
        }
        Log.Info($"spawn: {kit.Name} ({kit.Character}) stands at {body.Id}, warp x{Universe.GetSimulationSpeed():0}");
        return k;
    }
}
