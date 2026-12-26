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
/// The hands-on part of the science (user 12-14: "minijuegos para hacer esos experimentos, tipo los que se harían de verdad"): one mini game
/// at a time in a panel at the bottom of the view while the kitten works at the thing (its arms posed on it, SciArms). Each is what the crews
/// really did: level and orient by the sun compass, aim at the Earth, unfold and turn to the Sun, unfold booms, fill and sow, set up the
/// station, move the RTG's fuel (Apollo 12's stuck element), drill, drive a core tube, scoop, rake, photograph and pick with the tongs, probe.
/// </summary>
internal static partial class SciGames
{
    public abstract class Mini
    {
        public string Title = "", Help = "";
        public Thing? T;
        public KittenEva K = null!;
        public double Q;
        public bool Done, Cancelled;
        public bool Practice;                         // started from the CIENCIA tab's practice list: its result changes nothing
        public string Result = "";
        public double DoneAt;
        public double Clock;
        public double3 Spot;                          // CCF: where the work is (range check, arms)
        public abstract void Step(ImDrawListPtr dl, float2 o, float2 sz, float2 m, bool down, bool click, float dt);
        public virtual void Pose(double3 at) => SciArms.Set(K, at + new double3(-0.12, 0, 0.05), at + new double3(0.12, 0, 0.05), new double3(0, 0, -1), new double3(0, 0, -1));
        public abstract void Finish();
        protected void End(double q, string result) { if (Done) return; Q = Math.Clamp(q, 0, 1); Result = result; Done = true; DoneAt = Clock; }
    }

    public static Mini? Active;
    private static double _lastWall = double.NaN;

    public static void Start(Mini m, KittenEva k, double3 spot)
    {
        m.K = k;
        m.Spot = spot;
        Active = m;
        Log.Info($"science: mini game '{m.Title}' started");
    }

    // ------------------------------------------------------------------ colours and helpers
    private static readonly ImColor8 Bg = new(8, 12, 18, 235), Frame = new(90, 140, 190, 255), Txt = new(235, 240, 245, 255), Dim = new(140, 150, 165, 255);
    private static readonly ImColor8 Good = new(90, 230, 120, 255), Bad = new(255, 90, 70, 255), Warn = new(255, 200, 70, 255), Steel = new(170, 176, 186, 255);
    private static readonly ImColor8 Gold = new(220, 170, 60, 255), Sky = new(0, 0, 0, 255), EarthC = new(70, 130, 230, 255), SunC = new(255, 240, 200, 255);
    private static readonly ImColor8 Soil = new(96, 94, 90, 255), SoilDark = new(60, 59, 57, 255), Orange = new(240, 130, 30, 255);

    private static float2 V(double x, double y) => new((float)x, (float)y);
    private static float Len(float2 a) => MathF.Sqrt(a.X * a.X + a.Y * a.Y);
    private static void Text(ImDrawListPtr dl, float2 at, ImColor8 c, string s) => dl.AddText(at, c, s);
    private static void Bar(ImDrawListPtr dl, float2 at, float w, float h, double f, ImColor8 c, string label)
    {
        dl.AddRectFilled(at, at + V(w, h), new ImColor8(30, 36, 44, 255));
        dl.AddRectFilled(at, at + V(w * Math.Clamp(f, 0, 1), h), c);
        dl.AddRect(at, at + V(w, h), Frame);
        Text(dl, at + V(4, -18), Dim, label);
    }

    private static bool Btn(ImDrawListPtr dl, float2 at, float2 size, string label, float2 m, bool click, bool enabled = true)
    {
        bool over = m.X >= at.X && m.Y >= at.Y && m.X <= at.X + size.X && m.Y <= at.Y + size.Y;
        dl.AddRectFilled(at, at + size, !enabled ? new ImColor8(40, 44, 50, 255) : over ? new ImColor8(60, 110, 170, 255) : new ImColor8(36, 62, 96, 255));
        dl.AddRect(at, at + size, Frame);
        Text(dl, at + V(8, size.Y / 2 - 8), enabled ? Txt : Dim, label);
        return enabled && over && click;
    }

