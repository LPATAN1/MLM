using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.UI;
using KSA;
using static KittenJeb.Game.Base.MiningWorld;
using static KittenJeb.Game.Base.MiningMachines;

namespace KittenJeb.Game.Base;

/// <summary>The base window's MINING tab and the composition map in the RTS view (docs/MINING.md 5): mark prospecting areas and mine zones (dragged out on
/// the ground), unload machines, each machine's work and battery, the map's layer (what is known, cell by cell, its colour scale), the plant's flows.</summary>
internal static class MiningUi
{
    public enum Layer { Off, Ice, Iron, Ilmenite, Aluminium, Silicon, NativeIron, Regolith, Rocks, Sunlight }
    public static Layer Shown = Layer.Ice;
    public static bool ShowMap = true;

    private static string _msg = "";
    private static void Say(string m) { _msg = m; KittenJeb.Util.Log.Info("Mining: " + m); }

    // ------------------------------------------------------------------ the layers: value, scale, unit
    private static bool OnMars => StarAntRts.Body is { } b ? b.Id == "Mars" : Program.ControlledVehicle?.Parent?.Id == "Mars";
    private static (double v, double lo, double hi, string unit) Value(Known k, Layer l) => l switch
    {
        Layer.Ice => OnMars ? (k.H2O, 0, 50, "% water") : (k.H2O, 0, 6, "% water ice"),
        Layer.Iron => OnMars ? (k.FeO, 12, 34, "% FeO") : (k.FeO, 3, 20, "% FeO"),
        Layer.Ilmenite => (k.TiO2 / 0.526, 0, 12, "% ilmenite"),
        Layer.Aluminium => (k.Al2O3, OnMars ? 5 : 8, OnMars ? 14 : 30, "% Al2O3"),
        Layer.Silicon => (k.SiO2, OnMars ? 36 : 40, 47, "% SiO2"),
        Layer.NativeIron => (k.FeMetal, 0, 3.0, "% native Fe"),          // up to 3 % on the scale: iron-meteorite spots reach 2-8 %
        Layer.Regolith => (k.Regolith, 2, 15, "m of regolith"),
        Layer.Rocks => (k.Rocks * 100, 0, 50, "% stones"),
        Layer.Sunlight => (k.Lit * 100, 0, 100, "% of the time sunlit"),
        _ => (0, 0, 1, ""),
    };

    /// <summary>A colour scale: dark blue, blue, teal, green, yellow (the ice layer: from bare grey to white-blue).</summary>
    private static ImColor8 Colour(double t, Layer l, byte alpha)
    {
        t = Math.Clamp(t, 0, 1);
        if (l == Layer.Ice)
        {
            if (t < 0.01) return new ImColor8(70, 70, 76, (byte)(alpha * 0.6));
            return new ImColor8((byte)(40 + 180 * t), (byte)(90 + 150 * t), 255, alpha);
        }
        (double r, double g, double b)[] stops = { (0.15, 0.05, 0.35), (0.20, 0.30, 0.65), (0.10, 0.60, 0.60), (0.35, 0.80, 0.30), (0.98, 0.90, 0.15) };
        double f = t * (stops.Length - 1);
        int i = Math.Min(stops.Length - 2, (int)f);
        double u = f - i;
        var (r0, g0, b0) = stops[i]; var (r1, g1, b1) = stops[i + 1];
        return new ImColor8((byte)(255 * (r0 + (r1 - r0) * u)), (byte)(255 * (g0 + (g1 - g0) * u)), (byte)(255 * (b0 + (b1 - b0) * u)), alpha);
    }

    private static float2? Screen(Camera cam, Celestial body, double3 ccf)
    {
        Vehicle? rv = Program.ControlledVehicle;
        if (rv == null || rv.Parent != body) return null;
        double3 ego = cam.GetPositionEgo(rv) + (ccf - Optimus.CcfOf(rv)).Transform(body.GetCcf2Cce());
        if (!cam.IsPointWithinFov(ego)) return null;
        float2 s = cam.EgoToScreen(ego);
        if (float.IsNaN(s.X)) return null;
        return Program.MainViewport.Position + s;
    }

