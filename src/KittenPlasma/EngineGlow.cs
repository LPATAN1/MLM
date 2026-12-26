using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KSA;

namespace KittenPlasma;

/// <summary>
/// The V3 Raptors' heat glow and their pad frost (user 12-22: "efecto de glowing de los motores v3 igual que los de la v3 reales, en las partes
/// justas y necesarias ... también el hielo en las partes correctas"; "el glow tiene que ir subiendo de nivel conforme más tiempo esté funcionando
/// el motor e ir disminuyendo conforme esté apagado, para boosters y ship (cluster, VAC y sea level)").
/// Per nozzle a heat 0..1 that climbs the longer the engine burns (tens of seconds to full) and falls slowly once it is off (radiating, faster in air);
/// the shader (FxShaders.GlowFrag) lights only the hot band of each bell, measured on our meshes (tools: scratchpad bells.py):
/// - all three: the powerhead's top under the thrust structure (hot-gas manifolds, turbine housings); throat and bells stay dark. The vacuum
///   Raptor's bell extension glowed at 45 % until 12-23 (user: 'la campana no se pone al rojo vivo, es más arriba').
/// Frost: on the pad, fuelled, before the first burn, the cold upper engine (feed lines, pumps, manifolds above the bell) is white; it goes at ignition.
/// </summary>
internal static class EngineGlow
{
    public enum Kind { SeaLevel = 0, Vacuum = 1, Booster = 2 }

    public sealed class Nozzle
    {
        public Vehicle Vehicle = null!;
        public double3 ExitAsmb, UpAsmb;   // the exit's centre and the engine's axis pointing up into it (vehicle assembly frame)
        public double3 SideAsmb;           // a direction across the engine fixed to it (gimbal included): its patterns stay on the metal
        public Kind Kind;
        public double Heat, Frost;
        public float Seed;
    }

    private sealed class Track
    {
        public double Heat, Frost = -1;
        public bool Fired;
        public double Seen;
        public double3 LastCce;
    }

    private static readonly Dictionary<string, Track> Tracks = new();
    private static Nozzle[] _render = Array.Empty<Nozzle>();
    private static double _lastT = double.NaN, _logAt;
    public static Nozzle[] Render => _render;
    public static string Status = "";

    public static Kind? KindOf(string partId)
    {
        if (partId.Contains("R3_VAC", StringComparison.Ordinal)) return Kind.Vacuum;
        if (partId.Contains("BOOSTER_CLUSTER", StringComparison.Ordinal)) return Kind.Booster;
        if (partId.Contains("R3_SL", StringComparison.Ordinal)) return Kind.SeaLevel;
        return null;
    }

    // time constants (s of game time): to full glow burning, back to dark once off
    private static double HeatUp(Kind k) => k switch { Kind.Vacuum => 28, Kind.SeaLevel => 40, _ => 45 };
    private static double CoolDown(Kind k, bool air) => k switch { Kind.Vacuum => 75, Kind.SeaLevel => 50, _ => 40 } * (air ? 0.45 : 1.0);

    public static double UpdMaxMs, DrawMaxMs;

    /// <summary>
    /// The booster's axis from its body, not from its engines: the mean of the 33 exits and thrusts swings with the gimbal of the inner 13, and
    /// 70 m up the hot staging's gas and the dome's marks swung with it (12-24 user). Gives the dome's apex above the exits.
    /// </summary>
    private static double OnBodyAxis(double3 origin, double3 axis, ref double3 centre, ref double3 up)
    {
        axis = double3.Normalize(axis);
        if (double3.Dot(axis, up) < 0) axis = -axis;
        double h = double3.Dot(centre - origin, axis);
        centre = origin + axis * h;
        up = axis;
        return 33.05 - h;
    }

    public static void Update()
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        try { UpdateInner(); }
        finally { UpdMaxMs = Math.Max(UpdMaxMs, (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency); }
    }

