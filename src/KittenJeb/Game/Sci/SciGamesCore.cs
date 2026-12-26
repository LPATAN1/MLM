using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Game.Base;
using KSA;

namespace KittenJeb.Game.Sci;

/// <summary>
/// The two mini games of the drill sites (user 12-23: "agujerearlo y sacar la muestra, llevarla a una zona científica y ahí estudiar la muestra
/// que te dará los números exactos"; docs/DRILLS.md):
/// - Core: the lunar drill goes 3 m down, the string is pulled out gently, the core slid into its case. It leaves the marked hole.
/// - Assay: on the bench of a habitat or the science module: the scanner run along the core, its lines told apart, a piece warmed for its water.
/// Nothing here can be lost: a mistake costs a little time and a star.
/// </summary>
internal static partial class SciGames
{
    public sealed class Core : Mini
    {
        private const double Deep = 3.0;
        private readonly Celestial _body;
        private readonly double3 _at;
        private readonly Thing _drill;
        private readonly int _again;                                  // the spot whose core is taken again (0: a new one)
        private int _step;
        private double _depth, _heat, _pull, _up, _slip, _hot, _seatT;
        private bool _drag;
        private float2 _core;
        private float2 _grab;
        private readonly SciFx.Particles _fx = new();
        private static readonly double[] Stones = { 0.7, 1.55, 2.4 };

        public Core(Celestial body, double3 at, Thing drill, int again)
        {
            _body = body; _at = at; _drill = drill; _again = again;
            Title = "Deep core";
            Help = "Hold the mouse to drill. If the bit gets hot, let go for a moment. Goal: 3 m.";
        }

        public override void Pose(double3 at)
        {
            if (_step > 1) { base.Pose(at); SciDraw.ExtraKitten.Clear(); SciDraw.ExtraOf = K; SciDraw.ExtraKitten.Add((SciGeo.Drill, double4x4.CreateTranslation(at + new double3(0.45, 0.10, 0)))); return; }
            double sink = Math.Min(_depth - _up, 0.55);
            sink = Math.Max(0, sink);
            SciArms.Set(K, at + new double3(-0.20, -0.02, 0.86 - sink), at + new double3(0.20, -0.02, 0.86 - sink), new double3(-1, 0, 0), new double3(1, 0, 0));
            SciDraw.ExtraOf = K;
            SciDraw.ExtraKitten.Clear();
            double shake = _heat > 0.1 && _step == 0 ? Math.Sin(Clock * 60) * 0.004 : 0;
            SciDraw.ExtraKitten.Add((SciGeo.Drill, double4x4.CreateTranslation(at + new double3(shake, 0, -sink))));
        }

        public override void Step(ImDrawListPtr dl, float2 o, float2 sz, float2 m, bool down, bool click, float dt)
        {
            string[] steps = { "Drill", "Pull it out", "Into the case" };
            if (_step < 2) Ground(dl, o, sz, down, dt);
            else Case(dl, o, sz, m, down, click, dt);
            SciFx.Steps(dl, o + V(10, 10), steps, Math.Min(_step, 2));
            _fx.Draw(dl, dt);
        }

