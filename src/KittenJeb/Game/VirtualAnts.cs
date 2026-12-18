using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// A parked StarAnt that nobody needs stops being a vehicle: a vehicle costs ~0.12 ms a frame even parked on rails (11-05: 100 = 46 fps, 800 = 10 fps, however many loops were patched).
/// It stays as data and is drawn straight through its part models (PartModelDynamic.AddInstance, instanced). The user's idea, the trick of the virtual Starlinks (VirtualConstellation).
/// It is a vehicle again when the driven unit comes near, or when asked (<see cref="Wake"/>).
///
/// NOT saved yet: virtual units are lost on reload.
/// </summary>
internal static class VirtualAnts
{
    private sealed class Unit
    {
        public string Id = "";
        public Celestial Body = null!;
        public double3 OriginCcf;
        public doubleQuat Asmb2Ccf;
        public double Battery;
        public float4x4[] Matrices = Array.Empty<float4x4>();
        public double Speed, Spin;
    }

    private const double NearM = 5, FarM = 9, WheelsM = 60, DrawM = 1500, TickS = 0.25;
    private const int ToVirtualPerTick = 100, ToRealPerTick = 4, SnapFrames = 15;

    private static readonly List<Unit> Units = new();
    private static PartModelDynamic[] _models = Array.Empty<PartModelDynamic>();
    private static int _bodyModels, _frame;
    private static bool[] _isWheel = Array.Empty<bool>();
    private static double _lastMove;
    private static bool _anyMoving;
    private static readonly HashSet<string> Coming = new();
    private static readonly Dictionary<string, double> BatteryOf = new();
    private static double _next, _diagAt;
    private static bool _logged;

    /// <summary>OFF by default (user 11-05): ~50 real units are enough for a base; this stays as the future option towards 1000 (it still needs work: no collisions, not saved). Test: antvirt=1.</summary>
    public static bool Enabled;
    public static int Count => Units.Count;
    public static int Moving => Units.Count(u => Math.Abs(u.Speed) > 1);
    /// <summary>Test only: the unit the test measures from stays a vehicle.</summary>
    public static Vehicle? Keep;

    public static void Apply(Harmony h)
    {
        try
        {
            var m = AccessTools.Method(typeof(CelestialSystem), nameof(CelestialSystem.UpdateRenderData), new[] { typeof(IViewport), typeof(int) });
            h.Patch(m, postfix: new HarmonyMethod(typeof(VirtualAnts), nameof(DrawPostfix)));
        }
        catch (Exception ex) { Log.Error("virtual ants: hooking the drawing failed", ex); }
    }

    /// <summary>The battery a unit made real must start with, once (StarAnt.Step, when it finds its wheels). Negative: none kept.</summary>
    public static double TakeBattery(string id) => BatteryOf.Remove(id, out double b) ? b : -1;

    /// <summary>Called once per frame.</summary>
    public static void Tick()
    {
        double wall = Environment.TickCount64 / 1000.0;
        try { Move(wall); } catch (Exception ex) { Log.Debug($"virtual ants moving: {ex.Message}"); }
        if (!Enabled || wall < _next || Universe.CurrentSystem == null) return;
        _next = wall + TickS;
        try
        {
            Vehicle? mine = Program.ControlledVehicle;
            double3 minePos = double3.Zero;
            Celestial? mineBody = mine?.Parent as Celestial;
            bool mineDrives = mine != null && mineBody != null && StarAnt.Is(mine);
            if (mineDrives) minePos = CcfOf(mine!);
            int budget = ToVirtualPerTick;
            foreach (Vehicle k in Universe.CurrentSystem.All.OfType<Vehicle>())
            {
                if (Coming.Count > 0 && Coming.Remove(k.Id)) VirtualConstellation.Materializing.Remove(k.Id);
                if (wall >= _diagAt && k is not KittenEva && StarAnt.Is(k) && k.GetRadarAltitude() < 0.14)
                    Log.Info($"StarAnt LOW '{k.Id}'{(k == mine ? " (driven)" : "")}{(k == Keep ? " (test unit)" : "")}: radar {k.GetRadarAltitude():0.00}, situation {k.Situation}, {StarAnt.Diag(k)}");
                if (budget <= 0 || k == mine || k == Keep || k is KittenEva || !StarAnt.Is(k) || !k.Situation.IsOnRails()) continue;
                if (k.Parent is not Celestial c || (mineDrives && c == mineBody && (CcfOf(k) - minePos).Length() < FarM)) continue;
                Virtualize(k, c);
                budget--;
            }
            if (wall >= _diagAt) _diagAt = wall + 2;
            if (!mineDrives) return;
            budget = ToRealPerTick;
            for (int i = Units.Count - 1; i >= 0 && budget > 0; i--)
                if (Units[i].Body == mineBody && (Units[i].OriginCcf - minePos).Length() < NearM) { Materialize(i); budget--; }
        }
        catch (Exception ex) { Log.Debug($"virtual ants: {ex.Message}"); }
    }