    private static void UpdateInner()
    {
        var s = Settings.Current;
        if (!s.EngineGlow && !s.EngineFrost && !s.HotStageScorch) { _render = Array.Empty<Nozzle>(); return; }
        double now;
        try { now = Universe.GetElapsedSeconds(); } catch { return; }
        double dt = double.IsNaN(_lastT) ? 0 : Math.Clamp(now - _lastT, 0, 3600);
        if (now < _lastT) dt = 0;
        _lastT = now;
        var list = new List<Nozzle>();
        var boosters = new List<HotStageScorch.Booster>();
        var burning = new List<HotStageScorch.Burning>();
        var idle = new List<HotStageScorch.Burning>();      // the ship's engines not lit yet (the cold gas before the hot staging)
        int vehicles = 0, matched = 0, litN = 0, loadedN = 0, groundN = 0;
        try
        {
            var system = Universe.CurrentSystem;
            if (system == null) { _render = Array.Empty<Nozzle>(); return; }
            foreach (Vehicle v in system.All.OfType<Vehicle>())
            {
                if (v is KittenEva || v.Parts == null) continue;
                var nozzles = v.Parts.RocketNozzles;
                if (nozzles == null) continue;
                bool air = false, onGround = false, loaded = false;
                try
                {
                    // cold engines need cold propellant behind them: a fuelled vehicle (a caught, near-empty booster stays bare)
                    // (on the pad the tower and its 383,000 t mount are part of the stack's vehicle: a share of the mass alone never said "fuelled")
                    loaded = v.PropellantMass > 400_000 || (v.TotalMass > 0 && v.PropellantMass / v.TotalMass > 0.5);
                    air = v.PhysicsEnvironment.AtmosphericDensity > 0.01;
                    onGround = v.Situation.HasTerrainContact() || v.GetRadarAltitude() < 300;
                }
                catch { }
                int i = 0;
                bool any = false;
                // this vehicle's booster cluster (for the hot-staging marks): the centre of its exits and its axis
                Part? clusterPart = null;
                double3 clusterSum = default, clusterUp = default;
                int clusterN = 0, clusterLit = 0;
                bool thin = false;
                try { thin = v.PhysicsEnvironment.AtmosphericDensity < 0.003; } catch { }
                var en = nozzles.ModulesAndAllStates.GetEnumerator();
                while (en.MoveNext())
                {
                    var cur = en.Current;
                    int idx = i++;
                    Part? part = null;
                    try { part = cur.Module.Parent.FullPart; } catch { }
                    if (part == null || KindOf(part.Template.Id) is not Kind kind) continue;
                    matched++;
                    RocketNozzleState st = cur.State;
                    double3 pos = new(st.ThrustLocationVehicleAsmb.X, st.ThrustLocationVehicleAsmb.Y, st.ThrustLocationVehicleAsmb.Z);
                    double3 dir = new(st.ThrustDirectionVehicleAsmb.X, st.ThrustDirectionVehicleAsmb.Y, st.ThrustDirectionVehicleAsmb.Z);
                    if (dir.Length() < 1e-6) continue;
                    // the axis up into the engine
                    // (whichever lies further from the exit: the sea-level Raptor's part origin IS its exit, its nozzle sub-part's origin is
                    // 2.8 m up; the vacuum one and the cluster's outer bells the other way round)
                    double3 up = double3.Normalize(dir);
                    double3 refA = part.PositionVehicleAsmb - pos, refB = default;
                    try { refB = cur.Module.Parent.PositionVehicleAsmb - pos; } catch { }
                    double3 reference = refA.Length() >= refB.Length() ? refA : refB;
                    if (double3.Dot(reference, up) < 0) up = -up;
                    string key = v.Id + "#" + idx;
                    if (kind == Kind.Booster) { clusterPart ??= part; clusterSum += pos; clusterUp += up; clusterN++; if (st.ThrustFraction > 0.02) clusterLit++; }
                    double3 cce = default;
                    try { cce = v.GetPositionCce() + (pos - v.CenterOfMassAsmb).Transform(v.Body2Cce); } catch { }
                    if (!Tracks.TryGetValue(key, out Track? tr))
                    {
                        tr = new Track();
                        // a split (hot staging, any decoupling) makes new vehicles and renumbers the nozzles: the engine at this very
                        // place a moment ago keeps its heat, frost and history (12-23 user: 'cuando hay hotstage se reinicia el glow')
                        foreach (Track o in Tracks.Values)
                            if (o.Seen < now && now - o.Seen < 2 && (o.LastCce - cce).Length() < 3)
                            { tr.Heat = o.Heat; tr.Frost = o.Frost; tr.Fired = o.Fired; o.Seen = -1e9; break; }
                        Tracks[key] = tr;
                    }
                    tr.Seen = now;
                    tr.LastCce = cce;
                    double frac = st.ThrustFraction;
                    bool lit = frac > 0.02 && cur.FxState.VolumetricExhaust?.IsActive == true;
                    if (lit) { tr.Fired = true; litN++; }
                    if (lit && kind != Kind.Booster)
                        burning.Add(new HotStageScorch.Burning { Vehicle = v, ExitAsmb = pos, UpAsmb = up, Kind = (int)kind, Frac = frac, Seed = (float)((key.GetHashCode() & 0xffff) / 65535.0) });
                    else if (!lit && kind != Kind.Booster && thin)
                        idle.Add(new HotStageScorch.Burning { Vehicle = v, ExitAsmb = pos, UpAsmb = up, Kind = (int)kind, Seed = (float)((key.GetHashCode() & 0xffff) / 65535.0) });
                    if (loaded) loadedN++;
                    if (onGround && air) groundN++;
                    if (dt > 0)
                    {
                        if (lit)
                        {
                            double target = 0.45 + 0.55 * Math.Clamp(frac, 0, 1);
                            if (target > tr.Heat) tr.Heat += (target - tr.Heat) * (1 - Math.Exp(-dt / HeatUp(kind)));
                            else tr.Heat += (target - tr.Heat) * (1 - Math.Exp(-dt / CoolDown(kind, air)));
                        }
                        else tr.Heat *= Math.Exp(-dt / CoolDown(kind, air));
                    }
                    // frost: full on the pad before the first burn, gone in seconds once lit, sublimating slowly away from the pad
                    double frostWant = onGround && air && loaded && !tr.Fired ? 1 : 0;
                    if (tr.Frost < 0) tr.Frost = frostWant;
                    // (off the ground it shakes and blows off in seconds - and every frosted nozzle costs a pass over the whole scene)
                    else if (dt > 0) tr.Frost += (frostWant - tr.Frost) * (1 - Math.Exp(-dt / (lit ? 2.5 : frostWant > tr.Frost ? 120 : !onGround ? 2 : 600)));
                    // (only once cooling: burning, the first frames' heat is far below this and must be kept to build up)
                    if (!lit && tr.Heat < 0.004) tr.Heat = 0;
                    if (frostWant <= 0 && tr.Frost < 0.004) tr.Frost = 0;
                    double heat = s.EngineGlow ? tr.Heat : 0, frost = s.EngineFrost ? tr.Frost : 0;
                    if (s.EngineTestHeat >= 0) heat = s.EngineTestHeat;
                    if (s.EngineTestFrost >= 0) frost = s.EngineTestFrost;
                    if (heat <= 0 && frost <= 0) continue;
                    any = true;
                    double3 side = new(0, 1, 0);
                    try { side = new double3(0, 1, 0).Transform(cur.Module.Parent.Asmb2VehicleAsmb); } catch { }
                    side -= up * double3.Dot(side, up);
                    if (side.Length() < 1e-3) { side = double3.Cross(up, new double3(0, 0, 1)); if (side.Length() < 1e-3) side = double3.Cross(up, new double3(1, 0, 0)); }
                    side = double3.Normalize(side);
                    list.Add(new Nozzle
                    {
                        Vehicle = v, ExitAsmb = pos, UpAsmb = up, SideAsmb = side, Kind = kind, Heat = heat, Frost = frost,
                        Seed = (float)((key.GetHashCode() & 0xffff) / 65535.0),
                    });
                }
                if (any) vehicles++;
                if (clusterPart != null && clusterN > 0)
                {
                    double3 cc = clusterSum / clusterN, cu = double3.Normalize(clusterUp);
                    // the dome's apex: the booster body's mesh (KJ_BOOSTV2) has its 'blanket' apex 33.05 m up its own x axis from its origin
                    // (12-23: taken from the ship's exits instead, a vacuum Raptor lit later put the splash metres above the dome, in the air)
                    double apexH = double.NaN;
                    try
                    {
                        foreach (Part p in v.Parts.Parts)
                        {
                            if (p.Template.Id != "KJV3_BOOSTER_CORE") continue;
                            double3 ax = new double3(1, 0, 0).Transform(p.Asmb2VehicleAsmb);
                            apexH = OnBodyAxis(p.PositionVehicleAsmb, ax, ref cc, ref cu);
                            break;
                        }
                    }
                    catch { }
                    boosters.Add(new HotStageScorch.Booster { Vehicle = v, Part = clusterPart, ExitCentreAsmb = cc, UpAsmb = cu, ApexH = apexH, Lit = clusterLit, Count = clusterN, Thin = thin });
                }
            }
        }
        catch (Exception ex) { Log.Debug($"engine glow: {ex.Message}"); }
        HotStageScorch.Update(now, dt, boosters, burning, idle);
        // forget the nozzles of vehicles gone
        if (Tracks.Count > 512)
            foreach (string k in Tracks.Where(kv => now - kv.Value.Seen > 30 || kv.Value.Seen < -1e8).Select(kv => kv.Key).ToList()) Tracks.Remove(k);
        _render = list.ToArray();
        double hmax = 0, fmax = 0;
        foreach (Nozzle n in _render) { hmax = Math.Max(hmax, n.Heat); fmax = Math.Max(fmax, n.Frost); }
        Status = $"{_render.Length} nozzle(s) on {vehicles} vehicle(s), heat max {hmax:0.00}, frost max {fmax:0.00} (Raptors {matched}, lit {litN}, fuelled {loadedN}, on the ground in air {groundN})";
        double wall = Environment.TickCount64 / 1000.0;          // real seconds: under warp 10 s of game time is every frame (12-25)
        if (matched > 0 && wall - _logAt > 10)
        {
            _logAt = wall;
            Log.Info("ENGINE GLOW " + Status + " | " + string.Join(", ", _render.GroupBy(n => n.Kind).Select(g => $"{g.Key} {g.Count()} heat {g.Max(n => n.Heat):0.00}")) + $" | update max {UpdMaxMs:0.00} ms, draw max {DrawMaxMs:0.00} ms");
            UpdMaxMs = DrawMaxMs = 0;
        }
    }
}
