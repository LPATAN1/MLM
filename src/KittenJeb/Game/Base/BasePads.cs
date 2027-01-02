using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Core.Math;
using KittenJeb.Modules;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Base.BaseWorld;

namespace KittenJeb.Game.Base;

/// <summary>
/// Landing pads (user 11-10): a pad built at the base becomes a landing site by itself - named ("PAD 1", renamed in the BASE window), listed for the HLS
/// (STARSHIP tab and its panels) with its state: FREE, RESERVED (a ship is coming down to it) or OCCUPIED (a ship stands on it). Never two on one pad.
/// LAND ON a pad aims the HLS's LAND at the pad's centre (the X): LandingModule then lands ON it (Config HlsLandingPads, no hazard search).
/// "Deploy HLS to lunar orbit": an HLS (legs, interior) in a 20 km polar orbit with 50 % propellant, over the base, ready to pick a pad.
/// To come (user 11-10): a fuelling robot plugging into the ship's QD with flexible hoses - the pads keep a clear apron for it.
/// </summary>
internal static class BasePads
{
    public const double PadR = 14;                     // a ship within this of the centre stands on it

    public static IEnumerable<Site> Pads => Sites.Where(s => s.Bp.LandingPad && s.Complete);

    /// <summary>Reservations: pad site id -> the vehicle coming down to it.</summary>
    public static readonly Dictionary<int, string> Reserved = new();

    public static (double lat, double lon) LatLon(Site s)
    {
        var ll = Geo.LatLonFromDirection(new Vec3(s.Up.X, s.Up.Y, s.Up.Z));
        return (ll.latDeg, ll.lonDeg);
    }

    /// <summary>The vehicle standing on the pad (not robots, kittens, crates or units), if any.</summary>
    public static Vehicle? OnPad(Site s)
    {
        foreach (Vehicle v in Vehicles())
        {
            if (v.IsDisposed || v is KittenEva || StarAnt.Is(v) || Rover.RoverOps.Is(v) || OptimusCrate.Is(v) || v.Parent is not Celestial c || c.Id != s.Body) continue;
            double3 l = s.ToLocal(Optimus.CcfOf(v));
            if (Math.Sqrt(l.X * l.X + l.Y * l.Y) < PadR && l.Z < 40 && KsaBridge.OnGround(v)) return v;
        }
        return null;
    }

    public static string State(Site s, Vehicle? asker = null)
    {
        if (OnPad(s) is Vehicle v) return v == asker ? "YOU ARE ON IT" : $"OCCUPIED ({v.Id})";
        if (Reserved.TryGetValue(s.Id, out string? id))
        {
            if (Vehicles().Any(x => x.Id == id && !x.IsDisposed)) return asker != null && asker.Id == id ? "RESERVED FOR YOU" : $"IN USE ({id} landing)";
            Reserved.Remove(s.Id);
        }
        return "FREE";
    }

    /// <summary>A ship is coming down to this pad now (LAND running toward it).</summary>
    public static bool Incoming(Site s) => Reserved.TryGetValue(s.Id, out string? id) && Vehicles().FirstOrDefault(x => x.Id == id && !x.IsDisposed) is Vehicle v && Autopilots.For(v).DriverKind == DriverKind.Landing;

    /// <summary>This ship is landing on this pad now (LAND running, the pad reserved for it).</summary>
    public static bool LandingOn(Site s, Vehicle v) => Reserved.TryGetValue(s.Id, out string? id) && id == v.Id && Autopilots.For(v).DriverKind == DriverKind.Landing;

    /// <summary>The landing's own line (LAND's status: the wait for the brake, the descent...).</summary>
    public static string LandingStatus(Vehicle v)
    {
        string st = Autopilots.For(v).Landing.Status ?? "";
        int k = st.IndexOf("burn in", StringComparison.Ordinal);
        if (k >= 0 && double.TryParse(new string(st.Substring(k + 8).TakeWhile(ch => char.IsDigit(ch) || ch == '.').ToArray()), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double sec))
            return $"brake in {(int)(sec / 60)}:{(int)(sec % 60):00}";
        return st.Length > 60 ? st[..60] : st;
    }

    // ------------------------------------------------------------------ turning the ship on the ring so its cargo door faces the pad's opening (user 11-10: "con los RCS cuando pasa a los ring engines")
    private static double _rollLogAt;