    /// <summary>A CCF point in a kitten's frame (feet, X right, Y facing, Z up).</summary>
    public static double3 InKitten(KittenEva k, double3 ccf)
    {
        var (feet, rot) = SciFrames.KittenCcf(k);
        return (ccf - feet).Transform(rot.Inverse());
    }

    // ------------------------------------------------------------------ the panel
    /// <summary>Once a frame: the active game's panel; true while the mouse is over it.</summary>
    public static bool Draw()
    {
        Mini? g = Active;
        if (g == null || UI.Gui.Hidden) return false;
        double wall = Environment.TickCount64 / 1000.0;
        float dt = double.IsNaN(_lastWall) ? 0.016f : (float)Math.Clamp(wall - _lastWall, 0, 0.1);
        _lastWall = wall;
        g.Clock += dt;
        if (Program.ControlledVehicle != g.K || g.K.IsDisposed) { Active = null; return false; }
        if (g.Spot.Length() > 1 && (SciFrames.Ccf(g.K) - g.Spot).Length() > 3.5 && !g.Done)
        {
            SciWorld.Say($"{g.Title}: you have gone too far away - cancelled.");
            Active = null;
            return false;
        }
        if (g.Spot.Length() > 1) g.Pose(InKitten(g.K, g.Spot));
        IGameViewport vp = Program.MainViewport;
        float2 size = V(600, 470);
        ImGui.SetNextWindowPos(vp.Position + V(vp.Size.X / 2 - size.X / 2, vp.Size.Y - size.Y - 40));
        ImGui.SetNextWindowSize(size);
        bool over = false;
        if (ImGui.Begin("##kj_sci_game", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoScrollbar))
        {
            ImDrawListPtr dl = ImGui.GetWindowDrawList();
            float2 o = ImGui.GetCursorScreenPos();
            float2 m = ImGui.GetMousePos();
            over = ImGui.IsWindowHovered();
            // the panel (user 12-14: "muy currados visualmente"): dark glass with a lit edge, the title in the accent colour, the help under it
            float2 p0 = o - V(8, 8), p1 = o + size - V(8, 8);
            dl.AddRectFilled(p0 + V(0, 6), p1 + V(0, 6), SciFx.A(SciFx.Ink, 0.5), 16);
            dl.AddRectFilledMultiColor(p0, p1, new ImColor8(22, 30, 42, 245), new ImColor8(22, 30, 42, 245), new ImColor8(10, 14, 20, 250), new ImColor8(10, 14, 20, 250));
            dl.AddRect(p0, p1, SciFx.A(SciFx.Accent, 0.55), 16, ImDrawFlags.None, 1.5f);
            dl.AddLine(p0 + V(18, 1), V(p1.X - 18, p0.Y + 1), SciFx.A(SciFx.Paper, 0.35), 1);
            dl.AddRectFilled(o + V(0, 2), o + V(4, 16), SciFx.Accent, 2);
            SciFx.Label(dl, o + V(12, 0), g.Title.ToUpperInvariant(), SciFx.Accent);
            SciFx.Label(dl, o + V(12, 22), g.Help, SciFx.Muted);
            float2 co = o + V(0, 48), cs = V(584, 340);
            ImGui.SetCursorScreenPos(co);
            ImGui.InvisibleButton("##kj_sci_canvas", cs);
            bool down = ImGui.IsItemActive() && ImGui.IsMouseDown(ImGuiMouseButton.Left);
            bool click = ImGui.IsMouseClicked(ImGuiMouseButton.Left) && over;
            dl.AddRectFilled(co, co + cs, new ImColor8(8, 10, 14, 255), 10);
            dl.PushClipRect(co, co + cs, true);
            // the scene keeps living once done (no input), the result card over it
            try { g.Step(dl, co, cs, m, down && !g.Done, click && !g.Done, dt); }
            catch (Exception ex) { Log.Debug($"science game: {ex.Message}"); }
            if (g.Done) ResultCard(dl, co, cs, g);
            dl.PopClipRect();
            dl.AddRect(co, co + cs, SciFx.A(SciFx.Paper, 0.25), 10, ImDrawFlags.None, 1.2f);
            float2 fo = o + V(0, 400);
            if (g.Done)
            {
                if (SciFx.Button(dl, fo + V(450, 2), V(130, 34), "OK", m, click, SciFx.Ok, true, g.Clock) || g.Clock - g.DoneAt > 6) Close(g, true);
                double left = Math.Max(0, 6 - (g.Clock - g.DoneAt));
                SciFx.Label(dl, fo + V(300, 10), $"closes in {left:0} s", SciFx.Muted);
            }
            else if (SciFx.Button(dl, fo + V(450, 2), V(130, 34), "Cancel", m, click, new ImColor8(120, 130, 145, 255))) Close(g, false);
        }
        ImGui.End();
        return over;
    }

