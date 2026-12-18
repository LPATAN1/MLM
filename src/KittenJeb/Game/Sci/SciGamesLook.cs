using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Sci.SciCatalog;

namespace KittenJeb.Game.Sci;

/// <summary>
/// The mini games, drawn (user 12-14: "tienen que ser visualmente más bonitos y currados, tómate tu tiempo, y tienen que ser fáciles en
/// general ... muy currados visualmente. No full IA y cuadraditos"): each scene is the kit's own pieces rendered in Blender (SciSprites:
/// tools/hls/blender/sci_sprites.py) over painted backdrops - the Moon's horizon, the ground from above, the ground cut open - with glows,
/// dust, sparks, glass gauges and lit buttons (SciFx). The rules are forgiving: wide green bands, no speed traps, nothing fails outright.
/// </summary>
internal static partial class SciGames
{
    private static void Scene(ImDrawListPtr dl, float2 o, float2 sz, string bg, byte light = 170, double vignette = 0.55)
    {
        SciSprites.Cover(dl, bg, o, o + sz, new ImColor8(light, light, (byte)Math.Min(255, light + 8), 255));
        SciFx.Vignette(dl, o, sz, vignette);
    }

    /// <summary>A glossy bubble (the level's) or a water drop: a soft shadow, the body, a bright highlight.</summary>
    private static void Bubble(ImDrawListPtr dl, float2 c, float r, ImColor8 rim)
    {
        dl.AddCircleFilled(c + V(2, 3), r, SciFx.A(SciFx.Ink, 0.35), 32);
        dl.AddCircleFilled(c, r, new ImColor8(250, 252, 240, 215), 32);
        dl.AddCircle(c, r, rim, 32, 2);
        dl.AddCircleFilled(c - V(r * 0.35, r * 0.35), r * 0.32f, new ImColor8(255, 255, 255, 240), 16);
    }

    /// <summary>A knurled thumb screw seen from the side (the levelling legs): its thread, the knob, a cap.</summary>
    private static void LegScrew(ImDrawListPtr dl, float2 top, float2 bottom, float knobY, bool hot)
    {
        dl.AddRectFilledMultiColor(top - V(5, 0), bottom + V(5, 0), new ImColor8(120, 126, 136, 255), new ImColor8(200, 206, 214, 255),
                                   new ImColor8(200, 206, 214, 255), new ImColor8(120, 126, 136, 255));
        for (float y = top.Y + 4; y < bottom.Y; y += 6) dl.AddLine(V(top.X - 5, y), V(top.X + 5, y + 3), SciFx.A(SciFx.Ink, 0.45), 1.2f);
        float2 k = V(top.X, knobY);
        if (hot) SciFx.GlowRect(dl, k - V(26, 14), k + V(26, 14), 10, SciFx.Accent, 0.8);
        dl.AddRectFilledMultiColor(k - V(24, 13), k + V(24, 13), new ImColor8(220, 170, 70, 255), new ImColor8(250, 210, 120, 255),
                                   new ImColor8(170, 120, 40, 255), new ImColor8(150, 100, 30, 255));
        for (int i = -5; i <= 5; i++) dl.AddLine(k + V(i * 4, -13), k + V(i * 4, 13), SciFx.A(SciFx.Ink, 0.35), 1);
        dl.AddRect(k - V(24, 13), k + V(24, 13), SciFx.A(SciFx.Ink, 0.7), 4, ImDrawFlags.None, 1.2f);
    }

    // =================================================================== LEVEL AND ORIENT (seismometer, dust detector)
    public sealed class Level : Mini
    {
        private readonly double[] _legs = new double[3];
        private int _drag = -1;
        private double _bx, _by, _rose, _sunYaw = double.NaN, _settled;
        private int _phase;
        private readonly bool _orient;
        private readonly SciFx.Particles _fx = new();

        public Level(Thing t, bool orient)
        {
            T = t;
            _orient = orient;
            var r = new Random(t.Id * 31 + Environment.TickCount);
            for (int i = 0; i < 3; i++) _legs[i] = r.NextDouble() * 2 - 1;
            _rose = 40 + r.NextDouble() * 280;
            Title = $"{Of(t.K).Name}: level it{(orient ? " and turn it" : "")}";
            Help = "Raise or lower legs A, B and C (drag each wheel) until the bubble is in the middle. Then LOCK.";
        }

        private (double tx, double ty) Tilt()
        {
            double[] ax = { 0, -0.866, 0.866 }, ay = { 1, -0.5, -0.5 };
            double gx = 0, gy = 0;
            for (int i = 0; i < 3; i++) { gx += _legs[i] * ax[i]; gy += _legs[i] * ay[i]; }
            return (gx * 1.6, gy * 1.6);
        }

        public override void Step(ImDrawListPtr dl, float2 o, float2 sz, float2 m, bool down, bool click, float dt)
        {
            Scene(dl, o, sz, "bg_ground_top", 120);
            SciFx.Steps(dl, o + V(10, 10), _orient ? new[] { "Level", "Turn north" } : new[] { "Level" }, _phase);
            if (_phase == 0) StepLevel(dl, o, m, down, click, dt);
            else StepOrient(dl, o, m, down, click);
            _fx.Draw(dl, dt);
        }

        private void StepLevel(ImDrawListPtr dl, float2 o, float2 m, bool down, bool click, float dt)
        {
            float2 c = o + V(190, 190);
            var (tx, ty) = Tilt();
            _bx += (tx * 16 - _bx) * Math.Min(1, dt * 3.0);
            _by += (-ty * 16 - _by) * Math.Min(1, dt * 3.0);
            double tilt = Math.Sqrt(tx * tx + ty * ty);
            bool level = tilt < 0.6;
            _settled = level ? Math.Min(1, _settled + dt * 2) : Math.Max(0, _settled - dt * 3);
            string top = T!.K == Kind.Dust ? "dust_top" : "seismo_top";
            dl.AddCircleFilled(c + V(8, 10), 128, SciFx.A(SciFx.Ink, 0.5), 64);
            SciSprites.Draw(dl, top, c, 260, angle: (float)(tx * 0.01));
            SciFx.Glow(dl, c, 110, SciFx.Ok, _settled * 0.9);
            SciSprites.Draw(dl, "level_vial", c, 190);
            float2 b = c + V(Math.Clamp(_bx, -62, 62), Math.Clamp(_by, -62, 62));
            if (Len(b - c) > 62) b = c + (b - c) * (62 / Len(b - c));
            Bubble(dl, b, 15, level ? SciFx.Ok : new ImColor8(110, 150, 190, 255));
            // the three legs' screws on the right
            string[] n = { "A", "B", "C" };
            for (int i = 0; i < 3; i++)
            {
                float x = o.X + 395 + i * 62;
                float2 t0 = V(x, o.Y + 70), t1 = V(x, o.Y + 300);
                bool over = m.X > x - 30 && m.X < x + 30 && m.Y > t0.Y - 10 && m.Y < t1.Y + 10;
                if (click && over) _drag = i;
                float ky = (float)(o.Y + 185 - _legs[i] * 95);
                LegScrew(dl, t0, t1, ky, _drag == i || over);
                SciFx.Chip(dl, V(x - 13, o.Y + 306), n[i], _drag == i ? SciFx.Accent : SciFx.Paper);
            }
            if (!down) _drag = -1;
            if (_drag >= 0) _legs[_drag] = Math.Clamp(_legs[_drag] - ImGui.GetIO().MouseDelta.Y / 220.0, -1.2, 1.2);
            SciFx.Chip(dl, o + V(14, 300), level ? "Level!" : $"Tilt {tilt:0.0}°", level ? SciFx.Ok : SciFx.Paper);
            if (SciFx.Button(dl, o + V(196, 296), V(150, 34), _orient ? "LOCK AND TURN" : "LOCK", m, click, level ? SciFx.Ok : SciFx.Accent, level, Clock))
            {
                double q1 = tilt < 0.6 ? 1 : Math.Clamp(1 - (tilt - 0.6) / 3.0, 0, 1);
                _fx.Dust(c + V(0, 120), 14, 70);
                if (!_orient) { End(q1, tilt < 0.6 ? "Level: ready to measure." : "Half level: its data will be a bit worse."); return; }
                _phase = 1;
                Q = q1;
                if (SciWorld.BodyOf(T!) is Celestial body && SciFrames.Sky(body, T!.At, "Sol") is var (_, sy)) _sunYaw = sy * 180 / Math.PI;
                Help = "Turn the compass rose (drag sideways) until the gnomon's shadow falls on the orange mark. Then LOCK.";
            }
        }

