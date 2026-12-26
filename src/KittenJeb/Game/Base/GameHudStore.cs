using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Base.BaseWorld;
using static KittenJeb.Game.Base.HudKit;

namespace KittenJeb.Game.Base;

/// <summary>The colony store in the HUD (12-23): its row in the colony panel and its panel - what the Optimus carry down to it, the lift, what is under the ground.</summary>
internal static partial class GameHud
{
    private static readonly Col ColStore = new(150, 178, 214);
    private static readonly string[] StowNames = { "OFF", "KEEP ONE STACK UP", "SEND ALL DOWN" };
    private static readonly string[] StowSays =
    {
        "The stockpiles stay as they are.",
        "Idle Optimus carry the stockpiles down. One stack of each material stays up.",
        "Idle Optimus carry everything down, except what a site or a machine is waiting for.",
    };

    private static (string, Col) StoreState(Site s) => Warehouse.Of(s).Phase switch
    {
        Warehouse.Phase.Up => ("LIFT UP", Good), Warehouse.Phase.Away => ("LIFT AWAY", Accent), _ => ("DOOR MOVING", Accent),
    };

    private static int StoreTotal() => Store.Values.Sum();

    private static bool StorePanel(ImDrawListPtr dl, Site site, (float2 a, float2 b) cr)
    {
        var held = Store.Where(kv => kv.Value > 0 && kv.Key != Item.None).OrderByDescending(kv => kv.Value).Take(24).ToList();
        const int cols = 3;
        int rows = Math.Max(1, (held.Count + cols - 1) / cols);
        const float w = 560;
        float h = 236 + rows * 34;
        float2 p0 = VP0;
        float x0 = cr.a.X - w - 12 >= p0.X + 2 ? cr.a.X - w - 12 : cr.b.X + 12, y0 = Math.Clamp(cr.a.Y, p0.Y + 2, Math.Max(p0.Y + 2, p0.Y + VS.Y - h - 2));
        float2 a = Float("drill", V(x0, y0), V(w, h), 50), b = a + V(w, h);
        _sideRect = (a, b);
        Glass(dl, a, b, 12, ColStore);
        Header(dl, a, b, "", ColStore, "", "", 12, 50);
        bool over = In(a, b);
        if (!Image(dl, "bp_warehouse", a + V(10, 8), a + V(66, 46), 255, 5)) Icon(dl, "box", a + V(38, 28), 12, ColStore);
        Caps(dl, a + V(76, 9), site.Name.ToUpperInvariant(), Text, 16, 1.2f);
        var (st, sc) = StoreState(site);
        Txt(dl, a + V(76, 29), Muted, $"{StoreTotal():#,0} items under the ground", 13);
        Pill(dl, V(b.X - 52 - W(st) - 16, a.Y + 14), st, sc);
        if (Btn(dl, V(b.X - 40, a.Y + 12), V(b.X - 12, a.Y + 36), "X", Muted)) { _drill = 0; return true; }
        float x = a.X + 16, y = a.Y + 58, iw = w - 32;
        Caps(dl, V(x, y), "OPTIMUS CARRY THE STOCKPILES DOWN", A(Text, 220), 13, 1.2f);
        int going = BaseJobs.Stowing;
        string gs = $"{going} carrying now";
        if (going > 0) Txt(dl, V(b.X - 16 - W(gs, 13), y), Good, gs, 13);
        y += 21;
        float[] ws = { 90, 206, 170 };
        Col[] cs = { Muted, Accent, Good };
        float bx = x;
        for (int i = 0; i < 3; i++)
        {
            if (Btn(dl, V(bx, y), V(bx + ws[i], y + 28), StowNames[i], cs[i], (int)Warehouse.Mode == i, true, 13) && (int)Warehouse.Mode != i)
            {
                Warehouse.Mode = (Warehouse.Stow)i;
                Log.Info($"Base: stockpiles to the colony store: {StowNames[i].ToLowerInvariant()}");
            }
            bx += ws[i] + 8;
        }
        y += 34;
        Txt(dl, V(x, y), Muted, StowSays[(int)Warehouse.Mode], 13);
        y += 18;
        Txt(dl, V(x, y), Muted, "What a site or a machine needs comes back up on the lift by itself.", 13);
        y += 24;
        dl.AddLine(V(x, y), V(x + iw, y), new Col(255, 255, 255, 30), 1);
        y += 8;
        // the deck: its three places
        Txt(dl, V(x, y + 6), A(Text, 220), "ON THE LIFT", 13);
        for (int i = 0; i < site.Slots.Count && i < 3; i++)
        {
            Slot sl = site.Slots[i];
            float2 ca = V(x + 96 + i * 146, y), cb = ca + V(138, 28);
            Box(dl, ca, cb, new Col(14, 21, 32, 235), 6);
            if (sl.Item != Item.None && sl.Count + sl.Incoming > 0)
            {
                ItemPic(dl, sl.Item, V(ca.X + 16, ca.Y + 14), 11);
                Txt(dl, V(ca.X + 34, ca.Y + 6), sl.Lifted ? Good : Text, $"{sl.Count} / {BaseCatalog.Of(sl.Item).PerSlot}{(sl.Lifted ? "  came up" : "")}", 13);
            }
            else Txt(dl, V(ca.X + 34, ca.Y + 6), Muted, "empty", 13);
        }
        y += 38;
        Caps(dl, V(x, y), "UNDER THE GROUND", A(Text, 220), 13, 1.2f);
        y += 22;
        if (held.Count == 0) Txt(dl, V(x, y + 4), Muted, "Empty.", 13);
        float cw = iw / cols;
        for (int i = 0; i < held.Count; i++)
        {
            float cx = x + i % cols * cw, cy = y + i / cols * 34;
            ItemPic(dl, held[i].Key, V(cx + 13, cy + 14), 12);
            string n = $"{held[i].Value:#,0}";
            Txt(dl, V(cx + 32, cy + 5), Text, n, 15);
            string nm = Short(BaseCatalog.Of(held[i].Key).Name);
            float nx = cx + 40 + W(n, 15);
            while (nm.Length > 3 && W(nm, 12) > cx + cw - nx - 6) nm = nm[..^1];
            Txt(dl, V(nx, cy + 7), Muted, nm, 12);
        }
        return over;
    }
}