    /// <summary>The result over the finished scene: a card that rises in, three stars by the quality, the result line.</summary>
    private static void ResultCard(ImDrawListPtr dl, float2 co, float2 cs, Mini g)
    {
        double t = Math.Clamp((g.Clock - g.DoneAt) / 0.35, 0, 1), e = 1 - Math.Pow(1 - t, 3);
        dl.AddRectFilled(co, co + cs, SciFx.A(SciFx.Ink, 0.45 * e), 10);
        float2 a = co + V(70, 95 + 30 * (1 - e)), b = a + V(444, 150);
        ImColor8 tone = g.Q >= 0.75 ? SciFx.Ok : g.Q >= 0.4 ? new ImColor8(255, 200, 80, 255) : SciFx.Alarm;
        SciFx.GlowRect(dl, a, b, 18, tone, 0.5 * e);
        dl.AddRectFilledMultiColor(a, b, new ImColor8(26, 36, 50, 250), new ImColor8(26, 36, 50, 250), new ImColor8(12, 16, 22, 250), new ImColor8(12, 16, 22, 250));
        dl.AddRect(a, b, SciFx.A(tone, 0.9), 14, ImDrawFlags.None, 2);
        int stars = g.Q >= 0.9 ? 3 : g.Q >= 0.6 ? 2 : g.Q >= 0.3 ? 1 : 0;
        for (int i = 0; i < 3; i++)
        {
            float2 c = a + V(222 + (i - 1) * 52, 40);
            double pop = Math.Clamp((g.Clock - g.DoneAt - 0.25 - i * 0.15) / 0.2, 0, 1);
            float r = (float)(17 * (0.6 + 0.4 * pop) * (i < stars ? 1 + 0.25 * Math.Sin(Math.PI * pop) : 1));
            Star(dl, c, r, i < stars && pop > 0 ? new ImColor8(255, 214, 90, 255) : SciFx.A(SciFx.Muted, 0.45));
        }
        string q = $"Quality {g.Q * 100:0} %";
        float2 qs = ImGui.CalcTextSize(q), rs = ImGui.CalcTextSize(g.Result);
        SciFx.Label(dl, V(a.X + (444 - rs.X) / 2, a.Y + 78), g.Result, SciFx.Paper);
        SciFx.Label(dl, V(a.X + (444 - qs.X) / 2, a.Y + 104), q, tone);
    }

    private static void Star(ImDrawListPtr dl, float2 c, float r, ImColor8 col)
    {
        for (int i = 0; i < 5; i++)
        {
            double a0 = -Math.PI / 2 + i * 2 * Math.PI / 5, a1 = a0 + Math.PI / 5, a2 = a0 - Math.PI / 5;
            float2 tip = c + V(Math.Cos(a0) * r, Math.Sin(a0) * r);
            float2 in1 = c + V(Math.Cos(a1) * r * 0.45, Math.Sin(a1) * r * 0.45), in2 = c + V(Math.Cos(a2) * r * 0.45, Math.Sin(a2) * r * 0.45);
            dl.AddTriangleFilled(tip, in1, c, col);
            dl.AddTriangleFilled(tip, c, in2, col);
        }
    }