        private void StepOrient(ImDrawListPtr dl, float2 o, float2 m, bool down, bool click)
        {
            float2 c = o + V(210, 185);
            if (down) _rose = (_rose + ImGui.GetIO().MouseDelta.X * 0.25 + 360) % 360;
            double sun = double.IsNaN(_sunYaw) ? 120 : _sunYaw;
            double err = Math.Abs(((_rose % 360) + 540) % 360 - 180);
            bool ok = err < 6;
            dl.AddCircleFilled(c + V(8, 10), 145, SciFx.A(SciFx.Ink, 0.5), 64);
            SciFx.Glow(dl, c, 160, SciFx.Ok, ok ? 0.8 : 0);
            SciSprites.Draw(dl, "compass_rose", c, 290, angle: (float)(_rose * Math.PI / 180));
            // the degree numbers ride the rose
            for (int d = 0; d < 360; d += 30)
            {
                double a = (d + _rose - 90) * Math.PI / 180;
                string s = d == 0 ? "N" : $"{d}";
                float2 ts = ImGui.CalcTextSize(s);
                dl.AddText(c + V(Math.Cos(a) * 96, Math.Sin(a) * 96) - ts * 0.5f, d == 0 ? new ImColor8(190, 30, 20, 255) : new ImColor8(40, 44, 50, 255), s);
            }
            // the gnomon's shadow: a dark wedge away from the Sun; the Sun's glow on the far side
            double sh = (sun + 180 - 90) * Math.PI / 180;
            float2 dir = V(Math.Cos(sh), Math.Sin(sh)), side = V(-dir.Y, dir.X);
            dl.AddTriangleFilled(c + side * 5, c - side * 5, c + dir * 138, SciFx.A(SciFx.Ink, 0.6));
            float2 sunAt = c - dir * 175;
            SciFx.Glow(dl, sunAt, 46, new ImColor8(255, 236, 190, 255), 1.4);
            dl.AddCircleFilled(sunAt, 11, new ImColor8(255, 250, 230, 255), 24);
            // where the shadow must fall
            double mark = (sun + 180 + _rose - 90) * Math.PI / 180;
            float2 mp = c + V(Math.Cos(mark) * 132, Math.Sin(mark) * 132);
            SciFx.Glow(dl, mp, 20, SciFx.Hot, 0.9 + 0.3 * Math.Sin(Clock * 5));
            dl.AddCircleFilled(mp, 8, SciFx.Hot, 16);
            SciFx.Label(dl, o + V(400, 80), "Drag sideways", SciFx.Paper);
            SciFx.Label(dl, o + V(400, 100), "to turn the rose", SciFx.Muted);
            SciFx.Label(dl, o + V(400, 140), $"Sun at {sun:0}°", SciFx.Muted);
            SciFx.Chip(dl, o + V(400, 170), ok ? "North!" : $"Error {err:0}°", ok ? SciFx.Ok : SciFx.Paper);
            if (SciFx.Button(dl, o + V(420, 290), V(140, 36), "LOCK", m, click, ok ? SciFx.Ok : SciFx.Accent, ok, Clock))
            {
                double q2 = err < 6 ? 1 : Math.Clamp(1 - (err - 6) / 30.0, 0, 1);
                End(0.5 * Q + 0.5 * q2, q2 > 0.8 ? "Level and facing north." : "Turned with some error.");
            }
        }

        public override void Finish()
        {
            T!.Deployed = true;
            T.Quality = Q;
            SciWorld.Say($"{Of(T.K).Name} set up ({Q * 100:0} %). Connect it to the central station with a cable.");
        }
    }

    // =================================================================== AIM AT A BODY (retroreflector, the station's dish; the Sun for panels)
    public sealed class Aim : Mini
    {
        private readonly string _body;
        private double _yaw, _el, _ty, _te, _lockGlow;
        private readonly bool _turn;
        private int _phase;
        private int _latches;
        private double _unfold;
        private readonly SciFx.Particles _fx = new();

        public Aim(Thing t, string body, bool unfoldFirst)
        {
            T = t;
            _body = body;
            _turn = t.K != Kind.Station;
            _phase = unfoldFirst ? 0 : 1;
            _yaw = t.Yaw - Math.PI;
            _el = body == "Earth" ? 0.3 : 0.1;
            Title = t.K switch
            {
                Kind.Retro => "Retroreflector: point at the Earth",
                Kind.Station => "Station antenna: point at the Earth",
                Kind.Solar => "Solar panel: unfold and turn to the Sun",
                _ => $"{Of(t.K).Name}: take the cover off and turn to the Sun",
            };
            Help = unfoldFirst ? "Undo the three latches (click each one) and unfold by dragging up." : "Drag to move the sight onto the target; right button: fine adjustment. LOCK.";
        }

        private void Target()
        {
            if (SciWorld.BodyOf(T!) is Celestial b && SciFrames.Sky(b, T!.At, _body) is var (el, yaw)) { _ty = yaw; _te = el; }
        }

        private (string packed, string open) Pics() => T!.K switch
        {
            Kind.Solar => ("solar_packed_front", "solar_top"),
            Kind.Retro => ("retro_packed_front", "retro_front"),
            Kind.SolarWind => ("swind_front", "swind_front"),
            _ => ("station_packed_front", "station_front"),
        };

        public override void Step(ImDrawListPtr dl, float2 o, float2 sz, float2 m, bool down, bool click, float dt)
        {
            if (_phase == 0) Unfold(dl, o, sz, m, down, click);
            else Sight(dl, o, sz, m, down, click, dt);
            SciFx.Steps(dl, o + V(10, 10), new[] { "Unfold", _body == "Earth" ? "Point at the Earth" : "Turn to the Sun" }, _phase);
            _fx.Draw(dl, dt);
        }

        private void Unfold(ImDrawListPtr dl, float2 o, float2 sz, float2 m, bool down, bool click)
        {
            Scene(dl, o, sz, "bg_moon", 160);
            var (packed, open) = Pics();
            float2 floor = o + V(292, 300);
            dl.AddEllipseFilled(floor + V(0, 4), V(170, 16), SciFx.A(SciFx.Ink, 0.55));
            double e = _unfold * _unfold * (3 - 2 * _unfold);
            if (T!.K == Kind.Solar)
            {
                // the panel swings up off the box: drawn squashed by its angle above the packed case
                SciSprites.Draw(dl, packed, floor, 70, 0.5f, 1.0f);
                float h = (float)(220 * Math.Max(0.06, e));
                SciSprites.Draw(dl, open, floor - V(0, 60), h, 0.5f, 1.0f, 0, SciFx.A(SciFx.Paper, 1));
            }
            else
            {
                SciSprites.Draw(dl, packed, floor, 120, 0.5f, 1.0f, 0, SciFx.A(SciFx.Paper, 1 - e));
                SciSprites.Draw(dl, open, floor, 120 + 110 * (float)e, 0.5f, 1.0f, 0, SciFx.A(SciFx.Paper, e));
            }
            for (int i = 0; i < 3; i++)
            {
                float2 l = o + V(160 + i * 132, 320);
                bool free = i < _latches;
                bool next = i == _latches;
                if (next) SciFx.Glow(dl, l, 26, SciFx.Accent, 0.6 + 0.4 * Math.Sin(Clock * 5));
                dl.AddCircleFilled(l, 13, free ? SciFx.Ok : SciFx.Alarm, 24);
                dl.AddCircle(l, 13, SciFx.A(SciFx.Paper, 0.8), 24, 2);
                dl.AddLine(l - V(6, 0), l + V(6, 0), SciFx.Paper, 2.5f);
                if (!free) dl.AddLine(l - V(0, 6), l + V(0, 6), SciFx.Paper, 2.5f);
                if (next && click && Len(m - l) < 30) { _latches++; _fx.Sparks(l, 8, 140); }
            }
            if (_latches >= 3 && down) _unfold = Math.Clamp(_unfold - ImGui.GetIO().MouseDelta.Y / 200.0, 0, 1);
            SciFx.Label(dl, o + V(14, 44), _latches < 3 ? "Undo the red latches (click)" : "Drag up to unfold", SciFx.Paper);
            if (_latches >= 3) SciFx.Gauge(dl, o + V(540, 70), V(20, 200), _unfold, SciFx.Ok, "", true);
            if (_unfold > 0.98)
            {
                _phase = 1;
                Help = "Drag to move the sight onto the target; right button: fine adjustment. LOCK.";
            }
        }

        private void Sight(ImDrawListPtr dl, float2 o, float2 sz, float2 m, bool down, bool click, float dt)
        {
            Target();
            float2 cc = o + V(292, 180);
            float2 d = ImGui.GetIO().MouseDelta;
            bool fine = ImGui.IsMouseDown(ImGuiMouseButton.Right);
            if (down || fine && ImGui.IsWindowHovered())
            {
                double k = fine ? 0.0006 : 0.0022;
                _yaw += d.X * k;
                if (!_turn || T!.K == Kind.Retro) _el = Math.Clamp(_el - d.Y * k, -0.1, 1.5);
            }
            double ey = Math.IEEERemainder(_ty - _yaw, 2 * Math.PI), ee = _te - _el;
            bool panel = T!.K is Kind.Solar or Kind.SolarWind;
            double scale = 600;
            // the view through the sight: the horizon and its stars slide with the aim
            float px = (float)Math.Clamp(-_yaw * 160 % 400, -400, 400), py = (float)Math.Clamp(_el * scale * 0.5, -150, 300);
            SciSprites.Fill(dl, "bg_moon", o + V(-200 + px % 200, -120 + py), o + V(784 + px % 200, 460 + py), new ImColor8(150, 150, 160, 255));
            float2 tgt = cc + V(ey * scale, -ee * scale);
            if (_body == "Earth")
            {
                SciFx.Glow(dl, tgt, 46, new ImColor8(110, 170, 255, 255), 0.9);
                SciSprites.Draw(dl, "earth", tgt, 52);
            }
            else
            {
                SciFx.Glow(dl, tgt, 90, new ImColor8(255, 236, 190, 255), 1.6);
                dl.AddCircleFilled(tgt, 15, new ImColor8(255, 252, 235, 255), 32);
            }
            double errDeg = Math.Sqrt(ey * ey + (panel ? 0 : ee * ee)) * 180 / Math.PI;
            bool locked = errDeg < 3;
            _lockGlow = locked ? Math.Min(1, _lockGlow + dt * 3) : Math.Max(0, _lockGlow - dt * 3);
            // the sight: a dark ring round a clear circle, cross hairs with gaps, a lit lock ring
            dl.AddCircle(cc, 210, SciFx.A(SciFx.Ink, 0.85), 96, 260);
            ImColor8 rc = locked ? SciFx.Ok : SciFx.Accent;
            dl.AddCircle(cc, 86, SciFx.A(rc, 0.9), 96, 2);
            dl.AddCircle(cc, 30 + (float)(6 * Math.Sin(Clock * 4)) * (float)_lockGlow, SciFx.A(rc, 0.7 + 0.3 * _lockGlow), 48, 2);
            foreach (float2 a in new[] { V(1, 0), V(-1, 0), V(0, 1), V(0, -1) })
                dl.AddLine(cc + a * 40, cc + a * 84, SciFx.A(rc, 0.9), 2);
            for (int i = -4; i <= 4; i++) if (i != 0) dl.AddLine(cc + V(i * 18, -4), cc + V(i * 18, 4), SciFx.A(rc, 0.6), 1);
            if (_lockGlow > 0) SciFx.Glow(dl, cc, 70, SciFx.Ok, 0.35 * _lockGlow);
            if (panel) SciFx.Gauge(dl, o + V(20, 300), V(180, 14), Math.Max(0, Math.Cos(ey)) * (_te > -0.005 ? 1 : 0), SciFx.Hot, $"Power {Math.Max(0, Math.Cos(ey)) * 100:0} %");
            SciFx.Chip(dl, o + V(14, 44), locked ? "In the middle!" : $"Error {errDeg:0.0}°", locked ? SciFx.Ok : SciFx.Paper);
            if (_te < 0) SciFx.Chip(dl, o + V(14, 74), _body == "Earth" ? "The Earth is below the horizon" : "The Sun is below the horizon", new ImColor8(255, 200, 80, 255));
            // a hint arrow toward the target when it is out of the sight
            if (Len(tgt - cc) > 90)
            {
                float2 dv = (tgt - cc) * (1 / Len(tgt - cc));
                float2 p = cc + dv * 100, s2 = V(-dv.Y, dv.X);
                dl.AddTriangleFilled(p + dv * 14, p + s2 * 8, p - s2 * 8, SciFx.A(SciFx.Hot, 0.9));
            }
            if (SciFx.Button(dl, o + V(440, 292), V(124, 36), "LOCK", m, click, locked ? SciFx.Ok : SciFx.Accent, locked, Clock))
            {
                double q = panel ? (Math.Abs(ey) < 0.17 ? 1 : Math.Max(0, Math.Cos(ey))) : errDeg < 3 ? 1 : Math.Clamp(1 - (errDeg - 3) / 12.0, 0, 1);
                End(q, q > 0.8 ? "Aimed." : q > 0.4 ? "Aimed with some error." : "Badly aimed: it will hardly work.");
            }
        }