    /// <summary>What an order will do: a far unit drives as data, along its heading, over the terrain, with no physics. The ground is looked up for each only every SnapFrames frames
    /// (a lookup is ~15 us: 15 ms a frame for 1000). For now the only order is the test's.</summary>
    private static void Move(double wall)
    {
        double dt = Math.Min(wall - _lastMove, 0.25) * Universe.GetSimulationSpeed();
        _lastMove = wall;
        double goal = StarAnt.TestAhead * StarAnt.MaxSpeedMs;
        if (goal == 0 && !_anyMoving) return;
        _anyMoving = false;
        _frame++;
        for (int i = 0; i < Units.Count; i++)
        {
            Unit u = Units[i];
            u.Speed += Math.Clamp(goal - u.Speed, -StarAnt.AccelMs2 * dt, StarAnt.AccelMs2 * dt);
            if (u.Speed == 0) continue;
            _anyMoving = true;
            u.OriginCcf += new double3(0, 1, 0).Transform(u.Asmb2Ccf) * (u.Speed * dt);
            u.Spin += u.Speed * dt / StarAntGeo.WheelR;
            u.Battery = Math.Max(0, u.Battery - (StarAnt.IdleWatts + StarAnt.DriveWattsPerMs * Math.Abs(u.Speed)) * dt / StarAnt.BatteryCapacityJ);
            if ((i + _frame) % SnapFrames != 0) continue;
            // on the ground, standing up as it does there: the belly at the height it rests at, its X along the vertical
            double3 dir = double3.Normalize(u.OriginCcf);
            u.OriginCcf = dir * (u.Body.MeanRadius + u.Body.GetTerrainHeightFromDirCcf(dir, true) + StarAntGeo.RideCruise - StarAnt.SagM);
            double3 up = new double3(1, 0, 0).Transform(u.Asmb2Ccf), axis = double3.Cross(up, dir);
            double sin = axis.Length();
            if (sin > 1e-9) u.Asmb2Ccf = doubleQuat.Concatenate(u.Asmb2Ccf, doubleQuat.CreateFromAxisAngle(axis / sin, Math.Atan2(sin, double3.Dot(up, dir))));
        }
    }

    /// <summary>All of them real again near a point, for the orders to come. Returns how many were asked for.</summary>
    public static int Wake(Celestial body, double3 ccf, double radiusM)
    {
        int n = 0;
        for (int i = Units.Count - 1; i >= 0; i--)
            if (Units[i].Body == body && (Units[i].OriginCcf - ccf).Length() < radiusM) { Materialize(i); n++; }
        return n;
    }

    private static double3 CcfOf(Vehicle v)
    {
        PhysicsStates st = v.GetPhysicsStatesMutable();
        PhysicsStates.GetStatesCcf(in st.Origin, in st.Kinematic, out double3 pos, out double3 _, out doubleQuat _);
        return pos;
    }

    private static void Virtualize(Vehicle v, Celestial c)
    {
        Span<PartModelDynamicModule> mods = v.Parts.Modules.Get<PartModelDynamicModule>();
        if (_models.Length == 0)
        {
            // the body first: far away only it is drawn
            var list = new List<(PartModelDynamic model, bool body)>();
            foreach (ref PartModelDynamicModule m in mods) list.Add((m.PartModelDynamic, (m.Parent.Id ?? "").Contains("_Body")));
            _bodyModels = list.Count(x => x.body);
            _models = list.Select(x => x.model).ToArray();
            _isWheel = new bool[_models.Length];
        }
        if (mods.Length != _models.Length) return;
        PhysicsStates st = v.GetPhysicsStatesMutable();
        PhysicsStates.GetStatesCcf(in st.Origin, in st.Kinematic, out double3 pos, out double3 _, out doubleQuat body2Ccf);
        var u = new Unit
        {
            Id = v.Id, Body = c, Asmb2Ccf = body2Ccf, Battery = StarAnt.BatteryFraction(v),
            OriginCcf = pos - v.CenterOfMassAsmb.Transform(body2Ccf), Matrices = new float4x4[mods.Length],
        };
        int bodyAt = 0, restAt = _bodyModels;
        foreach (ref PartModelDynamicModule m in mods)
        {
            double4x4 local = m.Parent.ComputeMatrixAsmb2VehicleAsmb();
            bool isBody = (m.Parent.Id ?? "").Contains("_Body");
            int at = isBody ? bodyAt++ : restAt++;
            if (at < u.Matrices.Length) u.Matrices[at] = float4x4.Pack(in local);
            if (at < _models.Length)
            {
                _models[at] = m.PartModelDynamic;
                _isWheel[at] = (m.Parent.Id ?? "").Contains("_Wheel");
            }
        }
        VirtualConstellation.DestroySilently(v);
        Units.Add(u);
        if (!_logged) { _logged = true; Log.Info($"virtual ants: first unit data, {u.Matrices.Length} models, {_bodyModels} of the body"); }
    }

