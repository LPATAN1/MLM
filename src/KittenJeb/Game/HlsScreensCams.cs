using System;
using System.Collections.Generic;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;

namespace KittenJeb.Game;

/// <summary>The ship's own cameras on the cabin's screens (12-17): every built-in one KittenCam knows of this ship (tools/cams), on NAV
/// beside the touchdown ones, and the docking ones of both ships on DOCK.</summary>
internal static partial class HlsScreens
{
    private static readonly string?[] NavShip = new string?[11], NavShip2 = new string?[11], DockCam = new string?[11];
    private static readonly bool[] NavList = new bool[11], DockLive = new bool[11], DockTheirs = new bool[11];
    private static readonly int[] NavPage = new int[11];

    /// <summary>The ship's cameras worth a button on NAV: not those the page already has as LEG / DOOR / HULL / ENGINES.</summary>
    private static List<(string id, string name, string host)> NavCams(Vehicle v)
    {
        var list = new List<(string id, string name, string host)>();
        foreach (var c in LiveFeeds.ShipCameras(v))
            if (!c.name.StartsWith("Touchdown") && c.name is not ("Engines" or "Door" or "Hull")) list.Add(c);
        return list;
    }

    /// <summary>The docking cameras of one side. Docked, KSA has made one vehicle of both ships: told apart by their hulls.</summary>
    private static List<(string id, string name, string host)> DockCams(Vehicle v)
    {
        var list = new List<(string id, string name, string host)>();
        foreach (var c in LiveFeeds.ShipCameras(v)) if (c.name.StartsWith("Docking")) list.Add(c);
        return list;
    }

    private static bool OurHullCam(string host) => host.StartsWith("KJHLS_") || host.StartsWith("KJ_CARGO_");

    /// <summary>One ship camera's live picture, cropped to the box, with its name; false while there is none to show yet.</summary>
    private static bool ShipCamPane(Vehicle v, string id, string name, float mx, float my, float mw, float mh, bool active)
    {
        string key = "shipcam_" + v.Id + "_" + id;
        bool on = LiveFeeds.Want(key, v, () => LiveFeeds.ShipCameraPose(v, id), 1 / CamHz);
        _perfFeed++;
        ImTextureRef? tex = on ? LiveFeeds.Texture(key) : null;
        float ar = mw / mh / (16f / 9f), u0 = ar < 1 ? (1 - ar) / 2 : 0, v0 = ar > 1 ? (1 - 1 / ar) / 2 : 0;
        if (tex is ImTextureRef t) Image(t, mx, my, mw, mh, u0, v0, 1 - u0, 1 - v0);
        else
        {
            Fill(mx, my, mw, mh, Card2C);
            TextMid(mx + mw / 2, my + mh / 2, 16, !LiveFeeds.Available ? "NO CAMERA FEED (KITTENCAM)" : on ? "ACQUIRING" : "NO FREE VIEW", GreyC, 0);
        }
        string label = name.ToUpperInvariant();
        Fill(mx, my, Measure(label, 15) + 46, 26, new ImColor8(0, 0, 0, 150));
        Circle(mx + 14, my + 13, 4, tex is not null ? RedC : GreyC, 4);
        TextMid(mx + 26, my + 13, 15, label, WhiteC);
        Frame(mx, my, mw, mh, active ? BlueC : RuleC, active ? 2 : 1);
        return tex is not null;
    }

    /// <summary>DOCK's big picture in place of the drawing: the docking cameras of this ship or of the other one.</summary>
    private static void DockPicture(Vehicle v, Vehicle? t, bool docked, double gap, float x, float y, float w, float h, float rowY)
    {
        int s = _screen;
        var ours = new List<(string id, string name, string host)>();
        var theirs = new List<(string id, string name, string host)>();
        foreach (var c in DockCams(v)) (docked && !OurHullCam(c.host) ? theirs : ours).Add(c);
        Vehicle tv = docked || t == null ? v : t;
        if (!docked && t != null) theirs = DockCams(t);
        if (theirs.Count == 0) DockTheirs[s] = false;
        var list = DockTheirs[s] ? theirs : ours;
        Vehicle of = DockTheirs[s] ? tv : v;
        int at = list.FindIndex(c => c.id == DockCam[s]);
        if (at < 0 && list.Count > 0) { at = Math.Max(0, list.FindIndex(c => c.name.EndsWith(docked || gap < 8 ? "aft" : "approach"))); DockCam[s] = list[at].id; }
        if (list.Count == 0)
        {
            Fill(x, y, w, h, Card2C);
            TextMid(x + w / 2, y + h / 2, 16, "NO DOCKING CAMERA ON THIS SHIP", GreyC, 0);
        }
        else if (ShipCamPane(of, list[at].id, list[at].name, x, y, w, h, false) && list[at].name.EndsWith("approach"))
        {
            // the straight-out camera: its centre
            float cx = x + w / 2, cy = y + h / 2;
            Circle(cx, cy, 26, GreenC, 1.2f);
            Line(cx - 44, cy, cx - 10, cy, GreenC, 1.2f); Line(cx + 10, cy, cx + 44, cy, GreenC, 1.2f);
            Line(cx, cy - 44, cx, cy - 10, GreenC, 1.2f); Line(cx, cy + 10, cx, cy + 44, GreenC, 1.2f);
        }
        float bw = (w - 4 * 8) / 5;
        for (int i = 0; i < Math.Min(list.Count, 4); i++)
            if (Button(x + i * (bw + 8), rowY, bw, 32, list[i].name.Replace("Docking ", "").ToUpperInvariant(), true, i == at)) DockCam[s] = list[i].id;
        if (Button(x + 4 * (bw + 8), rowY, bw, 32, "OTHER SHIP", theirs.Count > 0, DockTheirs[s])) { DockTheirs[s] = !DockTheirs[s]; DockCam[s] = null; }
    }
}