        public override void Finish()
        {
            T!.Deployed = true;
            T.AimEl = _el;
            if (T.K == Kind.Station)
            {
                T.AimYaw = _yaw;
                T.Quality = Math.Max(0.2, Q);
                SciWorld.Say($"Central station ready: antenna on the Earth ({Q * 100:0} %). Connect the experiments and the RTG to its sockets.");
                return;
            }
            T.AimYaw = _yaw;
            T.Quality = T.K is Kind.Solar or Kind.SolarWind ? 1 : Q;
            SciWorld.TurnFront(T, _yaw);
            SciWorld.Say(T.K switch
            {
                Kind.Retro => $"Retroreflector aimed ({Q * 100:0} %): the observatories on Earth can measure now.",
                Kind.Solar => "Panel unfolded and facing the Sun: connect it to the station. On the Moon the Sun moves round: turn it again every few days.",
                _ => "Spectrometer open and turned: connect it to the station.",
            });
        }
    }

    // =================================================================== MAGNETOMETER BOOMS
    public sealed class Booms : Mini
    {
        private readonly double[] _ang = new double[3];
        private int _drag = -1;
        private double _speed;
        private int _bounces;
        private readonly SciFx.Particles _fx = new();

        public Booms(Thing t)
        {
            T = t;
            Title = "Magnetometer: unfold the arms";
            Help = "Drag the tip of each arm to its stop (the green mark). Gently at the end. Then LOCK.";
        }

        public override void Step(ImDrawListPtr dl, float2 o, float2 sz, float2 m, bool down, bool click, float dt)
        {
            Scene(dl, o, sz, "bg_ground_top", 115);
            SciFx.Steps(dl, o + V(10, 10), new[] { "Unfold the three arms" }, 0);
            float2 c = o + V(270, 195);
            float armH = 22, armW = armH * SciSprites.Aspect("magneto_arm");
            const float hingeU = 0.075f;
            for (int i = 0; i < 3; i++)
            {
                double deployed = -Math.PI / 2 + i * 2 * Math.PI / 3;       // the arm's final direction
                double folded = deployed + 2.4;                               // swung back along the body
                double a = folded + (deployed - folded) * _ang[i];
                float2 root = c + V(Math.Cos(deployed + 0.5) * 34, Math.Sin(deployed + 0.5) * 34);
                // the target: a faint arm where it must end, a lit stop
                SciSprites.Draw(dl, "magneto_arm", root, armH, hingeU, 0.5f, (float)deployed, SciFx.A(SciFx.Paper, 0.22));
                float2 stop = root + V(Math.Cos(deployed) * armW * 0.86, Math.Sin(deployed) * armW * 0.86);
                SciFx.Glow(dl, stop, 18, _ang[i] > 0.999 ? SciFx.Ok : SciFx.Accent, 0.6);
                float2 tip = root + V(Math.Cos(a) * armW * 0.86, Math.Sin(a) * armW * 0.86);
                dl.AddLine(root + V(4, 6), tip + V(4, 6), SciFx.A(SciFx.Ink, 0.45), 10);
                SciSprites.Draw(dl, "magneto_arm", root, armH, hingeU, 0.5f, (float)a);
                bool overTip = Len(m - tip) < 34;
                if (_ang[i] < 0.999 && (overTip || _drag == i)) SciFx.Glow(dl, tip, 24, SciFx.Accent, 0.9);
                if (click && overTip && _ang[i] < 0.999) _drag = i;
                SciFx.Chip(dl, o + V(400, 70 + i * 40), _ang[i] > 0.999 ? $"Arm {i + 1}: locked" : $"Arm {i + 1}: {_ang[i] * 100:0} %", _ang[i] > 0.999 ? SciFx.Ok : SciFx.Paper);
            }
            SciSprites.Draw(dl, "magneto_body", c, 120);
            if (!down) _drag = -1;
            if (_drag >= 0)
            {
                // the arm follows the mouse's angle round the body
                double deployed = -Math.PI / 2 + _drag * 2 * Math.PI / 3, folded = deployed + 2.4;
                double am = Math.Atan2(m.Y - c.Y, m.X - c.X);
                double rel = Math.IEEERemainder(am - folded, 2 * Math.PI) / (deployed - folded);
                double before = _ang[_drag];
                _ang[_drag] = Math.Clamp(rel, Math.Max(0, before - 0.2), Math.Min(1, before + 0.2));
                _speed = (_ang[_drag] - before) / Math.Max(dt, 1e-3);
                if (_ang[_drag] >= 1)
                {
                    float2 root = c + V(Math.Cos(deployed + 0.5) * 34, Math.Sin(deployed + 0.5) * 34);
                    float2 tip = root + V(Math.Cos(deployed) * armW * 0.86, Math.Sin(deployed) * armW * 0.86);
                    if (_speed > 5.0) { _ang[_drag] = 0.8; _bounces++; _fx.Sparks(tip, 10, 150); SciWorld.Say("It bounced off the stop! Gentler at the end."); }
                    else _fx.Sparks(tip, 6, 90);
                    _drag = -1;
                }
            }
            if (_bounces > 0) SciFx.Chip(dl, o + V(400, 200), $"Bounces: {_bounces}", new ImColor8(255, 200, 80, 255));
            bool all = _ang.All(x => x >= 0.999);
            if (all && SciFx.Button(dl, o + V(420, 290), V(140, 36), "LOCK", m, click, SciFx.Ok, true, Clock))
                End(Math.Max(0.6, 1 - 0.1 * _bounces), "Arms out. Now calibrate it (stay 15 m away for a minute).");
            _fx.Draw(dl, dt);
        }

        public override void Finish()
        {
            T!.Deployed = true;
            T.Quality = Q;
            T.Calibrated = false;
            T.CalibS = 60;
            SciWorld.Say("Magnetometer deployed: connect it and stay more than 15 m away for a minute so it calibrates (the suit has metal in it).");
        }
    }

    // =================================================================== LEAF: water, light, seeds
    public sealed class Plants : Mini
    {
        private double _fill, _valveSpin;
        private bool _light;
        private readonly double[] _seeds = new double[3];        // 0 not sown, then growing to 1
        private readonly SciFx.Particles _fx = new();

        public Plants(Thing t)
        {
            T = t;
            _fill = t.Water;
            Title = "Plant chamber: water, light and seeds";
            Help = "Hold the valve wheel down until the green band; turn the light on and sow the three pots (click).";
        }