        private void Ground(ImDrawListPtr dl, float2 o, float2 sz, bool down, float dt)
        {
            Scene(dl, o, sz, "bg_soil", 175, 0.45);
            float surf = o.Y + 0.215f * sz.Y, px = (sz.Y - 0.215f * sz.Y - 14) / (float)Deep, hx = o.X + 200;
            double at = _depth - _up;
            for (int i = 0; i < Stones.Length; i++)
                if (_depth < Stones[i] + 0.05) SciSprites.Draw(dl, i % 2 == 0 ? "rock_basalt_top" : "rock_breccia_top", V(hx + (i - 1) * 7, surf + (float)Stones[i] * px), 32, angle: i * 1.7f);
            bool stone = Stones.Any(s => Math.Abs(s - _depth) < 0.09);
            if (_step == 0)
            {
                if (down)
                {
                    _heat = Math.Min(1, _heat + dt * (stone ? 0.30 : 0.15));
                    double v = 0.42 * (stone ? 0.55 : 1) * (_heat > 0.85 ? 0.35 : 1);
                    if (_heat > 0.85) _hot += dt;
                    _depth = Math.Min(Deep, _depth + v * dt);
                    if (Clock % 0.06 < dt) { _fx.Dust(V(hx, surf), 2, 90); if (stone) _fx.Sparks(V(hx, surf + (float)_depth * px), 3, 90); }
                }
                else _heat = Math.Max(0, _heat - dt * 0.45);
                if (_depth >= Deep) { _step = 1; _heat = 0; Help = "Now pull it out: hold and let go to keep the needle in the green."; }
            }
            else
            {
                // hold: the pull grows; let go: it falls. In the green the string comes up; over it, it still comes, slower, and some of the core slips
                _pull = Math.Clamp(_pull + (down ? 0.55 : -0.50) * dt, 0, 1);
                double v = _pull < 0.2 ? 0 : _pull < 0.6 ? 0.75 : 0.35;
                if (_pull > 0.8) _slip += dt;
                _up = Math.Min(Deep, _up + v * dt);
                if (v > 0 && Clock % 0.1 < dt) _fx.Dust(V(hx, surf), 1, 40);
                if (_up >= Deep) { _step = 2; _core = o + V(sz.X / 2, 118); Help = "Drag the core into its case."; }
            }
            // the hole, the string in it (seen through the cut) and what stands out of it
            float bottom = surf + (float)at * px, w = 30;
            dl.AddRectFilled(V(hx - 17, surf), V(hx + 17, surf + (float)_depth * px + 3), new ImColor8(14, 12, 10, 240), 4);
            float shake = _step == 0 && down ? (float)Math.Sin(Clock * 80) * 1.4f : 0;
            float len = w / SciSprites.Aspect("core_string");
            dl.PushClipRect(V(o.X, surf - 44), V(o.X + sz.X, o.Y + sz.Y), true);
            SciSprites.Draw(dl, "core_string", V(hx + shake, bottom), len, 0.5f, 1f);
            if (bottom - len > surf - 40) SciSprites.Draw(dl, "core_string", V(hx + shake, bottom - len + 8), len, 0.5f, 1f);
            dl.PopClipRect();
            dl.AddEllipseFilled(V(hx + 8, surf + 2), V(44, 6), SciFx.A(SciFx.Ink, 0.6));
            SciSprites.Draw(dl, "drill_side", V(hx + shake, surf - 24), 108, 0.5f, 1f);
            for (int i = 1; i <= 3; i++)
            {
                dl.AddLine(V(hx + 34, surf + i * px), V(hx + 44, surf + i * px), SciFx.A(SciFx.Paper, 0.6), 1.5f);
                SciFx.Label(dl, V(hx + 48, surf + i * px - 9), $"{i} m", SciFx.Muted);
            }
            Dial(dl, o + V(470, 128), 62, _step == 0 ? _heat : _pull, _step == 0 ? "BIT HEAT" : "PULL");
            SciFx.Gauge(dl, o + V(380, 252), V(180, 14), (_step == 0 ? _depth : _up) / Deep, SciFx.Ok, _step == 0 ? $"Depth {_depth:0.0} of 3 m" : $"Out {_up:0.0} of 3 m");
            string hint = _step == 0 ? _heat > 0.85 ? "Hot: let go for a moment" : stone && down ? "A stone: keep going" : down ? "Going down" : "Hold the mouse to drill"
                                     : _pull > 0.8 ? "Too hard: let go" : _pull < 0.2 ? "Hold the mouse to pull" : "Coming up nicely";
            SciFx.Chip(dl, o + V(380, 288), hint, _step == 0 && _heat > 0.85 || _step == 1 && _pull > 0.8 ? SciFx.Alarm : SciFx.Accent);
        }

