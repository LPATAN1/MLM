using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// The Starlink constellation in KSA 6067's comms network, all of it (user 12-13: "que sean listos y encuentren la mejor
/// manera de interconectarse entre ellos").
///
/// KSA's network (CommsNetwork.Gather + CommsGraph.Solve) only knows real vehicles, and solves every frame comparing each
/// reached node with ALL others: fine for a few dozen, ~400 M link checks a frame for 20,000 satellites. Our deployed
/// Starlinks are virtual (data, not vehicles), so they were never in it.
///
/// Here:
///  - every virtual Starlink is appended to KSA's nodes (Gather postfix) as a relay with the V3 antenna; positions are
///    refreshed round-robin, ~1/60 of them a frame (a satellite moves ~8 km a second, the links are hundreds of km);
///  - KSA's call to CommsGraph.Solve (in CommsNetwork.Update) is replaced by SmartSolve: satellites link like the real
///    laser mesh, only to neighbours within a link range that follows the constellation's density (a spatial grid finds
///    them; same-shell links under 5,400 km are never hidden by the Earth, so a distance check is enough), ground stations
///    and real vehicles use KSA's own range + line-of-sight evaluator against everything else; and the graph is solved
///    once a second (the routes are kept between). Few satellites: KSA's own solver, every frame.
///
/// KSA 6121 (12-24): the network is a CommsSolveFrame, filled on the main thread (Gather) and solved on KSA's "CommsSolver" thread
/// (CommsSolveFrame.Solve), two of them in turn; it is shown one frame later. So the nodes go into the frame Gather is given, what they are is
/// kept per frame (Meta), and the solver calls are swapped inside CommsSolveFrame.Solve. KSA's new contact forecast (CommsForecastPass) takes every
/// node for a station or a real vehicle and would throw on ours: it is given the stations, the vehicles and the three data relays, never the
/// constellation. Without those two forecast hooks nothing is added to the network at all.
/// </summary>
internal static class VirtualComms
{
    /// <summary>Range power of the Starlink V3 antenna (Parts/Starlink: RangePower 100 000 km).</summary>
    private const double StarlinkRangePowerM = 100_000_000;
    /// <summary>Below this many nodes KSA's own solver runs (every frame, all pairs).</summary>
    private const int SmartAbove = 300;
    /// <summary>Two satellites ~550 km up see each other over the Earth's limb up to ~5,400 km.</summary>
    private const double MaxSatLinkM = 5_400_000;
    /// <summary>A ground station or a real vehicle looks for satellites this far around it (m): ~horizon at 550 km.</summary>
    private const double SpecialReachM = 3_000_000;

    // CommsSolveFrame is internal to KSA: its fields by reference
    private static AccessTools.FieldRef<object, CommsNode[]> _fNodes = null!;
    private static AccessTools.FieldRef<object, int> _fCount = null!;
    private static AccessTools.FieldRef<object, Vehicle?[]> _fVehicle = null!;
    private static AccessTools.FieldRef<object, CommsRoute[]> _fChosen = null!;
    private static AccessTools.FieldRef<object, CommsRadioTable> _fRadios = null!;
    private static AccessTools.FieldRef<object, bool> _fBudget = null!;
    private static Action<object, int> _ensure = null!;
    private static Func<object> _shown = null!;

    /// <summary>What Gather put into one of KSA's two frames.</summary>
    private sealed class Meta
    {
        public int FirstVirtual = -1, VirtualCount, RelayFirst = -1;
        public int[] Relay = Array.Empty<int>();        // the data relays in this frame, from RelayFirst on: their places in Relays
        // node (minus the first virtual) -> the satellite and its place in _pos
        public VirtualConstellation.VSat[] Sat = Array.Empty<VirtualConstellation.VSat>();
        public int[] Pos = Array.Empty<int>();
        public int Mesh = -1, MeshLength;        // the mesh whose routes this frame holds
    }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, Meta> Metas = new();
    private static Meta MetaOf(object frame) => Metas.GetValue(frame, _ => new Meta());
    private static bool _failed, _logged, _solveLogged;
    private static double _solveLogAt;

    // cached positions (round-robin refresh)
    private static double3[] _pos = Array.Empty<double3>();
    private static int _refreshAt;
    private static List<VirtualConstellation.VSat>? _posFor;
    private static int _posCount, _posAllCount;
    private static Meta _laserMeta = new();
    private static int[] _sampleIdx = Array.Empty<int>();

    public static void Apply(Harmony h)
    {
        try
        {
            Type? frame = AccessTools.TypeByName("KSA.CommsSolveFrame"), pass = AccessTools.TypeByName("KSA.CommsForecastPass");
            var gather = AccessTools.Method(typeof(CommsNetwork), "Gather");
            var update = AccessTools.Method(typeof(CommsNetwork), nameof(CommsNetwork.Update));
            var shown = AccessTools.Field(typeof(CommsNetwork), "_shown");
            var solve = frame == null ? null : AccessTools.Method(frame, "Solve");
            var ensure = frame == null ? null : AccessTools.Method(frame, "EnsureCapacity");
            var copy = pass == null ? null : AccessTools.Method(pass, "CopyNodes");
            var source = pass == null ? null : AccessTools.Method(pass, "SourceOf");
            if (gather == null || update == null || shown == null || solve == null || ensure == null || copy == null || source == null)
            { Log.Warn("virtual comms: KSA's comms network has changed - the virtual Starlinks and the data relays are out of it"); return; }
            _fNodes = AccessTools.FieldRefAccess<CommsNode[]>(frame, "Nodes");
            _fCount = AccessTools.FieldRefAccess<int>(frame, "NodeCount");
            _fVehicle = AccessTools.FieldRefAccess<Vehicle?[]>(frame, "VehicleOf");
            _fChosen = AccessTools.FieldRefAccess<CommsRoute[]>(frame, "ChosenRoutes");
            _fRadios = AccessTools.FieldRefAccess<CommsRadioTable>(frame, "Radios");
            _fBudget = AccessTools.FieldRefAccess<bool>(frame, "LinkBudget");
            var pf = System.Linq.Expressions.Expression.Parameter(typeof(object)); var pn = System.Linq.Expressions.Expression.Parameter(typeof(int));
            _ensure = System.Linq.Expressions.Expression.Lambda<Action<object, int>>(System.Linq.Expressions.Expression.Call(System.Linq.Expressions.Expression.Convert(pf, frame!), ensure, pn), pf, pn).Compile();
            _shown = System.Linq.Expressions.Expression.Lambda<Func<object>>(System.Linq.Expressions.Expression.Convert(System.Linq.Expressions.Expression.Field(null, shown), typeof(object))).Compile();
            // the forecast first: with our nodes in the network and without these two it would throw every frame
            _forecastCopies = 0;
            h.Patch(copy, transpiler: new HarmonyMethod(typeof(VirtualComms), nameof(ForecastCopyTranspiler)));
            if (_forecastCopies != 1) { Log.Warn($"virtual comms: the forecast's node copy has changed ({_forecastCopies}) - the virtual Starlinks and the data relays are out of the network"); return; }
            h.Patch(source, prefix: new HarmonyMethod(typeof(VirtualComms), nameof(ForecastSourcePrefix)));
            _solverCalls = 0;
            h.Patch(solve, prefix: new HarmonyMethod(typeof(VirtualComms), nameof(FrameSolvePrefix)), transpiler: new HarmonyMethod(typeof(VirtualComms), nameof(FrameSolveTranspiler)));
            if (_solverCalls != 5) Log.Warn($"virtual comms: expected 5 solver calls in CommsSolveFrame.Solve, replaced {_solverCalls}");
            _satellites = _solverCalls == 5;
            h.Patch(gather, postfix: new HarmonyMethod(typeof(VirtualComms), nameof(GatherPostfix)));
            h.Patch(update, prefix: new HarmonyMethod(typeof(VirtualComms), nameof(UpdateTimePre)), postfix: new HarmonyMethod(typeof(VirtualComms), nameof(UpdateTimePost)));
            Log.Info("virtual comms: every virtual Starlink relays in KSA's comms network (neighbour mesh, solved once a second)");
        }
        catch (Exception ex) { Log.Error("virtual comms: hook failed", ex); }
    }