    /// <summary>RCS roll flags for an HLS coming down on the ring onto its reserved pad: its +Z (the cargo door) onto the pad's -Y (the opening and its ramp),
    /// at up to 3 deg/s, a dead band of 2 deg; none above the ring height, after contact, or with no pad.</summary>
    public static ThrusterMapFlags PadRollFlags(Vehicle v, double height)
    {
        var sc = Config.Current.Starship;
        // from the start of the landing burn (11-10: on the ring alone it had 20 s for a 170 deg turn and touched down 130 deg off)
        if (!sc.HlsPadRoll || !double.IsFinite(height) || height > 3000 || height < 0.6) return ThrusterMapFlags.None;
        Site? pad = Pads.FirstOrDefault(p => Reserved.TryGetValue(p.Id, out string? id) && id == v.Id);
        if (pad == null) return ThrusterMapFlags.None;
        try
        {
            PhysicsStates st = v.GetPhysicsStatesMutable();
            PhysicsStates.GetStatesCcf(in st.Origin, in st.Kinematic, out double3 pos, out double3 _, out doubleQuat body2Ccf);
            double3 up = double3.Normalize(pos);
            double3 door = new double3(0, 0, 1).Transform(body2Ccf);
            door -= up * double3.Dot(door, up);
            double3 want = -pad.Fwd;
            want -= up * double3.Dot(want, up);
            if (door.LengthSquared() < 1e-6 || want.LengthSquared() < 1e-6) return ThrusterMapFlags.None;
            door = double3.Normalize(door); want = double3.Normalize(want);
            double err = Math.Atan2(double3.Dot(double3.Cross(door, want), up), double3.Dot(door, want));
            double3 noseCcf = new double3(1, 0, 0).Transform(body2Ccf);
            double rate = v.BodyRates.X * Math.Sign(double3.Dot(noseCcf, up));      // about the vertical (the nose is up)
            double wantRate = Math.Abs(err) < 2 * Math.PI / 180 ? 0 : Math.Clamp(0.5 * err, -5 * Math.PI / 180, 5 * Math.PI / 180);
            double dRate = (wantRate - rate) * (sc.HlsPadRollSign >= 0 ? 1 : -1);
            const double dead = 0.4 * Math.PI / 180;
            ThrusterMapFlags f = dRate > dead ? ThrusterMapFlags.RollRight : dRate < -dead ? ThrusterMapFlags.RollLeft : ThrusterMapFlags.None;
            if (Environment.TickCount64 / 1000.0 - _rollLogAt > 2)
            {
                _rollLogAt = Environment.TickCount64 / 1000.0;
                Log.Info(FormattableString.Invariant($"'{v.Id}': PADROLL {pad.PadName}: door {err * 180 / Math.PI:0.0} deg off the opening, rate {rate * 180 / Math.PI:0.00} deg/s, {f} (h {height:0} m)"));
            }
            return f;
        }
        catch { return ThrusterMapFlags.None; }
    }

    /// <summary>The pad picked in the selectors (flight computer, HLS screens); 0: the coordinates as set.</summary>
    public static int SelectedId;

    public static Site? Selected => Pads.FirstOrDefault(p => p.Id == SelectedId);

    /// <summary>Picked as the landing site (the trip's site too): its coordinates into the HLS settings; LAND ON it when in orbit round its body.</summary>
    public static string Select(Site pad)
    {
        SelectedId = pad.Id;
        var (lat, lon) = LatLon(pad);
        var sc = Config.Current.Starship;
        sc.HlsSiteLat = lat;
        sc.HlsSiteLon = lon;
        Config.Save();
        return $"{pad.PadName} is the landing site";
    }

    /// <summary>The pads (names and states) for a list, the selected one's index (-1: none).</summary>
    public static (List<Site> pads, string[] labels, int index) Choices(Vehicle v)
    {
        var pads = Pads.ToList();
        var labels = pads.Select(p => $"{p.PadName}  -  {State(p, v)}").ToArray();
        return (pads, labels, pads.FindIndex(p => p.Id == SelectedId));
    }

    public static bool Free(Site s, Vehicle asker) => State(s, asker) is "FREE" or "RESERVED FOR YOU";