        private void Case(ImDrawListPtr dl, float2 o, float2 sz, float2 m, bool down, bool click, float dt)
        {
            Scene(dl, o, sz, "bg_moon", 185, 0.4);
            float2 seat = o + V(sz.X / 2, 262), half = V(236, 26);
            dl.AddEllipseFilled(seat + V(0, 36), V(276, 10), SciFx.A(SciFx.Ink, 0.55));
            SciSprites.Draw(dl, "core_case", seat, 56);
            if (_seatT <= 0)
            {
                bool over = Math.Abs(m.X - _core.X) < half.X && Math.Abs(m.Y - _core.Y) < half.Y;
                if (click && over) { _drag = true; _grab = _core - m; }
                if (!down) _drag = false;
                if (_drag) _core = m + _grab;
                float2 d = seat + V(0, -4) - _core;
                SciFx.GlowRect(dl, seat - V(232, 18), seat + V(232, 18), 10, SciFx.Accent, 0.35 + 0.35 * Math.Sin(Clock * 4));
                if (Len(d) < 34) { _seatT = 0.01; _fx.Dust(seat, 8, 60); }
                if (!_drag) SciFx.Chip(dl, o + V(sz.X / 2 - 78, 172), "Drag it down here", SciFx.Accent);
            }
            else
            {
                _seatT += dt;
                _core += (seat + V(0, -4) - _core) * Math.Min(1, dt * 14);
                if (_seatT > 0.6) End(1 - Math.Min(0.35, _hot * 0.08) - Math.Min(0.35, _slip * 0.12), "The core is whole. This hole is marked: a drill can stand here.");
            }
            SciSprites.Draw(dl, "core_rock", _core + V(3, 5), 34, tint: new ImColor8(0, 0, 0, 110));
            SciSprites.Draw(dl, "core_rock", _core, 34);
        }

        public override void Finish()
        {
            int no = _again;
            if (no == 0) no = Drills.Cored(_body, _at, Q).Id;
            // the drill down beside the hole, the core in the hands
            var (feet, rot) = SciFrames.KittenCcf(K);
            double3 side = feet + new double3(1.0, 0.5, 0).Transform(rot);
            SciWorld.PutOnGround(_drill, _body, side, SciFrames.YawOf(side, new double3(0, 1, 0).Transform(rot)));
            Thing core = SciWorld.Make(Kind.DeepCore, _body, feet, no);
            core.Host = _drill.Host;
            SciWorld.Take(core, K);
            SciWorld.Say($"Core {no} taken and its hole marked. Carry it to the desk of a habitat or the science module to study it.");
        }
    }

    public sealed class Assay : Mini
    {
        private readonly Thing _core;
        private readonly Drills.Spot _sp;
        private int _step, _peak, _bad;
        private readonly bool[] _seen = new bool[40];
        private double _warm, _vap, _wrongT, _okT;
        private float _sx;
        private bool _drag;
        private readonly SciFx.Particles _fx = new();
        private readonly double[] _fe = new double[40], _ti = new double[40], _al = new double[40];
        private static readonly (string el, string kev, double x, ImColor8 col)[] Lines =
        {
            ("Aluminium", "1.5 keV", 0.14, new(190, 210, 230, 255)), ("Titanium", "4.5 keV", 0.52, new(170, 180, 255, 255)), ("Iron", "6.4 keV", 0.80, new(255, 160, 110, 255)),
        };

        public Assay(Thing core, Drills.Spot sp)
        {
            _core = core; _sp = sp;
            Title = $"Study of core {sp.Id}";
            Help = "Drag the scanner along the core, from one end to the other.";
            var r = new Random(sp.Id * 7919);
            double p1 = r.NextDouble() * 6, p2 = r.NextDouble() * 6;
            for (int i = 0; i < 40; i++)
            {
                double u = i / 39.0;
                bool dark = u is > 0.14 and < 0.23 or > 0.67 and < 0.72, pale = u is > 0.38 and < 0.53;
                _fe[i] = Math.Clamp(0.35 + (dark ? 0.45 : 0) - (pale ? 0.22 : 0) + 0.06 * Math.Sin(i * 1.7 + p1) + 0.04 * r.NextDouble(), 0.03, 1);
                _ti[i] = Math.Clamp(0.16 + (dark ? 0.55 : 0) - (pale ? 0.10 : 0) + 0.04 * Math.Sin(i * 2.3 + p2) + 0.03 * r.NextDouble(), 0.03, 1);
                _al[i] = Math.Clamp(0.45 - (dark ? 0.30 : 0) + (pale ? 0.35 : 0) + 0.05 * Math.Sin(i * 1.1 + p2) + 0.04 * r.NextDouble(), 0.03, 1);
            }
        }