    private static long _updT0;
    private static void UpdateTimePre() => _updT0 = Stopwatch.GetTimestamp();
    private static void UpdateTimePost()
    {
        // the lasers of the network KSA shows (its two frames take turns: the other one is being solved)
        try
        {
            object f = _shown();
            int n = _fCount(f);
            Meta m = MetaOf(f);
            if (n > 0) RecordLasers(_fNodes(f).AsSpan(0, n), _fChosen(f).AsSpan(0, n), m.FirstVirtual, m, _fVehicle(f));
        }
        catch (Exception ex) { Log.Debug($"lasers: {ex.Message}"); }
        double ms = (Stopwatch.GetTimestamp() - _updT0) * 1000.0 / Stopwatch.Frequency;
        if (ms >= 15 && Environment.TickCount64 / 1000.0 - _updLogAt > 5) { _updLogAt = Environment.TickCount64 / 1000.0; Log.Info($"SLOW comms.update (KSA, all of it): {ms:0.0} ms"); }
    }
    private static double _updLogAt;
    private static int _forecastCopies, _solverCalls;
    private static bool _satellites;

    // ------------------------------------------------------------------ KSA's contact forecast (6121)

    /// <summary>CommsForecastPass.CopyNodes: the network without the constellation (it has no vehicles behind it, and the forecast solves all pairs).</summary>
    private static IEnumerable<CodeInstruction> ForecastCopyTranspiler(IEnumerable<CodeInstruction> code)
    {
        var get = AccessTools.PropertyGetter(typeof(CommsNetwork), "Nodes");
        var ours = AccessTools.Method(typeof(VirtualComms), nameof(ForecastNodes));
        foreach (var c in code)
        {
            if (get != null && c.Calls(get)) { c.operand = ours; _forecastCopies++; }
            yield return c;
        }
    }

    public static ReadOnlySpan<CommsNode> ForecastNodes()
    {
        object f = _shown();
        Meta m = MetaOf(f);
        int n = _fCount(f);
        return _fNodes(f).AsSpan(0, m.FirstVirtual >= 0 ? Math.Min(n, m.FirstVirtual) : n);
    }

    private static System.Reflection.ConstructorInfo? _sourceCtor;
    private static object? _landed;

    /// <summary>A data relay stands still over the turning Earth: for the forecast, a "landed" node 35,800 km up.</summary>
    private static bool ForecastSourcePrefix(int __0, ref object __result)
    {
        object f = _shown();
        Meta m = MetaOf(f);
        if (m.RelayFirst < 0 || __0 < m.RelayFirst || __0 >= m.RelayFirst + m.Relay.Length) return true;
        int k = m.Relay[__0 - m.RelayFirst]; if (_bodies[k] is not { } body) return true;
        if (_sourceCtor == null)
        {
            Type node = AccessTools.TypeByName("KSA.CommsForecastNode"), kind = AccessTools.TypeByName("KSA.CommsNodeSource");
            _landed = Enum.Parse(kind, "Landed");
            _sourceCtor = AccessTools.Constructor(node, new[] { kind, typeof(Vehicle), typeof(Celestial), typeof(double3) });
        }
        __result = _sourceCtor!.Invoke(new[] { _landed, null, body, RelayCcf(k) });
        return false;
    }

    internal static double3 RelayCcf(int k) => Relays[k].Dir * Relays[k].Radius;

    /// <summary>With KSA's Antenna Power & Gain rule on, a node needs a radio: one for all of ours of a kind, worked out from the range power.</summary>
    private static (double power, int radio, int radios) RadioOf(object frame, CommsRules rules, double rangePowerM)
    {
        if (!_fBudget(frame)) return (rules.VehiclePower(rangePowerM), 0, 0);
        CommsRadioTable t = _fRadios(frame);
        int k = t.Add(CommsRadio.From(t.Bands, 0, new List<CommsBandGain>(), rangePowerM, CommsRadioKind.Antenna), rules.RangeScale);
        return (t.UpperRangePower(k, 1), k, 1);
    }

    // ------------------------------------------------------------------ nodes

    private static void GatherPostfix(object __0, CelestialSystem system, UniverseTime now, CommsRules rules)
    {
        using var __sw = new SlowWatch("comms.gather");
        object frame = __0;
        Meta meta = MetaOf(frame);
        meta.FirstVirtual = -1; meta.VirtualCount = 0;
        AddRelays(frame, meta, system, rules);
        if (_failed || !_satellites) return;
        var all = VirtualConstellation.All;
        int max = Config.Current.Starship.MaxVirtualCommsNodes;
        if (all.Count == 0 || max <= 0) return;
        try
        {
            // above max (a million...): an evenly spread sample
            int stride = Math.Max(1, (all.Count + max - 1) / max);
            int nv = (all.Count + stride - 1) / stride;
            if (_pos.Length < nv) Array.Resize(ref _pos, Math.Max(nv, _pos.Length * 2));
            if (_sampleIdx.Length < nv) Array.Resize(ref _sampleIdx, Math.Max(nv, _sampleIdx.Length * 2));
            // positions: all of them when the sample changes, else an eighth a frame (12-13: 100,000 worked out every frame
            // was 22 ms of every frame; the mesh is solved once a second from them anyway)
            bool fullPos = nv != _posCount || !ReferenceEquals(_posFor, all) || all.Count != _posAllCount;
            int share = fullPos ? nv : Math.Max(1, (nv + 7) / 8);
            for (int c = 0; c < share; c++)
            {
                int k = fullPos ? c : (_refreshAt + c) % nv;
                int i = k * stride;
                _sampleIdx[k] = i;
                var s = all[i];
                var parent = s.Orbit?.Parent;
                if (parent == null) { _pos[k] = new double3(double.NaN, 0, 0); continue; }
                VirtualConstellation.StateCci(s, now, out double3 pCci, out _);
                _pos[k] = pCci.Transform(parent.GetCci2Cce()) + parent.GetPositionEcl();
            }
            _refreshAt = fullPos ? 0 : (_refreshAt + share) % nv;
            _posCount = nv; _posFor = all; _posAllCount = all.Count;
            var (power, radio, radios) = RadioOf(frame, rules, StarlinkRangePowerM);
            int n0 = _fCount(frame);
            _ensure(frame, n0 + nv);
            var nodes = _fNodes(frame); var veh = _fVehicle(frame);
            int n = n0;
            if (meta.Sat.Length < nv) { meta.Sat = new VirtualConstellation.VSat[Math.Max(nv, meta.Sat.Length * 2)]; meta.Pos = new int[meta.Sat.Length]; }
            else if (nv < meta.VirtualCount) Array.Clear(meta.Sat);
            for (int i = 0; i < nv; i++)
            {
                if (double.IsNaN(_pos[i].X)) continue;
                nodes[n] = new CommsNode(_pos[i], power, CommsNodeType.Vehicle, CanRelay: true, FirstRadio: radio, RadioCount: radios);
                veh[n] = null;
                meta.Sat[n - n0] = all[_sampleIdx[i]];
                meta.Pos[n - n0] = i;
                n++;
            }
            _fCount(frame) = n;
            meta.FirstVirtual = n0; meta.VirtualCount = n - n0;
            if (!_logged)
            {
                _logged = true;
                Log.Info($"virtual comms: {meta.VirtualCount} of {all.Count} virtual Starlinks in the comms network");
            }
        }
        catch (Exception ex)
        {
            _failed = true;
            meta.FirstVirtual = -1; meta.VirtualCount = 0;
            Log.Error("virtual comms: adding the virtual satellites failed - left out of the network", ex);
        }
    }

