using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.Payload;

/// <summary>
/// The Starship V3 Cargo's payload (user 12-31: "una starship cargo, para que la gente pueda poner su carga dentro"): whatever is joined to the adapter's node in the bay.
/// While it is aboard it sleeps: its engines, decouplers, parachutes and thrusters do not answer, its sequences wait after the ship's (+100), and nothing of ours that
/// counts, lights, fills or vents the ship's engines and tanks sees them (Own). Let go, it is a vehicle like any other and its sequences are 1, 2, 3 again.
/// </summary>
internal static class PayloadBay
{
    public const int Shift = 100;
    /// <summary>A sequence number that sleeps. KSA counts all of them down by one each time the ship has spent one (101 was 100 in orbit, 12-31: nothing woke), so with room below.</summary>
    internal static bool Sleeps(int number) => number > Shift / 2;
    /// <summary>What to take off the sleeping numbers so that the first is 1.</summary>
    internal static int Back(IEnumerable<int> numbers) { int low = numbers.Where(Sleeps).DefaultIfEmpty(1).Min(); return low - 1; }

    // ------------------------------------------------------------------ who is who
    public static Part? Nose(PartTree? tree)
    {
        if (tree == null) return null;
        if (tree.Root is { } r && r.Template?.Id == V3CargoGeo.Part) return r;
        foreach (Part p in tree.Parts) if (!p.IsSubPart && p.Template?.Id == V3CargoGeo.Part) return p;
        return null;
    }

    private sealed class Memo { public int Count = -1; public Part? Nose, Root; public readonly System.Collections.Concurrent.ConcurrentDictionary<Type, (int count, int all, Part root, Array own)> Own = new(); }
    private static readonly ConditionalWeakTable<PartTree, Memo> Known = new();

    private static Memo Look(PartTree tree)
    {
        Memo m = Known.GetOrCreateValue(tree);
        int n = tree.Parts.Length;
        if (m.Count != n || m.Nose != null && m.Nose.Tree != tree)
        {
            Part? nose = Nose(tree);
            m.Root = nose == null ? null : RootOf(nose);
            m.Nose = nose;
            m.Count = n;
        }
        else if (m.Nose != null && (m.Root == null || m.Root.TreeParent != m.Nose)) m.Root = RootOf(m.Nose);
        return m;
    }

    public static Part? NoseOf(PartTree? tree) => tree == null ? null : Look(tree).Nose;
    public static bool Is(Vehicle? v) => v?.Parts != null && Look(v.Parts).Nose != null;

    /// <summary>The adapter's node.</summary>
    public static Part.Connector? Node(Part nose)
    {
        foreach (Part.Connector c in nose.Connectors) if (c.Id != null && c.Id.EndsWith(V3CargoGeo.Node, StringComparison.Ordinal)) return c;
        return null;
    }

    /// <summary>The part of the payload that stands on the adapter, null: the bay is empty.</summary>
    private static Part? RootOf(Part nose)
    {
        if (Node(nose)?.Connection is not { } c) return null;
        Part other = c.OtherPart(nose).FullPart;
        return other != nose && other.TreeParent == nose ? other : null;
    }

    public static Part? Payload(PartTree? tree) => tree == null ? null : Look(tree).Root;
    public static Part? Payload(Vehicle? v) => Payload(v?.Parts);

    /// <summary>The part belongs to a payload that is still aboard.</summary>
    public static bool Aboard(Part? p)
    {
        Part? f = p?.FullPart;
        if (f?.Tree is not { } tree || Payload(tree) is not { } root) return false;
        for (int k = 0; f != null && k < 4096; f = f.TreeParent, k++) if (f == root) return true;
        return false;
    }

    public static List<Part> PartsOf(Part root)
    {
        var l = new List<Part> { root };
        for (int i = 0; i < l.Count && l.Count < 20000; i++) l.AddRange(l[i].TreeChildren);
        return l;
    }

    /// <summary>All the payload's modules of a kind: KSA's "SubtreeModules" is one part and its subparts, not the branch.</summary>
    public static List<T> All<T>(Part root) where T : Module<T>, IDisposable
    {
        var l = new List<T>();
        foreach (Part p in PartsOf(root)) l.AddRange(p.SubtreeModules.Get<T>());
        return l;
    }
    public static List<ISequenced> Sequenced(Part root)
    {
        var l = new List<ISequenced>();
        foreach (Part p in PartsOf(root)) foreach (ISequenced s in p.GetSubtreeSequencedModules()) l.Add(s);
        return l;
    }

