using System;
using System.Collections.Generic;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.GroundCrew;

/// <summary>The real tower for the crane's sequence (ArmsLogic). The catch code is not touched: the arms' clips are driven as the pilot can, and the turn about
/// the tower is added to the two arms' pose (AnimationSiblings).</summary>
internal sealed class GroundArms : ICrane
{
    private readonly Vehicle _tower;
    private readonly Part _mz;
    private readonly int _pad;
    public GPose Mount { get; }
    public double CatchZ { get; }
    public double Aim { get; }
    private static bool _told;
    private readonly double _lean;

    private GroundArms(Vehicle tower, Part mz, int pad, GPose mount, Part olm)
    {
        _tower = tower; _mz = mz; _pad = pad; Mount = mount;
        // in the mount part's frame: x up, the ground at GroundX
        doubleQuat q = olm.Asmb2VehicleAsmb.Inverse();
        double3 axis = (mz.PositionVehicleAsmb - olm.PositionVehicleAsmb).Transform(q), at = (Tower.CatchAsmb(mz, Tower.ArmsForGap(mz, ArmsLogic.ShutGap)) - olm.PositionVehicleAsmb).Transform(q);
        CatchZ = at.X - StarbasePad.GroundX;
        _lean = GroundSite.Lean(tower, olm) * 180 / Math.PI;
        Aim = GroundYard.Wrap(Math.Atan2(at.Z - axis.Z, at.Y - axis.Y) - Math.Atan2(-axis.Z, -axis.Y));
        if (_told) return;
        _told = true;
        Log.Info(FormattableString.Invariant($"ground: arms of pad {pad}: axis {axis.Y:0.000}, {axis.Z:0.000} of the mount, catch point {CatchZ:0.00} m up, {Aim * 180 / Math.PI:0.00} deg past the mount"));
        if (Math.Abs(axis.Y - ArmsLogic.Pivot.E) + Math.Abs(axis.Z - ArmsLogic.Pivot.N) > 0.05) Log.Warn("ground: the arms do not turn about the axis the ground crew counts with");
    }

    public static GroundArms? Of(int pad)
    {
        if (GroundOps.TowerAt(pad) is not { } t || Tower.MechazillaOf(t) is not { } mz) return null;
        foreach (Part p in t.Parts.Parts)
            if (p.Template.Id.StartsWith("KJGSE_PAD", StringComparison.Ordinal)) { GPose q = GroundSite.Of(t, p); return new GroundArms(t, mz, pad, q with { Z = q.Z + StarbasePad.GroundX }, p); }
        return null;
    }

    public double Clip(string clip) => clip == "Pushers" ? Tower.PusherAt(_mz) : Tower.Current(_mz, clip);
    public void Drive(string clip, double to) => Tower.Drive(_mz, clip, to);
    public double ArmsFor(double gap) => Tower.ArmsForGap(_mz, gap);
    public double Paving(double e) => GroundSite.Paving(e);
    public void Say(string s) => Log.Info(FormattableString.Invariant($"ground: {s} [the tower leans {_lean:0.000} deg, its ground at {Mount.Z:0.00} m]"));

    public void Disconnect(bool booster)
    {
        foreach (Part p in _tower.Parts.Parts)
        {
            if (!p.Template.Id.StartsWith("KJGSE_QD", StringComparison.Ordinal)) continue;
            Tower.Drive(p, "Plate", 1); Tower.Drive(p, "Deck", 0); Tower.Drive(p, "Slew", 1);
        }
        if (booster) Clamps(1);
    }

    /// <summary>The ship's arm back at its hatch, as before a launch (PadLaunch).</summary>
    public static void Connect(Vehicle tower)
    {
        foreach (Part p in tower.Parts.Parts)
            if (p.Template.Id.StartsWith("KJGSE_QD", StringComparison.Ordinal)) { Tower.Drive(p, "Slew", 0); Tower.Drive(p, "Deck", 1); Tower.Drive(p, "Plate", 0); }
    }

