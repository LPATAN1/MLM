using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Game.Payload;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.BigSats;

/// <summary>The big satellites as they fly: which one is in a bay, that it is written down when it is let go, and that it opens by itself once the ship is far enough.</summary>
internal static class BigOps
{
    /// <summary>Under this it does not stay up: not delivered, m.</summary>
    public const double LowestPe = 150e3;
    /// <summary>Beyond what it reaches when open, how far everything else has to be, m.</summary>
    public const double Room = 30;

    public static int KindOf(Part? p)
    {
        if (p?.Template?.Id is not { } id || !id.StartsWith(BigGeo.Part, StringComparison.Ordinal)) return -1;
        for (int k = 0; k < BigGeo.All.Length; k++) if (id.AsSpan(BigGeo.Part.Length).SequenceEqual(BigGeo.All[k].Id)) return k;
        return -1;
    }
    /// <summary>The satellite's part in a vehicle that is one, or carries one.</summary>
    public static Part? PartOf(Vehicle? v)
    {
        if (v?.Parts == null) return null;
        foreach (Part p in v.Parts.Parts) if (KindOf(p) >= 0) return p;
        return null;
    }
    public static KeyframeAnimationModule? Clip(Part p) { foreach (KeyframeAnimationModule a in p.Modules.Get<KeyframeAnimationModule>()) return a; return null; }

    /// <summary>The mission in that ship's bay: by its books, or the first open one of that kind (a ship from the VAB).</summary>
    public static BigBook.Mission? Aboard(Vehicle? v)
    {
        if (v == null || KindOf(PayloadBay.Payload(v)) is not (>= 0 and var k)) return null;
        if (BigBook.Of(Econ.Fleet.In(v.Id).FirstOrDefault(c => c.Payload.Length > 0)?.Payload) is { } m && m.K == k) return m;
        if (BigBook.Open().Select(q => q.m).FirstOrDefault(q => q.K == k) is { } open) return open;
        int s = 1; while (BigBook.Stage($"{BigBook.Word(k)} {s}") > 0) s++;
        return new BigBook.Mission(k, s);
    }

    /// <summary>From PayloadDeploy: the adapter has let go, "load" is now a vehicle of its own.</summary>
    public static void Out(Vehicle load, string name)
    {
        if (KindOf(PartOf(load)) < 0 || !BigBook.Is(name) || BigBook.FlownOf(name) != null) return;
        BigBook.S.Flown.Add(new BigBook.Flown { Name = name, Vehicle = load.Id, At = KsaBridge.Now });
        Log.Info($"BIGSAT '{load.Id}': {name} is out, it opens when the ship is far enough");
    }

    /// <summary>What to do with one that is out: pure, for the bench. "far": to the nearest other vehicle, m.</summary>
    internal enum Next { Wait, Open, Opening, Low, Done }
    internal static Next Say(BigGeo.Sat g, double clock, double goal, double far, double pe) =>
        clock >= g.Open - 0.05 ? pe < LowestPe ? Next.Low : Next.Done : goal >= g.Open - 0.05 ? Next.Opening : goal > 0 || clock > 0 ? Next.Wait : far < g.Reach + Room ? Next.Wait : Next.Open;

    private static double _lookAt;
    private static readonly HashSet<string> _told = new();
    public static void Update()
    {
        double wall = Environment.TickCount64 / 1000.0;
        if (wall < _lookAt || Universe.CurrentSystem == null || Program.IsEditorOpen) return;
        _lookAt = wall + 0.5;
        if (Econ.Money.S.Big is not { } s) return;
        foreach (var f in s.Flown)
        {
            if (f.Open || !Universe.CurrentSystem.All.TryGet(f.Vehicle, out Astronomical a) || a is not Vehicle { IsDisposed: false } v || PartOf(v) is not { } p || Clip(p) is not { } clip) continue;
            var g = BigGeo.All[KindOf(p)];
            switch (Say(g, PayloadBay.TimeOf(clip), clip.TimeGoal, Nearest(v), v.Orbit?.PeriapsisAltitude ?? 0))
            {
                case Next.Open:
                    clip.TimeGoal = (float)g.Open;
                    Log.Info($"BIGSAT '{v.Id}': {f.Name} opens, {g.Open:0} s");
                    Econ.Money.Say($"{f.Name} opens.");
                    break;
                case Next.Low:
                    if (_told.Add(f.Name)) { Log.Info($"BIGSAT '{v.Id}': open, but its orbit comes down to {v.Orbit!.PeriapsisAltitude / 1000:0} km"); Econ.Money.Say($"{f.Name} is open, but its orbit comes down to {v.Orbit.PeriapsisAltitude / 1000:0} km: it has to stay above {LowestPe / 1000:0}.", false); }
                    break;
                case Next.Done:
                    f.Open = true;
                    Log.Info($"BIGSAT '{v.Id}': {f.Name} is open and on its orbit, {v.Orbit!.PeriapsisAltitude / 1000:0} x {v.Orbit.ApoapsisAltitude / 1000:0} km");
                    Econ.Money.Say(ScopeOps.Glass(f) != null ? $"{f.Name} is open. Point it from Missions, Telescopes." : $"{f.Name} is open and at work.");
                    break;
            }
        }
    }

    private static double Nearest(Vehicle v)
    {
        double far = double.PositiveInfinity;
        foreach (Vehicle o in Universe.CurrentSystem!.All.OfType<Vehicle>())
            if (!ReferenceEquals(o, v) && !o.IsDisposed && ReferenceEquals(o.Orbit?.Parent, v.Orbit?.Parent)) far = Math.Min(far, (o.GetPositionCci() - v.GetPositionCci()).Length());
        return far;
    }
}