    // ------------------------------------------------------------------ data relays in GEO (12-13)
    // User: "se quedan sin conexion ... a 300 km de la Tierra ... siempre deberian estar conectados". From 300 km a vehicle
    // sees ~1,900 km round: 6 pads cover 12 % of the orbit and even 77 real ground sites only 91 % (the South Pacific and
    // the Southern Ocean have no land). What the ISS really does: NASA's TDRS, three geostationary relays (East 41 W,
    // West 174 W, Z 85 E) linked to White Sands (41 W, 174 W) and Guam (174 W, 85 E): from 300 km, 100 % of the orbit.
    private const double GeoRadiusM = 42_164_000;
    private const double RelayRangePowerM = 1e11;   // a big dish: 100 million km of "range power" (KSA: range = sqrt(Pa Pb))
    // 437 (user 02-01-2027: "que se puedan controlar las Starships Lunares desde fuera de oribta terrestre ya que se pierde la conexion"): the range was
    // enough, the Moon itself was in the way. Four relays round the Moon and four round Mars at the corners of a tetrahedron, 6 radii out: from any
    // point of the ground, or over it, one is well above the horizon, and they see each other past the body. Mars' have the bigger dish: 400 million km.
    private const double MarsRangePowerM = 1e13, Tetra = 0.57735026918962576;
    internal static readonly (string Name, string Body, double3 Dir, double Radius, double Power)[] Relays = MakeRelays();
    private static (string, string, double3, double, double)[] MakeRelays()
    {
        var l = new List<(string, string, double3, double, double)>();
        foreach (var (name, lon) in new[] { ("TDRS East", -41.0), ("TDRS West", -174.0), ("TDRS Z", 85.0) }) l.Add((name, "Earth", new double3(Math.Cos(lon * Math.PI / 180), Math.Sin(lon * Math.PI / 180), 0), GeoRadiusM, RelayRangePowerM));
        foreach (var (body, r, power) in new[] { ("Luna", 1_737_400.0 * 6, RelayRangePowerM), ("Mars", 3_389_500.0 * 6, MarsRangePowerM) })
        {
            int n = 0;
            foreach (var d in new[] { new double3(1, 1, 1), new double3(1, -1, -1), new double3(-1, 1, -1), new double3(-1, -1, 1) }) l.Add(($"{(body == "Luna" ? "Lunar" : body)} relay {++n}", body, d * Tetra, r, power));
        }
        return l.ToArray();
    }
    private static readonly Celestial?[] _bodies = new Celestial?[Relays.Length];
    private static CelestialSystem? _bodiesFor;
    private static int[] _there = Array.Empty<int>();
    private static bool _relaysLogged;

    private static void AddRelays(object frame, Meta meta, CelestialSystem system, CommsRules rules)
    {
        meta.RelayFirst = -1;
        if (!Config.Current.Starship.GeoRelays) return;
        try
        {
            if (!ReferenceEquals(_bodiesFor, system))
            {
                _bodiesFor = system;
                for (int k = 0; k < Relays.Length; k++) _bodies[k] = system.All.TryGet(Relays[k].Body, out Astronomical? e) ? e as Celestial : null;
                _there = Enumerable.Range(0, Relays.Length).Where(k => _bodies[k] != null).ToArray();
            }
            if (_there.Length == 0) return;
            int n0 = _fCount(frame);
            _ensure(frame, n0 + _there.Length);
            var nodes = _fNodes(frame); var veh = _fVehicle(frame);
            var near = RadioOf(frame, rules, RelayRangePowerM); var far = RadioOf(frame, rules, MarsRangePowerM);
            for (int i = 0; i < _there.Length; i++)
            {
                int k = _there[i]; Celestial body = _bodies[k]!; var (power, radio, radios) = Relays[k].Power == MarsRangePowerM ? far : near;
                nodes[n0 + i] = new CommsNode(body.GetPositionEcl() + RelayCcf(k).Transform(body.GetCcf2Cce()), power, CommsNodeType.Vehicle, CanRelay: true, FirstRadio: radio, RadioCount: radios);
                veh[n0 + i] = null;
            }
            _fCount(frame) = n0 + _there.Length;
            meta.RelayFirst = n0; meta.Relay = _there;
            if (!_relaysLogged) { _relaysLogged = true; Log.Info($"comms: {_there.Length} data relays in the network: {string.Join(", ", _there.Select(k => Relays[k].Name))}"); }
        }
        catch (Exception ex) { meta.RelayFirst = -1; Log.Debug($"comms: relays: {ex.Message}"); }
    }

    // ------------------------------------------------------------------ solver

    // all of this runs on KSA's CommsSolver thread (one), except the mesh jobs
    private static Meta _solving = new();
    private static bool _meshed, _meshNew;

    private static void FrameSolvePrefix(object __instance) => _solving = MetaOf(__instance);

    private static IEnumerable<CodeInstruction> FrameSolveTranspiler(IEnumerable<CodeInstruction> code)
    {
        var swap = new Dictionary<System.Reflection.MethodInfo, System.Reflection.MethodInfo>();
        foreach (var (theirs, ours) in new[] { (nameof(CommsGraph.Solve), nameof(SmartSolve)), (nameof(CommsGraph.SolveControlPoints), nameof(SmartControlPoints)),
            (nameof(CommsGraph.SolveStrongest), nameof(SmartStrongest)), (nameof(CommsGraph.CopyControlRoutes), nameof(SmartCopyControl)), (nameof(CommsGraph.ChooseRoutes), nameof(SmartChoose)) })
            if (AccessTools.Method(typeof(CommsGraph), theirs) is { } a && AccessTools.Method(typeof(VirtualComms), ours) is { } b) swap[a] = b;
        foreach (var c in code)
        {
            if (c.operand is System.Reflection.MethodInfo m && swap.TryGetValue(m, out var to)) { c.operand = to; _solverCalls++; }
            yield return c;
        }
    }