        public override void Pose(double3 at) => SciArms.Set(K, at + new double3(-0.14, -0.08, 0.06), at + new double3(0.14, -0.08, 0.06), new double3(0, 0.5, -1), new double3(0, 0.5, -1));

        public override void Step(ImDrawListPtr dl, float2 o, float2 sz, float2 m, bool down, bool click, float dt)
        {
            Scene(dl, o, sz, "bg_lab", 150, 0.5);
            _wrongT = Math.Max(0, _wrongT - dt); _okT = Math.Max(0, _okT - dt);
            if (_step == 0) Scan(dl, o, sz, m, down, click, dt);
            else if (_step == 1) Spectrum(dl, o, sz, m, click, dt);
            else Water(dl, o, sz, down, dt);
            SciFx.Steps(dl, o + V(10, 10), new[] { "Scan the core", "Name the lines", "Warm it for water" }, Math.Min(_step, 2));
            _fx.Draw(dl, dt);
        }

        private void Scan(ImDrawListPtr dl, float2 o, float2 sz, float2 m, bool down, bool click, float dt)
        {
            const float x0 = 72, x1 = 512;
            float2 seat = o + V(292, 288);
            if (_sx < x0) _sx = x0 - 22;
            dl.AddEllipseFilled(seat + V(0, 32), V(262, 9), SciFx.A(SciFx.Ink, 0.45));
            SciSprites.Draw(dl, "core_case", seat, 53);
            SciSprites.Draw(dl, "core_rock", seat + V(0, -4), 33);
            // the chart: what the scanner has read so far, over its own place on the core
            float2 c0 = o + V(x0, 52), c1 = o + V(x1, 140);
            dl.AddRectFilled(c0 - V(10, 8), c1 + V(10, 8), new ImColor8(10, 16, 24, 225), 9);
            dl.AddRect(c0 - V(10, 8), c1 + V(10, 8), SciFx.A(SciFx.Accent, 0.5), 9);
            float cw = (x1 - x0) / 39;
            for (int i = 0; i < 39; i++)
            {
                if (!_seen[i] || !_seen[i + 1]) continue;
                void L(double[] v, ImColor8 c) => dl.AddLine(V(c0.X + i * cw, c1.Y - (float)v[i] * 80), V(c0.X + (i + 1) * cw, c1.Y - (float)v[i + 1] * 80), c, 2);
                L(_al, Lines[0].col); L(_ti, Lines[1].col); L(_fe, Lines[2].col);
            }
            for (int i = 0; i < 40; i++) if (_seen[i]) dl.AddRectFilled(V(o.X + x0 + (i - 0.5f) * cw, seat.Y - 22), V(o.X + x0 + (i + 0.5f) * cw, seat.Y - 19), SciFx.Ok);
            float2 sc = V(o.X + _sx, seat.Y + 34);
            bool over = Math.Abs(m.X - sc.X) < 70 && m.Y > sc.Y - 170 && m.Y < sc.Y + 12;
            if (click && over) _drag = true;
            if (!down) _drag = false;
            if (_drag)
            {
                float was = _sx;
                _sx = Math.Clamp(m.X - o.X, x0 - 22, x1 + 22);
                int a = (int)Math.Floor((Math.Min(was, _sx) - x0) / cw), b = (int)Math.Ceiling((Math.Max(was, _sx) - x0) / cw);
                for (int i = Math.Max(0, a); i <= Math.Min(39, b); i++) _seen[i] = true;
                SciFx.Glow(dl, V(sc.X, seat.Y - 6), 34, SciFx.Accent, 0.9);
            }
            dl.AddRectFilledMultiColor(V(sc.X - 9, seat.Y - 58), V(sc.X + 9, seat.Y + 12), SciFx.A(SciFx.Accent, _drag ? 0.55 : 0.15), SciFx.A(SciFx.Accent, _drag ? 0.55 : 0.15), SciFx.A(SciFx.Accent, 0.02), SciFx.A(SciFx.Accent, 0.02));
            SciSprites.Draw(dl, "core_scanner", sc, 162, 0.5f, 1f);
            double f = _seen.Count(s => s) / 40.0;
            if (!_drag) SciFx.Chip(dl, V(Math.Clamp(sc.X - 60, o.X + 12, o.X + 400), sc.Y - 188), f <= 0 ? "Drag me along" : "Keep going", SciFx.Accent);
            if (f >= 1) { _step = 1; _drag = false; Help = "Each element shines at its own energy. Which one is the lit line?"; }
        }