    private static void Close(Mini g, bool ok)
    {
        Active = null;
        SciDraw.ExtraKitten.Clear();
        SciDraw.ExtraOf = null;
        if (!ok || !g.Done) { SciWorld.Say($"{g.Title}: cancelled."); return; }
        if (g.Practice) { SciWorld.Say($"{g.Title}: practice over ({g.Q * 100:0} %)."); return; }
        try { g.Finish(); } catch (Exception ex) { Log.Error("science game finish", ex); }
    }

    // =================================================================== RTG FUEL: unscrew the cask's dome, draw the element out, put it in
    public sealed class Fuel : Mini
    {
        private readonly Thing _cask;
        private int _phase;
        private double _turns, _lastAng = double.NaN, _out, _in;
        private bool _jam;
        private int _taps;

        public Fuel(Thing rtg, Thing cask)
        {
            T = rtg;
            _cask = cask;
            Title = "RTG: load the fuel";
            Help = "Unscrew the cask's dome: drag the mouse in a circle around it.";
        }

        public override void Pose(double3 at)
        {
            base.Pose(at);
            if (_phase >= 1)
            {
                SciDraw.ExtraOf = K;
                SciDraw.ExtraKitten.Clear();
                double3 grip = new(SciArms.DimsOf(K).HalfWidth + 0.03, 0.25, SciArms.DimsOf(K).ShoulderZ - 0.2);
                SciDraw.ExtraKitten.Add((SciGeo.RtgElement, double4x4.CreateTranslation(grip)));
            }
        }

        // (user 12-14: "además de soso y penoso el minijuego era complicadísimo, casi imposible de manera humana": the pull had to stay under
        // 150 px/s for 600 px, any faster flick jammed it, and the tool's heat rose even with the mouse let go - it always ended in failure.
        // "Tienen que ser visualmente más bonitos y currados ... no cuadraditos": now the kit's own Blender pictures (SciSprites) - the cask
        // from above with its dome turning and lifting, the cask from the front with the red-hot capsule drawn out of its neck, the RTG taking
        // it in and warming - glows, sparks, a hammer. Easy: 1.5 turns either way, short drags with no speed limit, the Apollo 12 jam once as a
        // story beat (3 taps), no failing.)
        private double _shakeT, _hammerT, _lockT = -1, _warm;
        private readonly SciFx.Particles _fx = new();
        private const float PxM = 380;                       // pixels a metre in the side views
        private static readonly string[] StepNames = { "Unscrew", "Take the capsule out", "Put it in the RTG" };

        /// <summary>The red-hot capsule's glow round where it is in the element picture (its lower 30 %).</summary>
        private void CapsuleGlow(ImDrawListPtr dl, float2 bottom, float h)
        {
            double pulse = 0.75 + 0.25 * Math.Sin(Clock * 3.1);
            SciFx.Glow(dl, bottom - V(0, h * 0.15), h * 0.16f, SciFx.Hot, 1.2 * pulse);
        }

        public override void Step(ImDrawListPtr dl, float2 o, float2 sz, float2 m, bool down, bool click, float dt)
        {
            SciSprites.Cover(dl, "bg_moon", o, o + sz, new ImColor8(150, 150, 160, 255));
            SciFx.Vignette(dl, o, sz, 0.6);
            SciFx.Steps(dl, o + V(10, 10), StepNames, _phase);
            if (_phase == 0) Unscrew(dl, o, sz, m, down, dt);
            else if (_phase == 1) Pull(dl, o, sz, m, down, click, dt);
            else Insert(dl, o, sz, m, down, click, dt);
            _fx.Draw(dl, dt);
        }