    // with the mesh: the vehicles with a crew that control probes, only among the real ones; the strongest route is the mesh's too; and nothing
    // of it again until there is a new mesh (each of KSA's two frames keeps its own routes)
    public static void SmartControlPoints(ReadOnlySpan<CommsNode> nodes, CommsOccluders occluders, ILinkEvaluator evaluator, Span<CommsRoute> routes, Span<double> lengths, Span<int> settled)
    {
        int n = _meshed ? _solving.FirstVirtual : nodes.Length;
        if (!_meshed || _meshNew) CommsGraph.SolveControlPoints(nodes[..n], occluders, evaluator, routes[..n], lengths[..n], settled[..n]);
        if (!_meshed || !_meshNew) return;
        if (_fewest.Length < routes.Length) _fewest = new CommsRoute[routes.Length + 64];
        routes.CopyTo(_fewest);
    }
    private static CommsRoute[] _fewest = Array.Empty<CommsRoute>();

    public static void SmartStrongest(ReadOnlySpan<CommsNode> nodes, CommsOccluders occluders, ILinkEvaluator evaluator, Span<CommsRoute> routes, Span<double> costs, Span<int> heap, Span<int> heapIndex)
    {
        if (!_meshed) CommsGraph.SolveStrongest(nodes, occluders, evaluator, routes, costs, heap, heapIndex);
        else if (_meshNew) _fewest.AsSpan(0, nodes.Length).CopyTo(routes);
    }

    public static void SmartCopyControl(ReadOnlySpan<CommsRoute> fewestHops, Span<CommsRoute> strongest)
    {
        if (!_meshed) CommsGraph.CopyControlRoutes(fewestHops, strongest);
    }

    public static void SmartChoose(ReadOnlySpan<CommsRoute> fewestHops, ReadOnlySpan<CommsRoute> strongest, ReadOnlySpan<CommsRouting> routing, Span<CommsRoute> chosen, Span<int> relayedThrough, Span<CommsLinkUse> linkUse)
    {
        if (!_meshed || _meshNew) CommsGraph.ChooseRoutes(fewestHops, strongest, routing, chosen, relayedThrough, linkUse);
    }

    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static double _lastSolveS = double.NegativeInfinity;
    private static readonly Dictionary<(long, long, long), List<int>> Grid = new(), CGrid = new(), BgGrid = new(), BgCGrid = new();
    private static readonly Stack<List<int>> SolveSpare = new(), BgSpare = new(), Spare = new();     // (Spare: the lasers', main thread)
    private static readonly ILinkEvaluator RangeOnly = new RangeAndSightEvaluator();

    // the mesh is solved once a second on a worker from copies of the nodes and the bodies (12-13: 120 ms with a million satellites; KSA waits for
    // its CommsSolver thread at the end of each frame); at once only when the nodes are others: a route may never lead to a node that is not there
    private static System.Threading.Tasks.Task<(CommsRoute[] Routes, double Link, int Cells, double Ms)>? _job;
    private static int _jobLength, _jobFirst, _meshLength = -1, _meshFirst, _meshId;
    private static CommsRoute[] _mesh = Array.Empty<CommsRoute>();

    /// <summary>Same signature as CommsGraph.Solve (the call is swapped in CommsSolveFrame.Solve).</summary>
    public static void SmartSolve(ReadOnlySpan<CommsNode> nodes, CommsOccluders occluders, ILinkEvaluator evaluator, Span<CommsRoute> routes, Span<int> queue)
    {
        Meta m = _solving;
        int first = m.FirstVirtual, nv = m.VirtualCount;
        _meshed = nodes.Length > SmartAbove && first >= 0 && nv > 0 && first + nv == nodes.Length;
        if (!_meshed)
        {
            m.Mesh = -1; _meshLength = -1;
            CommsGraph.Solve(nodes, occluders, evaluator, routes, queue);
            return;
        }
        double t = Clock.Elapsed.TotalSeconds;
        if (evaluator is LinkBudgetEvaluator) evaluator = RangeOnly;       // (its radio table is the frame's, not for another thread; the range power says the same)
        if (_job != null && _job.IsCompleted)
        {
            if (_job.IsFaulted) Log.Warn($"virtual comms: mesh worker failed ({_job.Exception?.InnerException?.Message})");
            else if (_jobLength == nodes.Length && _jobFirst == first) Take(_job.Result, t, "on a worker");
            _job = null;
        }
        if (_meshLength != nodes.Length || _meshFirst != first)
        {
            Take(SolveMesh(nodes.ToArray(), first, nv, occluders, evaluator, new CommsRoute[nodes.Length], new int[nodes.Length], Grid, CGrid, SolveSpare), t, "at once");
            _lastSolveS = t;
        }
        else if (_job == null && t - _lastSolveS >= 1.0)
        {
            _lastSolveS = t;
            var snap = nodes.ToArray();
            var bodies = new CommsOccluder[occluders.Count];
            for (int i = 0; i < bodies.Length; i++) bodies[i] = occluders[i];
            _jobLength = snap.Length; _jobFirst = first;
            int f = first, n = nv; var ev = evaluator;
            _job = System.Threading.Tasks.Task.Run(() =>
                SolveMesh(snap, f, n, CommsOccluders.From(bodies), ev, new CommsRoute[snap.Length], new int[snap.Length], BgGrid, BgCGrid, BgSpare));
        }
        _meshNew = m.Mesh != _meshId || m.MeshLength != nodes.Length;
        if (_meshNew) { _mesh.AsSpan(0, nodes.Length).CopyTo(routes); m.Mesh = _meshId; m.MeshLength = nodes.Length; }

        void Take((CommsRoute[] Routes, double Link, int Cells, double Ms) r, double at, string how)
        {
            _mesh = r.Routes; _meshLength = r.Routes.Length; _meshFirst = first; _meshId++;
            if (_solveLogged && at - _solveLogAt <= 10) return;
            _solveLogged = true; _solveLogAt = at;
            int connected = 0;
            for (int i = first; i < r.Routes.Length; i++) if (r.Routes[i].Status == SignalStatus.Connected) connected++;
            Log.Info($"virtual comms: mesh solved in {r.Ms:0.0} ms {how} - {nv} satellites, links up to {r.Link / 1000:0} km, {connected} with a route home, {r.Cells} grid cells");
        }
    }