    /// <summary>The vehicle's own modules, without those of the payload it carries.</summary>
    public static Span<T> Own<T>(this PartTree tree) where T : Module<T>, IDisposable
    {
        Span<T> all = tree.Modules.Get<T>();
        if (all.Length == 0 || Payload(tree) is not { } root) return all;
        // asked for each physics step by the pilots: worked out again only when the ship changes
        Memo memo = Look(tree);
        if (memo.Own.TryGetValue(typeof(T), out var had) && had.count == memo.Count && had.all == all.Length && had.root == root) return (T[])had.own;
        var hers = new HashSet<Part>(PartsOf(root));
        T[] own = all.ToArray().Where(m => !hers.Contains(m.Parent.FullPart)).ToArray();
        memo.Own[typeof(T)] = (memo.Count, all.Length, root, own);
        return own;
    }

    // ------------------------------------------------------------------ what it weighs, measures and costs
    internal readonly record struct Mass(double Dry, double Prop) { public double Kg => Dry + Prop; }

    public static Mass MassOf(Part root)
    {
        double dry = 0, prop = 0;
        foreach (InertMass im in All<InertMass>(root)) dry += im.MassPropertiesAsmb.Props.Mass;
        if (root.Tree is { } tree)
        {
            var hers = new HashSet<Part>(PartsOf(root));
            var ms = tree.Moles.States;
            foreach (ISubstanceStore s in tree.SubstanceStores) if (hers.Contains(s.FullPart)) prop += s.ComputeMassPropertiesVehicleAsmb(ms).Props.Mass;
        }
        return new Mass(dry, prop);
    }

    /// <summary>What a payload costs to build: by its dry mass, its engines, what thinks and feeds it, its cabins, its propellant, and putting it in the bay.</summary>
    internal readonly record struct Bill(double Structure, double Engines, double Systems, double Cabins, double Propellant, double Integration)
    {
        public double Usd => Structure + Engines + Systems + Cabins + Propellant + Integration;
        public IEnumerable<(string what, double usd)> Lines()
        {
            yield return ("Structure and tanks", Structure);
            if (Engines > 0) yield return ("Engines and thrusters", Engines);
            if (Systems > 0) yield return ("Computers, antennas, power", Systems);
            if (Cabins > 0) yield return ("Cabins", Cabins);
            if (Propellant > 0) yield return ("Propellant", Propellant);
            yield return ("Putting it in the bay", Integration);
        }
    }

    internal static Bill Price(double dry, double prop, int engines, int thrusters, int computers, int antennas, int batteries, int panels, int cabins)
    {
        static double R(double usd) => Math.Round(usd / 1000) * 1000;
        return new Bill(R(dry * 1500), engines * 1.2e6 + thrusters * 40e3, computers * 1.5e6 + antennas * 0.4e6 + batteries * 0.1e6 + panels * 0.25e6, cabins * 9e6, R(prop * 3), 500e3);
    }

    public static Bill Cost(Part root)
    {
        Mass m = MassOf(root);
        return Price(m.Dry, m.Prop, All<EngineController>(root).Count, All<ThrusterController>(root).Count, All<Avionics>(root).Count, All<Antenna>(root).Count, All<Battery>(root).Count, All<SolarPanel>(root).Count, All<Habitat>(root).Count);
    }

