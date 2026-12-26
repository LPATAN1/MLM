using System;
using System.Linq;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// shiporbit=km (user 12-23: "una ship v3 en orbita con el combustible justo para desorbitar y volver a starbase"): the empty tower on
/// Starbase's Pad 2, then the ship (vehicle=...) in a circular orbit that high whose track passes over that pad heading east, most of a
/// revolution before it, with shipt=tonnes (default the pilot's return reserve) in its tanks. Its launch site is that pad, as after a
/// launch from there, so LAND brings it home; the user presses it. The test does nothing more and the game stays open.
/// </summary>
internal static partial class LegTest
{
    private static double _soKm = double.NaN, _soTonnes = double.NaN, _soAt = double.NaN;
    private static int _soStage;
    private static Vehicle? _soTower, _soShip;
    /// <summary>How far round the orbit before the pad the ship starts, degrees: time to look round and press LAND.</summary>
    private const double SoBeforeDeg = 330;

    private static void ShipOrbitTick(double t)
    {
        switch (_soStage)
        {
            case 0:
                RemoveStockRockets(null!);
                _soTower = StarbaseTowers.At(0) ?? StarbaseTowers.SpawnOn(0, "KJ_STARBASE_TOWER", "Starbase tower Pad 2");
                if (_soTower == null) { Finish("shiporbit: the tower could not be set up"); return; }
                _soAt = Wall;
                _soStage = 1;
                return;
            case 1:
                if (Wall - _soAt < 2) return;
                Program.GetMainCamera().SetFollow(_soTower!, tidalLocking: true, changeControl: true);   // in the physics bubble: it settles and anchors
                _soAt = Wall;
                _soStage = 2;
                return;
            case 2:
                // anchored, its arms up and the second tower standing (StarbaseTowers) before the ship takes the view away
                if (Wall - _soAt < 35 || (!Tower.IsAnchored(_soTower!) && Wall - _soAt < 90)) return;
                if (!Tower.IsAnchored(_soTower!)) Log.Warn("LEGTEST shiporbit: the tower is not anchored after 90 s");
                _soShip = PlaceShipInOrbit();
                if (_soShip == null) return;
                _soAt = Wall;
                _soStage = 3;
                return;
            case 3:
                if (Wall - _soAt < 1) return;
                var tanks = _soShip!.Parts.Modules.Get<Tank>().ToArray();
                double cap = 0;
                foreach (Tank k in tanks) foreach (Mole m in k.Moles) if (m.IsLiquid || m.IsSolid) cap += m.GetStoredMass(m.ContainerVolume);
                double want = double.IsNaN(_soTonnes) ? Config.Current.Starship.ShipVentTargetT : _soTonnes;
                if (!(cap > 1000)) { Finish("shiporbit: no propellant tanks found"); return; }
                _fillJob = PropTransfer.Fill(_soShip, tanks, Math.Clamp(want * 1000 / cap, 0, 1), 1e7);
                Log.Info(FormattableString.Invariant($"LEGTEST shiporbit: tanks to {want:0.0} t of {cap / 1000:0.0} t"));
                _soAt = Wall;
                _soStage = 4;
                return;
            case 4:
                if (!_fillJob!.Done && Wall - _soAt < 30) return;
                Log.Info($"LEGTEST shiporbit: {PropTransfer.Fills(_soShip!, _soShip!.Parts.Modules.Get<Tank>().ToArray())} ({_fillJob.Status}); mass {_soShip.TotalMass / 1000:0.0} t");
                Finish("shiporbit: the ship is the user's");
                return;
        }
    }

    private static Vehicle? PlaceShipInOrbit()
    {
        var earth = (Celestial)_soTower!.Parent;
        var saves = AccessTools.Property(typeof(VehicleSaves), "Saves")?.GetValue(null) as LookupCollection<VehicleSave>;
        if (saves == null || !saves.TryGet(_vehicleName, out VehicleSave save)) { Finish($"shiporbit: craft '{_vehicleName}' not saved"); return null; }
        PartTree? tree = save.Load(Program.MainViewport);
        if (tree == null) { Finish($"shiporbit: craft '{_vehicleName}' did not load"); return null; }
        tree.ApplyTankAssignments();
        var now = Universe.GetElapsedTime();
        IParentBody pb = earth;
        var (lat, lon) = StarbasePad.PadLatLon(0);
        double r = earth.MeanRadius + _soKm * 1000, vc = Math.Sqrt(pb.Mu / r), before = SoBeforeDeg * Math.PI / 180, secs = before * r / vc;
        double3 north = ConstellationPlanner.North(earth);
        // where the pad will be when the ship passes over it, and the plane that crosses it there heading due east
        double3 site = double3.Normalize(earth.GetDirCcfFromLatLon(lat, lon).Transform(earth.GetCcf2Cci(now + secs)));
        double3 east = double3.Normalize(double3.Cross(north, site));
        double3 pos = (site * Math.Cos(before) - east * Math.Sin(before)) * r;
        double3 vel = (site * Math.Sin(before) + east * Math.Cos(before)) * vc;
        var orbit = Orbit.CreateFromStateCci(earth, now, pos, vel, new byte4(120, 200, 255, 255));
        string id = "SHIP V3";
        for (int i = 2; Universe.CurrentSystem!.All.TryGet(id, out Astronomical _); i++) id = $"SHIP V3_{i}";
        Vehicle v = Vehicle.CreateVehicle(Universe.CurrentSystem, doubleQuat.Identity, double3.Zero, earth, id, tree.Root, orbit);
        earth.Children.Add(v);
        v.UpdatePerFrameData();
        Modules.LaunchSites.Set(v, earth, lat, lon);
        try { HlsPower.FillBattery(v); } catch (Exception ex) { Log.Debug($"LEGTEST shiporbit: battery: {ex.Message}"); }
        Program.GetMainCamera().SetFollow(v, tidalLocking: true, changeControl: true);
        Log.Info(FormattableString.Invariant($"LEGTEST shiporbit: '{id}' ({v.Parts.Count} parts) in a {_soKm:0} km circular orbit, over Pad 2 ({lat:0.0000},{lon:0.0000}) in {Dur.Of(secs)}"));
        return v;
    }

}