    private static (CommsRoute[] Routes, double Link, int Cells, double Ms) SolveMesh(CommsNode[] nodes, int first, int nv,
        CommsOccluders occluders, ILinkEvaluator evaluator, CommsRoute[] routes, int[] queue,
        Dictionary<(long, long, long), List<int>> grid, Dictionary<(long, long, long), List<int>> cgrid, Stack<List<int>> spare)
    {
        long t0 = Stopwatch.GetTimestamp();
        // link range between satellites: ~3 spacings of the shell (20,000 -> ~550 km, 100,000 -> ~240 km, 150 -> the 5,400 km
        // limb limit). The floor was 500 km: at 100,000 each satellite then compared ~1,000 others (mesh 132 ms, 12-13)
        double shell = 4 * Math.PI * 6_921_000.0 * 6_921_000.0;
        double link = Math.Clamp(3 * Math.Sqrt(shell / nv), 100_000, MaxSatLinkM);
        // a crowded constellation (a compact band, not a whole shell) packs thousands a cell: shrink the cells until ~12
        for (int pass = 0; ; pass++)
        {
            foreach (var l in grid.Values) { l.Clear(); spare.Push(l); }
            grid.Clear();
            for (int i = first; i < nodes.Length; i++)
            {
                var key = Cell(nodes[i].PositionEcl, link);
                if (!grid.TryGetValue(key, out var list)) { list = spare.Count > 0 ? spare.Pop() : new List<int>(); grid[key] = list; }
                list.Add(i);
            }
            double occ = (double)nv / Math.Max(grid.Count, 1);
            if (occ <= 12 || pass >= 3 || link <= 20_000) break;
            link = Math.Max(link / Math.Sqrt(occ / 12), 20_000);
        }
        double link2 = link * link;
        // a coarse grid for the ground stations and real vehicles (they look 3,000 km round, the fine cells may be 20 km)
        const double Coarse = 500_000;
        foreach (var l in cgrid.Values) { l.Clear(); spare.Push(l); }
        cgrid.Clear();
        for (int i = first; i < nodes.Length; i++)
        {
            var key = Cell(nodes[i].PositionEcl, Coarse);
            if (!cgrid.TryGetValue(key, out var list)) { list = spare.Count > 0 ? spare.Pop() : new List<int>(); cgrid[key] = list; }
            list.Add(i);
        }

        int head = 0, tail = 0;
        for (int i = 0; i < nodes.Length; i++)
        {
            if (nodes[i].Type == CommsNodeType.Station) { routes[i] = new CommsRoute(SignalStatus.Connected, -1, 0, i, -1, -1, 1.0); queue[tail++] = i; }
            else routes[i] = CommsRoute.Lost;
        }
        int reach = (int)Math.Ceiling(SpecialReachM / Coarse);
        while (head < tail)
        {
            int u = queue[head++];
            CommsNode a = nodes[u];
            if (a.Type == CommsNodeType.Vehicle && !a.CanRelay) continue;
            bool uSat = u >= first;
            // ground stations and real vehicles (few): KSA's evaluator; a satellite only reaches those round it
            for (int j = 0; j < first; j++)
            {
                if (routes[j].Status == SignalStatus.Connected) continue;
                if (uSat && (nodes[j].PositionEcl - a.PositionEcl).LengthSquared() > SpecialReachM * SpecialReachM) continue;
                if (evaluator.Evaluate(in a, in nodes[j], occluders).State == LinkState.Linked) LinkA(nodes, routes, queue, ref tail, u, j);
            }
            // satellites around: a satellite's mesh neighbours (distance only), or what a station / vehicle can see
            var g = uSat ? grid : cgrid;
            var c = Cell(a.PositionEcl, uSat ? link : Coarse);
            int r = uSat ? 1 : reach;
            for (long dx = -r; dx <= r; dx++)
            for (long dy = -r; dy <= r; dy++)
            for (long dz = -r; dz <= r; dz++)
            {
                if (!g.TryGetValue((c.Item1 + dx, c.Item2 + dy, c.Item3 + dz), out var list)) continue;
                foreach (int j in list)
                {
                    if (routes[j].Status == SignalStatus.Connected) continue;
                    bool ok = uSat
                        ? (nodes[j].PositionEcl - a.PositionEcl).LengthSquared() <= link2
                        : evaluator.Evaluate(in a, in nodes[j], occluders).State == LinkState.Linked;
                    if (ok) LinkA(nodes, routes, queue, ref tail, u, j);
                }
            }
        }
        double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
        return (routes, link, grid.Count, ms);
    }

    private static void LinkA(CommsNode[] nodes, CommsRoute[] routes, int[] queue, ref int tail, int from, int to)
    {
        double d = double3.Distance(nodes[from].PositionEcl, nodes[to].PositionEcl);
        double strength = routes[from].Strength * CommsGraph.LinkStrength(d, Math.Sqrt(nodes[from].RangePowerMeters * nodes[to].RangePowerMeters));
        routes[to] = new CommsRoute(SignalStatus.Connected, from, routes[from].Hops + 1, routes[from].Station, -1, -1, strength, routes[from].PathLength + d);
        queue[tail++] = to;
    }

    // ------------------------------------------------------------------ lasers (user 12-13: "que veas un laser venir de cada uno")

    /// <summary>One end of a laser: a virtual satellite (index in All) or a real Starlink vehicle.</summary>
    /// <summary>One end: a virtual satellite (the object itself, its cache index only for culling) or a real vehicle.
    /// By object, not by index (12-13: satellites turning real leave VirtualConstellation.All and shift the indices -
    /// the terminals then chased the wrong satellites until the next rebuild: "movimientos random").</summary>
    private readonly record struct End(VirtualConstellation.VSat? V, int Cache, Vehicle? Real)
    {
        public object Key => (object?)V ?? Real!;
    }
    private static readonly List<(End A, End B, bool Radio)> Lasers = new();
    /// <summary>Each real Starlink's laser partners (rebuilt with the lasers, once a second).</summary>
    private static readonly Dictionary<Vehicle, List<End>> PartnerIndex = new();

    /// <summary>The real Starlinks of the last mesh (the ones near the camera).</summary>
    public static IEnumerable<Vehicle> RealSatellites() => PartnerIndex.Keys;

    /// <summary>A satellite's partners and where they are now (exact positions).</summary>
    public static void PartnersOf(Vehicle v, UniverseTime now, List<(object Key, double3 Ecl)> into)
    {
        into.Clear();
        if (!PartnerIndex.TryGetValue(v, out var list)) return;
        foreach (var e in list)
            if (EndEcl(e, now, out var ecl)) into.Add((e.Key, ecl));
    }

    private static bool EndEcl(End e, UniverseTime now, out double3 ecl)
    {
        ecl = default;
        if (e.Real != null)
        {
            if (e.Real.IsDisposed) return false;
            ecl = e.Real.GetPositionEcl();
            return true;
        }
        var s = e.V;
        if (s == null) return false;
        var parent = s.Orbit?.Parent;
        if (parent == null) return false;
        VirtualConstellation.StateCci(s, now, out double3 pc, out _);
        ecl = pc.Transform(parent.GetCci2Cce()) + parent.GetPositionEcl();
        return true;
    }

    private static void IndexPartners()
    {
        PartnerIndex.Clear();
        foreach (var (a, b, radio) in Lasers)
        {
            if (a.Real != null && SatelliteControl.IsSatellite(a.Real)) Add(a.Real, b);
            if (b.Real != null && SatelliteControl.IsSatellite(b.Real)) Add(b.Real, a);
        }
        // the 4 nearest only (a satellite can be in more pairs than it has terminals for): sorted by the drawing's order
        static void Add(Vehicle v, End e)
        {
            if (!PartnerIndex.TryGetValue(v, out var l)) PartnerIndex[v] = l = new List<End>();
            if (l.Count < 6) l.Add(e);
        }
    }

    private static double _lasersAt = double.NegativeInfinity;
    private static int _lasersFor = -1;
    private static readonly List<int> SatNodes = new();
    private static readonly Dictionary<(long, long, long), List<int>> LGrid = new();
    private static readonly HashSet<long> LPairs = new();
    private static readonly Dictionary<int, object> NodeKey = new();
    private static readonly Dictionary<object, int> KeyNode = new();
    private static readonly Dictionary<int, int> Degree = new();
    private static readonly List<(object, object)> PrevLinks = new();