    /// <summary>A mesh's points, one in each 4 cm (at its scale of 1): the farthest from its middle.</summary>
    private static readonly ConditionalWeakTable<MeshReference, double3[]> Hulls = new();
    private static double3[] Hull(MeshReference mesh) => Hulls.GetValue(mesh, static m =>
    {
        var best = new Dictionary<(int, int, int), (double far, double3 p)>();
        double3 lo = new(double.MaxValue), hi = new(double.MinValue);
        if (m.PositionsCompare == null) return Array.Empty<double3>();
        foreach (double3[] prim in m.PositionsCompare) foreach (double3 q in prim) { lo = new(Math.Min(lo.X, q.X), Math.Min(lo.Y, q.Y), Math.Min(lo.Z, q.Z)); hi = new(Math.Max(hi.X, q.X), Math.Max(hi.Y, q.Y), Math.Max(hi.Z, q.Z)); }
        double3 mid = (lo + hi) * 0.5;
        double size = (hi - lo).Length(), cell = Math.Max(size / 60, 1e-4);
        foreach (double3[] prim in m.PositionsCompare)
            foreach (double3 q in prim)
            {
                var k = ((int)Math.Floor((q.X - lo.X) / cell), (int)Math.Floor((q.Y - lo.Y) / cell), (int)Math.Floor((q.Z - lo.Z) / cell));
                double d = (q - mid).LengthSquared();
                if (!best.TryGetValue(k, out var had) || d > had.far) best[k] = (d, q);
            }
        return best.Values.Select(b => b.p).ToArray();
    });

    private static IEnumerable<MeshReference> Meshes(Part sp)
    {
        var l = new List<MeshReference>();
        foreach (PartModelModule m in sp.Modules.Get<PartModelModule>()) if (m.PartModel?.Template?.Mesh?.Get() is { } a) l.Add(a);
        foreach (PartModelDynamicModule m in sp.Modules.Get<PartModelDynamicModule>()) if (m.PartModelDynamic?.Template?.Mesh?.Get() is { } b) l.Add(b);
        return l;
    }

    /// <summary>All the triangles of a payload that stands in the nose's frame, x, y and out of the doors in turn (Starfactory.LiftHold).</summary>
    public static float[] Triangles(PartTree load)
    {
        var l = new List<float>();
        void One(Part q)
        {
            double4x4 m = q.MatrixAsmb2VehicleAsmb;
            foreach (MeshReference mesh in Meshes(q))
                if (mesh.PositionsCompare != null)
                    foreach (double3[] prim in mesh.PositionsCompare)
                        for (int i = 0; i < prim.Length / 3 * 3; i++) { double3 c = prim[i].Transform(m); l.Add((float)c.X); l.Add((float)c.Y); l.Add((float)-c.Z); }
        }
        foreach (Part p in PartsOf(load.Root)) { One(p); foreach (Part sp in p.SubParts) One(sp); }
        return l.ToArray();
    }

    /// <summary>The payload's parts against the bay: which of them do not fit, and all of it together.</summary>
    public static PayloadRoom Measure(Part nose, Part root, Dictionary<Part, PayloadRoom.Fault>? bad = null)
    {
        var room = new PayloadRoom();
        double4x4.Invert(nose.MatrixAsmb2VehicleAsmb, out double4x4 toNose);
        foreach (Part p in PartsOf(root))
        {
            var f = PayloadRoom.Fault.None;
            void One(Part q)
            {
                double4x4 m = q.MatrixAsmb2VehicleAsmb * toNose;
                foreach (MeshReference mesh in Meshes(q)) foreach (double3 v in Hull(mesh)) { double3 c = v.Transform(m); f |= room.Add(c.X, c.Y, c.Z); }
            }
            room.Begin();
            One(p);
            foreach (Part sp in p.SubParts) One(sp);
            room.End();
            if (f != PayloadRoom.Fault.None && bad != null) bad[p] = f;
        }
        return room;
    }

    // ------------------------------------------------------------------ asleep, awake
    /// <summary>A sequence nothing is left in goes from the list.</summary>
    private static void Tidy(SequenceList l)
    {
        foreach (Sequence s in l.Sequences) if (s.Parts.IsEmpty) s.Activated = true;
        l.RemoveSpentSequences();
    }

    /// <summary>The payload's own sequences wait after the ship's, its thrusters are off. Any number of times.</summary>
    public static void Sleep(PartTree tree, Vehicle? v)
    {
        if (Payload(tree) is not { } root) return;
        int n = 0;
        foreach (ISequenced s in Sequenced(root)) if (s.Sequence > 0 && !Sleeps(s.Sequence)) { s.Sequence += Shift; n++; }
        if (v != null) foreach (ThrusterController t in All<ThrusterController>(root)) if (t.IsActive) { t.SetIsActive(v, false); n++; }
        if (v != null) foreach (EngineController e in All<EngineController>(root)) if (e.IsActive) { e.SetIsActive(v, false); n++; }
        if (n > 0) { tree.SequenceList.ResetCaches(); Tidy(tree.SequenceList); if (v != null) { Log.Info($"PAYLOAD '{v.Id}': {root.Template.Id} and {PartsOf(root).Count - 1} more part(s) sleep in the bay"); } }
    }