        private void Spectrum(ImDrawListPtr dl, float2 o, float2 sz, float2 m, bool click, float dt)
        {
            float2 a = o + V(40, 56), b = o + V(544, 232);
            dl.AddRectFilled(a, b, new ImColor8(10, 16, 24, 235), 10);
            dl.AddRect(a, b, SciFx.A(SciFx.Accent, 0.5), 10);
            float w = b.X - a.X - 40, h = b.Y - a.Y - 46;
            double[] hs = { 0.72, 0.34 + Math.Min(0.3, _sp.C.TiO2 / 25), 0.45 + Math.Min(0.4, _sp.C.FeO / 40) };
            double Y(double u)
            {
                double v = 0.05 + 0.05 * Math.Exp(-u * 2) + 0.012 * Math.Sin(u * 190) + 0.10 * Math.Exp(-Math.Pow((u - 0.18) / 0.012, 2));
                for (int i = 0; i < 3; i++) v += hs[i] * Math.Exp(-Math.Pow((u - Lines[i].x) / 0.014, 2));
                return v;
            }
            float2 P(double u) => V(a.X + 20 + u * w, b.Y - 28 - Y(u) * h);
            for (int i = 0; i < 252; i++)
            {
                double u = i / 252.0;
                bool lit = _peak < 3 && Math.Abs(u - Lines[_peak].x) < 0.04;
                ImColor8 c = lit ? SciFx.Hot : SciFx.Accent;
                for (int k = 0; k < 3; k++) if ((k < _peak) && Math.Abs(u - Lines[k].x) < 0.04) c = Lines[k].col;
                dl.AddLine(P(u), P(u + 1 / 252.0), c, lit ? 3 : 2);
            }
            for (int k = 0; k < 3; k++)
            {
                float px = a.X + 20 + (float)Lines[k].x * w;
                if (k < _peak) SciFx.Label(dl, V(px - ImGui.CalcTextSize(Lines[k].el).X / 2, P(Lines[k].x).Y - 20), Lines[k].el, Lines[k].col);
                if (k == _peak) { SciFx.Glow(dl, P(Lines[k].x), 26, SciFx.Hot, 0.6 + 0.4 * Math.Sin(Clock * 5)); SciFx.Label(dl, V(px - 24, P(Lines[k].x).Y - 22), Lines[k].kev, SciFx.Hot); }
            }
            SciFx.Label(dl, V(a.X + 14, b.Y - 22), "energy (keV)", SciFx.Muted);
            // the three choices with their own energy written on them: read the lit line's number and press the same one
            int[] order = { 2, 0, 1 };
            for (int i = 0; i < 3; i++)
            {
                int e = order[i];
                bool done = e < _peak;
                if (SciFx.Button(dl, o + V(40 + i * 172, 252), V(160, 40), $"{Lines[e].el}  {Lines[e].kev}", m, click && !done, done ? new ImColor8(90, 100, 114, 255) : Lines[e].col) && !done)
                {
                    if (e == _peak) { _peak++; _okT = 0.8; _fx.Sparks(P(Lines[e].x), 14, 120); }
                    else { _bad++; _wrongT = 1.6; }
                }
            }
            SciFx.Chip(dl, o + V(40, 304), _wrongT > 0 ? "Not that one: look for the same number" : _peak >= 3 ? "All three named" : $"The lit line is at {Lines[_peak].kev}", _wrongT > 0 ? SciFx.Alarm : _okT > 0 || _peak >= 3 ? SciFx.Ok : SciFx.Hot);
            if (_peak >= 3 && _okT <= 0) { _step = 2; Help = "Hold the mouse to warm a piece of the core: its ice turns to vapour and is weighed."; }
        }

