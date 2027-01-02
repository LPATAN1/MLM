using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Game.Econ;
using KittenJeb.Game.GroundCrew;
using KittenJeb.Game.Payload;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.Starfactory;

/// <summary>
/// The payload lift in the game (PlantLift has its stages, PlantSite.Lifter draws it): the player's real payload is what is seen on it, the ship's real doors open and shut, and at the
/// adapter the ship is made again with it, or without. The ship is gone for a second or two meanwhile: a copy of it is drawn in its place.
/// </summary>
internal static class LiftOps
{
    private static double Wall => Environment.TickCount64 / 1000.0;
    private static double _handAt;

    // ------------------------------------------------------------------ the payload on the lift
    private sealed class Freight { public PartTree? Tree; public LiftHold Hold = new(); }
    private static readonly Dictionary<int, Freight> _freight = new();

    private static Freight Of(PJob j)
    {
        if (_freight.TryGetValue(j.Id, out Freight? f)) return f;
        f = _freight[j.Id] = new Freight();
        try
        {
            // out of the ship: as it is in there now; into it, or already out when the game was loaded: as it is in the list
            if (j.Take && GroundOps.Find(j.Real) is { } v && PayloadBay.Copy(v) is { } own) { f.Tree = own.Tree; f.Tree.SetRootPose(own.P, own.Q); }
            else if (PayloadBook.Find(j.Load) is { } e && PayloadBook.Load(e) is { } tree) { f.Tree = tree; tree.SetRootPose(new double3(e.P[0], e.P[1], e.P[2]), new doubleQuat(e.Q[0], e.Q[1], e.Q[2], e.Q[3])); }
            if (f.Tree == null) { Log.Warn($"lift: the parts of '{j.Load}' are not to be had, it is not drawn"); return f; }
            f.Tree.ReinitializeDerivedValues();
            // parts by themselves stand as they were modelled, solar panels wide open: as they are in the ship, folded
            foreach (KeyframeAnimationModule a in f.Tree.Modules.Get<KeyframeAnimationModule>()) a.ApplyAnimationTransforms(j.Take && GroundOps.Find(j.Real) != null ? a.TimeGoal : PayloadBay.TimeOf(a));
            f.Tree.ResetCachedPosMatrixValues();
            f.Hold = LiftHold.Of(PayloadBay.Triangles(f.Tree));
            Log.Info(FormattableString.Invariant($"lift: '{j.Load}' {f.Hold.Low:0.00}..{f.Hold.Top:0.00} m, {f.Hold.Pads.Length} pads, {(f.Hold.Boom ? f.Hold.Slings.Length : 0)} slings, carried {f.Hold.Raise * 100:0} cm up{(f.Hold.Ramp ? "" : ", no room for the ramp")}"));
        }
        catch (Exception ex) { Log.Error($"lift: '{j.Load}'", ex); }
        return f;
    }
    public static LiftHold HoldOf(PJob j) => Of(j).Hold;

    // ------------------------------------------------------------------ the doors
    private static PJob? JobOf(string vehicle) => vehicle.Length > 0 ? PlantOps.Works?.Jobs.Find(j => j.Lift && j.Slot >= 0 && j.Real == vehicle) : null;
    /// <summary>The lift works at that ship: its doors are the lift's.</summary>
    public static bool At(string vehicle) => JobOf(vehicle) != null;
    public static double DoorNow(PJob j) => GroundOps.Find(j.Real) is { } v ? PayloadBay.DoorAt(v) : PlantWorks.DoorsOpen(j) ? 1 : 0;

    /// <summary>Once a frame: the doors as each lift wants them, and the lifts for the payloads that wait for one.</summary>
    public static void Tick(PlantWorks w)
    {
        foreach (PJob j in w.Jobs)
            if (j.Lift && j.Slot >= 0 && GroundOps.Find(j.Real) is { } v) PayloadBay.SetDoors(v, PlantWorks.DoorsOpen(j));
        if (_freight.Count > 0)
            foreach (int id in _freight.Keys.Where(k => !w.Jobs.Exists(j => j.Id == k && j.Slot >= 0)).ToArray()) { _freight[id].Tree?.Dispose(); _freight.Remove(id); }
        if (w.Wants.Count == 0) return;
        foreach (var (ship, name) in w.Wants.ToArray())
        {
            int place = Array.IndexOf(w.Berths, ship);
            double usd = PayloadBook.Find(name)?.Usd ?? 0;
            if (place < 0 || PayloadBook.Find(name) == null) { w.Wants.Remove(ship); Money.Gain(usd, $"{name}: not loaded", false); Money.Say($"{GroundOps.NameOf(ship)}: {name} is not loaded{(place < 0 ? "" : ", it is no longer in the list")}.", false); continue; }
            if (w.Moves.Exists(m => m.Place == place) || w.Jobs.Exists(j => j.Slot == place) || TestOps.For(ship) != null) continue;
            if (w.Lift(place, GroundOps.NameOf(ship), PlantOps.KindOf(ship), name, false, usd) != null) w.Wants.Remove(ship);
        }
    }

