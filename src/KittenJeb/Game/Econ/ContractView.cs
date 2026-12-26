using System;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Game.Base;
using KittenJeb.Game.Sci;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Base.HudKit;
using Col = KittenJeb.Game.Base.Col;

namespace KittenJeb.Game.Econ;

/// <summary>The contract being followed, on the screen: a small card with its step and hint, and in the world the zone it asks for (a marker with the distance,
/// a ring on the ground when it is near).</summary>
internal static class ContractView
{
    private static readonly Col Ink = new(9, 11, 14, 225), Line = new(255, 255, 255, 34), White = new(236, 239, 242, 255), Grey = new(150, 157, 166, 255), Pale = new(170, 196, 228, 255), Blue = new(78, 160, 255, 255);

    private static Celestial? Here(out double3 me)
    {
        me = default;
        if (Program.ControlledVehicle is not { IsDisposed: false } v || v.Parent is not Celestial { Id: "Luna" } c) return null;
        me = SciFrames.Ccf(v);
        return c;
    }

    /// <summary>From what the player controls to the contract's zone (m), null when it is not on the Moon.</summary>
    public static double? Distance(Contract c)
    {
        if (c.Radius <= 0 || Here(out double3 me) == null) return null;
        double3 at = Contracts.PlaceOf(c.Lat, c.Lon);
        return at.LengthSquared() < 1 ? null : (at - me).Length();
    }

    private static string Far(double d) => d >= 10000 ? $"{d / 1000:0} km" : d >= 1000 ? $"{d / 1000:0.0} km" : $"{d:0} m";

    /// <summary>under: from where on the left edge is free (our own screen), NaN: under the tabs.</summary>
    public static void Draw(IGameViewport vp, float under = float.NaN)
    {
        if (Contracts.Tracked is not { } c || Contracts.StepOf(c) is not { } s) return;
        if (s.Mark) Mark(vp, c);
        if (!StarAntRts.On && !MissionMenu.NeedsMouse) Card(vp, c, s, under);
    }

    /// <summary>"left" / "right" / "ahead" / "behind" of where the kitten looks: the marker may be out of the picture.</summary>
    private static void Mark(IGameViewport vp, Contract c)
    {
        if (vp.Mode == CameraMode.Map || Here(out double3 me) is not { } moon) return;
        double3 at = Contracts.PlaceOf(c.Lat, c.Lon);
        if (at.LengthSquared() < 1) return;
        double d = (at - me).Length();
        if (d > 60000) return;
        Camera cam = vp.GetCamera();
        ImDrawListPtr dl = ImGuiHelper.GetOverlayDrawList(vp);
        double3 up = double3.Normalize(at), e = double3.Normalize(double3.Cross(new double3(0, 0, 1), up)), n = double3.Cross(up, e);
        double3 egoMe = cam.GetPositionEgo(Program.ControlledVehicle!);
        doubleQuat r2e = moon.GetCcf2Cce();
        float2? P(double3 ccf)
        {
            double3 ego = egoMe + (ccf - me).Transform(r2e);
            if (!cam.IsPointWithinFov(ego)) return null;
            float2 q = cam.EgoToScreen(ego);
            return float.IsNaN(q.X) || float.IsNaN(q.Y) ? null : vp.Position + q;
        }
        if (d < 600 && c.Radius < 200)
        {
            const int k = 48;
            float2? last = null;
            for (int i = 0; i <= k; i++)
            {
                double t = i * 2 * Math.PI / k;
                float2? p = P(Ring(c, moon, i % k, k, at + e * (c.Radius * Math.Cos(t)) + n * (c.Radius * Math.Sin(t))) + up * 0.15);
                if (last is { } l && p is { } q) dl.AddLine(l, q, new Col(78, 160, 255, 210), 2.5f);
                last = p;
            }
        }
        if (P(at + up * (d > 300 ? d * 0.03 : 6)) is not { } m) return;
        float z = 8;
        dl.AddQuadFilled(m + V(0, -z - 2), m + V(z + 2, 0), m + V(0, z + 2), m + V(-z - 2, 0), new Col(6, 10, 16, 220));
        dl.AddQuadFilled(m + V(0, -z), m + V(z, 0), m + V(0, z), m + V(-z, 0), Blue);
        string name = c.Place, dist = d < c.Radius ? "you are here" : Far(d);
        float w = Math.Max(W(name, 13), W(dist, 13));
        dl.AddRectFilled(m + V(16, -19), m + V(28 + w, 19), new Col(6, 10, 16, 200), 0);
        Txt(dl, m + V(22, -17), White, name, 13);
        Txt(dl, m + V(22, 1), Pale, dist, 13);
    }

