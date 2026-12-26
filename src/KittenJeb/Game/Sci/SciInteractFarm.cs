using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Game.Base;
using KSA;

namespace KittenJeb.Game.Sci;

internal static partial class SciInteract
{
    private static Base.Act? _mine;
    private static long _mineUntil;

    /// <summary>A step begun and left (the kitten was switched, another reach came first): free again for the others.</summary>
    internal static void HandCheck()
    {
        if (_mine == null) return;
        if (_mine.Done) { _mine = null; return; }
        if (Environment.TickCount64 < _mineUntil) return;
        if (_mine.Hand == "you") _mine.Hand = "";
        _mine = null;
    }

    private static void FarmTargets(KittenEva k, Celestial body, Func<double3, double3> ego, Func<double3, bool> near)
    {
        foreach (BaseWorld.Site s in BaseWorld.Sites)
        {
            if (s.Body != body.Id || !s.Complete || s.Demolish) continue;
            Works? w = Farms.Of(s) ?? (Works?)Factories.Of(s);
            if (w == null) continue;
            int n = 0;
            foreach (Base.Act a in w.Acts)
            {
                if (a.Done || a.By != null) continue;
                Farm? f = w as Farm;
                // the farm's kitten gives its place while it has not begun
                bool walking = f != null && a.Hand == "kitten" && f.Hand.Doing == a && !f.Hand.Working;
                if (a.Hand.Length > 0 && !walking) continue;
                double3 e = ego(s.ToCcf(new double3(a.Face.X, a.Face.Y, 1.0 + 0.12 * n)));
                if (!near(e)) continue;
                n++;
                string name = char.ToUpperInvariant(a.Name[0]) + a.Name[1..];
                double secs = Math.Clamp(a.Secs / 3, 2.5, 6);
                Targets.Add(new Target($"act{s.Id}_{a.Key}", e, s.Name, name, new()
                {
                    new("Do it yourself", () =>
                    {
                        if (a.Done || a.By != null) { SciWorld.Say("A robot took it first."); return; }
                        if (f != null && f.Hand.Doing == a) { f.Hand.Doing = null; f.Hand.Path.Clear(); }
                        a.Hand = "you";
                        _mine = a;
                        _mineUntil = Environment.TickCount64 + (long)(secs * 1000) + 1500;
                        ReachThen(k, new double3(0, 0.45, 0.35), secs, () => { a.T = 1; a.Done = true; });
                    }, _reach == null && SciWorld.Held(k.Id) == null, _reach != null ? "one thing at a time" : "your hands are full"),
                }));
            }
        }
        foreach (BaseWorld.Site s in BaseWorld.Sites)
        {
            if (s.Body != body.Id || !s.Complete || Fridges.Of(s) is not Fridge fr) continue;
            double3 e = ego(s.ToCcf(new double3(0, -1.15, 1.0)));
            if (near(e))
                Targets.Add(new Target($"fridge{s.Id}", e, s.Name, fr.Meals > 0 ? $"{fr.Meals:#,0} meals: every kitten within 5 km eats from it by itself" : "empty: a farm fills it", new()
                {
                    new("Open the doors", () => ReachThen(k, new double3(0, 0.45, 0.4), 0.9, () => Fridges.OpenUp(s))),
                }));
        }
    }
}