        private void Unscrew(ImDrawListPtr dl, float2 o, float2 sz, float2 m, bool down, float dt)
        {
            float2 c = o + V(300, 190);
            double a = Math.Atan2(m.Y - c.Y, m.X - c.X);
            bool turning = false;
            if (down && Len(m - c) > 20)
            {
                if (!double.IsNaN(_lastAng))
                {
                    double da = Math.Abs(Math.IEEERemainder(a - _lastAng, 2 * Math.PI));
                    _turns += da / (2 * Math.PI);
                    turning = da > 0.002;
                }
                _lastAng = a;
            }
            else _lastAng = double.NaN;
            double f = Math.Min(_turns / 1.5, 1);
            // the cask from above, its shadow; the dome over it turning and rising as it comes off (bigger, its shadow further out)
            dl.AddCircleFilled(c + V(10, 12), 118, new ImColor8(0, 0, 0, 110), 64);
            SciSprites.Draw(dl, "rtg_cask_top", c, 250);
            float lift = (float)(f * 0.10);
            dl.AddCircleFilled(c + V(8 + lift * 120, 10 + lift * 140), 96, new ImColor8(0, 0, 0, (byte)(70 + 60 * f)), 64);
            SciSprites.Draw(dl, "rtg_dome_top", c - V(lift * 30, lift * 40), 196 * (1 + lift), angle: (float)(-_turns * 2 * Math.PI));
            if (turning && (int)(_turns * 24) != (int)((_turns - 0.003) * 24)) _fx.Dust(c + V(Math.Cos(a) * 100, Math.Sin(a) * 100), 2, 50);
            SciFx.Ring(dl, c, 132, f, SciFx.Ok);
            // a hint: the arrows going round
            for (int i = 0; i < 3; i++)
            {
                double b = Clock * 1.6 + i * 2 * Math.PI / 3;
                float2 p = c + V(Math.Cos(b) * 150, Math.Sin(b) * 150), t = V(-Math.Sin(b), Math.Cos(b));
                dl.AddTriangleFilled(p + t * 10, p - t * 6 + V(Math.Cos(b), Math.Sin(b)) * 7, p - t * 6 - V(Math.Cos(b), Math.Sin(b)) * 7, SciFx.A(SciFx.Accent, 0.8));
            }
            SciFx.Label(dl, o + V(445, 120), "Drag in a circle");
            SciFx.Label(dl, o + V(445, 140), "around the dome", SciFx.Muted);
            SciFx.Label(dl, o + V(470, 200), $"{f * 100:0} %", SciFx.Ok);
            if (f >= 1)
            {
                _phase = 1;
                _fx.Dust(c, 18, 90);
                Help = "Take the capsule out: drag up with the mouse held down. It is red hot!";
                SciWorld.Say("Dome off.");
            }
        }

        private void Pull(ImDrawListPtr dl, float2 o, float2 sz, float2 m, bool down, bool click, float dt)
        {
            float2 floor = o + V(300, sz.Y - 8);
            float caskH = 0.44f * PxM, elemH = 0.74f * PxM;
            float shake = _shakeT > 0 ? (float)(Math.Sin(Clock * 70) * 4 * _shakeT) : 0;
            _shakeT = Math.Max(0, _shakeT - dt * 1.5);
            if (!_jam && down)
            {
                _out = Math.Clamp(_out + Math.Max(0, -ImGui.GetIO().MouseDelta.Y / 220.0), 0, 1);
                if (_taps == 0 && _out >= 0.45) { _out = 0.45; _jam = true; _shakeT = 1; SciWorld.Say("Stuck! As on Apollo 12: the heat made the capsule swell. Hit it with the hammer."); }
            }
            // the element behind the cask: its capsule starts low in the cask, comes up out of the neck
            float rise = (float)(_out * 0.36 * PxM);
            float2 capBottom = floor - V(-shake, caskH * 0.25f + rise);
            CapsuleGlow(dl, capBottom, elemH);
            SciSprites.Draw(dl, "rtg_element", capBottom, elemH, 0.5f, 1.0f);
            dl.AddEllipseFilled(floor + V(4, -2), V(80, 10), new ImColor8(0, 0, 0, 120));
            SciSprites.Draw(dl, "rtg_cask_side", floor + V(shake, 0), caskH, 0.5f, 1.0f);
            if (_out > 0.2) _fx.Motes(floor - V(0, caskH + 4), 30, Clock % 0.2 < dt ? 1 : 0);
            // the hammer: swings in at the tool's grip on each tap
            float2 grip = capBottom - V(0, elemH * 0.97f);
            if (_hammerT > 0)
            {
                _hammerT = Math.Max(0, _hammerT - dt * 3.5);
                float swing = (float)(Math.Pow(_hammerT, 2) * 1.3);
                SciSprites.Draw(dl, "hammer_side", grip + V(60, 30), 120, 0.5f, 0.15f, -1.2f + swing);
            }
            if (_jam)
            {
                SciFx.Chip(dl, o + V(14, 44), "STUCK! The heat has made it swell", SciFx.Alarm);
                if (SciFx.Button(dl, o + V(420, 150), V(150, 44), $"HIT IT  {_taps}/3", m, click, SciFx.Hot, true, Clock))
                {
                    _taps++;
                    _hammerT = 1;
                    _shakeT = 0.8;
                    _fx.Sparks(grip + V(8, 6), 22);
                    if (_taps >= 3) { _jam = false; SciWorld.Say("Freed! Keep pulling."); }
                }
            }
            else SciFx.Label(dl, o + V(420, 160), "Drag up");
            SciFx.Gauge(dl, o + V(540, 60), V(22, 220), _out, SciFx.Ok, "", true);
            SciFx.Label(dl, o + V(512, 286), $"{_out * 100:0} %", SciFx.Ok);
            if (_out >= 1)
            {
                _phase = 2;
                Help = "Put it in the RTG: drag down. Then TURN AND LOCK.";
            }
        }

