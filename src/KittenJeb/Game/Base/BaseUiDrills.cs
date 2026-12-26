using System;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;

namespace KittenJeb.Game.Base;

/// <summary>The core holes in the RTS view (user 12-23: "sale como un agujero o una zona marcada que es la única en la que se podrán construir
/// estos taladros"): a ring on the ground and a label over each one that has no drill; lit up while a drill is being placed.</summary>
internal static partial class BaseUi
{
    private static void CoreMarks(Camera cam, Celestial body, ImDrawListPtr dl, float2 mouse)
    {
        if (Drills.Spots.Count == 0) return;
        bool placing = Drills.IsDrill(_placing);
        double t = Environment.TickCount64 / 1000.0, pulse = 0.5 + 0.5 * Math.Sin(t * 3);
        foreach (Drills.Spot sp in Drills.Spots)
        {
            if (sp.Body != body.Id || Drills.DrillOn(sp) != null) continue;
            double3 up = double3.Normalize(sp.At), e = double3.Normalize(double3.Cross(new double3(0, 0, 1), up)), n = double3.Cross(up, e);
            if (Screen(cam, body, sp.At + up * 0.6) is not float2 s) continue;
            byte al = placing ? (byte)(150 + 105 * pulse) : (byte)150;
            var col = sp.Studied ? new ImColor8(110, 230, 140, al) : new ImColor8(255, 180, 70, al);
            for (int k = 0; k < (placing ? 2 : 1); k++)
            {
                double r = k == 0 ? 1.6 : 2.2 + 1.2 * pulse;
                var pts = new double3[28];
                for (int i = 0; i < pts.Length; i++) { double a = i * 2 * Math.PI / pts.Length; pts[i] = sp.At + e * (r * Math.Cos(a)) + n * (r * Math.Sin(a)) + up * 0.08; }
                Line(cam, body, dl, pts, true, col, placing ? 2.5f : 1.8f);
            }
            string label = $"{sp.Name}{(sp.Studied ? "" : "  -  not studied")}";
            float w = ImGui.CalcTextSize(label).X + 18;
            float2 a0 = s + new float2(-w / 2, -42), b0 = a0 + new float2(w, 22);
            dl.AddRectFilled(a0, b0, new ImColor8(12, 18, 27, 215), 6);
            dl.AddRect(a0, b0, col, 6);
            dl.AddText(a0 + new float2(9, 3), new ImColor8(235, 240, 246, 255), label);
            dl.AddLine(new float2(s.X, b0.Y), s, col, 1.5f);
            if (Hovering(mouse, a0.X, a0.Y, w, 22))
                dl.AddText(new float2(a0.X, a0.Y - 20), new ImColor8(255, 255, 255, 240), sp.Studied ? Drills.Numbers(sp) : "take its core to a habitat or the science module: a kitten studies it there");
        }
    }
}