    /// <summary>By itself: its first sequence is the next one again, its thrusters answer.</summary>
    public static bool Wake(Vehicle v)
    {
        PartTree tree = v.Parts;
        if (tree == null || Look(tree).Nose != null) return false;
        int n = 0;
        var hers = new List<ISequenced>();
        foreach (Part p in tree.Parts) if (!p.IsSubPart) foreach (ISequenced s in p.GetSubtreeSequencedModules()) if (Sleeps(s.Sequence)) hers.Add(s);
        int back = Back(hers.Select(s => s.Sequence));
        foreach (ISequenced s in hers) { s.Sequence -= back; n++; }
        if (n == 0 && !Sleeping.TryGetValue(v, out _)) return false;
        Sleeping.Remove(v);
        SequenceList l = tree.SequenceList;
        l.SetActiveSequence(0);
        l.ResetCaches();
        foreach (Sequence s in l.Sequences) s.Activated = false;
        Tidy(l);
        foreach (ThrusterController t in tree.Modules.Get<ThrusterController>()) if (!t.IsActive) t.SetIsActive(v, true);
        Log.Info($"PAYLOAD '{v.Id}': awake, {n} module(s) back in their sequences");
        return true;
    }
    /// <summary>Let go and not yet clear of the bay.</summary>
    internal static readonly ConditionalWeakTable<Vehicle, object> Sleeping = new();

    /// <summary>A sequence that is the payload's, in a vehicle that carries one.</summary>
    public static bool Hers(Vehicle v, Sequence s) => Sleeps(s.Number) && Payload(v) != null;

    // ------------------------------------------------------------------ hooks
    public static void InstallHooks(Harmony h)
    {
        foreach (Type t in new[] { typeof(EngineController), typeof(Decoupler), typeof(ParachuteDeploy), typeof(ParachuteCut), typeof(ThrusterController) })
        {
            var m = AccessTools.Method(t, "SetIsActive", new[] { typeof(Vehicle), typeof(bool) });
            if (m == null) { Log.Warn($"payload: {t.Name}.SetIsActive not found"); continue; }
            h.Patch(m, prefix: new HarmonyMethod(typeof(PayloadBay), nameof(ActivePrefix)));
        }
        h.Patch(AccessTools.Method(typeof(SequenceList), nameof(SequenceList.ActivateNextSequence)), prefix: new HarmonyMethod(typeof(PayloadBay), nameof(NextPrefix)));
    }

    private static bool ActivePrefix(object __instance, Vehicle? vehicle, bool activationState)
    {
        if (!activationState || vehicle == null) return true;
        try
        {
            if (vehicle.Parts is not { } tree || Look(tree).Root == null) return true;
            return !(__instance is IPartParent { Parent: { } p } && Aboard(p));
        }
        catch { return true; }
    }

    private static double _toldAt = double.NegativeInfinity;
    /// <summary>The ship's sequences are over: the space bar does not wake what is in the bay.</summary>
    private static bool NextPrefix(SequenceList __instance, Vehicle vehicle)
    {
        try
        {
            if (vehicle?.Parts == null || Payload(vehicle) == null) return true;
            foreach (Sequence s in __instance.Sequences)
            {
                if (s.Activated || s.Parts.IsEmpty) continue;
                if (!Hers(vehicle, s)) return true;
                if (KsaBridge.Now - _toldAt > 3) { _toldAt = KsaBridge.Now; UI.MainWindow.Notify("The payload sleeps in the bay: release it first (DEPLOY PAYLOAD)"); }
                return false;
            }
        }
        catch (Exception ex) { Log.Debug($"payload sequence: {ex.Message}"); }
        return true;
    }

    // ------------------------------------------------------------------ on and off the adapter
    /// <summary>The pose of a part seen from the nose, and back.</summary>
    internal static (double3 p, doubleQuat q) Rel(Part nose, Part part)
    {
        doubleQuat inv = doubleQuat.Inverse(nose.Asmb2VehicleAsmb);
        return ((part.PositionVehicleAsmb - nose.PositionVehicleAsmb).Transform(inv), part.Asmb2VehicleAsmb.Concatenate(inv));
    }