    // ------------------------------------------------------------------ on the adapter
    /// <summary>The same ship with the payload in it, or without. True: she stands there.</summary>
    public static bool Exchange(PJob j)
    {
        PlantWorks w = PlantOps.Works!;
        if (PlantOps.Swapping != j.Real)
        {
            if (PlantOps.Swapping.Length > 0 || Wall < _handAt || MissionMenu.Busy) return false;
            string mine = GroundOps.Find(j.Real) != null ? j.Real : Fleet.Named(j.Name)?.Vehicle ?? "";
            if (mine.Length == 0 || GroundOps.Find(mine) is not { } v) return false;                // lost: the ground crew takes her out of the place, and this with her
            if (PayloadBay.Payload(v) != null != j.Take) return Done(w, j, mine);
            if (!j.Take && PayloadBook.Find(j.Load) == null)
            {
                Money.Gain(j.Paid, $"{j.Load}: not loaded", false);
                Money.Say($"{j.Name}: {j.Load} is no longer in the list, her bay stays empty.", false);
                j.Load = "";
                return true;
            }
            _handAt = Wall + 5;
            Of(j);
            Ghost.Keep(v, j.Name);
            string no = MissionMenu.Refit(j.Real, 0, PlantOps.PoseIn(j.Slot), j.Take ? "" : j.Load, true);
            if (no.Length > 0) { Ghost.Drop(); j.Why = no; Log.Warn($"lift: {j.Name}: {no}"); return false; }
            PlantOps.Swapping = j.Real;
            return false;
        }
        if (MissionMenu.Busy) return false;
        PlantOps.Swapping = "";
        string id = Fleet.Named(j.Name)?.Vehicle ?? "";
        if (id.Length == 0) { Ghost.Drop(); if (!j.Take) Money.Gain(j.Paid, $"{j.Load}: not loaded", false); j.Paid = 0; return false; }    // she went to the hangar: told by the menu
        return Done(w, j, id);
    }

    private static bool Done(PlantWorks w, PJob j, string id)
    {
        w.Berths[j.Slot] = id;
        j.Real = id;
        if (j.Take) Money.Gain(j.Paid, $"{j.Load}: taken out of {j.Name}", false);
        j.Paid = 0;
        return true;
    }

    /// <summary>The lift has left.</summary>
    public static string Left(PJob j)
    {
        if (j.Next.Length > 0) PlantOps.Works!.Wants[j.Real] = j.Next;
        if (j.Load.Length > 0) Money.Say(j.Take ? $"{j.Load} is out of {j.Name}{(j.Next.Length > 0 ? $", {j.Next} comes next" : "")}." : $"{j.Name} has {j.Load} in its bay.");
        return j.Real;
    }

    // ------------------------------------------------------------------ orders of the player
    /// <summary>Out of the ship of a place; next: what goes in after it, already paid.</summary>
    public static string TakeOut(int place, string next = "")
    {
        if (PlantOps.Works is not { } w) return "the Starfactory is not there";
        string no = PlantOps.WhyNotFetch(place);
        if (no.Length > 0) return no;
        string id = w.Berths[place];
        if (GroundOps.Find(id) is not { } v || PayloadBay.Payload(v) == null) return "its bay is empty";
        return w.Lift(place, GroundOps.NameOf(id), PlantOps.KindOf(id), PayloadBook.NameOf(v), true, PayloadBook.Aboard(id), next) != null ? "" : "something is done with it";
    }
    public static string PutIn(int place, string name)
    {
        if (PlantOps.Works is not { } w) return "the Starfactory is not there";
        string no = PlantOps.WhyNotFetch(place);
        if (no.Length > 0) return no;
        string id = w.Berths[place];
        return w.Lift(place, GroundOps.NameOf(id), PlantOps.KindOf(id), name, false, PayloadBook.Find(name)?.Usd ?? 0) != null ? "" : "something is done with it";
    }

    // ------------------------------------------------------------------ drawn
    /// <summary>The payload with the ship's own axes at s: Z up, X out of its doors.</summary>
    public static void Draw(PJob j, in double4x4 nose2Ego, IViewport viewport, int frame)
    {
        Freight f = Of(j);
        try { f.Tree?.UpdateRenderData(in nose2Ego, false, viewport, frame); }
        catch (Exception ex) { f.Tree = null; Log.Error($"lift: '{j.Load}' cannot be drawn", ex); }       // the lift goes on, and all the factory with it
    }