        private void Water(ImDrawListPtr dl, float2 o, float2 sz, bool down, float dt)
        {
            _warm = Math.Clamp(_warm + (down ? 0.35 : -0.12) * dt, 0, 1);
            if (_warm > 0.45) _vap = Math.Min(1, _vap + dt * 0.33 * _warm);
            bool ice = _sp.C.H2O > 0;
            float2 at = o + V(200, 250);
            // the hot plate and the piece on it, its vapour going up into the glass
            dl.AddEllipseFilled(at + V(0, 34), V(120, 11), SciFx.A(SciFx.Ink, 0.5));
            dl.AddRectFilled(at + V(-96, 12), at + V(96, 32), new ImColor8(58, 64, 74, 255), 7);
            dl.AddRectFilledMultiColor(at + V(-84, 7), at + V(84, 14), Warmth(_warm), Warmth(_warm), Warmth(_warm * 0.8), Warmth(_warm * 0.8));
            SciFx.Glow(dl, at + V(0, 6), 90, SciFx.Hot, _warm * 0.7);
            dl.PushClipRect(at + V(-58, -30), at + V(58, 10), true);
            SciSprites.Draw(dl, "core_rock", at + V(-150, -8), 34);
            dl.PopClipRect();
            dl.AddRect(at + V(-70, -130), at + V(70, 10), SciFx.A(SciFx.Paper, 0.55), 22, ImDrawFlags.None, 2);
            dl.AddRectFilledMultiColor(at + V(-66, -124), at + V(-48, 0), SciFx.A(SciFx.Paper, 0.22), SciFx.A(SciFx.Paper, 0.02), SciFx.A(SciFx.Paper, 0.02), SciFx.A(SciFx.Paper, 0.14));
            if (ice && _warm > 0.45 && Clock % 0.12 < dt) _fx.Dust(at + V((new Random((int)(Clock * 1000)).NextDouble() - 0.5) * 80, -24), 2, 60);
            SciFx.Gauge(dl, o + V(360, 120), V(190, 16), _warm, SciFx.Hot, "Heat");
            SciFx.Gauge(dl, o + V(360, 180), V(190, 16), _vap, ice ? SciFx.Accent : SciFx.Muted, ice ? $"Water found: {_sp.C.H2O * _vap:0.0} %" : "Water found: none");
            SciFx.Chip(dl, o + V(360, 216), _vap >= 1 ? "Done" : down ? _warm > 0.45 ? ice ? "The ice is coming out" : "Dry so far" : "Warming up" : "Hold the mouse to heat", SciFx.Accent);
            if (_vap >= 1)
            {
                Drills.Mix x = Drills.Yield(_sp.C, false, Mat.Iron, 0);
                End(1 - 0.12 * Math.Min(4, _bad), FormattableString.Invariant($"Iron {(x.FeO + x.Fe) * 100:0.0} %   titanium oxide {x.TiO2 * 100:0.0} %   alumina {x.Al * 100:0.0} %   water {x.H2O * 100:0.0} %"));
            }
        }

        private static ImColor8 Warmth(double f) => new((byte)(70 + 185 * f), (byte)(60 + 70 * f), (byte)(58 - 20 * f), 255);

        public override void Finish()
        {
            Drills.Study(_sp.Id);
            SciWorld.Things.Remove(_core);
            SciWorld.Say($"Core {_sp.Id} studied: the exact numbers are in its drill's panel (RTS view). Set its slider with them.");
        }
    }
}