        public override void Step(ImDrawListPtr dl, float2 o, float2 sz, float2 m, bool down, bool click, float dt)
        {
            Scene(dl, o, sz, "bg_moon", 120);
            int stepNow = _fill < 0.8 ? 0 : !_light ? 1 : _seeds.Any(s => s <= 0) ? 2 : 3;
            SciFx.Steps(dl, o + V(10, 10), new[] { "Water", "Light", "Seeds" }, stepNow);
            // the chamber; its light on: a warm glow inside the dome
            float2 ch = o + V(250, 300);
            dl.AddEllipseFilled(ch + V(0, 4), V(140, 14), SciFx.A(SciFx.Ink, 0.6));
            if (_light) SciFx.Glow(dl, ch - V(0, 170), 130, new ImColor8(255, 230, 170, 255), 0.9 + 0.1 * Math.Sin(Clock * 2));
            SciSprites.Draw(dl, "leaf_front", ch, 240, 0.5f, 1.0f);
            // the three pots in front of it
            for (int i = 0; i < 3; i++)
            {
                float2 p = o + V(150 + i * 100, 312);
                if (_seeds[i] > 0) _seeds[i] = Math.Min(1, _seeds[i] + dt * 0.8);
                bool over = Len(m - p) < 34;
                if (_seeds[i] <= 0 && over) SciFx.Glow(dl, p, 30, SciFx.Accent, 0.8);
                dl.AddEllipseFilled(p, V(30, 11), new ImColor8(70, 52, 36, 255));
                dl.AddEllipse(p, V(30, 11), SciFx.A(SciFx.Paper, 0.5), 0, 24, 1.5f);
                if (_seeds[i] > 0)
                {
                    float g = (float)_seeds[i];
                    dl.AddLine(p, p - V(0, 26 * g), new ImColor8(70, 160, 70, 255), 2.5f);
                    dl.AddTriangleFilled(p - V(0, 22 * g), p - V(14 * g, 30 * g), p - V(2, 28 * g), new ImColor8(90, 200, 90, 255));
                    dl.AddTriangleFilled(p - V(0, 20 * g), p + V(14 * g, -28 * g), p + V(2, -26 * g), new ImColor8(80, 190, 80, 255));
                }
                if (click && over && _seeds[i] <= 0) { _seeds[i] = 0.01; _fx.Dust(p, 6, 40); }
            }
            // the water tank: glass, the water's surface waving, the green band where it should be
            float2 ta = o + V(440, 60), tb = o + V(490, 280);
            float th = tb.Y - ta.Y;
            dl.AddRectFilled(ta - V(3, 3), tb + V(3, 3), SciFx.A(SciFx.Ink, 0.8), 8);
            dl.AddRectFilled(ta, tb, new ImColor8(26, 34, 44, 230), 6);
            float gy0 = tb.Y - th * 1.0f / 1.15f, gy1 = tb.Y - th * 0.8f / 1.15f;
            dl.AddRectFilled(V(ta.X - 8, gy0), V(tb.X + 8, gy1), SciFx.A(SciFx.Ok, 0.25), 3);
            dl.AddRect(V(ta.X - 8, gy0), V(tb.X + 8, gy1), SciFx.A(SciFx.Ok, 0.9), 3, ImDrawFlags.None, 1.5f);
            float wy = tb.Y - th * (float)Math.Min(_fill, 1.15) / 1.15f;
            for (int x = 0; x < 50; x += 2)
            {
                float y = wy + (float)(Math.Sin(Clock * 4 + x * 0.25) * 2);
                dl.AddRectFilledMultiColor(V(ta.X + x, y), V(ta.X + x + 2, tb.Y), new ImColor8(90, 170, 255, 235), new ImColor8(90, 170, 255, 235),
                                           new ImColor8(30, 90, 200, 235), new ImColor8(30, 90, 200, 235));
            }
            dl.AddRectFilledMultiColor(ta + V(3, 3), V(ta.X + 14, tb.Y - 3), SciFx.A(SciFx.Paper, 0.25), SciFx.A(SciFx.Paper, 0.0), SciFx.A(SciFx.Paper, 0.0), SciFx.A(SciFx.Paper, 0.25));
            dl.AddRect(ta, tb, SciFx.A(SciFx.Paper, 0.45), 6, ImDrawFlags.None, 1.2f);
            SciFx.Label(dl, V(ta.X - 6, tb.Y + 6), $"{_fill * 100:0} %", _fill > 1.0 ? SciFx.Alarm : _fill >= 0.8 ? SciFx.Ok : SciFx.Paper);
            // the valve wheel: held, it turns and the water flows
            float2 valve = o + V(530, 170);
            bool onValve = Len(m - valve) < 32;
            if (onValve && down) { _fill += dt * 0.18; _valveSpin += dt * 6; if (Clock % 0.1 < dt) _fx.Dust(V(465, 0) + V(o.X, wy), 1, 20); }
            if (onValve) SciFx.Glow(dl, valve, 34, SciFx.Accent, 0.6);
            dl.AddCircle(valve, 24, new ImColor8(200, 60, 50, 255), 32, 6);
            for (int k = 0; k < 4; k++)
            {
                double a = _valveSpin + k * Math.PI / 2;
                dl.AddLine(valve, valve + V(Math.Cos(a) * 22, Math.Sin(a) * 22), new ImColor8(200, 60, 50, 255), 4);
            }
            dl.AddCircleFilled(valve, 6, SciFx.Paper, 16);
            SciFx.Label(dl, valve + V(-22, 30), "valve", SciFx.Muted);
            if (SciFx.Button(dl, o + V(14, 60), V(110, 32), _light ? "LIGHT: ON" : "LIGHT: OFF", m, click, _light ? new ImColor8(240, 200, 90, 255) : SciFx.Accent, !_light && _fill >= 0.8, Clock))
                _light = !_light;
            if (_light && _seeds.All(x => x > 0) && _fill >= 0.5 && SciFx.Button(dl, o + V(14, 100), V(110, 32), "CLOSE", m, click, SciFx.Ok, true, Clock))
            {
                double q = _fill > 1.0 ? Math.Max(0.3, 1 - (_fill - 1) * 4) : Math.Min(1, _fill / 0.8);
                End(q, _fill > 1.0 ? "Too much water: something is waterlogged." : "Sown: now wait for them to grow (about 7 days).");
            }
            _fx.Draw(dl, dt);
        }

        public override void Finish()
        {
            T!.Deployed = true;
            T.Quality = Q;
            T.Water = Math.Min(1, _fill);
            SciWorld.Say("Plant chamber running: connect it to the station (25 W of light and heat). Top up the water every few days.");
        }
    }

    // =================================================================== CENTRAL STATION: latches, shade, mast, switches, then the dish
    public sealed class StationSetup : Mini
    {
        private int _step;
        private double _shade, _mast;
        private readonly bool[] _sw = new bool[4];
        private static readonly string[] Sw = { "BAT", "PWR", "TX", "EXP" };
        private int _latchMask, _wrong;
        private readonly SciFx.Particles _fx = new();

        public StationSetup(Thing t)
        {
            T = t;
            Title = "Central station: deploy";
            Help = "Undo the 4 latches, raise the sunshade, put the mast up and switch on BAT, PWR, TX and EXP in order.";
        }

        public override void Step(ImDrawListPtr dl, float2 o, float2 sz, float2 m, bool down, bool click, float dt)
        {
            Scene(dl, o, sz, "bg_moon", 150);
            SciFx.Steps(dl, o + V(10, 10), new[] { "Latches", "Sunshade", "Mast", "Switch on" }, _step);
            float2 floor = o + V(220, 315);
            dl.AddEllipseFilled(floor + V(0, 4), V(160, 15), SciFx.A(SciFx.Ink, 0.55));
            double e = Math.Min(1, _shade * 0.5 + _mast * 0.5);
            SciSprites.Draw(dl, "station_packed_front", floor, 150, 0.5f, 1.0f, 0, SciFx.A(SciFx.Paper, 1 - e));
            SciSprites.Draw(dl, "station_front", floor, 150 + 90 * (float)e, 0.5f, 1.0f, 0, SciFx.A(SciFx.Paper, e));
            if (_step == 0)
            {
                for (int i = 0; i < 4; i++)
                {
                    float2 l = floor + V(i < 2 ? -128 : 128, i % 2 == 0 ? -120 : -40);
                    bool open = (_latchMask & (1 << i)) != 0;
                    if (!open) SciFx.Glow(dl, l, 24, SciFx.Alarm, 0.5 + 0.3 * Math.Sin(Clock * 5 + i));
                    dl.AddCircleFilled(l, 12, open ? SciFx.Ok : SciFx.Alarm, 24);
                    dl.AddCircle(l, 12, SciFx.Paper, 24, 2);
                    if (click && Len(m - l) < 28 && !open) { _latchMask |= 1 << i; _fx.Sparks(l, 6, 120); }
                }
                if (_latchMask == 15) _step = 1;
                SciFx.Label(dl, o + V(400, 80), "Click the red latches", SciFx.Paper);
            }
            else if (_step == 1)
            {
                SciFx.Label(dl, o + V(400, 80), "Drag up:", SciFx.Paper);
                SciFx.Label(dl, o + V(400, 100), "the sunshade rises", SciFx.Muted);
                if (down) _shade = Math.Clamp(_shade - ImGui.GetIO().MouseDelta.Y / 140.0, 0, 1);
                SciFx.Gauge(dl, o + V(540, 70), V(20, 200), _shade, SciFx.Ok, "", true);
                if (_shade >= 1) _step = 2;
            }
            else if (_step == 2)
            {
                SciFx.Label(dl, o + V(400, 80), "Drag up:", SciFx.Paper);
                SciFx.Label(dl, o + V(400, 100), "the mast goes up", SciFx.Muted);
                if (down) _mast = Math.Clamp(_mast - ImGui.GetIO().MouseDelta.Y / 140.0, 0, 1);
                SciFx.Gauge(dl, o + V(540, 70), V(20, 200), _mast, SciFx.Ok, "", true);
                if (_mast >= 1) _step = 3;
            }
            else
            {
                // the switch panel, close up on the right
                float2 pa = o + V(380, 70), pb = o + V(570, 250);
                dl.AddRectFilled(pa + V(4, 6), pb + V(4, 6), SciFx.A(SciFx.Ink, 0.6), 10);
                dl.AddRectFilledMultiColor(pa, pb, new ImColor8(70, 74, 82, 255), new ImColor8(70, 74, 82, 255), new ImColor8(40, 43, 50, 255), new ImColor8(40, 43, 50, 255));
                dl.AddRect(pa, pb, SciFx.A(SciFx.Paper, 0.5), 10, ImDrawFlags.None, 1.5f);
                SciFx.Label(dl, pa + V(12, 8), "In order: BAT, PWR, TX, EXP", SciFx.Muted);
                int next = Array.IndexOf(_sw, false);
                for (int i = 0; i < 4; i++)
                {
                    float2 s = pa + V(30 + i * 44, 95);
                    bool on = _sw[i];
                    dl.AddCircleFilled(s - V(0, 44), 6, on ? SciFx.Ok : new ImColor8(60, 30, 30, 255), 16);
                    if (on) SciFx.Glow(dl, s - V(0, 44), 14, SciFx.Ok, 0.8);
                    dl.AddRectFilled(s - V(11, 22), s + V(11, 22), new ImColor8(24, 26, 30, 255), 4);
                    float2 tip = s + V(0, on ? -18 : 18);
                    dl.AddLine(s, tip, new ImColor8(210, 214, 220, 255), 5);
                    dl.AddCircleFilled(tip, 5, SciFx.Paper, 12);
                    if (i == next) SciFx.GlowRect(dl, s - V(11, 22), s + V(11, 22), 8, SciFx.Accent, 0.5 + 0.4 * Math.Sin(Clock * 5));
                    dl.AddText(s + V(-12, 30), on ? SciFx.Ok : SciFx.Muted, Sw[i]);
                    if (click && Math.Abs(m.X - s.X) < 18 && Math.Abs(m.Y - s.Y) < 30)
                    {
                        if (i == next) { _sw[i] = true; _fx.Sparks(s - V(0, 44), 5, 80); }
                        else if (!_sw[i]) { _wrong++; SciWorld.Say("Not that one yet! The order matters (overload)."); }
                    }
                }
                if (_sw.All(x => x)) End(Math.Max(0.8, 1 - 0.05 * _wrong), "Station on. Now point the antenna at the Earth.");
            }
            _fx.Draw(dl, dt);
        }