    /// <summary>A tree of its own put on the adapter: by the connector asked for, or the lowest free one that looks down; without any, its lowest point stands on it.</summary>
    public static string PutOn(PartTree ship, PartTree load, int connector = -1, (double3 p, doubleQuat q)? pose = null)
    {
        if (NoseOf(ship) is not { } nose || Node(nose) is not { } node) return "this ship has no payload adapter";
        if (node.Connection != null) return "the adapter is taken";
        Part root = load.Root;
        if (root == null) return "it has no parts";
        if (pose is { } at)
        {
            Part.Connector? by = connector >= 0 && connector < root.Connectors.Length ? root.Connectors[connector] : null;
            load.SetRootPose(nose.PositionVehicleAsmb + at.p.Transform(nose.Asmb2VehicleAsmb), at.q.Concatenate(nose.Asmb2VehicleAsmb).NormalizeOrIdentity());
            if (!nose.AddChild(root)) return "KSA did not join it to the ship";
            Join(node, by, root);
        }
        else if ((connector >= 0 && connector < root.Connectors.Length ? root.Connectors[connector] : Lowest(load)) is { } own)
        {
            if (!node.ConnectAndMerge(own, out _)) return "KSA did not join it to the adapter";
        }
        else
        {
            // nothing to join by: it stands on the adapter by its lowest point
            load.NormalizeRootRotation();
            double low = double.PositiveInfinity;
            foreach (Part p in PartsOf(root)) { void One(Part q) { foreach (MeshReference m in Meshes(q)) foreach (double3 v in Hull(m)) low = Math.Min(low, v.Transform(q.MatrixAsmb2VehicleAsmb).X); } One(p); foreach (Part sp in p.SubParts) One(sp); }
            if (!double.IsFinite(low)) low = root.PositionVehicleAsmb.X;
            double3 rel = new double3(V3CargoGeo.NodeX + root.PositionVehicleAsmb.X - low, 0, 0);
            load.SetRootPose(nose.PositionVehicleAsmb + rel.Transform(nose.Asmb2VehicleAsmb), nose.Asmb2VehicleAsmb);
            if (!nose.AddChild(root)) return "KSA did not join it to the ship";
            Join(node, null, root);
        }
        ship.ResetCachedPosMatrixValues();
        Known.Remove(ship);
        return Payload(ship) != null ? "" : "KSA did not join it to the adapter";
    }

    private static void Join(Part.Connector node, Part.Connector? by, Part root)
    {
        if (by is { Connection: null }) node.Connect(by);
        else Part.Connection.Connect(node, root);
    }

    /// <summary>The free connector a payload stands on: of those that look down in its own frame (x is up), the lowest.</summary>
    private static Part.Connector? Lowest(PartTree load)
    {
        Part.Connector? best = null;
        double low = double.PositiveInfinity;
        foreach (Part p in PartsOf(load.Root))
            foreach (Part.Connector c in p.Connectors)
            {
                if (c.Connection != null || (c.Flags & (Part.Connector.Flag.Internal | Part.Connector.Flag.ToSurface | Part.Connector.Flag.Edge)) != 0) continue;
                double3 n = double3.UnitX.Transform(c.Asmb2VehicleAsmb);
                if (n.X > -0.8 || c.PositionVehicleAsmb.X >= low - 0.001) continue;
                low = c.PositionVehicleAsmb.X; best = c;
            }
        return best;
    }

    /// <summary>The payload turned about the bay's axis where it stands, quarter turns.</summary>
    public static void Turn(PartTree ship, int quarters)
    {
        if (NoseOf(ship) is not { } nose || Payload(ship) is not { } root) return;
        double3 c = nose.PositionVehicleAsmb, ax = double3.Normalize(double3.UnitX.Transform(nose.Asmb2VehicleAsmb));
        doubleQuat r = doubleQuat.CreateFromAxisAngle(ax, quarters * Math.PI / 2);
        foreach (Part p in PartsOf(root))
        {
            p.PositionParentAsmb = c + (p.PositionParentAsmb - c).Transform(r);
            p.Asmb2ParentAsmb = p.Asmb2ParentAsmb.Concatenate(r).NormalizeOrIdentity();
            p.PositionParentAsmbSafe = p.PositionParentAsmb;
            p.Asmb2ParentAsmbSafe = p.Asmb2ParentAsmb;
        }
        ship.ResetCachedPosMatrixValues();
        ship.ReinitializeDerivedValues();
    }