    private static void Materialize(int i)
    {
        Unit u = Units[i];
        PartTemplate? tpl = ModLibrary.Get<PartTemplate>(StarAntGeo.Part);
        if (tpl == null) return;
        var root = new Part(tpl.Id, tpl);
        PartTree tree = root.CreateOwnTree();
        tree.ResetCachedPosMatrixValues();
        tree.ReinitializeDerivedValues();
        var mp = tree.ComputeInertMassPropertiesAsmb() + tree.ComputePropellantMassPropertiesAsmb();
        var (min, max) = tree.ComputeBoundingBoxAsmb();
        doubleQuat ccf2Cce = u.Body.GetCcf2Cce();
        double3 atCci = u.OriginCcf.Transform(ccf2Cce).Transform(u.Body.GetCci2Cce().Inverse());
        var (lat, lon) = KsaBridge.LatLonOf(u.Body, KsaBridge.V(atCci));
        var st = Vehicle.GetInitialKinematicStateForLocation(u.Body, Universe.GetNextSimStep().NextTime, lat, lon, min, max, double3.Unpack(in mp.Offset), new byte4(255, 200, 0, 255));
        // pointing where it was
        double3 wanted = new double3(0, 1, 0).Transform(u.Asmb2Ccf).Transform(ccf2Cce).Transform(st.Body2Cce.Inverse());
        doubleQuat yaw = doubleQuat.CreateFromAxisAngle(new double3(1, 0, 0), Math.Atan2(wanted.Z, wanted.Y));
        st.Body2Cce = st.Body2Cce * yaw;
        st.BodyRates = st.BodyRates.Transform(yaw.Inverse());
        Units.RemoveAt(i);
        BatteryOf[u.Id] = u.Battery;
        Coming.Add(u.Id);
        VirtualConstellation.Materializing.Add(u.Id);
        InputEvents.CreateVehicleBuffer.Add(new InputEvents.CreateVehicleData
        {
            System = Universe.CurrentSystem, Parent = st.Orbit.Parent, Id = u.Id, Body2Cce = st.Body2Cce, BodyRates = st.BodyRates, Orbit = st.Orbit, Root = tree.Root,
        });
    }

    private static void DrawPostfix(IViewport viewport, int frameIndex)
    {
        if (Units.Count == 0 || _models.Length == 0) return;
        try
        {
            Camera cam = viewport.GetCamera();
            Celestial? last = null;
            double3 bodyEgo = double3.Zero;
            doubleQuat ccf2Cce = default;
            foreach (Unit u in Units)
            {
                if (u.Body != last)
                {
                    last = u.Body;
                    bodyEgo = cam.GetPositionEgo(u.Body);
                    ccf2Cce = u.Body.GetCcf2Cce();
                }
                double3 ego = bodyEgo + u.OriginCcf.Transform(ccf2Cce);
                double far = ego.Length();
                if (far > DrawM) continue;
                int n = far > WheelsM ? _bodyModels : u.Matrices.Length;
                doubleQuat q = doubleQuat.Concatenate(u.Asmb2Ccf, ccf2Cce);
                double4x4 asmb2Ego = double4x4.CreateFromQuaternion(q) * double4x4.CreateTranslation(ego);
                float4x4 a2e = float4x4.Pack(in asmb2Ego);
                bool spins = u.Spin != 0 && n > _bodyModels;
                float4x4 spin = default;
                if (spins)
                {
                    double4x4 sp = double4x4.CreateFromQuaternion(doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), u.Spin));
                    spin = float4x4.Pack(in sp);
                }
                for (int i = 0; i < n; i++)
                    _models[i].AddInstance(new PartModelDynamic.PerInstanceData { ModelMatrix = (spins && _isWheel[i] ? spin * u.Matrices[i] : u.Matrices[i]) * a2e, Temperature = 250f }, viewport, frameIndex);
            }
        }
        catch (Exception ex) { Log.Debug($"virtual ants drawing: {ex.Message}"); }
    }
}