        private void Insert(ImDrawListPtr dl, float2 o, float2 sz, float2 m, bool down, bool click, float dt)
        {
            float2 floor = o + V(300, sz.Y - 6);
            float rtgH = 0.64f * PxM, elemH = 0.74f * PxM;
            if (down && _lockT < 0) _in = Math.Clamp(_in + Math.Max(0, ImGui.GetIO().MouseDelta.Y / 160.0), 0, 1);
            _warm += ((_lockT >= 0 ? 1 : _in * 0.5) - _warm) * Math.Min(1, dt * 1.5);
            // the capsule behind the RTG, coming down into its socket at the top
            float2 top = floor - V(0, rtgH * 0.93f);
            float2 capBottom = top + V(0, (float)(-12 + _in * 0.24 * PxM));
            CapsuleGlow(dl, capBottom, elemH);
            SciSprites.Draw(dl, "rtg_element", capBottom, elemH, 0.5f, 1.0f);
            dl.AddEllipseFilled(floor + V(4, -2), V(100, 12), new ImColor8(0, 0, 0, 120));
            SciFx.GlowRect(dl, floor - V(70, rtgH * 0.8f), floor + V(70, -rtgH * 0.25f), 26, SciFx.Hot, _warm);
            SciSprites.Draw(dl, "rtg_side", floor, rtgH, 0.5f, 1.0f, 0, new ImColor8(255, (byte)(255 - 60 * _warm), (byte)(255 - 110 * _warm), 255));
            if (_warm > 0.3) _fx.Motes(floor - V(0, rtgH * 0.75f), 110, Clock % 0.12 < dt ? 1 : 0);
            SciFx.Gauge(dl, o + V(540, 60), V(22, 220), _in, SciFx.Ok, "", true);
            SciFx.Label(dl, o + V(512, 286), $"{_in * 100:0} %", SciFx.Ok);
            if (_lockT >= 0)
            {
                _lockT += dt;
                SciFx.Chip(dl, o + V(14, 44), "Locked: the RTG is warming up", SciFx.Ok);
                if (_lockT > 1.4) End(1, "Fuel loaded! The RTG is warming up: in half an hour it will give 73 W.");
            }
            else if (_in >= 1)
            {
                if (SciFx.Button(dl, o + V(400, 150), V(170, 44), "TURN AND LOCK", m, click, SciFx.Ok, true, Clock))
                {
                    _lockT = 0;
                    _fx.Sparks(top, 10, 160);
                }
            }
            else SciFx.Label(dl, o + V(420, 160), "Drag down");
        }

        public override void Finish()
        {
            if (Q <= 0) return;
            T!.Fuelled = true;
            T.FuelledAt = KsaBridge.Now;
            T.Deployed = true;
            T.Quality = 1;
            _cask.CaskEmpty = true;
            SciWorld.Say("RTG loaded: plug it into the station (red power socket). It takes half an hour to give its 73 W.");
        }
    }
}