    /// <summary>How the payload is joined: the connector of its first part, -1: by its surface.</summary>
    public static int Joint(Part nose, Part root)
    {
        if (Node(nose)?.Connection is not { } c) return -1;
        for (int i = 0; i < root.Connectors.Length; i++) if (root.Connectors[i].Connection == c) return i;
        return -1;
    }

    // ------------------------------------------------------------------ carried over when its ship is made again
    internal sealed record Carried(PartTree Tree, int Joint, double3 P, doubleQuat Q);
    /// <summary>A copy of what a vehicle has in its bay, as it is now: the same ship made again (joined to its booster) takes it along.</summary>
    public static Carried? Copy(Vehicle? v)
    {
        if (v?.Parts is not { } tree || NoseOf(tree) is not { } nose || Payload(tree) is not { } root) return null;
        var (p, q) = Rel(nose, root);
        int joint = Joint(nose, root);
        return new Carried(PartCloner.CloneSubtreeAsTree(root, 1u, false), joint, p, q);
    }

    // ------------------------------------------------------------------ the doors
    public static KeyframeAnimationModule? Doors(Part? nose)
    {
        if (nose != null) foreach (KeyframeAnimationModule a in nose.Modules.Get<KeyframeAnimationModule>()) return a;
        return null;
    }
    /// <summary>The bay's lamps: on while its doors are open or moving (they have no shadows: shut in they would shine through the tiles).</summary>
    internal static bool Lit(LightModule l)
    {
        if (Doors(l.Parent.FullPart) is not { } d) return false;
        return d.TimeGoal > 0 || Moving(d);
    }
    private static bool Moving(KeyframeAnimationModule d)
    {
        try { return d.Parent.FullPart.Tree is { } t && t.States.TryGetTypeList(out ModuleStateful<KeyframeAnimationModule, KeyframeAnimationModule.State, EmptyStruct, EmptyStruct>.StateList l) && l.GetModuleAndState(d).State.TimeCurrent > 0.3f; }
        catch { return false; }
    }

    /// <summary>Where an animation is, s.</summary>
    internal static float TimeOf(KeyframeAnimationModule d)
    {
        try { return d.Parent.FullPart.Tree is { } t && t.States.TryGetTypeList(out ModuleStateful<KeyframeAnimationModule, KeyframeAnimationModule.State, EmptyStruct, EmptyStruct>.StateList l) ? l.GetModuleAndState(d).State.TimeCurrent : d.TimeGoal; }
        catch { return d.TimeGoal; }
    }
    /// <summary>How far the doors are open now, 0..1.</summary>
    public static double DoorAt(Vehicle v) => Doors(NoseOf(v.Parts)) is { } d ? Math.Clamp(TimeOf(d) / Math.Max(0.1, d.Shared.Duration), 0, 1) : 0;
    /// <summary>A ship that is being made stands there with her doors already open.</summary>
    public static void Opened(PartTree tree)
    {
        if (Doors(NoseOf(tree)) is not { } d) return;
        tree.ReinitializeDerivedValues();
        d.ApplySaveData(new KeyframeAnimationModule.SaveData { TimeGoal = d.Shared.Duration, TimeCurrent = d.Shared.Duration }, tree.States);
    }

    public static bool DoorsOpen(Vehicle v) => Doors(NoseOf(v.Parts)) is { TimeGoal: > 0 };
    public static void SetDoors(Vehicle v, bool open)
    {
        if (Doors(NoseOf(v.Parts)) is not { } d) return;
        float goal = open ? d.Shared.Duration : 0;
        if (d.TimeGoal == goal) return;
        if (!open && MarsBase.MarsLift.Through(v)) return;          // whoever asks: not on the lift's beams
        d.TimeGoal = goal;
        Log.Info($"PAYLOAD '{v.Id}': the bay's doors {(open ? "open" : "shut")}");
    }
}