    private static int Deg(int node) => Degree.TryGetValue(node, out int d) ? d : 0;

    private static void AddLink(int a, int b, object ka, object kb, int first, Vehicle?[] veh, List<(object, object)> kept)
    {
        int lo = Math.Min(a, b), hi = Math.Max(a, b);
        if (!LPairs.Add(((long)lo << 32) | (uint)hi)) return;
        if (EndOf(a, first, veh) is not End ea || EndOf(b, first, veh) is not End eb) return;
        Lasers.Add((ea, eb, false));
        Degree[a] = Deg(a) + 1; Degree[b] = Deg(b) + 1;
        kept.Add((ka, kb));
    }

    /// <summary>The laser mesh as the real one: every satellite (virtual or a real Starlink) to its 4 nearest neighbours
    /// within the link range (two in its plane, two in the planes beside it, in a real shell), once a second.</summary>
    private static void RecordLasers(ReadOnlySpan<CommsNode> nodes, ReadOnlySpan<CommsRoute> routes, int first, Meta meta, Vehicle?[] veh)
    {
        using var __sw = new SlowWatch("lasers.record");
        if (!Config.Current.Starship.StarlinkLasers) { Lasers.Clear(); PartnerIndex.Clear(); return; }
        double t = Clock.Elapsed.TotalSeconds;
        if (nodes.Length == _lasersFor && t - _lasersAt < 1.0) return;
        _lasersAt = t; _lasersFor = nodes.Length;
        _laserMeta = meta;
        Lasers.Clear(); SatNodes.Clear(); LPairs.Clear();
        // only the satellites near the camera: no other beam is ever drawn (100,000 every second was a hitch, 12-13)
        double3 camEcl = default; bool haveCam = false;
        try { camEcl = Program.MainViewport.GetCamera().PositionEcl; haveCam = true; } catch { }
        double nearCam = Math.Max(Config.Current.Starship.StarlinkLaserRangeKm * 1000 * 1.1, 1_000_000);
        // the ones in range by distance only (no allocation), the 3,000 nearest by a plain key sort, and only those are
        // looked up as satellites (12-13: a satellite object for each of ~50,000 in range + a sort by delegate = 22 ms
        // once a second inside the band, the 1 Hz hitch)
        const int MaxMeshSats = 3000;
        int nIn = 0;
        if (_candD.Length < nodes.Length) { _candD = new double[nodes.Length]; _candI = new int[nodes.Length]; }
        double near2 = nearCam * nearCam;
        for (int i = 0; i < nodes.Length; i++)
        {
            double d2 = haveCam ? (nodes[i].PositionEcl - camEcl).LengthSquared() : 0;
            if (d2 > near2 || double.IsNaN(d2)) continue;
            _candD[nIn] = d2; _candI[nIn] = i; nIn++;
        }
        if (haveCam && nIn > MaxMeshSats) Array.Sort(_candD, _candI, 0, nIn);
        for (int k = 0; k < nIn && SatNodes.Count < MaxMeshSats; k++)
        {
            int i = _candI[k];
            if (IsSatNode(i, first, veh)) SatNodes.Add(i);
        }
        int ns = SatNodes.Count;
        if (ns < 1) return;   // one satellite: no mesh, but a vehicle can still talk through it
        double shell = 4 * Math.PI * 6_921_000.0 * 6_921_000.0;
        double link = Math.Clamp(3 * Math.Sqrt(shell / ns), 100_000, MaxSatLinkM), link2 = link * link;
        for (int pass = 0; ; pass++)
        {
            foreach (var l in LGrid.Values) { l.Clear(); Spare.Push(l); }
            LGrid.Clear();
            foreach (int i in SatNodes)
            {
                var key = Cell(nodes[i].PositionEcl, link);
                if (!LGrid.TryGetValue(key, out var list)) { list = Spare.Count > 0 ? Spare.Pop() : new List<int>(); LGrid[key] = list; }
                list.Add(i);
            }
            double occ = (double)ns / Math.Max(LGrid.Count, 1);
            if (occ <= 12 || pass >= 3 || link <= 20_000) break;
            link = Math.Max(link / Math.Sqrt(occ / 12), 20_000);
        }
        link2 = link * link;
        // node -> its key (the satellite object), and back
        NodeKey.Clear(); KeyNode.Clear();
        foreach (int i in SatNodes)
            if (EndOf(i, first, veh) is End en) { NodeKey[i] = en.Key; KeyNode[en.Key] = i; }
        Degree.Clear();
        var kept = new List<(object, object)>();
        // 1) links already up stay up while the partner is within range (+10 %): a real laser link is not dropped because
        //    another satellite came a little nearer (12-13: re-picking the 4 nearest every second swapped partners and
        //    sent the terminals slewing from one to another)
        double keep2 = link2 * 1.21;
        foreach (var (ka, kb) in PrevLinks)
        {
            if (!KeyNode.TryGetValue(ka, out int a) || !KeyNode.TryGetValue(kb, out int b)) continue;
            if ((nodes[a].PositionEcl - nodes[b].PositionEcl).LengthSquared() > keep2) continue;
            if (Deg(a) >= 4 || Deg(b) >= 4) continue;
            AddLink(a, b, ka, kb, first, veh, kept);
        }
        // 2) free terminals take the nearest satellites that have one free too
        Span<int> best = stackalloc int[8];
        Span<double> bestD = stackalloc double[8];
        foreach (int i in SatNodes)
        {
            if (Deg(i) >= 4 || !NodeKey.TryGetValue(i, out var ki)) continue;
            int nb = 0;
            double3 p = nodes[i].PositionEcl;
            var c = Cell(p, link);
            for (long dx = -1; dx <= 1; dx++)
            for (long dy = -1; dy <= 1; dy++)
            for (long dz = -1; dz <= 1; dz++)
            {
                if (!LGrid.TryGetValue((c.Item1 + dx, c.Item2 + dy, c.Item3 + dz), out var list)) continue;
                foreach (int j in list)
                {
                    if (j == i || Deg(j) >= 4) continue;
                    double d2 = (nodes[j].PositionEcl - p).LengthSquared();
                    if (d2 > link2) continue;
                    int k;
                    if (nb < 8) k = nb++;
                    else if (d2 >= bestD[7]) continue;
                    else k = 7;
                    while (k > 0 && bestD[k - 1] > d2) { best[k] = best[k - 1]; bestD[k] = bestD[k - 1]; k--; }
                    best[k] = j; bestD[k] = d2;
                }
            }
            for (int k = 0; k < nb && Deg(i) < 4; k++)
            {
                int j = best[k];
                if (Deg(j) >= 4 || !NodeKey.TryGetValue(j, out var kj)) continue;
                int a = Math.Min(i, j), b = Math.Max(i, j);
                if (LPairs.Contains(((long)a << 32) | (uint)b)) continue;
                AddLink(i, j, ki, kj, first, veh, kept);
            }
        }
        PrevLinks.Clear();
        PrevLinks.AddRange(kept);
        // other vehicles: the radio link (Ku/Ka phased array, as the real ships use) to the satellite their signal goes through
        for (int i = 0; i < nodes.Length && i < veh.Length; i++)
        {
            Vehicle? v = veh[i];
            if (v == null || v.IsDisposed || SatelliteControl.IsSatellite(v) || routes[i].Status != SignalStatus.Connected) continue;
            int j = routes[i].NextHop;
            if (j < 0 || j >= nodes.Length || EndOf(j, first, veh) is not End sat) continue;
            Lasers.Add((new End(null, -1, v), sat, true));
        }
        IndexPartners();
        // nearest first: the drawing stops at its cap, so it keeps the ones that show (a million: thousands near the camera)
        if (haveCam && Lasers.Count > 1)
        {
            var now0 = Universe.GetElapsedTime();
            var keyed = new List<(double D, (End, End, bool) L)>(Lasers.Count);
            foreach (var l in Lasers)
            {
                double d = EndEcl(l.A, now0, out var pa) ? (pa - camEcl).LengthSquared() : double.MaxValue;
                keyed.Add((d, l));
            }
            keyed.Sort((x, y) => x.D.CompareTo(y.D));
            Lasers.Clear();
            foreach (var k in keyed) Lasers.Add(k.L);
        }
    }