    /// <summary>LAND ON this pad: the site set to its centre, the pad reserved, LAND engaged if the ship is in flight round the pad's body.</summary>
    public static string LandOn(Vehicle v, Site pad)
    {
        if (!Free(pad, v)) return $"{pad.PadName}: {State(pad, v)}";
        if (v.Parent is not Celestial c || c.Id != pad.Body) return $"{pad.PadName} is on {pad.Body}: get into orbit there first";
        foreach (int k in Reserved.Where(kv => kv.Value == v.Id).Select(kv => kv.Key).ToList()) Reserved.Remove(k);
        Reserved[pad.Id] = v.Id;
        var (lat, lon) = LatLon(pad);
        var sc = Config.Current.Starship;
        sc.HlsSiteLat = lat;
        sc.HlsSiteLon = lon;
        Config.Save();
        Sync();
        if (KsaBridge.OnGround(v)) return $"{pad.PadName} reserved: the site of the next landing";
        var ap = Autopilots.For(v);
        ap.Landing.TargetMode = LandingTargetMode.Coordinates;
        ap.Landing.TargetLat = lat;
        ap.Landing.TargetLon = lon;
        if (!ap.Engage(DriverKind.Landing)) { Reserved.Remove(pad.Id); return "LAND refused: " + ap.Landing.Status; }
        Log.Info(FormattableString.Invariant($"Base: {v.Id} landing on {pad.PadName} ({lat:0.00000}, {lon:0.00000})"));
        return $"LAND engaged: {pad.PadName}";
    }

    // ------------------------------------------------------------------ the pads in the HLS's list (Config HlsLandingPads): ours kept in step
    private static readonly HashSet<string> Ours = new();
    private static string _sig = "0001";          // never a real signature: the first Sync of a session always runs (purges stale pads)

    public static void Sync()
    {
        string sig = string.Join(";", Pads.Select(p => $"{p.Id}:{p.PadName}"));
        if (sig == _sig) return;
        _sig = sig;
        var list = Config.Current.Starship.HlsLandingPads;
        // the base's pads replaced: those of this session, those marked as the base's, and older ones named as the base names them ("PAD n") -
        // left behind by earlier games they were ghosts the HLS landed on (11-12: three stale "PAD 2", it landed beside the real pads)
        list.RemoveAll(p => Ours.Contains(p.Name) || p.Base || System.Text.RegularExpressions.Regex.IsMatch(p.Name, @"^PAD \d+$"));
        Ours.Clear();
        foreach (Site s in Pads)
        {
            var (lat, lon) = LatLon(s);
            list.Add(new HlsPad { Name = s.PadName, Body = s.Body, Lat = lat, Lon = lon, Base = true });
            Ours.Add(s.PadName);
        }
        Config.Save();
        Log.Info($"Base: landing pads for the HLS: {string.Join(", ", Pads.Select(p => p.PadName))}");
    }

    /// <summary>A finished pad gets its name (the first free "PAD n").</summary>
    public static void Name(Site s)
    {
        if (s.PadName.Length > 0) return;
        for (int n = 1; ; n++)
            if (Sites.All(o => o == s || o.PadName != $"PAD {n}")) { s.PadName = $"PAD {n}"; break; }
    }

    public static void Update()
    {
        foreach (Site s in Sites) if (s.Bp.LandingPad && s.Complete) Name(s);
        Sync();
        // a reservation ends when its ship stands on the pad or is gone
        foreach (var (padId, vid) in Reserved.ToList())
        {
            Site? p = Sites.FirstOrDefault(x => x.Id == padId);
            Vehicle? v = Vehicles().FirstOrDefault(x => x.Id == vid && !x.IsDisposed);
            if (p == null || v == null || OnPad(p) == v && Autopilots.For(v).DriverKind != DriverKind.Landing) Reserved.Remove(padId);
        }
        DeployStep();
    }

    // ------------------------------------------------------------------ an HLS put in lunar orbit (user 11-10: "deploy HLS to orbit")
    private static string? _deployId;
    private static double _deployAt;
    public static string DeployMsg = "";