    private static (int id, double3[] pts) _ring = (-1, Array.Empty<double3>());
    /// <summary>The ring's points on the real ground, measured once for each contract.</summary>
    private static double3 Ring(Contract c, Celestial moon, int i, int n, double3 flat)
    {
        if (_ring.id != c.Id || _ring.pts.Length != n) _ring = (c.Id, new double3[n]);
        if (_ring.pts[i].LengthSquared() < 1) _ring.pts[i] = SciFrames.Ground(moon, flat);
        return _ring.pts[i];
    }

    private static void Card(IGameViewport vp, Contract c, Contracts.Step s, float under = float.NaN)
    {
        const float w = 300;
        Contracts.Kind k = Contracts.Of(c);
        var hint = GameHud.Wrap(s.Hint, w - 28);
        var text = GameHud.Wrap(s.Text, w - 28);
        var (have, need) = MissionMenu.SafeDone(s, c);
        double? d = s.Mark ? Distance(c) : null;
        float h = 34 + text.Count * 19 + (need > 1 ? 14 : 0) + hint.Count * 18 + 12;
        float2 a = vp.Position + (float.IsNaN(under) ? V(0, (float)Math.Round(vp.Size.Y * 0.32f) + 116) : V(12, under)), b = a + V(w, h);
        ImGui.SetNextWindowPos(a);
        ImGui.SetNextWindowSize(V(w + 2, h + 2));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, V(0, 0));
        ImGui.Begin("##kj_contract", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoMove
                                     | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoDocking);
        ImGui.PopStyleVar(2);
        try
        {
            var dl = ImGui.GetWindowDrawList();
            float2 m = ImGui.GetIO().MousePos;
            bool hover = ImGui.IsWindowHovered();
            dl.AddRectFilled(a, b, Ink, 0);
            dl.AddRect(a, b, Line, 0, ImDrawFlags.None, 1);
            dl.AddRectFilled(a, V(a.X + 2, b.Y), Blue, 0);
            string right = need > 1 ? $"{MissionMenu.Num(Math.Clamp(have, 0, need))} / {MissionMenu.Num(need)}" : d is double dd ? Far(dd) : "";
            Txt(dl, V(a.X + 14, a.Y + 9), Grey, k.Title.Length > 28 ? k.Title[..27] + "." : k.Title, 12);
            Txt(dl, V(b.X - 30 - W(right, 12), a.Y + 9), Pale, right, 12);
            // its cross: off the screen, still taken
            float2 xa = V(b.X - 24, a.Y + 6), xb = V(b.X - 6, a.Y + 24);
            bool xo = hover && m.X >= xa.X && m.X <= xb.X && m.Y >= xa.Y && m.Y <= xb.Y;
            dl.AddLine(xa + V(5, 5), xb - V(5, 5), xo ? White : Grey, 1.5f);
            dl.AddLine(V(xb.X - 5, xa.Y + 5), V(xa.X + 5, xb.Y - 5), xo ? White : Grey, 1.5f);
            float y = a.Y + 30;
            foreach (string l in text) { Txt(dl, V(a.X + 14, y), White, l, 14); y += 19; }
            if (need > 1)
            {
                dl.AddRectFilled(V(a.X + 14, y + 4), V(b.X - 14, y + 7), new Col(255, 255, 255, 30), 0);
                dl.AddRectFilled(V(a.X + 14, y + 4), V(a.X + 14 + (w - 28) * (float)Math.Clamp(have / need, 0, 1), y + 7), Blue, 0);
                y += 14;
            }
            foreach (string l in hint) { Txt(dl, V(a.X + 14, y), Grey, l, 14); y += 18; }
            if (hover && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) { if (xo) Contracts.Track(null); else MissionMenu.OpenAt(2); }
        }
        finally { ImGui.End(); }
    }
}