        public override void Finish()
        {
            SciWorld.Say("Station deployed: point its antenna.");
            Start(new Aim(T!, "Earth", false), K, Spot);
        }
    }

    // =================================================================== DRILL (a bore hole for the heat flow probes)
    public sealed class Drill : Mini
    {
        private readonly Thing _hf;
        private readonly double3 _at;
        private double _depth, _torque, _stuckS, _stemDepth = 0.5;
        private bool _needStem, _stuck;
        private readonly double[] _rocks;
        private readonly float[] _rockX;
        private readonly SciFx.Particles _fx = new();

        public Drill(Thing heatflow, double3 at)
        {
            _hf = heatflow;
            _at = at;
            T = heatflow;
            var r = new Random((int)(at.X * 1000) ^ (int)(at.Y * 1000));
            _rocks = Enumerable.Range(0, 3).Select(_ => 0.3 + r.NextDouble() * 2.0).ToArray();
            _rockX = Enumerable.Range(0, 3).Select(_ => (float)(r.NextDouble() * 16 - 8)).ToArray();
            Title = "Drill: hole for the heat probe";
            Help = "Hold to drill. If the needle gets to the red, let go for a moment. Add a rod every 50 cm. Goal: 2.5 m.";
        }

        public override void Pose(double3 at)
        {
            const double KS = SciCatalog.KS;
            double sink = Math.Min(_depth, 0.55) * KS;
            SciArms.Set(K, at + new double3(-0.20 * KS, -0.02, 0.86 * KS - sink), at + new double3(0.20 * KS, -0.02, 0.86 * KS - sink), new double3(-1, 0, 0), new double3(1, 0, 0));
            SciDraw.ExtraOf = K;
            SciDraw.ExtraKitten.Clear();
            double shake = _torque > 0.1 ? Math.Sin(Clock * 60) * 0.004 * _torque : 0;
            SciDraw.ExtraKitten.Add((SciGeo.Drill, double4x4.CreateTranslation(at + new double3(shake, 0, -sink))));
        }

        public override void Step(ImDrawListPtr dl, float2 o, float2 sz, float2 m, bool down, bool click, float dt)
        {
            Scene(dl, o, sz, "bg_soil", 175, 0.45);
            SciFx.Steps(dl, o + V(10, 10), new[] { $"Drill ({_depth:0.0} of 2.5 m)" }, 0);
            float surf = o.Y + 0.215f * sz.Y, pxm = (o.Y + sz.Y - 12 - surf) / 2.5f;
            float hx = o.X + 220;
            bool inRock = _rocks.Any(rd => Math.Abs(rd - _depth) < 0.08);
            double resist = 0.30 + _depth * 0.10 + (inRock ? 0.45 : 0);
            // the stones in the way, the hole so far, the stem in it
            for (int i = 0; i < 3; i++)
            {
                float2 rp = V(hx + _rockX[i], surf + (float)_rocks[i] * pxm);
                if (_depth > _rocks[i] + 0.08) continue;
                SciSprites.Draw(dl, i % 2 == 0 ? "rock_basalt_top" : "rock_breccia_top", rp, 34, angle: i * 1.3f);
            }
            float dy = (float)(_depth * pxm);
            dl.AddRectFilled(V(hx - 9, surf), V(hx + 9, surf + dy), new ImColor8(14, 12, 10, 235), 3);
            float shake = _torque > 0.1 && down ? (float)(Math.Sin(Clock * 80) * 2 * _torque) : 0;
            for (float y = surf - 60; y < surf + dy; y += 24)
            {
                dl.AddRectFilledMultiColor(V(hx - 4 + shake, y), V(hx + 4 + shake, Math.Min(y + 22, surf + dy)), new ImColor8(210, 212, 205, 255),
                                           new ImColor8(250, 250, 245, 255), new ImColor8(250, 250, 245, 255), new ImColor8(210, 212, 205, 255));
                dl.AddLine(V(hx - 5 + shake, y), V(hx + 5 + shake, y), new ImColor8(120, 120, 120, 255), 2);
            }
            // the drill on top of the stem, its shadow on the ground
            dl.AddEllipseFilled(V(hx + 10, surf + 2), V(40, 6), SciFx.A(SciFx.Ink, 0.6));
            float drillH = 150;
            SciSprites.Draw(dl, "drill_side", V(hx + shake, surf - 60), drillH, 0.5f, 1.0f);
            if (down && !_stuck && !_needStem && Clock % 0.06 < dt) _fx.Dust(V(hx, surf), 2, 90);
            if (_needStem)
            {
                SciFx.Chip(dl, o + V(14, 44), "Rod all the way in: add another", new ImColor8(255, 200, 80, 255));
                if (SciFx.Button(dl, o + V(380, 230), V(180, 38), "ADD A ROD", m, click, SciFx.Hot, true, Clock)) { _needStem = false; _stemDepth += 0.5; }
            }
            else if (_stuck)
            {
                _stuckS -= dt;
                SciFx.Chip(dl, o + V(14, 44), "Stuck! Let go for a moment...", SciFx.Alarm);
                if (down) _stuckS = Math.Max(_stuckS, 0.5);
                if (_stuckS <= 0) _stuck = false;
            }
            else if (down)
            {
                _torque += (resist - _torque) * Math.Min(1, dt * 3);
                if (_torque > 0.97) { _stuck = true; _stuckS = 0.8; _fx.Sparks(V(hx, surf + dy), 12, 160); }
                else _depth = Math.Min(Math.Min(2.5, _stemDepth), _depth + dt * 0.14 / resist);
                if (_depth >= _stemDepth - 1e-6 && _depth < 2.5) _needStem = true;
            }
            else _torque *= Math.Max(0, 1 - dt * 3);
            Dial(dl, o + V(470, 110), 62, _torque, "TORQUE");
            SciFx.Gauge(dl, o + V(380, 300), V(180, 14), _depth / 2.5, SciFx.Ok, $"Depth {_depth:0.00} m");
            if (_depth >= 2.5) End(1, "A 2.5 m hole. The heat probe is in.");
            else if (_depth > 1.0 && !_needStem && SciFx.Button(dl, o + V(380, 196), V(180, 30), "STOP HERE (shallower)", m, click, new ImColor8(120, 130, 145, 255)))
                End(_depth / 2.5, $"A {_depth:0.0} m hole: the probe will measure worse.");
            _fx.Draw(dl, dt);
        }

        public override void Finish()
        {
            if (_hf.Holes.Count >= 2) { SciWorld.Say("The heat flow experiment already has its two holes."); return; }
            _hf.Holes.Add(_at);
            _hf.Deployed = true;
            _hf.Quality = Math.Max(_hf.Quality, Q);
            SciWorld.Say($"Probe {_hf.Holes.Count}/2 in its hole. {(_hf.Holes.Count < 2 ? "Make the second one a few metres away." : "Both in: connect the heat flow experiment to the station.")}");
        }
    }

    /// <summary>A round dial (torque, force): a dark face, green / amber / red arcs, the needle.</summary>
    private static void Dial(ImDrawListPtr dl, float2 c, float r, double f, string label)
    {
        dl.AddCircleFilled(c + V(3, 4), r + 4, SciFx.A(SciFx.Ink, 0.6), 48);
        dl.AddCircleFilled(c, r + 4, new ImColor8(70, 74, 82, 255), 48);
        dl.AddCircleFilled(c, r, new ImColor8(18, 22, 28, 255), 48);
        float a0 = MathF.PI * 0.75f, span = MathF.PI * 1.5f;
        (double from, double to, ImColor8 col)[] arcs = { (0, 0.6, SciFx.Ok), (0.6, 0.85, new ImColor8(255, 200, 80, 255)), (0.85, 1, SciFx.Alarm) };
        foreach (var (from, to, col) in arcs)
        {
            dl.PathArcTo(c, r - 8, a0 + span * (float)from, a0 + span * (float)to, 24);
            dl.PathStroke(col, ImDrawFlags.None, 6);
        }
        double fa = a0 + span * Math.Clamp(f, 0, 1);
        float2 tip = c + V(Math.Cos(fa) * (r - 14), Math.Sin(fa) * (r - 14));
        dl.AddLine(c, tip, new ImColor8(255, 255, 255, 255), 3);
        dl.AddCircleFilled(c, 6, new ImColor8(200, 206, 214, 255), 16);
        float2 ts = ImGui.CalcTextSize(label);
        dl.AddText(c + V(-ts.X / 2, r * 0.35f), SciFx.Muted, label);
    }

    // =================================================================== CORE TUBE with the hammer: rhythm, then pull it out
    public sealed class Hammer : Mini
    {
        private double _phaseT, _depth, _pull, _lost, _hitT, _swing;
        private int _bad;
        private bool _pulling;
        private string _last = "";
        private double _lastT = -9;
        private readonly SciFx.Particles _fx = new();

        public Hammer(Thing tube)
        {
            T = tube;
            _depth = tube.Depth;
            Title = "Core tube: drive it with the hammer";
            Help = "Hit (click) when the needle goes through the green zone. Goal: 34 cm. Then pull it out upwards.";
        }