    public static string DeployHls()
    {
        if (Universe.CurrentSystem == null || !Universe.CurrentSystem.All.TryGet("Luna", out Astronomical? a) || a is not Celestial moon) return "no Moon";
        var saves = HarmonyLib.AccessTools.Property(typeof(VehicleSaves), "Saves")?.GetValue(null) as LookupCollection<VehicleSave>;
        if (saves == null || !saves.TryGet("HLS_V3", out VehicleSave save)) return "vehicle 'HLS_V3' not saved";
        PartTree? tree = save.Load(Program.MainViewport);
        if (tree == null) return "HLS_V3 did not load";
        LegTest.AddHlsLegs(tree);
        LegTest.AddInternals(tree);
        tree.ResetCachedPosMatrixValues();
        tree.ReinitializeDerivedValues();
        // a 20 km polar orbit over the base (or its first pad), a quarter turn before it: time to pick a pad and plan the brake
        double3 siteCcf = Pads.FirstOrDefault()?.Up ?? Sites.FirstOrDefault(s => s.Body == "Luna")?.Up ?? new double3(0, 0, -1);
        doubleQuat ccf2Cci = moon.GetCcf2Cci();
        double3 site = siteCcf.Transform(ccf2Cci);
        IParentBody pb = moon;
        double3 spin = pb.GetAngularVelocityCci();
        double3 n = double3.Cross(spin.Length() > 0 ? spin / spin.Length() : new double3(0, 0, 1), site);
        if (n.Length() < 1e-6) n = double3.Cross(new double3(1, 0, 0), site);
        n /= n.Length();
        double3 d = double3.Cross(n, site);
        double r = moon.MeanRadius + 20000;
        double3 pos = -d * r;
        double3 vel = site * Math.Sqrt(pb.Mu / r);
        var orbit = Orbit.CreateFromStateCci(moon, Universe.GetElapsedTime(), pos, vel, new byte4(120, 200, 255, 255));
        // standing up in its orbit: nose (assembly +X) away from the Moon
        double3 upCce = (pos / pos.Length()).Transform(moon.GetCci2Cce()), alongCce = (vel / vel.Length()).Transform(moon.GetCci2Cce());
        doubleQuat body2Cce = DockJets.FromAxes(upCce, alongCce, double3.Cross(upCce, alongCce));
        string id = "HLS " + DateTime.Now.ToString("HHmmss");
        InputEvents.CreateVehicleBuffer.Add(new InputEvents.CreateVehicleData
        {
            System = Universe.CurrentSystem, Parent = moon, Id = id, Body2Cce = body2Cce, BodyRates = double3.Zero, Orbit = orbit, Root = tree.Root,
        });
        _deployId = id;
        _deployAt = Environment.TickCount64 / 1000.0;
        DeployMsg = $"{id}: going into a 20 km lunar orbit...";
        Log.Info($"Base: deploying {id} to a 20 km lunar orbit");
        return DeployMsg;
    }

    /// <summary>Once the ship exists: its tanks to 50 %, the controls to it.</summary>
    private static void DeployStep()
    {
        if (_deployId == null) return;
        Vehicle? v = Vehicles().FirstOrDefault(x => x.Id == _deployId && !x.IsDisposed);
        if (v == null)
        {
            if (Environment.TickCount64 / 1000.0 - _deployAt > 20) { DeployMsg = "the HLS did not appear"; _deployId = null; }
            return;
        }
        _deployId = null;
        try
        {
            PropTransfer.Fill(v, v.Parts.Modules.Get<Tank>().ToArray(), 0.5, 1e7);
            // its crew (user 11-10: "con los 4 kittens"): four free kittens of the roster in its seats, its battery full
            if (StarshipControl.IsHls(v)) HlsPower.FillBattery(v);
            int seated = 0;
            foreach (var kit in Universe.KittenRoster.Kittens)
            {
                if (seated >= 4) break;
                if (kit.Kia || !string.IsNullOrEmpty(kit.AssignedVehicleId)) continue;
                if (v.AddCrewToFirstAvailableSeat(kit.NameHash) == CrewSeatResult.Seated) { kit.StartMission(v.Id); seated++; }
            }
            Log.Info($"Base: {v.Id}: {seated} kitten(s) aboard");
            HarmonyLib.AccessTools.Method(typeof(Universe), "ControlVehicle")?.Invoke(null, new object[] { v.Id });
            if (StarAntRts.On) DeployMsg = $"{v.Id} in lunar orbit, 50 % propellant - leave the RTS view and pick a pad in the STARSHIP tab";
            else DeployMsg = $"{v.Id} in lunar orbit, 50 % propellant, crew aboard: pick a pad in the STARSHIP tab (LANDING PADS)";
            Log.Info($"Base: {v.Id} deployed, tanks to 50 %");
        }
        catch (Exception ex) { DeployMsg = "deployed, but: " + ex.Message; }
    }
}
