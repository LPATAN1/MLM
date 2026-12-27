using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Modules;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Starbase's two towers, both real (user 12-17: "tienen que haber 2 torres físicamente en Starbase, siempre en cada lanzamiento").
/// A stack launched there brings its own tower; the other pad gets the saved craft KJ_STARBASE_TOWER (mount, tower, arms, quick
/// disconnect) as soon as the stack stands. A launch goes to Pad 2, or to Pad 1 while Pad 2 is taken: a stack on it, or a rocket in
/// flight that will come back to it. The empty tower already standing on the chosen pad makes room for the new one.
/// </summary>
internal static class StarbaseTowers
{
    private const string Craft = "KJ_STARBASE_TOWER", TowerId = "Starbase tower";
    private static double _next, _failedUntil;
    private static bool _noCraft;
    /// <summary>Test (LegTest second=NAME): the next tower put up is this whole stack instead.</summary>
    public static string? NextStack;

    private static bool On => StarbasePad.PadCount == 2 && Config.Current.Starship.StarbaseTwoTowers;

    private static List<Vehicle> Vehicles()
    {
        var list = new List<Vehicle>();
        if (Universe.CurrentSystem != null)
            foreach (Vehicle v in Universe.CurrentSystem.All.OfType<Vehicle>())
                if (!v.IsDisposed && v is not KittenEva) list.Add(v);
        return list;
    }

    /// <summary>The vehicle whose launch mount stands on this pad.</summary>
    public static Vehicle? At(int pad) => Vehicles().FirstOrDefault(v => StarbasePad.PadOf(v) == pad && HasMount(v));

    private static bool HasMount(Vehicle v)
    {
        foreach (Part p in v.Parts.Parts) if (p.Template.Id.StartsWith("KJGSE_PAD", StringComparison.Ordinal)) return true;
        return false;
    }

    private static bool TowerOnly(Vehicle v)
    {
        foreach (Part p in v.Parts.Parts) if (!p.Template.Id.StartsWith("KJGSE_", StringComparison.Ordinal)) return false;
        return true;
    }

    /// <summary>Why this pad cannot be launched from now ("" = it can).</summary>
    private static string Taken(int pad)
    {
        Vehicle? t = At(pad);
        if (t == null) return "";
        if (GroundCrew.GroundOps.Uses(pad)) return "the ground crew is at work there";
        if (!TowerOnly(t)) return $"'{t.Id}' stands on it";
        if (Tower.MechazillaOf(t) is { } mz)
            foreach (var ap in Autopilots.Driving())
                if (ap.DriverKind == DriverKind.Landing && ap.Landing.ComesTo(mz)) return $"'{ap.Vehicle.Id}' is coming to it";
        foreach (Vehicle v in Vehicles())
        {
            if (ReferenceEquals(v, t) || GroundCrew.GroundHold.Is(v) && StarbasePad.PadOf(v) != pad || !(StarshipControl.IsBooster(v) || StarshipControl.IsShipStage(v))) continue;
            if (!LaunchSites.TryGet(v, out var s) || s == null || s.Body.Id != "Earth" || StarbasePad.PadAt(s.Lat, s.Lon) != pad) continue;
            return Tower.IsHeld(v) || KsaBridge.OnGround(v) ? $"'{v.Id}' is in its arms" : $"'{v.Id}' is coming back to it";
        }
        return "";
    }

    /// <summary>The pad for a new launch; -1 = both taken. The empty tower on it is removed.</summary>
    public static int ForLaunch(out string why)
    {
        why = "";
        if (!On) return 0;
        string a = Taken(0), b = a.Length == 0 ? "" : Taken(1);
        int pad = a.Length == 0 ? 0 : b.Length == 0 ? 1 : -1;
        if (pad < 0) { why = $"Pad 2: {a}. Pad 1: {b}."; return -1; }
        if (At(pad) is { } old)
        {
            InputEvents.VehicleDestroyBuffer.Add(new InputEvents.VehicleDestroyData { Vehicle = old, Recovered = true });
            Log.Info($"starbase towers: '{old.Id}' makes room for the launch on {Name(pad)}");
        }
        Log.Info($"starbase towers: launch from {Name(pad)}{(a.Length > 0 ? $" ({Name(0)}: {a})" : "")}");
        _next = Environment.TickCount64 / 1000.0 + 6;
        return pad;
    }

    private static string Name(int pad) => pad == 0 ? "Pad 2" : "Pad 1";

    private static double _firstAt;

    /// <summary>Someone looks at Starbase: the ground view is open, or the vehicle flown is near.</summary>
    private static bool Someone(Celestial earth)
    {
        if (GroundCrew.GroundCam.On) return true;
        if (Program.ControlledVehicle is not { IsDisposed: false } me || !ReferenceEquals(me.Parent, earth)) return false;
        return (me.GetPositionCci() - GroundCrew.GroundSite.Point(0, 0, 0).Transform(earth.GetCcf2Cci())).Length() < 20_000;
    }