    // ------------------------------------------------------------------ the RTS view: the map, the areas' outlines, what is under the mouse
    public static void DrawMap(Camera cam, IGameViewport vp, ImDrawListPtr dl, float2 mouse)
    {
        if (StarAntRts.Body is not Celestial body) return;
        // the areas
        foreach (Area a in Areas.Where(x => x.Body == body.Id))
        {
            var col = a.Kind == "mine" ? new ImColor8(255, 160, 60, 230) : new ImColor8(90, 200, 255, 230);
            var pts = new List<float2?>();
            foreach (var (x, y) in new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) })
                pts.Add(Screen(cam, body, Ground(body, a.ToCcf(new double3(x * a.Hx, y * a.Hy, 0))) + double3.Normalize(a.Origin) * 0.1));
            for (int i = 0; i < 4; i++) if (pts[i] is float2 p0 && pts[(i + 1) % 4] is float2 p1) dl.AddLine(p0, p1, col, 2.2f);
            if (pts[3] is float2 lab)
            {
                string txt = a.Kind == "mine" ? $"{a.Name}  {EstimateOf(a).Left:0.0} t left" : $"{a.Name}  {Coverage(a) * 100:0} % mapped";
                dl.AddText(lab + new float2(4, -18), col, txt);
            }
        }
        if (!ShowMap || Shown == Layer.Off) return;
        // the known cells within 350 m of the view's ground point, as coloured squares on the ground
        double3 centre = default;
        if (!StarAntRts.GroundAt(cam, vp.Position, vp.Position + new float2(vp.Size.X * 0.5f, vp.Size.Y * 0.5f), out centre)) return;
        Known? hover = null;
        double hd = 2.0;
        StarAntRts.GroundAt(cam, vp.Position, mouse, out double3 under);
        foreach (Known k in Map.Values)
        {
            if ((k.At - centre).Length() > 350) continue;
            var (v, lo, hi, _) = Value(k, Shown);
            double3 up = double3.Normalize(k.At);
            double3 e = double3.Cross(new double3(0, 0, 1), up);
            if (e.LengthSquared() < 1e-12) e = new double3(1, 0, 0);
            e = double3.Normalize(e) * (CellM / 2);
            double3 n = double3.Cross(up, e);
            double3 lift = up * 0.08;
            float2? a0 = Screen(cam, body, k.At - e - n + lift), a1 = Screen(cam, body, k.At + e - n + lift), a2 = Screen(cam, body, k.At + e + n + lift), a3 = Screen(cam, body, k.At - e + n + lift);
            if (a0 is not float2 p0 || a1 is not float2 p1 || a2 is not float2 p2 || a3 is not float2 p3) continue;
            dl.AddQuadFilled(p0, p1, p2, p3, Colour((v - lo) / (hi - lo), Shown, k.Level >= 2 ? (byte)200 : (byte)140));
            if (k.Level >= 2) dl.AddQuad(p0, p1, p2, p3, new ImColor8(255, 255, 255, 200), 1.5f);
            double d = (k.At - under).Length();
            if (d < hd) { hd = d; hover = k; }
        }
        // the scale, bottom left
        float lx = vp.Position.X + 20, ly = vp.Position.Y + vp.Size.Y - 70;
        var (_, l0, l1, unit) = Value(new Known(), Shown);
        for (int i = 0; i < 100; i++) dl.AddRectFilled(new float2(lx + i * 2.2f, ly), new float2(lx + i * 2.2f + 2.3f, ly + 12), Colour(i / 99.0, Shown, 230));
        dl.AddText(new float2(lx, ly - 18), new ImColor8(255, 255, 255, 230), $"MAP: {Shown}   {l0:0.#} .. {l1:0.#} {unit}   (white edge: drilled core)");
        if (hover != null)
        {
            string t = $"{(hover.Level >= 2 ? "CORE (exact)" : "SCAN (+-10..25 %)")}\n{(hover.IceTop < 0.005 ? $"water in its minerals {hover.H2O:0.0} %" : $"ice {hover.H2O:0.00} % under {hover.IceTop:0.00} m dry")}\nFeO {hover.FeO:0.0} %  ilmenite {hover.TiO2 / 0.526:0.0} %  native Fe {hover.FeMetal:0.00} %\n"
                       + $"Al2O3 {hover.Al2O3:0.0} %  SiO2 {hover.SiO2:0.0} %\nregolith {hover.Regolith:0.0} m  stones {hover.Rocks * 100:0} %\nsunlit {hover.Lit * 100:0} % of the time{(hover.Psr ? "  PERMANENT SHADOW" : "")}";
            dl.AddRectFilled(mouse + new float2(16, 12), mouse + new float2(330, 130), new ImColor8(10, 14, 20, 220));
            dl.AddText(mouse + new float2(22, 16), new ImColor8(255, 255, 255, 240), t);
        }
    }

    // ------------------------------------------------------------------ the tab
    /// <summary>Machines without printing them: the DEBUG tab (437).</summary>
    internal static void Debug(Action<string> place)
    {
        foreach (var (name, id) in new[] { ("Prospector rover", "prospector"), ("Drum excavator", "excavator"), ("Haul truck", "truck"), ("Bucket-wheel excavator", "bwe") }) { if (ImGui.Button(name)) BaseUi.Say(Deliver(id)); ImGui.SameLine(); }
        if (ImGui.Button("1 mini hauler in stock")) BaseUi.Say(Drills.DebugHauler()); ImGui.SameLine();
        if (ImGui.Button("Core hole (studied)")) { place("area:core"); BaseUi.Say("click where the drill will stand"); }
    }

    public static void Tab(Action<string> place)
    {
        if (_msg.Length > 0) Gui.TextColored(in Gui.Orange, _msg);
        // 1. prospecting
        ImGui.Text("1. PROSPECTING - map what the ground holds before digging");
        if (ImGui.Button("Mark a prospecting area")) { place("area:prospect"); Say("drag out the prospecting area in the RTS view"); }
        Gui.TextColored(in Gui.Muted, "The rover sweeps the area in lanes 4 m apart (neutron spectrometer: ice; radar: regolith depth, stones; LIBS/XRF: Fe, Ti, Al, Si), then drills cores.");
        // the map
        bool sm = ShowMap;
        if (ImGui.Checkbox("Show the map in the RTS view", ref sm)) ShowMap = sm;
        ImGui.SameLine();
        ImGui.SetNextItemWidth(160);
        string[] names = Enum.GetNames<Layer>();
        int li = (int)Shown;
        if (ImGui.Combo("layer##minelayer", ref li, names, names.Length)) Shown = (Layer)li;
        ImGui.Text($"Known cells: {Map.Count} ({Map.Values.Count(k => k.Level >= 2)} cored)");
        ImGui.Separator();
        // 2. machines
        ImGui.Text("2. MACHINES");
        foreach (Machine m in All)
        {
            ImGui.PushID(m.Id);
            float4 c = m.BatteryJ / m.CapJ < 0.25 ? Gui.Red : m.Hold ? Gui.Orange : Gui.Green;
            Gui.TextColored(in c, $"{m.Name}  {m.BatteryJ / m.CapJ * 100:0} %  {(m.Kind == "excavator" ? $"{m.LoadKg:0} kg  " : "")}{m.Task}");
            ImGui.SameLine();
            if (ImGui.SmallButton(m.Hold ? "START" : "STOP")) m.Hold = !m.Hold;
            ImGui.SameLine();
            var mine = Areas.Where(a => a.Kind == (m.Kind == "prospector" ? "prospect" : "mine")).ToList();
            string[] items = new[] { "auto" }.Concat(mine.Select(a => a.Name)).ToArray();
            int sel = Math.Max(0, mine.FindIndex(a => a.Id == m.AreaId) + 1);
            ImGui.SetNextItemWidth(140);
            if (ImGui.Combo("##area", ref sel, items, items.Length)) m.AreaId = sel == 0 ? 0 : mine[sel - 1].Id;
            ImGui.PopID();
        }
        ImGui.Separator();
        // 3. mine zones
        ImGui.Text("3. MINING - strip the top 0.5 m with the excavators");
        if (ImGui.Button("Mark a mine zone")) { place("area:mine"); Say("drag out the mine zone in the RTS view (best on mapped ground)"); }
        foreach (Area a in Areas.ToList())
        {
            ImGui.PushID(1000 + a.Id);
            if (a.Kind == "prospect")
            {
                ImGui.Text($"{a.Name}: {2 * a.Hx:0} x {2 * a.Hy:0} m, {Coverage(a) * 100:0} % mapped");
                ImGui.SameLine();
                // the area becomes a mine zone, exactly as it is (its map stays: the map is of the ground, not of the area)
                if (ImGui.SmallButton("TURN INTO MINE ZONE"))
                {
                    Say(TurnIntoMine(a));
                    ImGui.PopID();
                    continue;
                }
            }
            else
            {
                Estimate e = EstimateOf(a);
                ImGui.Text($"{a.Name}: {2 * a.Hx:0} x {2 * a.Hy:0} m, map {e.Known * 100:0} %: {e.Left:0.0} of {e.Tonnes:0.0} t left");
                Gui.TextColored(in Gui.Muted, $"   in it: ice {e.Ice * 1000:0} kg, ilmenite {e.Ilmenite * 1000:0} kg, native iron {e.Iron * 1000:0} kg, plagioclase {e.Anorthite:0.0} t");
            }
            ImGui.SameLine();
            bool pz = a.Paused;
            if (ImGui.Checkbox("pause", ref pz)) a.Paused = pz;
            ImGui.SameLine();
            if (ImGui.SmallButton("remove")) { Areas.Remove(a); MiningDraw.Forget(a.Id); foreach (Machine m in All) if (m.AreaId == a.Id) m.AreaId = 0; }
            ImGui.PopID();
        }
        ImGui.Separator();
        // 4. the refinery (its process chain, crew and stations: the PRODUCTION panel)
        ImGui.Text("4. REFINERY (BUILD > INDUSTRY; its process chain, crew and stations in PRODUCTION)");
        foreach (BaseWorld.Site s in BaseWorld.Sites.Where(x => x.Bp.Id == "plant"))
        {
            Plant p = PlantOf(s)!;
            ImGui.Text($"{s.Name}: {(s.Complete ? "built" : $"building ({s.Current?.Name})")}  -  {p.Status}");
            Gui.TextColored(in Gui.Muted, $"   power {p.DemandW / 1000:0.0} kW wanted, {p.Supply * 100:0} % given    hopper {p.RawKg:0} / {Plant.HopperCapKg:0} kg   delivered {p.DeliveredKg / 1000:0.00} t   ingots cast {p.IngotsMade:0}");
            if (CatchUp.Status(s.Id) is string cu && cu.Length > 0) Gui.TextColored(in Gui.Muted, "   " + cu);
            ImGui.Text("   cells:"); ImGui.SameLine();
            if (ImGui.RadioButton($"balanced##cm{s.Id}", p.CellMode == 0)) p.CellMode = 0; ImGui.SameLine();
            if (ImGui.RadioButton($"iron first##cm{s.Id}", p.CellMode == 1)) p.CellMode = 1; ImGui.SameLine();
            if (ImGui.RadioButton($"aluminium / silicon first##cm{s.Id}", p.CellMode == 2)) p.CellMode = 2; ImGui.SameLine();
            if (ImGui.RadioButton($"sinter feedstock first##cm{s.Id}", p.CellMode == MiningWorld.FeedFirst)) p.CellMode = MiningWorld.FeedFirst; ImGui.SameLine();
            if (ImGui.RadioButton($"plagioclase first##cm{s.Id}", p.CellMode == MiningWorld.PlagFirst)) p.CellMode = MiningWorld.PlagFirst;
            Gui.TextColored(in Gui.Muted, $"   pools waiting: Fe {p.PoolFe:0.0} kg, Al {p.PoolAl:0.0} kg, Si {p.PoolSi:0.0} kg, Ti {p.PoolTi:0.0} kg{(p.PoolCu > 0 ? $", Cu {p.PoolCu:0.0} kg" : "")}; bath: plagioclase {p.CellAn:0} kg, TiO2 {p.CellTiO2:0} kg");
            Gui.TextColored(in Gui.Muted, $"   iron from the tailings' FeO: {p.TailFeOKg + p.CellSilFeO:0.0} kg FeO waiting ({p.CellSilKg:0} kg silicate in the cells' bath), iron pool {p.PoolFe:0.0} / {FeIngotKg:0} kg");
            if (!BasePower.JunctionUp(s)) Gui.TextColored(in Gui.Red, "   NO POWER: its junction is not built yet (Receiving stage)");
            else if (BasePower.NetOf(s) is not BasePower.Net net || net.Sites.Count < 2) Gui.TextColored(in Gui.Red, "   NO POWER: not cabled to the solar arrays / a battery bank yet (the Optimus lay the cable: they need cable reels)");
            else if (p.Supply < 0.99) Gui.TextColored(in Gui.Orange, $"   the network gives {p.Supply * 100:0} % of what it wants: more solar arrays or a battery bank");
        }
        // the charging pads
        foreach (BaseWorld.Site s in BaseWorld.Sites.Where(x => x.Bp.Id == "charger"))
        {
            double sup = SupplyOf(s);
            var who = All.Where(m => m.Charging && m.PlantId == s.Id).Select(m => m.Name).ToList();
            float4 c = !s.Complete ? Gui.Muted : sup < 0.05 ? Gui.Red : Gui.Green;
            Gui.TextColored(in c, $"{s.Name}: {(s.Complete ? (sup < 0.05 ? "NO POWER (cable its junction to the grid)" : $"power {sup * 100:0} %") : "being built")}{(who.Count > 0 ? "  -  charging " + string.Join(", ", who) : "")}");
        }
        Gui.TextColored(in Gui.Muted, "docs/MINING.md explains every step and the numbers behind it.");
    }
}