        public override void Pose(double3 at)
        {
            const double KS = SciCatalog.KS;
            double lift = Math.Max(0, _swing);
            double top = (0.38 - _depth) * KS;
            SciArms.Set(K, at + new double3(-0.03, -0.02, top), at + new double3(0.04, -0.04, top + 0.02 + lift * 0.12), new double3(0, 0, -1), new double3(0, 1, 0));
            SciDraw.ExtraOf = K;
            SciDraw.ExtraKitten.Clear();
            SciDraw.ExtraKitten.Add((SciGeo.Hammer, double4x4.CreateFromQuaternion(doubleQuat.CreateFromAxisAngle(new double3(1, 0, 0), -1.2 + lift))
                                                   * double4x4.CreateTranslation(at + new double3(0.04, -0.04, top + 0.02 + lift * 0.12))));
            _swing = Math.Max(-0.2, _swing - 0.08);
        }

        public override void Step(ImDrawListPtr dl, float2 o, float2 sz, float2 m, bool down, bool click, float dt)
        {
            Scene(dl, o, sz, "bg_soil", 175, 0.45);
            SciFx.Steps(dl, o + V(10, 10), new[] { "Drive", "Pull out" }, _pulling ? 1 : 0);
            float surf = o.Y + 0.215f * sz.Y;
            const float PxM = 420;
            float hx = o.X + 180;
            float tubeL = 0.38f * PxM, tubeW = 26;
            float topY = surf - (float)((0.38 - _depth) * PxM) - (float)(_pull * 0.40 * PxM);
            // the tube, its buried part darkened behind the soil line
            float2 ta = V(hx - tubeW / 2, topY), tb = V(hx + tubeW / 2, topY + tubeL);
            dl.AddRectFilledMultiColor(ta, tb, new ImColor8(170, 174, 182, 255), new ImColor8(235, 238, 242, 255), new ImColor8(235, 238, 242, 255), new ImColor8(170, 174, 182, 255));
            for (int i = 1; i < 8; i++) dl.AddLine(V(ta.X, ta.Y + i * tubeL / 8), V(tb.X, ta.Y + i * tubeL / 8), SciFx.A(SciFx.Ink, 0.35), 1);
            dl.AddRectFilled(V(ta.X - 4, ta.Y - 10), V(tb.X + 4, ta.Y + 4), new ImColor8(120, 124, 132, 255), 3);      // the anvil cap
            if (tb.Y > surf) dl.AddRectFilled(V(ta.X, surf), V(tb.X, Math.Min(tb.Y, o.Y + sz.Y)), SciFx.A(new ImColor8(40, 34, 28, 255), 0.55));
            dl.AddRect(ta, tb, SciFx.A(SciFx.Ink, 0.7), 2, ImDrawFlags.None, 1.2f);
            if (!_pulling)
            {
                // the hammer swings down on each click
                _hitT = Math.Max(0, _hitT - dt * 4);
                float ang = -1.1f + (float)(1 - _hitT) * 0.0f + (float)(_hitT * _hitT) * -0.0f;
                float swing = _hitT > 0 ? (float)(-0.2 + (1 - _hitT) * 1.3) : 1.1f;
                SciSprites.Draw(dl, "hammer_side", V(hx + 90, ta.Y - 8), 150, 0.5f, 0.12f, -swing - ang * 0);
                _phaseT += dt * 1.0;
                double x = (Math.Sin(_phaseT * Math.PI) + 1) / 2;
                // the rhythm meter: an arc, a green middle, a swinging needle
                float2 mc = o + V(440, 190);
                float r = 92;
                dl.PathArcTo(mc, r, MathF.PI * 1.1f, MathF.PI * 1.9f, 40);
                dl.PathStroke(SciFx.A(SciFx.Alarm, 0.7), ImDrawFlags.None, 16);
                dl.PathArcTo(mc, r, MathF.PI * (1.1f + 0.8f * 0.3f), MathF.PI * (1.1f + 0.8f * 0.7f), 30);
                dl.PathStroke(SciFx.Ok, ImDrawFlags.None, 16);
                double na = Math.PI * (1.1 + 0.8 * x);
                dl.AddLine(mc, mc + V(Math.Cos(na) * (r + 12), Math.Sin(na) * (r + 12)), SciFx.Paper, 3);
                dl.AddCircleFilled(mc, 7, SciFx.Paper, 16);
                if (click && m.Y > o.Y && m.Y < o.Y + sz.Y)
                {
                    _swing = 1.0;
                    _hitT = 1;
                    bool good = x > 0.3 && x < 0.7;
                    double hit = good ? 0.05 : 0.02;
                    if (!good) _bad++;
                    _depth = Math.Min(0.34, _depth + hit / (1 + _depth * 4));
                    _fx.Dust(V(hx, surf), good ? 10 : 4, 110);
                    _fx.Sparks(V(hx, ta.Y - 6), good ? 6 : 2, 140);
                    _last = good ? "Good hit!" : "Off the beat";
                    _lastT = Clock;
                    if (_bad >= 8) { End(0.5, "Tube a bit bent: a short core comes out."); return; }
                }
                if (Clock - _lastT < 0.8) SciFx.Chip(dl, o + V(380, 100), _last, _last.StartsWith("Good") ? SciFx.Ok : new ImColor8(255, 200, 80, 255));
                SciFx.Gauge(dl, o + V(360, 300), V(200, 14), _depth / 0.34, SciFx.Ok, $"Driven {_depth * 100:0} of 34 cm");
                if (_depth >= 0.335 || _depth > 0.15 && SciFx.Button(dl, o + V(380, 250), V(180, 30), "PULL IT OUT NOW", m, click, new ImColor8(120, 130, 145, 255)))
                { _pulling = true; Help = "Pull up (drag) to take the tube out with its core."; }
            }
            else
            {
                if (down)
                {
                    double v = -ImGui.GetIO().MouseDelta.Y / 260.0;
                    if (v / Math.Max(dt, 1e-3) > 2.5) { _lost += 0.03; _fx.Dust(V(hx, tb.Y), 3, 40); }
                    _pull = Math.Clamp(_pull + Math.Max(0, v), 0, 1);
                }
                SciFx.Label(dl, o + V(380, 160), "Drag up", SciFx.Paper);
                SciFx.Gauge(dl, o + V(540, 70), V(20, 200), _pull, SciFx.Ok, "", true);
                if (_pull >= 1) End(Math.Clamp(1 - _lost - 0.05 * _bad, 0.5, 1), $"A {_depth * 100:0} cm core with its layers.");
            }
            _fx.Draw(dl, dt);
        }

        public override void Finish()
        {
            if (SciWorld.BodyOf(T!) is not Celestial b) return;
            double kg = _depth * 2.0 * Math.Max(0.4, Q);
            Sample s = SciWorld.NewSample(Rock.Core, kg, b, T!.At, 0.6 + 0.4 * Q, K.Id);
            T.InGround = false;
            T.Depth = 0;
            SciWorld.Things.Remove(T);
            SciWorld.Say($"Core no. {s.No}: {kg:0.00} kg in the bag. Put it in a sample box.");
        }
    }

    // =================================================================== SCOOP: regolith into a bag
    public sealed class Scoop : Mini
    {
        private double _fill, _spill, _lift;
        private int _phase;
        private readonly bool _icy;
        private readonly SciFx.Particles _fx = new();

        public Scoop(bool icy)
        {
            _icy = icy;
            Title = $"Scoop: regolith sample{(icy ? " (icy)" : "")}";
            Help = "Drag the scoop from side to side along the strip of ground to fill it; then lift it to the bag.";
        }

        public override void Step(ImDrawListPtr dl, float2 o, float2 sz, float2 m, bool down, bool click, float dt)
        {
            Scene(dl, o, sz, "bg_moon", 165);
            SciFx.Steps(dl, o + V(10, 10), new[] { "Fill the scoop", "Into the bag" }, _phase);
            float2 d = ImGui.GetIO().MouseDelta;
            float gy = o.Y + 250;
            // the band to dig in
            dl.AddRectFilledMultiColor(V(o.X, gy), V(o.X + sz.X, gy + 40), SciFx.A(SciFx.Ink, 0.0), SciFx.A(SciFx.Ink, 0.0), SciFx.A(SciFx.Ok, 0.18), SciFx.A(SciFx.Ok, 0.18));
            dl.AddLine(V(o.X, gy), V(o.X + sz.X, gy), SciFx.A(SciFx.Ok, 0.6), 1.5f);
            float2 bag = o + V(500, 120);
            SciSprites.Draw(dl, "sample_bag", bag, 80);
            float scoopH = 260;
            if (_phase == 0)
            {
                float sx = Math.Clamp(m.X, o.X + 30, o.X + sz.X - 120), sy = Math.Clamp(m.Y, o.Y + 80, gy + 30);
                bool inBand = m.Y > gy - 6 && m.Y < gy + 44;
                if (down && inBand)
                {
                    _fill = Math.Min(1.2, _fill + Math.Abs(d.X) / 1000.0);
                    if (Math.Abs(d.X) > 2 && Clock % 0.05 < dt) _fx.Dust(V(sx, gy + 8), 2, 80);
                }
                float2 head = V(sx, sy);
                SciSprites.Draw(dl, "scoop_side", head, scoopH, 0.5f, 0.95f, 0.5f);
                Pile(dl, head, _fill);
                SciFx.Gauge(dl, o + V(380, 300), V(180, 14), _fill / 1.2, _fill > 1 ? new ImColor8(255, 200, 80, 255) : SciFx.Ok, $"Scoop {Math.Min(_fill, 1) * 100:0} %");
                if (_fill >= 0.8 && SciFx.Button(dl, o + V(380, 60), V(180, 34), "LIFT TO THE BAG", m, click, SciFx.Ok, true, Clock))
                { _phase = 1; Help = "Drag up gently: hard pulls spill some regolith."; }
            }
            else
            {
                if (down)
                {
                    double v = -d.Y;
                    if (Math.Abs(d.X) > 45 || v > 50) { _spill += 0.01; _fx.Dust(V(o.X + 120 + (float)_lift * 360, gy - (float)_lift * 140), 4, 60); }
                    _lift = Math.Clamp(_lift + Math.Max(0, v) / 160.0, 0, 1);
                }
                float2 head = V(o.X + 120 + (float)_lift * 330, gy - (float)_lift * 120);
                SciSprites.Draw(dl, "scoop_side", head, scoopH, 0.5f, 0.95f, 0.5f - (float)_lift * 0.4f);
                Pile(dl, head, _fill * (1 - _spill));
                if (_lift > 0.9) SciFx.Glow(dl, bag, 50, SciFx.Ok, 0.6);
                SciFx.Gauge(dl, o + V(380, 300), V(180, 14), 1 - _spill, _spill > 0.3 ? SciFx.Alarm : SciFx.Ok, $"Not spilled {(1 - _spill) * 100:0} %");
                if (_lift >= 1) End(Math.Clamp(1 - _spill - Math.Max(0, _fill - 1) * 0.3, 0.5, 1), "Regolith in the bag.");
            }
            _fx.Draw(dl, dt);
        }