    /// <summary>Main thread, once a frame: the pad without a tower gets one, both when neither has.</summary>
    public static void Tick()
    {
        double wall = Environment.TickCount64 / 1000.0;
        if (wall < _next) return;
        _next = wall + 1;
        if (!On || _noCraft || wall < _failedUntil || MissionMenu.Busy || Universe.GetSimulationSpeed() is <= 0 or > 1.5) return;
        try
        {
            Vehicle? a = At(0), b = At(1);
            if (a != null && b != null) return;
            if (a == null && b == null)
            {
                // nothing launched yet in this game: Pad B had its tower as scenery and Pad A none at all (user 12-27: "ha desaparecido una torre")
                if (wall < _firstAt || !GroundCrew.GroundSite.Ready(out Celestial earth) || !Someone(earth)) return;
                _firstAt = wall + 60;
                _next = wall + 3;
                Raise(0, earth);
                return;
            }
            Vehicle there = (a ?? b)!;
            // not under a landing or a countdown, and only with someone there to see it
            if (!Tower.IsAnchored(there) || !GroundCrew.GroundCam.On && (Program.ControlledVehicle is not { } me || me.Parent != there.Parent || (me.GetPositionCci() - there.GetPositionCci()).Length() > 20_000)) return;
            if (!double.IsNaN(PadLaunch.TMinus(there)) || Vehicles().Any(v => Autopilots.TryGet(v, out var ap) && ap != null && ap.DriverKind == DriverKind.Landing)) return;
            Raise(a == null ? 0 : 1, (Celestial)there.Parent);
        }
        catch (Exception ex)
        {
            _failedUntil = wall + 60;
            Log.Error("starbase towers: the second tower could not be set up", ex);
        }
    }

    /// <summary>A saved build stood on this pad, tanks full as the editor set them, no control or camera change (the mission menu).
    /// Its id: idBase, or idBase_2, _3... (RendezvousLaunch.CraftKey drops that number, the ascent learnt for the build still applies).</summary>
    public static Vehicle? SpawnOn(int pad, string craft, string idBase, Action<PartTree>? complete = null, Func<PartTree?>? load = null)
    {
        if (!Universe.CurrentSystem!.All.TryGet("Earth", out Astronomical? ea) || ea is not Celestial earth) return null;
        var saves = AccessTools.Property(typeof(VehicleSaves), "Saves")?.GetValue(null) as LookupCollection<VehicleSave>;
        if (saves == null || !saves.TryGet(craft, out VehicleSave save)) { Log.Warn($"starbase towers: craft '{craft}' not saved"); return null; }
        PartTree? tree = load != null ? load() : save.Load(Program.MainViewport);
        if (tree == null) { Log.Warn($"starbase towers: craft '{craft}' did not load"); return null; }
        complete?.Invoke(tree);
        tree.ApplyTankAssignments();
        var mp = tree.ComputeInertMassPropertiesAsmb() + tree.ComputePropellantMassPropertiesAsmb();
        var (min, max) = tree.ComputeBoundingBoxAsmb();
        var (lat, lon) = StarbasePad.PadLatLon(pad);
        StarbasePad.Pending = tree;
        StarbasePad.PendingPad = pad;
        var st = Vehicle.GetInitialKinematicStateForLocation(earth, Universe.GetNextSimStep().NextTime, lat, lon, min, max, double3.Unpack(in mp.Offset), new byte4(255, 255, 255, 60));
        string id = idBase;
        for (int i = 2; Universe.CurrentSystem.All.TryGet(id, out Astronomical _); i++) id = $"{idBase}_{i}";
        Vehicle v = Vehicle.CreateVehicle(Universe.CurrentSystem, st.Body2Cce, st.BodyRates, Universe.CurrentSystem.HomeBody, id, tree.Root, st.Orbit);
        st.Orbit.Parent.Children.Add(v);
        v.UpdatePerFrameData();
        Log.Info($"starbase towers: '{id}' ({craft}) set on {Name(pad)} ({v.Parts.Count} parts)");
        return v;
    }

    private static void Raise(int pad, Celestial earth)
    {
        var saves = AccessTools.Property(typeof(VehicleSaves), "Saves")?.GetValue(null) as LookupCollection<VehicleSave>;
        string? stack = NextStack;
        NextStack = null;
        string craft = stack ?? Craft;
        if (saves == null || !saves.TryGet(craft, out VehicleSave save)) { if (stack == null) _noCraft = true; Log.Warn($"starbase towers: craft '{craft}' not saved - no second tower"); return; }
        PartTree? tree = save.Load(Program.MainViewport);
        if (tree == null) { if (stack == null) _noCraft = true; Log.Warn($"starbase towers: craft '{craft}' did not load"); return; }
        if (stack != null) tree.ApplyTankAssignments();
        var mp = tree.ComputeInertMassPropertiesAsmb() + tree.ComputePropellantMassPropertiesAsmb();
        var (min, max) = tree.ComputeBoundingBoxAsmb();
        var (lat, lon) = StarbasePad.PadLatLon(pad);
        StarbasePad.Pending = tree;
        StarbasePad.PendingPad = pad;
        var st = Vehicle.GetInitialKinematicStateForLocation(earth, Universe.GetNextSimStep().NextTime, lat, lon, min, max, double3.Unpack(in mp.Offset), new byte4(255, 255, 255, 60));
        string first = stack != null ? $"{stack} B" : $"{TowerId} {Name(pad)}", id = first;
        for (int i = 2; Universe.CurrentSystem!.All.TryGet(id, out Astronomical _); i++) id = $"{first} {i}";
        // as KSA's own CreateVehicleData, without taking the controls and the camera
        Vehicle v = Vehicle.CreateVehicle(Universe.CurrentSystem, st.Body2Cce, st.BodyRates, Universe.CurrentSystem.HomeBody, id, tree.Root, st.Orbit);
        st.Orbit.Parent.Children.Add(v);
        v.UpdatePerFrameData();
        Log.Info($"starbase towers: '{id}' set on {Name(pad)} ({v.Parts.Count} parts)");
    }
}