    private static int _compared = -1;
    /// <summary>Told once for each lift that has come to its ship: how far the real nose is from where the lift takes it to be.</summary>
    public static void Compare(PJob j, IViewport viewport, in At nose, double3 o, double3 f, double3 l, double3 u)
    {
        if (_compared == j.Id || GroundOps.Find(j.Real) is not { } v || PayloadBay.NoseOf(v.Parts) is not { } part) return;
        _compared = j.Id;
        double4x4 m = part.MatrixAsmb2VehicleAsmb * v.GetMatrixAsmb2Ego(viewport.GetCamera());
        double3 In(double3 d) => new(double3.Dot(d, f), double3.Dot(d, l), double3.Dot(d, u));
        double3 at = In(new double3(m.M41, m.M42, m.M43) - o) - nose.O, up = In(new double3(m.M11, m.M12, m.M13)), back = In(new double3(m.M31, m.M32, m.M33));
        double turned = Math.Acos(Math.Clamp(-double3.Dot(back, nose.X), -1, 1)) * 180 / Math.PI, leans = Math.Acos(Math.Clamp(up.Z, -1, 1)) * 180 / Math.PI;
        string s = FormattableString.Invariant($"lift: the nose of '{j.Real}' is {at.X * 100:0.0} {at.Y * 100:0.0} {at.Z * 100:0.0} cm (f l up) from where the lift takes it to be, turned {turned:0.00} deg, leaning {leans:0.00}");
        if (at.Length() > 0.05 || turned > 0.5 || leans > 0.3) Log.Warn(s); else Log.Info(s);
    }

    /// <summary>The ship while she is made again: a copy of all her parts as they were, where she was.</summary>
    internal static class Ghost
    {
        private static PartTree? _tree;
        private static Vehicle? _of;
        private static string _name = "";
        private static double _since;
        private static double _next;
        private static double3[]? _at;                                    // her axes and her origin in the site's frame

        public static void Keep(Vehicle v, string name)
        {
            Drop();
            try
            {
                _tree = PartCloner.CloneSubtreeAsTree(v.Parts.Root, 1u, false);
                Same(v.Parts.Root, _tree.Root);
                _tree.ResetCachedPosMatrixValues();
                _tree.ReinitializeDerivedValues();
                var had = v.Parts.Modules.Get<KeyframeAnimationModule>(); var mine = _tree.Modules.Get<KeyframeAnimationModule>();
                for (int i = 0; i < had.Length && i < mine.Length; i++) { float t = PayloadBay.TimeOf(had[i]); mine[i].ApplySaveData(new KeyframeAnimationModule.SaveData { TimeGoal = t, TimeCurrent = t }, _tree.States); mine[i].ApplyAnimationTransforms(t); }
                _of = v; _name = name; _since = Wall; _next = 0; _at = null;
            }
            catch (Exception ex) { Log.Error("lift: no copy of the ship", ex); Drop(); }
        }
        /// <summary>Every part where hers is: engines that are not mounted are out of sight on her too (EngineBook.Veil).</summary>
        private static void Same(Part a, Part b)
        {
            if ((a.PositionParentAsmb - b.PositionParentAsmb).Length() > 0.01 && a.TreeParent != null) b.PositionParentAsmb = a.PositionParentAsmb;
            var sa = a.SubParts; var sb = b.SubParts;
            for (int i = 0; i < sa.Length && i < sb.Length; i++) if ((sa[i].PositionParentAsmb - sb[i].PositionParentAsmb).Length() > 0.01) sb[i].PositionParentAsmb = sa[i].PositionParentAsmb;
            var ca = a.TreeChildren; var cb = b.TreeChildren;
            for (int i = 0; i < ca.Count && i < cb.Count; i++) Same(ca[i], cb[i]);
        }
        public static void Drop() { _tree?.Dispose(); _tree = null; _of = null; _at = null; }

        /// <summary>True: she stands for the real one now, with what was in her bay.</summary>
        public static bool Shown(string name) => _tree != null && _name == name && _of != null && GroundOps.Find(_of.Id) != _of && Next() == null;
        private static Vehicle? Next() => Fleet.Named(_name)?.Vehicle is { Length: > 0 } id && GroundOps.Find(id) is { } n && n != _of ? n : null;

        public static void Draw(IViewport viewport, int frame, double3 o, double3 f, double3 l, double3 u)
        {
            if (_tree == null || _of == null) return;
            if (Wall - _since > 60) { Drop(); return; }
            if (GroundOps.Find(_of.Id) == _of)
            {
                double4x4 m = _of.GetMatrixAsmb2Ego(viewport.GetCamera());
                double3 In(double x, double y, double z) { var d = new double3(x, y, z); return new double3(double3.Dot(d, f), double3.Dot(d, l), double3.Dot(d, u)); }
                _at = new[] { In(m.M11, m.M12, m.M13), In(m.M21, m.M22, m.M23), In(m.M31, m.M32, m.M33), In(m.M41 - o.X, m.M42 - o.Y, m.M43 - o.Z) };
                return;
            }
            // a moment longer than needed: the new one is not drawn in her very first frame
            if (Next() != null) { if (_next == 0) _next = Wall; else if (Wall - _next > 0.12) { Drop(); return; } }
            if (_at == null) return;
            double3 Out(double3 d) => f * d.X + l * d.Y + u * d.Z;
            double3 x_ = Out(_at[0]), y_ = Out(_at[1]), z_ = Out(_at[2]), p = o + Out(_at[3]);
            var to = new double4x4(x_.X, x_.Y, x_.Z, 0, y_.X, y_.Y, y_.Z, 0, z_.X, z_.Y, z_.Z, 0, p.X, p.Y, p.Z, 1);
            try { _tree.UpdateRenderData(in to, false, viewport, frame); }
            catch (Exception ex) { Log.Error("lift: the ship's copy cannot be drawn", ex); _tree = null; }
        }
    }
}