        private void Pile(ImDrawListPtr dl, float2 head, double f)
        {
            if (f <= 0.02) return;
            ImColor8 c = _icy ? new ImColor8(215, 222, 235, 255) : new ImColor8(118, 114, 108, 255);
            float r = (float)(8 + 10 * Math.Min(1.2, f));
            dl.AddCircleFilled(head - V(0, 6), r, c, 20);
            dl.AddCircleFilled(head - V(r * 0.4f, 8), r * 0.6f, SciFx.A(SciFx.Paper, 0.18), 16);
        }

        public override void Finish()
        {
            if (K.Parent is not Celestial b) return;
            double kg = 0.12 + 0.10 * Q;
            Sample s = SciWorld.NewSample(_icy ? Rock.Ice : Rock.Regolith, kg, b, SciFrames.Ccf(K), 0.5 + 0.5 * Q, K.Id);
            SciWorld.Say($"Bag no. {s.No}: {kg:0.00} kg of {RockName(s.Type)}.{(_icy ? " Into the cold container as soon as you can!" : "")}");
        }
    }

    // =================================================================== RAKE: walnut-sized stones out of the regolith
    public sealed class Rake : Mini
    {
        private int _strokes;
        private double _stroke, _shake, _shakeVis;
        private readonly List<(float2 p, Rock r, double taken, float ang)> _found = new();
        private readonly List<(float2 a, float2 b)> _furrows = new();
        private readonly Random _rnd = new();
        private bool _shaken;
        private float2 _last;
        private readonly SciFx.Particles _fx = new();

        public Rake()
        {
            Title = "Rake: pebbles";
            Help = "Drag the rake toward you (top to bottom) 4 times; then shake it sideways to sieve and pick up the stones (click).";
        }

        private static string Pic(Rock r) => r switch { Rock.Anorthosite => "rock_anorthosite_top", Rock.Basalt => "rock_basalt_top", Rock.Glass => "rock_glass_top", _ => "rock_breccia_top" };

        public override void Step(ImDrawListPtr dl, float2 o, float2 sz, float2 m, bool down, bool click, float dt)
        {
            Scene(dl, o, sz, "bg_ground_top", 150, 0.45);
            SciFx.Steps(dl, o + V(10, 10), new[] { $"Rake {_strokes}/4", "Sieve", "Pick up" }, _strokes < 4 ? 0 : !_shaken ? 1 : 2);
            foreach (var (a, b) in _furrows)
            {
                dl.AddLine(a + V(0, 2), b + V(0, 2), SciFx.A(SciFx.Ink, 0.35), 3);
                dl.AddLine(a, b, SciFx.A(SciFx.Paper, 0.12), 1);
            }
            float2 d = ImGui.GetIO().MouseDelta;
            float2 bag = o + V(520, 290);
            SciSprites.Draw(dl, "sample_bag", bag, 64);
            // the stones found (they fly to the bag when picked)
            for (int i = 0; i < _found.Count; i++)
            {
                var f = _found[i];
                if (f.taken >= 1) continue;
                float2 p = o + f.p;
                if (f.taken > 0) { f.taken = Math.Min(1, f.taken + dt * 2.5); p = p + (bag - p) * (float)(f.taken * f.taken); _found[i] = f; }
                else if (_shaken && Len(m - p) < 24) SciFx.Glow(dl, p, 22, SciFx.Accent, 0.9);
                SciSprites.Draw(dl, Pic(f.r), p, 22 * (float)(1 - 0.5 * f.taken), angle: f.ang);
                if (_shaken && click && f.taken <= 0 && Len(m - p) < 24) { _found[i] = (f.p, f.r, 0.01, f.ang); _fx.Dust(p, 4, 50); }
            }
            float2 rp = V(Math.Clamp(m.X, o.X + 60, o.X + sz.X - 60), Math.Clamp(m.Y, o.Y + 40, o.Y + sz.Y - 20));
            if (_strokes < 4)
            {
                if (down)
                {
                    _stroke += Math.Max(0, d.Y) / 180.0;
                    if (d.Y > 1) { _furrows.Add((_last, rp)); if (_furrows.Count > 300) _furrows.RemoveAt(0); if (Clock % 0.08 < dt) _fx.Dust(rp, 2, 40); }
                }
                if (_stroke >= 1)
                {
                    _stroke = 0;
                    _strokes++;
                    int n = _rnd.Next(1, 3);
                    for (int i = 0; i < n; i++)
                    {
                        double u = _rnd.NextDouble();
                        _found.Add((V(60 + _rnd.Next(0, 380), 70 + _rnd.Next(0, 200)), u < 0.4 ? Rock.Anorthosite : u < 0.7 ? Rock.Breccia : u < 0.9 ? Rock.Basalt : Rock.Glass, 0, (float)(_rnd.NextDouble() * 6)));
                    }
                    _fx.Dust(rp, 10, 70);
                }
                SciFx.Gauge(dl, o + V(380, 300), V(120, 14), _stroke, SciFx.Ok, "Pass");
            }
            else if (!_shaken)
            {
                if (down) _shake += Math.Abs(d.X) / 700.0;
                _shakeVis = down ? Math.Min(1, _shakeVis + dt * 4) : Math.Max(0, _shakeVis - dt * 4);
                if (down && Math.Abs(d.X) > 2 && Clock % 0.05 < dt) _fx.Dust(rp, 3, 60);
                SciFx.Gauge(dl, o + V(380, 300), V(120, 14), _shake, SciFx.Ok, "Sieved");
                SciFx.Label(dl, o + V(380, 260), "Shake sideways", SciFx.Paper);
                if (_shake >= 1) { _shaken = true; Help = "Click each pebble to put it in the bag; then FINISH."; }
            }
            _last = rp;
            SciSprites.Draw(dl, "rake_top", rp + V((float)(Math.Sin(Clock * 40) * 4 * _shakeVis), 0), 70, 0.5f, 0.15f);
            if (_shaken && SciFx.Button(dl, o + V(14, 296), V(130, 34), "FINISH", m, click, SciFx.Ok, _found.All(f => f.taken > 0), Clock))
            {
                int got = _found.Count(f => f.taken > 0);
                End(_found.Count == 0 ? 0.6 : 0.5 + 0.5 * got / (double)_found.Count, $"{got} pebbles in bags.");
            }
            _fx.Draw(dl, dt);
        }

        public override void Finish()
        {
            if (K.Parent is not Celestial b) return;
            foreach (var f in _found.Where(x => x.taken > 0))
                SciWorld.NewSample(f.r, 0.01 + _rnd.NextDouble() * 0.03, b, SciFrames.Ccf(K), 0.7, K.Id);
            SciWorld.Say("Pebbles bagged: put them in a sample box.");
        }
    }

    // =================================================================== TONGS: photograph, then pick a stone up
    public sealed class Tongs : Mini
    {
        private readonly RockSpot _rock;
        private int _phase;
        private double _needle, _photo, _grip, _flash;
        private readonly bool _gnomon;
        private float2 _tong;
        private readonly SciFx.Particles _fx = new();

        public Tongs(RockSpot r, bool gnomonNear)
        {
            _rock = r;
            _gnomon = gnomonNear;
            Title = "Tongs: document and pick up the stone";
            Help = $"Photo: shoot (click) when the light meter's needle is in the green{(gnomonNear ? " (better with the gnomon beside it)." : ".")}";
        }

        public override void Pose(double3 at)
        {
            var d = SciArms.DimsOf(K);
            SciArms.Set(K, null, new double3(d.HalfWidth + 0.03, 0.12 + 0.45 * d.Reach, d.ShoulderZ - 0.75 * d.Reach), null, new double3(0, 0.4, -1));
        }

        private string Pic => _rock.R switch { Rock.Anorthosite => "rock_anorthosite_top", Rock.Basalt => "rock_basalt_top", Rock.Glass => "rock_glass_top", Rock.Ice => "rock_ice_top", _ => "rock_breccia_top" };