    private static double[] _candD = Array.Empty<double>();
    private static int[] _candI = Array.Empty<int>();

    /// <summary>As EndOf != null, without making the End.</summary>
    private static bool IsSatNode(int node, int first, Vehicle?[] veh)
    {
        if (first >= 0 && node >= first)
        {
            int k = node - first;
            return k < _laserMeta.VirtualCount && _laserMeta.Sat[k] != null;
        }
        Vehicle? v = node < veh.Length ? veh[node] : null;
        return v != null && !v.IsDisposed && SatelliteControl.IsSatellite(v);
    }

    private static End? EndOf(int node, int first, Vehicle?[] veh)
    {
        if (first >= 0 && node >= first)
        {
            int k = node - first;
            return k < _laserMeta.VirtualCount && _laserMeta.Sat[k] is { } sat ? new End(sat, _laserMeta.Pos[k], null) : null;
        }
        Vehicle? v = node < veh.Length ? veh[node] : null;
        return v != null && !v.IsDisposed && SatelliteControl.IsSatellite(v) ? new End(null, -1, v) : null;
    }

    private static bool EndPos(End e, UniverseTime now, double3 camEcl, double near2, out double3 ecl, out double3 bodyEcl, out double bodyR)
    {
        ecl = default; bodyEcl = default; bodyR = 0;
        if (e.Real != null)
        {
            if (e.Real.IsDisposed || e.Real.Parent is not Celestial rp) return false;
            ecl = e.Real.GetPositionEcl(); bodyEcl = rp.GetPositionEcl(); bodyR = rp.MeanRadius;
            return true;
        }
        var s = e.V;
        if (s == null) return false;
        // the cached position culls (its index may be stale: then only the culling is off); the exact one draws
        if (e.Cache >= 0 && e.Cache < _pos.Length && (_pos[e.Cache] - camEcl).LengthSquared() > near2 * 4) return false;
        var parent = s.Orbit?.Parent;
        if (parent == null) return false;
        VirtualConstellation.StateCci(s, now, out double3 pc, out _);
        ecl = pc.Transform(parent.GetCci2Cce()) + parent.GetPositionEcl();
        bodyEcl = parent.GetPositionEcl(); bodyR = parent.MeanRadius;
        return true;
    }

    /// <summary>Every frame (Mod.OnFrame): the beams near the camera, a wide faint glow and a thin bright core.</summary>
    public static void DrawLasers()
    {
        if (Config.Current.Starship.StarlinkLaser3D) return;   // drawn as tubes in the scene (DrawLaserTubes)
        using var __sw = new SlowWatch("lasers.draw");
        if (Lasers.Count == 0 || !Config.Current.Starship.StarlinkLasers) return;
        try
        {
            IGameViewport vp = Program.MainViewport;
            Camera cam = vp.GetCamera();
            ImDrawListPtr dl = ImGuiHelper.GetOverlayDrawList(vp);
            float2 origin = vp.Position;
            double3 camEcl = cam.PositionEcl;
            double far = Math.Max(Config.Current.Starship.StarlinkLaserRangeKm, 50) * 1000;
            double near2 = far * far * 1.2;
            var now = Universe.GetElapsedTime();
            int drawn = 0, beyond = 0, max = Math.Max(Config.Current.Starship.StarlinkLaserMax, 1);
            int processed = 0;
            foreach (var (ea, eb, radio) in Lasers)
            {
                if (drawn >= max || ++processed > 2 * max) break;   // nearest first: hidden / off-screen ones count too
                if (!EndPos(ea, now, camEcl, near2, out var pa, out var body, out double r)) continue;
                if (!EndPos(eb, now, camEcl, near2, out var pb, out _, out _)) continue;
                if (!radio)
                {
                    if (ea.Real != null && LaserTerminals.BeamStart(ea.Real, eb.Key, out var ta)) pa = ta;
                    if (eb.Real != null && LaserTerminals.BeamStart(eb.Real, ea.Key, out var tb)) pb = tb;
                }
                double3 ga = pa - camEcl, gb = pb - camEcl;
                double d = Math.Min(ga.Length(), gb.Length());
                if (d > far) { if (++beyond > 200) break; continue; }   // sorted nearest first: the rest are farther still
                double3 c = body - camEcl;
                if (HiddenBy(ga, c, r * 0.995) || HiddenBy(gb, c, r * 0.995)) continue;
                float2 sa = cam.EgoToScreen(cam.EclToEgo(pa)), sb = cam.EgoToScreen(cam.EclToEgo(pb));
                if (float.IsNaN(sa.X) || float.IsNaN(sb.X) || float.IsNaN(sa.Y) || float.IsNaN(sb.Y)) continue;
                float fade = (float)Math.Clamp(1 - d / far, 0, 1);
                fade *= fade;
                byte glowA = (byte)(70 * fade), coreA = (byte)(235 * fade);
                if (coreA < 6) continue;
                if (radio)
                {
                    dl.AddLine(origin + sa, origin + sb, new ImColor8(255, 170, 40, (byte)(glowA / 2)), 3f);
                    dl.AddLine(origin + sa, origin + sb, new ImColor8(255, 215, 120, coreA), 1f);
                }
                else
                {
                    if (d < 1_500_000) dl.AddLine(origin + sa, origin + sb, new ImColor8(90, 200, 255, glowA), 5f);   // the glow only near
                    dl.AddLine(origin + sa, origin + sb, new ImColor8(210, 245, 255, coreA), 1.4f);
                }
                drawn++;
            }
        }
        catch (Exception ex) { Log.Debug($"virtual comms: lasers: {ex.Message}"); }
    }

    // ------------------------------------------------------------------ lasers as 3D tubes (12-13: the 2D lines were drawn over the
    // vehicles; tubes in the scene go behind whatever is nearer, as the chute lines do - KSA's SplineRenderer)

    private static readonly List<SplineRenderer.TRSComponents> TubeSamples = new(), RadioSamples = new();
    private static readonly List<int> TubeCounts = new(), RadioCounts = new();
    private static readonly List<float> TubeRadii = new(), RadioRadii = new();
    private static TextureReference? _tubeTex;
    private const int MaxTubePieces = 16;
    private const int MaxTubeBeams = 400;    // the far ones are under a pixel
    private const int TubesPerBatch = 64;    // KSA SplineRenderer: "A batch may carry at most 64 tubes"