    /// <summary>The mount's hold-downs and its umbilical: 1 open, 0 shut.</summary>
    public void Clamps(double open)
    {
        foreach (Part p in _tower.Parts.Parts)
            if (p.Template.Id.StartsWith("KJGSE_PAD", StringComparison.Ordinal)) { Tower.Drive(p, "Clamps", open); Tower.Drive(p, "Umbilical", open); }
    }

    public bool Disconnected
    {
        get
        {
            foreach (Part p in _tower.Parts.Parts) if (p.Template.Id.StartsWith("KJGSE_QD", StringComparison.Ordinal) && Tower.Current(p, "Slew") < 0.99) return false;
            return true;
        }
    }

    public void Rails(double left, double right) => Tower.DriveRails(_mz, left, right);
    public void Pushers(double left, double right) => Tower.DrivePushers(_mz, left, right);
    public double Soon(string clip, double dt) => Tower.Soon(_mz, clip, dt);
    public double Length(string clip) => Tower.Length(_mz, clip);

    public bool See(ArmJob j, out GPose at, out Shape shape)
    {
        at = default; shape = new Shape();
        if (GroundOps.Find(j.Vehicle) is not { } v || Body.Of(v, j.Booster) is not { } b) return false;
        shape = b;
        at = GroundSite.Of(v, b.Ref);
        return true;
    }

    public bool TakeOver() => Tower.TakeOver(_tower);
    public string? Take(ArmJob j) => GroundOps.Take(j);
    public Stand? Ready(ArmJob j) => GroundOps.StandReady(j.Pad, j.Booster);
    public void OnStand(ArmJob j, Stand s, GPose at) => GroundOps.OnStand(j, s, at);
    public void OnMount(ArmJob j) { GroundOps.OnMount(j); if (j.Booster) Clamps(0); }          // the little arms in under its rim, and its umbilicals (user 12-27)

    // ------------------------------------------------------------------ the turn, given to the arms' animation
    private static volatile (Part a28, double yaw)[] _yaw = Array.Empty<(Part, double)>();
    private static readonly Dictionary<Part, double> _shown = new();

    /// <summary>The extra turn of the parts hanging from this one (AnimationSiblings). False almost always.</summary>
    public static bool Turned(Part parent, out doubleQuat q)
    {
        var l = _yaw;
        for (int i = 0; i < l.Length; i++)
            if (ReferenceEquals(l[i].a28, parent) && l[i].yaw != 0)
            {
                bool up = new double3(1, 0, 0).Transform(parent.Asmb2VehicleAsmb).X > 0;
                q = doubleQuat.CreateFromAxisAngle(new double3(1, 0, 0), up ? l[i].yaw : -l[i].yaw);
                return true;
            }
        q = default;
        return false;
    }

    private static Part? Carriage(Part mz)
    {
        foreach (Part p in mz.SubParts)
        {
            if (p.Template.Id.EndsWith("_A28", StringComparison.Ordinal)) return p;
            foreach (Part q in p.SubParts) if (q.Template.Id.EndsWith("_A28", StringComparison.Ordinal)) return q;
        }
        return null;
    }

    public void ShowYaw(double yaw)
    {
        if (Carriage(_mz) is not { } a) return;
        if (_shown.TryGetValue(a, out double was) ? was == yaw : yaw == 0) return;
        if (_shown.Count > 4) foreach (Part old in new List<Part>(_shown.Keys)) if (_shown[old] == 0) _shown.Remove(old);
        _shown[a] = yaw;
        var l = new List<(Part, double)>();
        foreach (var (p, w) in _shown) l.Add((p, w));
        _yaw = l.ToArray();
        Tower.DirtyClips(a);
        Tower.ForceColliderRefresh(_tower);
    }

    public static void Forget() { _shown.Clear(); _yaw = Array.Empty<(Part, double)>(); }
}