        public override void Step(ImDrawListPtr dl, float2 o, float2 sz, float2 m, bool down, bool click, float dt)
        {
            Scene(dl, o, sz, "bg_ground_top", 150, 0.45);
            SciFx.Steps(dl, o + V(10, 10), new[] { "Photo", "Pick up" }, _phase);
            float2 rc = o + V(250, 190);
            float rs = (float)(110 * _rock.Scale);
            if (_phase == 0)
            {
                dl.AddEllipseFilled(rc + V(18, 14), V(rs * 0.5f, rs * 0.3f), SciFx.A(SciFx.Ink, 0.45));
                SciSprites.Draw(dl, Pic, rc, rs, angle: 0.4f);
                if (_gnomon) SciSprites.Draw(dl, "gnomon_top", rc + V(rs * 0.8f, 10), 80);
                // the camera's viewfinder: corner marks, the focus ring, the light meter
                float2 fa = o + V(70, 60), fb = o + V(430, 320);
                foreach (var (p, sx, sy) in new[] { (fa, 1, 1), (V(fb.X, fa.Y), -1, 1), (V(fa.X, fb.Y), 1, -1), (fb, -1, -1) })
                {
                    dl.AddLine(p, p + V(28 * sx, 0), SciFx.Paper, 2.5f);
                    dl.AddLine(p, p + V(0, 28 * sy), SciFx.Paper, 2.5f);
                }
                dl.AddCircle(rc, 40, SciFx.A(SciFx.Paper, 0.6), 48, 1.5f);
                _needle = Math.Sin(Clock * 1.4) * 0.5 + 0.5;
                bool good = _needle > 0.3 && _needle < 0.7;
                Dial(dl, o + V(500, 150), 56, _needle, "LIGHT");
                SciFx.Chip(dl, o + V(452, 230), good ? "Shoot!" : "Wait...", good ? SciFx.Ok : SciFx.Muted);
                if (click && m.Y < o.Y + sz.Y - 10)
                {
                    _photo = Math.Abs(_needle - 0.5) < 0.2 ? 1 : Math.Clamp(1 - (Math.Abs(_needle - 0.5) - 0.2) * 3, 0.4, 1);
                    _phase = 1;
                    _flash = 1;
                    _tong = o + V(100, 60);
                    Help = "Take the tongs over the stone and hold to close them; lift it to the top.";
                }
                return;
            }
            _flash = Math.Max(0, _flash - dt * 2.5);
            float2 d = ImGui.GetIO().MouseDelta;
            if (_grip < 1)
            {
                _tong = V(m.X, Math.Min(m.Y, o.Y + sz.Y - 30));
                bool on = Len(_tong - rc) < 50;
                if (on) SciFx.Glow(dl, rc, rs * 0.6f, SciFx.Accent, 0.5);
                if (down && on) _grip += dt * 1.6;
                else _grip = Math.Max(0, _grip - dt);
            }
            else if (down)
            {
                if (Len(d) > 80) { _grip = 0; _fx.Dust(_tong, 8, 60); SciWorld.Say("It fell! Grab it again."); }
                else _tong += d;
                if (_tong.Y < o.Y + 60) End(0.6 + 0.25 * _photo + (_gnomon ? 0.15 : 0), "Stone documented and in its bag.");
            }
            float2 rockAt = _grip >= 1 ? _tong + V(0, 40) : rc;
            float lift = _grip >= 1 ? Math.Clamp((rc.Y - _tong.Y) / 200f, 0, 1) : 0;
            dl.AddEllipseFilled(rc + V(18 + lift * 30, 14 + lift * 30), V(rs * 0.5f * (1 - lift * 0.4f), rs * 0.3f * (1 - lift * 0.4f)), SciFx.A(SciFx.Ink, 0.45 * (1 - lift * 0.6)));
            SciSprites.Draw(dl, Pic, rockAt, rs * (1 + lift * 0.15f), angle: 0.4f);
            // the tongs from above: the shaft up to the top of the view, two jaws closing
            float open = (float)(1 - Math.Min(1, _grip));
            SciSprites.Draw(dl, "tongs_side", _tong + V(0, 40), 300, 0.5f, 0.97f);
            dl.AddLine(_tong + V(-4, 20), _tong + V(-6 - 18 * open, 46), new ImColor8(200, 204, 210, 255), 4);
            dl.AddLine(_tong + V(4, 20), _tong + V(6 + 18 * open, 46), new ImColor8(200, 204, 210, 255), 4);
            SciFx.Gauge(dl, o + V(380, 300), V(180, 14), Math.Min(1, _grip), SciFx.Ok, _grip >= 1 ? "Got it: lift it" : "Closing the tongs");
            if (_flash > 0) dl.AddRectFilled(o, o + sz, SciFx.A(SciFx.Paper, 0.85 * _flash));
            _fx.Draw(dl, dt);
        }

        public override void Finish()
        {
            if (K.Parent is not Celestial b) return;
            double r = 0.08 * _rock.Scale;
            double kg = 4.0 / 3 * Math.PI * r * r * r * 0.55 * 3000;
            SciWorld.TakenRocks.Add(_rock.Key);
            Sample s = SciWorld.NewSample(_rock.R, kg, b, _rock.At, Q, K.Id);
            SciWorld.Say($"Sample no. {s.No}: {RockName(_rock.R)}, {kg:0.00} kg, documented at {Q * 100:0} %.{(_rock.R == Rock.Ice ? " Ice: into the cold container now!" : "")}");
        }
    }

    // =================================================================== DIELECTRIC PROBE
    public sealed class Probe : Mini
    {
        private readonly Thing _box;
        private double _depth, _hold, _bad;
        private readonly double _band;
        private readonly List<float> _trace = new();
        private readonly SciFx.Particles _fx = new();

        public Probe(Thing box)
        {
            _box = box;
            _band = 0.45 + new Random().NextDouble() * 0.2;
            Title = "Dielectric probe: measure";
            Help = "Hold down: the mouse's height is the force. In the green band it goes in. Push it 12 cm in and hold for 2 s.";
        }

        public override void Step(ImDrawListPtr dl, float2 o, float2 sz, float2 m, bool down, bool click, float dt)
        {
            Scene(dl, o, sz, "bg_soil", 175, 0.45);
            SciFx.Steps(dl, o + V(10, 10), new[] { "Push 12 cm in", "Measure" }, _depth < 0.12 ? 0 : 1);
            float surf = o.Y + 0.215f * sz.Y;
            double force = down ? Math.Clamp(1 - (m.Y - o.Y) / sz.Y, 0, 1) : 0;
            bool ok = Math.Abs(force - _band) < 0.18;
            if (down)
            {
                if (_depth < 0.12) { if (ok) { _depth += dt * 0.08; if (Clock % 0.1 < dt) _fx.Dust(o + V(200, 0.215f * sz.Y), 2, 50); } else if (force > _band + 0.18) _bad += dt * 0.5; }
                else if (ok) _hold += dt;
                else _hold = Math.Max(0, _hold - dt * 0.5);
            }
            // the probe pushed in: its two tines under the surface
            float sink = (float)(_depth * 700);
            float2 tip = V(o.X + 200, surf + sink);
            SciSprites.Draw(dl, "lda_side", tip + V(0, 4), 230, 0.5f, 1.0f);
            if (_depth > 0) dl.AddRectFilled(V(tip.X - 14, surf), V(tip.X + 14, surf + sink + 4), SciFx.A(new ImColor8(40, 34, 28, 255), 0.45));
            // the force meter
            float2 ma = o + V(330, 60);
            float mh = 240;
            dl.AddRectFilled(ma - V(3, 3), ma + V(33, mh + 3), SciFx.A(SciFx.Ink, 0.8), 8);
            dl.AddRectFilled(ma, ma + V(30, mh), new ImColor8(26, 32, 40, 235), 6);
            float g0 = ma.Y + mh * (float)(1 - _band - 0.18), g1 = ma.Y + mh * (float)(1 - _band + 0.18);
            dl.AddRectFilled(V(ma.X, g0), V(ma.X + 30, g1), SciFx.A(SciFx.Ok, 0.45), 4);
            float fy = ma.Y + mh * (float)(1 - force);
            dl.AddLine(V(ma.X - 8, fy), V(ma.X + 38, fy), ok ? SciFx.Ok : SciFx.Paper, 3);
            SciFx.Label(dl, ma + V(-6, mh + 8), "FORCE", SciFx.Muted);
            // the probe's screen: the signal trace while it measures
            float2 sa = o + V(390, 70), sb = o + V(570, 200);
            dl.AddRectFilled(sa - V(4, 4), sb + V(4, 4), new ImColor8(70, 74, 82, 255), 8);
            dl.AddRectFilled(sa, sb, new ImColor8(8, 22, 14, 255), 4);
            for (int i = 1; i < 4; i++) dl.AddLine(V(sa.X, sa.Y + i * 32), V(sb.X, sa.Y + i * 32), SciFx.A(SciFx.Ok, 0.12), 1);
            if (_depth >= 0.12 && down && ok) _trace.Add((float)(Math.Sin(Clock * 9) * 0.4 + Math.Sin(Clock * 23) * 0.15 + (new Random((int)(Clock * 100)).NextDouble() - 0.5) * 0.2));
            if (_trace.Count > 90) _trace.RemoveAt(0);
            for (int i = 1; i < _trace.Count; i++)
                dl.AddLine(V(sa.X + (i - 1) * 2, (sa.Y + sb.Y) / 2 - _trace[i - 1] * 50), V(sa.X + i * 2, (sa.Y + sb.Y) / 2 - _trace[i] * 50), SciFx.Ok, 1.6f);
            SciFx.Label(dl, sa + V(6, 4), _depth < 0.12 ? "waiting for contact" : ok ? "measuring" : "pressure off", SciFx.A(SciFx.Ok, 0.8));
            SciFx.Gauge(dl, o + V(390, 250), V(180, 14), _depth / 0.12, SciFx.Ok, $"{_depth * 100:0} cm in");
            if (_depth >= 0.12) SciFx.Gauge(dl, o + V(390, 300), V(180, 14), _hold / 2, SciFx.Ok, "Measuring...");
            if (_hold >= 2) End(Math.Clamp(1 - _bad * 0.15, 0.6, 1), "Measurement taken.");
            _fx.Draw(dl, dt);
        }

        public override void Finish()
        {
            double3 here = SciFrames.Ccf(K);
            bool fresh = _box.Spots.All(s => (s - here).Length() > 5);
            if (!fresh) { SciWorld.Say("You already measured next to here: find another spot more than 5 m away."); return; }
            _box.Spots.Add(here);
            double pts = 6 * Q;
            if (_box.Linked) { _box.Data += pts; SciLedger.Add(pts, "dielectric measurements"); }
            SciWorld.Say($"Dielectric measurement {_box.Spots.Count} ({Q * 100:0} %){(_box.Linked ? "" : " stored in the probe: connect its unit to the station to send it")}.");
        }
    }
}