    /// <summary>From the satellites' render pass, for the main viewport: every beam near the camera as a thin tube, cut in
    /// pieces whose radius follows their distance (a steady ~2 px wide line, near or far).</summary>
    public static void DrawLaserTubes(IViewport viewport, int frameIndex)
    {
        if (Lasers.Count == 0 || !Config.Current.Starship.StarlinkLasers || !Config.Current.Starship.StarlinkLaser3D) return;
        using var __sw = new SlowWatch("lasers.tubes");
        try
        {
            if (!ReferenceEquals(viewport, Program.MainViewport)) return;
            Camera cam = viewport.GetCamera();
            double3 camEcl = cam.PositionEcl;
            double far = Math.Max(Config.Current.Starship.StarlinkLaserRangeKm, 50) * 1000;
            double near2 = far * far * 1.2;
            var now = Universe.GetElapsedTime();
            int drawn = 0, processed = 0, beyond = 0, max = Math.Min(Math.Max(Config.Current.Starship.StarlinkLaserMax, 1), MaxTubeBeams);
            TubeSamples.Clear(); TubeCounts.Clear(); TubeRadii.Clear(); RadioSamples.Clear(); RadioCounts.Clear(); RadioRadii.Clear();
            double pxAngle = 1.6 / Math.Max(viewport.Size.Y, 1);   // ~1.6 px of the view's height, a 1 rad view (a fair mean)
            foreach (var (ea, eb, radio) in Lasers)
            {
                if (drawn >= max || ++processed > 2 * max) break;
                if (!EndPos(ea, now, camEcl, near2, out var pa, out var body, out double r)) continue;
                if (!EndPos(eb, now, camEcl, near2, out var pb, out _, out _)) continue;
                if (!radio)
                {
                    if (ea.Real != null && LaserTerminals.BeamStart(ea.Real, eb.Key, out var ta)) pa = ta;
                    if (eb.Real != null && LaserTerminals.BeamStart(eb.Real, ea.Key, out var tb)) pb = tb;
                }
                double3 ga = pa - camEcl, gb = pb - camEcl;
                double d = Math.Min(ga.Length(), gb.Length());
                if (d > far) { if (++beyond > 200) break; continue; }
                double3 c = body - camEcl;
                if (HiddenBy(ga, c, r * 0.995) && HiddenBy(gb, c, r * 0.995)) continue;
                var samples = radio ? RadioSamples : TubeSamples;
                var counts = radio ? RadioCounts : TubeCounts;
                var radii = radio ? RadioRadii : TubeRadii;
                double3 ea0 = cam.EclToEgo(pa), eb0 = cam.EclToEgo(pb);
                // from the end nearer the camera, pieces that grow with the distance (each at most half its distance from
                // the camera), the radius from each piece's near end: a beam leaving a satellite 10 m away is a thin line there,
                // not the 12 m rod the middle of a 40 km piece gave it (12-13: "el laser que sale es gigante")
                if (ea0.LengthSquared() > eb0.LengthSquared()) (ea0, eb0) = (eb0, ea0);
                double3 dir = eb0 - ea0;
                double len = dir.Length();
                if (len < 1e-3) continue;
                dir /= len;
                double sAt = 0;
                for (int k = 0; k < MaxTubePieces && sAt < len; k++)
                {
                    double3 p0 = ea0 + dir * sAt;
                    double dNear = Math.Max(p0.Length(), 1.0);
                    double step = k == MaxTubePieces - 1 ? len - sAt : Math.Min(Math.Max(dNear * 0.5, 2.0), len - sAt);
                    double3 p1 = ea0 + dir * (sAt + step);
                    Span<float3> wp = stackalloc float3[2] { float3.Pack(in p0), float3.Pack(in p1) };
                    Span<SplineRenderer.TRSComponents> two = stackalloc SplineRenderer.TRSComponents[2];
                    SplineCurve.BuildSamples(wp, two);
                    samples.Add(two[0]); samples.Add(two[1]);
                    counts.Add(2);
                    radii.Add((float)Math.Clamp(dNear * pxAngle * 0.5 * (radio ? 0.7 : 1.0), 0.01, 400));
                    sAt += step;
                }
                drawn++;
            }
            _tubeTex ??= ModLibrary.Get<TextureReference>("DefaultPbrMap");
            var pdd = new SplineRenderer.PerDrawData { AlbedoTextureIndex = _tubeTex.BindlessHandle, NormalTextureIndex = _tubeTex.BindlessHandle, PbrTextureIndex = _tubeTex.BindlessHandle };
            var uv = new float2(1, 1);
            var cyan = new float4(0.45f, 2.2f, 4.0f, 1f);   // over-bright cyan: reads as light, not a painted rod
            var amber = new float4(3.0f, 1.8f, 0.4f, 1f);
            Submit(TubeSamples, TubeCounts, TubeRadii, cyan, uv, pdd, viewport, frameIndex);
            Submit(RadioSamples, RadioCounts, RadioRadii, amber, uv, pdd, viewport, frameIndex);
        }
        catch (Exception ex) { Log.Debug($"virtual comms: laser tubes: {ex.Message}"); }
    }

    /// <summary>The tubes in batches of 64 (KSA's limit per call); every tube here is 2 samples.</summary>
    private static void Submit(List<SplineRenderer.TRSComponents> samples, List<int> counts, List<float> radii, float4 color, float2 uv,
        SplineRenderer.PerDrawData pdd, IViewport viewport, int frameIndex)
    {
        var s = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(samples);
        var c = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(counts);
        var r = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(radii);
        int sampleAt = 0;
        for (int t0 = 0; t0 < c.Length; t0 += TubesPerBatch)
        {
            int nt = Math.Min(TubesPerBatch, c.Length - t0);
            int ns = 0;
            for (int k = 0; k < nt; k++) ns += c[t0 + k];
            SplineRenderer.AddTubes(s.Slice(sampleAt, ns), c.Slice(t0, nt), r.Slice(t0, nt), in color, in uv, 4, in pdd, viewport, frameIndex);
            sampleAt += ns;
        }
    }

    /// <summary>The camera->p segment (camera at the origin) passes through the sphere of centre c.</summary>
    private static bool HiddenBy(double3 p, double3 c, double radius)
    {
        double dd = double3.Dot(p, p);
        if (dd < 1e-9) return false;
        double b = double3.Dot(c, p) / dd;
        double cc = double3.Dot(c, c) - radius * radius;
        if (cc <= 0) return false;
        double disc = b * b - cc / dd;
        if (disc < 0) return false;
        double t = b - Math.Sqrt(disc);
        return t > 0 && t < 1 - 1e-4;
    }

    private static void Link(Span<CommsRoute> routes, Span<int> queue, ref int tail, int from, int to)
    {
        routes[to] = new CommsRoute(SignalStatus.Connected, from, routes[from].Hops + 1, routes[from].Station, -1);
        queue[tail++] = to;
    }

    private static (long, long, long) Cell(double3 p, double size)
        => ((long)Math.Floor(p.X / size), (long)Math.Floor(p.Y / size), (long)Math.Floor(p.Z / size));
}
