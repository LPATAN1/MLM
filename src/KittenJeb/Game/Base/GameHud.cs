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

/// <summary>
/// The colony's game HUD in the RTS view (user 11-12: "botones en la pantalla como están RTS ON y BASE ... como el menú para construir del
/// Surviving Mars, cada cosa con su foto y casilla, una UI guapa y bien ordenadita"). No window: drawn over the view like the RTS and BASE buttons.
/// - Top left: the resource bar (power, batteries, robots, gases, ingots, parts), each with its picture; its detail on hover.
/// - Bottom: the build bar - six categories on hexagonal badges; one open: its buildings as tiles above it, each with its picture (rendered
///   from its real models: tools/hls/blender/thumbs.py), its name and what it costs against what is in stock; on hover a card with its
///   description; a click places it (as from the BASE window).
/// - Right: the colony's machines (refinery, printer: status, crew, progress) and the sites being built; a click opens the BASE window.
/// The BASE window stays as it was, for everything in detail.
/// Each panel can be moved (user 11-12): right click on it - a small menu: unlock (then drag it with the left button), lock, put it back; kept in config.json.
/// </summary>
internal static partial class GameHud
{
    private static string _open = "";                  // the build category open ("" none)
    private static string _hover = "";
    private static readonly Dictionary<string, float> Anim = new();
    private static double _lastWall = double.NaN;
    private static float _dt;

    // ------------------------------------------------------------------ the pictures (KJ_ICON_<name> textures, KJBASE/Icons)
    private static readonly Dictionary<string, ImTextureRef?> Tex = new();

    internal static ImTextureRef? Pic(string name)
    {
        if (name.Length == 0) return null;                    // no picture (HLS): its glyph instead
        if (Tex.TryGetValue(name, out ImTextureRef? t)) return t;
        ImTextureRef? r = null;
        try
        {
            TextureReference tr = ModLibrary.Get<TextureReference>("KJ_ICON_" + name);
            if (tr != null && tr.Texture != null)
            {
                if (!tr.ImguiTextureRef.HasValue) tr.BindToImgui(Program.LinearClampedSampler);
                r = tr.ImguiTextureRef;
            }
        }
        catch (Exception ex) { Log.Debug($"HUD picture {name}: {ex.Message}"); }
        Tex[name] = r;
        return r;
    }

    internal static bool Image(ImDrawListPtr dl, string name, float2 a, float2 b, byte alpha = 255, float round = 6)
    {
        if (Pic(name) is not ImTextureRef t) return false;
        dl.AddImageRounded(t, a, b, V(0, 0), V(1, 1), new ImColor8(255, 255, 255, alpha), round, ImDrawFlags.None);
        return true;
    }

    /// <summary>A part of a picture, without round corners.</summary>
    internal static bool Picture(ImDrawListPtr dl, string name, float2 a, float2 b, float2 uv0, float2 uv1, byte alpha)
    {
        if (Pic(name) is not ImTextureRef t) return false;
        dl.AddImage(t, a, b, uv0, uv1, new ImColor8(255, 255, 255, alpha));
        return true;
    }

    /// <summary>A whole picture on any four corners (from its upper left, clockwise).</summary>
    internal static bool Quad(ImDrawListPtr dl, string name, float2 a, float2 b, float2 c, float2 d, byte alpha)
    {
        if (Pic(name) is not ImTextureRef t) return false;
        dl.AddImageQuad(t, a, b, c, d, V(0, 0), V(1, 0), V(1, 1), V(0, 1), new ImColor8(255, 255, 255, alpha));
        return true;
    }

    public static string PicOf(Item i) => i switch
    {
        Item.Beam => "item_beam", Item.Plate => "item_plate", Item.Footing => "item_footing", Item.KitAirlock => "item_kit_airlock", Item.KitSystems => "item_kit_systems",
        Item.KitInterior => "item_kit_interior", Item.KitSolar => "item_kit_solar", Item.SackRegolith => "item_sack_raw", Item.SackIron => "item_sack_proc",
        Item.Battery => "item_battery", Item.Cable => "item_tool_reel", Item.PadTiles => "item_tiles", Item.IronCrate => "item_crate_iron", Item.TiO2Crate => "item_crate_tio2",
        Item.AnorthiteCrate => "item_crate_anorthite", Item.O2Bottle => "item_bottle_o2", Item.H2Bottle => "item_bottle_h2", Item.WaterBottle => "item_bottle_water",
        Item.IngotFe => "item_ingot_fe", Item.IngotAl => "item_ingot_al", Item.IngotTi => "item_ingot_ti", Item.IngotSi => "item_ingot_si", Item.IngotCu => "item_ingot_cu", Item.FeedCrate => "item_crate_feed",
        Item.PvModule => "item_pv_pallet", Item.BatteryT2 => "item_battery_t2", Item.BatteryT3 => "item_battery_t3", Item.MiniReactor => "item_mini_reactor", Item.IngotAlSi => "item_ingot_al",
        Item.PipeSection => "item_pipe", Item.Refractory => "item_refractory", Item.AnodeSet => "item_anode", Item.PvCassette => "item_pv_cassette", Item.FuelCanister => "item_fuel_canister",
        Item.Hauler => "item_hauler", Item.FoodCrate => "item_food", Item.MarsModule or Item.MarsSqd or Item.MarsRtg or Item.FarmModule => "item_mars_unit",
        _ => "",
    };

    /// <summary>An item's picture, or its glyph if the picture is not there.</summary>
    internal static void ItemPic(ImDrawListPtr dl, Item it, float2 c, float half)
    {
        if (!Image(dl, PicOf(it), c - V(half, half), c + V(half, half), 255, 2)) Icon(dl, IconOf(it), c, half * 0.8f, ColourOf(it));
    }

    // ------------------------------------------------------------------ the build menu's entries
    private sealed record Entry(string Id, string Name, string Sub, string Pic, string Glyph, string Info);

    private static bool OnMars => Program.ControlledVehicle?.Parent?.Id == "Mars";
    /// <summary>What is made for Mars is on the bar only there.</summary>
    private static (string cat, string glyph, Col col)[] Cats => OnMars ? AllCats : AllCats[..^1];
    private static readonly (string cat, string glyph, Col col)[] AllCats =
    {
        ("STOCKPILES", "zone", new Col(84, 196, 120)), ("HABITATION", "home", new Col(110, 190, 255)), ("POWER", "power", new Col(250, 192, 64)),
        ("INDUSTRY", "factory", new Col(244, 140, 40)), ("FLUIDS", "drop", new Col(90, 170, 255)), ("MINING", "mine", new Col(200, 150, 100)), ("TRANSPORT", "pad", new Col(170, 140, 255)), ("SCIENCE", "factory", new Col(120, 220, 160)), ("MARS", "pad", new Col(226, 112, 62)),
    };

    private static List<Entry> EntriesOf(string cat)
    {
        Entry Bp(string id, string pic)
        {
            Blueprint b = BaseCatalog.Blueprints[id];
            return new Entry(id, Short(b.Name), Sub(b.Name), pic, IconOfBp(id), b.Info);
        }
        return cat switch
        {
            "STOCKPILES" => new()
            {
                new("zone:Raw", "Raw stockpile", "ore and regolith", "zone_raw", "zone", "Ore and regolith as dug. Drag it out on the ground; the robots stake it out."),
                new("zone:Processed", "Processed stockpile", "materials", "zone_proc", "zone", "The refinery's materials: ingots, bottled oxygen, hydrogen and water, crates of concentrate and of sinter feedstock."),
                new("zone:Parts", "Parts stockpile", "building parts", "zone_parts", "zone", "What the buildings take: beams, shell plates, footings, kits, cable reels, pad tiles."),
                Bp("warehouse", "bp_warehouse"),
            },
            "HABITATION" => new() { Bp("habitat", "bp_habitat"), Bp("farm", "bp_farm"), Bp("fridge", "bp_fridge") },
            "POWER" => new() { Bp("solar", "bp_solar"), Bp("battery", "bp_battery"), Bp("solar_t2", "bp_solar_t2"), Bp("battery_t2", "bp_battery_t2"), Bp("battery_t3", "bp_battery_t3"), Bp("nuke_mini", "bp_nuke_mini"), Bp("mars_rtg", "bp_mars_rtg"), Bp("solar_t3", "bp_solar_t3"), Bp("lamp", "bp_lamp"), Bp("nuke_t4", "bp_nuke_t4"),
                new("deliver:reactor", "Reactor module", "from the Earth, one crate", "bp_nuke_module", "power", "The T4 reactor module (a molten-salt thorium breeder with its first fuel, two sCO2 turbo-alternators, all in one cargo crate) set down from the cargo onto a T4 site whose cradle is built. The Optimus open its doors and connect it; then they build its shield, switchyard and radiators.") },
            "INDUSTRY" => new() { Bp("plant", "bp_plant"), Bp("cells", "bp_cells"), Bp("refinery_t2", "bp_refinery_t2"), Bp("printer", "bp_printer"), Bp("charger", "bp_charger"), Bp("robot_charger", "bp_robot_charger"), Bp("robot_factory", "bp_robot_factory"), Bp("fuel_plant", "bp_fuel_plant") },
            "MARS" => new() { Bp("mars_pad", "bp_mars_pad"), Bp("mars_plant", "bp_mars_plant"), Bp(MarsBase.MarsWorks.FarmId, "bp_mars_plant_t2"), Bp("mars_sqd", "bp_mars_sqd"), Bp("mars_rtg", "bp_mars_rtg") },
            "FLUIDS" => new()
            {
                new("pipe", "Pipeline", "buried, vacuum-jacketed", "bp_pipe", "drop", "Draw a pipe between buildings' ports: click a port (the stub with the valve by a refinery, a tank, a habitat), click the corners, click the other port. It snaps to ports and to other pipes (a tee). One fluid a network: it turns red if they would mix. The Optimus dig the trench, lay and weld a 4 m section at a time (printed pipe sections) and backfill it."),
                Bp("tank_sphere", "bp_tank_sphere"),
                Bp("splitter", "bp_splitter"),
            },
            "MINING" => new()
            {
                new("area:prospect", "Prospecting area", "survey", "area_prospect", "mine", "Drag out an area: a prospector rover sweeps it in lanes and maps what the ground holds, then drills cores where it is most interesting."),
                new("area:mine", "Mine zone", "excavation", "area_mine", "mine", "Drag out a zone on mapped ground: the excavators dig it lane by lane, layer by layer, and take the regolith to the refinery."),
                new("area:convert", "Prospect to mine zone", "convert", "area_convert", "mine", "Click a prospecting area: it becomes a mine zone, same place and size. Its map is kept and the excavators start on it."),
                Bp("asm_prospector", "bp_asm_prospector"),
                Bp("asm_excavator", "bp_asm_excavator"),
                Bp("asm_bwe", "bp_asm_bwe"),
                Bp("asm_truck", "bp_asm_truck"),
                Bp("drill_t1", "bp_drill_t1"), Bp("drill_t2", "bp_drill_t2"),
                new("deploy:hauler", "Mini hauler", "300 kg, printed", "mine_hauler", "robot", "A small battery haul truck, printed by the 3D printer. It loads under a T1 drill and carries 300 kg a trip to the refinery. Cheap, but its battery is small: give it a charging pad."),
            },
            "SCIENCE" => new() { Bp("lab_process", "bp_lab_process"), Bp("lab_science", "bp_lab_science") },
            "TRANSPORT" => new()
            {
                Bp("pad", "bp_pad"),
                new("deliver:kit", "Colony starter cargo", "from the Earth, once", "bp_cargo_kit", "ship", "What the first cargo ship brings, once: a supply container with every part of the first T1 base (4 solar arrays, 2 battery banks, the refinery, the 3D printer, a charging pad), spares, the systems kits for the processing lab (printed on the Moon) and the printer's first ingots, plus 2 prospector rovers and 2 drum excavators. Set down beside the Optimus crate; stake out the stockpiles and the Optimus carry it all there."),
                new("ship:hls", "HLS to lunar orbit", "deploy", "", "ship", "An HLS with legs and crew in a 20 km polar orbit over the base, 50 % propellant. Then pick a pad in its STARSHIP tab: LANDING PADS."),
            },
            _ => new(),
        };
    }

    private static Dictionary<Item, int> Cost(string id)
    {
        var need = new Dictionary<Item, int>();
        if (id == "deploy:hauler") need[Item.Hauler] = 1;
        if (BaseCatalog.Blueprints.TryGetValue(id, out Blueprint? b))
            foreach (StageDef st in b.Stages)
            {
                // the fuel farm runs with its first line: what that takes (the other two are added when there is material)
                if (id == MarsBase.MarsWorks.FarmId && st.Name == BaseCatalog.FarmSecond) break;
                foreach (ElementDef e in st.Elements) if (e.Needs != Item.None) need[e.Needs] = need.GetValueOrDefault(e.Needs) + 1;
            }
        return need;
    }

    private static void Act(Entry e)
    {
        // a building the colony has not researched yet (docs/PROGRESION.md): the research tree on it instead (debug: free materials place it anyway)
        if (ResearchTree.Locked(e.Id, out ResearchNode? lockBy) && lockBy != null && !DebugFree)
        {
            BaseUi.Say($"{e.Name} needs the research '{lockBy.Name}' (tier {lockBy.Tier}): RESEARCH");
            _research = true; _rBranch = lockBy.Branch; _rSel = lockBy.Id;
            return;
        }
        if (e.Id.StartsWith("zone:")) BaseUi.Place(e.Id, $"drag out the {e.Id[5..]} stockpile on the ground");
        else if (e.Id == "area:prospect") BaseUi.Place(e.Id, "drag out the prospecting area on the ground");
        else if (e.Id == "area:mine") BaseUi.Place(e.Id, "drag out the mine zone on the ground (best on mapped ground)");
        else if (e.Id == "area:convert")
        {
            if (MiningWorld.Areas.Any(a => a.Kind == "prospect")) BaseUi.Place(e.Id, "click the prospecting area to turn into a mine zone");
            else BaseUi.Say("no prospecting area yet: mark one first (MINING, Prospecting area)");
        }
        else if (e.Id is "deliver:reactor" or "deliver:kit" or "deliver:rover" or "ship:hls") BaseUi.Say(Econ.Orders.Order(e.Id));
        else if (e.Id == Crew.SpawnKitten.Id) BaseUi.Place(e.Id, "KITTEN: click the ground, or a rover to seat it there   -   right click: done");
        else if (e.Id == "deploy:hauler") BaseUi.Say(Drills.DeployHauler());
        else if (e.Id.StartsWith("deliver:")) BaseUi.Say(MiningMachines.Deliver(e.Id[8..]));
        else if (e.Id == "pipe") BaseUi.Place("pipe", "PIPES: click a building's pipe port (or a pipe), then the corners, then the other end   -   right click: drop the route / leave");
        else BaseUi.Place(e.Id, $"{e.Name}: left click on the ground to place it, Q/E to turn it");
    }

    // ------------------------------------------------------------------ every frame in the RTS view
    private static float2 _mouse;
    private static bool _click, _free;

    // ------------------------------------------------------------------ the panels that open, dragged by their header (user 12-23: "no los puedo mover por la pantalla")
    // drawn in this order: a later one is on top, and what is under it does not take the mouse
    private static readonly string[] FloatOrder = { "machine", "tank", "reactor", "drill", "goals", "tutorial", "tutorial0", "research", "crew" };
    private static readonly Dictionary<string, (float2 a, float2 b, float grab)> _floats = new();
    private static Dictionary<string, (float2 a, float2 b, float grab)> _floatsWere = new();
    private static string _fDrag = "";
    private static float2 _fFrom, _fOrig;
    private static bool _covered, _onBtn;

    private static bool Covered(string id)
    {
        int me = Array.IndexOf(FloatOrder, id);
        foreach (var (k, f) in _floatsWere)
            if (Array.IndexOf(FloatOrder, k) > me && _mouse.X >= f.a.X && _mouse.X <= f.b.X && _mouse.Y >= f.a.Y && _mouse.Y <= f.b.Y) return true;
        return false;
    }

    /// <summary>The top-left of a panel that opens: its own place, or where it was dragged; kept on screen. grab: the height of its header.</summary>
    private static float2 Float(string id, float2 def, float2 size, float grab)
    {
        var all = Config.Current.HudLayout.Floats;
        all.TryGetValue(id, out HudPanelPlace? pl);
        float2 Kept(float2 q) => V(Math.Clamp(q.X, VP0.X + 2, Math.Max(VP0.X + 2, VP0.X + VS.X - size.X - 2)), Math.Clamp(q.Y, VP0.Y + 2, Math.Max(VP0.Y + 2, VP0.Y + VS.Y - size.Y - 2)));
        if (_fDrag == id)
        {
            pl ??= all[id] = new HudPanelPlace();
            float2 q = Kept(_fOrig + (_mouse - _fFrom));
            pl.X = q.X - VP0.X; pl.Y = q.Y - VP0.Y;
        }
        float2 at = Kept(pl != null ? V(VP0.X + pl.X, VP0.Y + pl.Y) : def);
        _floats[id] = (at, at + size, grab);
        return at;
    }

    /// <summary>After a panel that opens is drawn: its header lights a grip under the mouse; a press on it (not on a button) drags the panel, a double
    /// click puts it back in its own place.</summary>
    private static bool Grip(string id, ImDrawListPtr dl)
    {
        if (!_floats.TryGetValue(id, out var f)) return false;
        bool drag = _fDrag == id;
        bool on = drag || _fDrag.Length == 0 && _drag.Length == 0 && _menu.Length == 0 && !_onBtn && In(f.a, V(f.b.X, f.a.Y + f.grab));
        if (!on) return drag;
        float cx = (f.a.X + f.b.X) / 2;
        for (int i = -3; i <= 3; i++)
            for (int j = 0; j < 2; j++)
                Box(dl, V(cx + i * 6 - 1, f.a.Y + 3 + j * 4), V(cx + i * 6 + 1, f.a.Y + 5 + j * 4), drag ? Accent : A(Text, 200), 0);
        ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeAll);
        if (!drag && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) { if (Config.Current.HudLayout.Floats.Remove(id)) Config.Save(); }
        else if (!drag && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) { _fDrag = id; _fFrom = _mouse; _fOrig = f.a; }
        return true;
    }

    private static bool In(float2 a, float2 b) => _free && !_covered && _mouse.X >= a.X && _mouse.X <= b.X && _mouse.Y >= a.Y && _mouse.Y <= b.Y;

    private static float Ease(string key, bool on)
    {
        float v = Anim.GetValueOrDefault(key);
        v += ((on ? 1 : 0) - v) * Math.Min(1, _dt * 14);
        Anim[key] = v;
        return v;
    }

    /// <summary>Draws the HUD; true while the mouse is over it (the view does not take that click).</summary>
    public static bool Draw(IGameViewport vp, ImDrawListPtr worldDl, float2 mouse)
    {
        // its own layer (user 11-12: the prospecting grid and the HLS's screens were drawn over the menus): a window with no background, no inputs and
        // never brought to the front covering the view - above everything drawn on the world overlay (map, labels, 3D screens), under the game's windows
        ImGui.SetNextWindowPos(vp.Position);
        ImGui.SetNextWindowSize(new float2(vp.Size.X, vp.Size.Y));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(0, 0));
        ImGui.Begin("##kj_colony_hud", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoSavedSettings
                                       | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoDocking);
        ImGui.PopStyleVar(2);
        try { return DrawLayer(vp, ImGui.GetWindowDrawList(), mouse); }
        finally { ImGui.End(); }
    }

    private static bool DrawLayer(IGameViewport vp, ImDrawListPtr dl, float2 mouse)
    {
        double wall = Environment.TickCount64 / 1000.0;
        _dt = double.IsNaN(_lastWall) ? 0 : (float)Math.Clamp(wall - _lastWall, 0, 0.1);
        _lastWall = wall;
        // the scale (user 11-12, 2560x1440: "los menus son muy pequeños"): drawn at design size in a design-size view, then every vertex scaled up
        float sc = ScaleFor(vp);
        VP0 = vp.Position;
        VS = new float2(vp.Size.X / sc, vp.Size.Y / sc);
        mouse = VP0 + (mouse - VP0) * (1 / sc);
        int v0 = dl.VtxBuffer.Count;
        HudKit.TextScale = sc;
        try { return DrawScaled(vp, dl, mouse); }
        finally
        {
            HudKit.TextScale = 1;
            Span<ImDrawVert> vs = dl.VtxBuffer.Span;
            for (int i = v0; i < vs.Length; i++) vs[i].pos = VP0 + (vs[i].pos - VP0) * sc;
        }
    }

    /// <summary>The view's corner and its size in design pixels (the real size over the scale).</summary>
    private static float2 VP0, VS;

    /// <summary>The HUD's scale: the same share of the view at any size - its height over 900 px (the user's 900 px window 1.0 - as it was, user 11-12 "antes estaba bien"; 1080 1.2, 1440 1.6) - times the player's own (right-click menu).</summary>
    public static float ScaleFor(IGameViewport vp) => Math.Clamp(Config.Current.HudLayout.Scale, 0.5f, 2f);      // no automatic scale (user 11-12: the original size was right)

    private static bool DrawScaled(IGameViewport vp, ImDrawListPtr dl, float2 mouse)
    {
        _mouse = mouse;
        _free = !ImGui.GetIO().WantCaptureMouse && !HlsCrew.Captured;
        _click = _free && ImGui.IsMouseClicked(ImGuiMouseButton.Left);
        _frameN++;
        if (_seen.Count > 400) _seen.Clear();
        if (_btnE.Count > 1500) _btnE.Clear();
        bool over = false;
        _tips.Clear();
        _sideRect = null; _goalsRect = null;
        _floatsWere = new(_floats);
        _floats.Clear();
        if (_fDrag.Length > 0 && !ImGui.IsMouseDown(ImGuiMouseButton.Left)) { _fDrag = ""; Config.Save(); }
        try
        {
            _covered = Covered("");
            HudMarks.Clear();
            TutorialStep();
            if (_alone) { over |= Slide("tutorial0", dl, () => TutorialPanel(dl)); _covered = false; TutorialMark(dl); return over; }
            Rects.Clear();
            over |= Panel(PResources, () => Resources(vp, dl));
            over |= Panel(PBuild, () => BuildBar(vp, dl));
            over |= Panel(PColony, () => Colony(vp, dl));
            over |= Slide("machine" + _machine, dl, () => MachinePanel(vp, dl));
            over |= Slide("tank" + _tank, dl, () => TankPanel(vp, dl));
            over |= Slide("reactor" + _reactor, dl, () => ReactorPanel(vp, dl));
            over |= Slide("drill" + _drill, dl, () => DrillPanel(vp, dl));
            _covered = Covered("");
            over |= ResearchButton(vp, dl);
            over |= _tut != null ? Slide("tutorial", dl, () => TutorialPanel(dl)) : Slide("goals", dl, () => GoalsPanel(vp, dl));
            over |= Slide("research", dl, () => ResearchPanel(vp, dl), 18);
            over |= Slide("crew", dl, () => CrewPanel(vp, dl));
            _covered = false;
            Toast(vp, dl);
            over |= _fDrag.Length > 0;
            _covered = Covered("");           // the bars' own menus and dragging: not through a panel on top of them
            bool onPanel = Rects.Values.Any(r => In(r.a, r.b));
            if (HoverTank != 0 && !onPanel && !over && Sites.FirstOrDefault(x => x.Id == HoverTank) is Site hs && BaseFluids.TankOf(hs) is BaseFluids.Tank ht)
            {
                string body = string.Join("\n", TankLines(hs, ht));
                float2 tsz = TipSize(hs.Name.ToUpperInvariant(), body);
                float2 at = V(Math.Min(_mouse.X + 18, VP0.X + VS.X - tsz.X - 4), Math.Min(_mouse.Y + 18, VP0.Y + VS.Y - tsz.Y - 4));
                Tip(dl, at, hs.Name.ToUpperInvariant(), body);
            }
            over |= Arrange(vp, dl);
            _covered = false;
            TutorialMark(dl);
            FlushTips(dl);
            if (_open.Length > 0 && _free && _menu.Length == 0 && (ImGui.IsKeyPressed(ImGuiKey.Escape) || ImGui.IsMouseClicked(ImGuiMouseButton.Right) && !onPanel) && BaseUi.PlacingWhat.Length == 0) _open = "";
        }
        catch (Exception ex) { Log.Debug($"game HUD: {ex.Message}"); }
        return over;
    }

    // ------------------------------------------------------------------ moving the panels (user 11-12: "click derecho ... fijar/desfijar la posicion de la barra y con el click izquierdo moverla")
    private const string PResources = "RESOURCES", PBuild = "BUILD", PColony = "PRODUCTION";
    private static readonly Dictionary<string, (float2 a, float2 b, float2 def)> Rects = new();
    /// <summary>A list or a menu open that waits for the mouse.</summary>
    internal static bool WaitsForMouse => _menu.Length > 0 || _open.Length > 0;
    private static string _menu = "", _drag = "";
    private static float2 _menuAt, _dragFrom, _dragOrig;

    private static HudPanelPlace PlaceOf(string id) => id switch
    {
        PResources => Config.Current.HudLayout.Resources,
        PBuild => Config.Current.HudLayout.Build,
        _ => Config.Current.HudLayout.Colony,
    };

    /// <summary>A panel drawn: clicks on its contents only while it is locked (unlocked, a press drags it), none while the menu is open or one is dragged.</summary>
    private static bool Panel(string id, Func<bool> draw)
    {
        bool keep = _click;
        if (!PlaceOf(id).Locked || _menu.Length > 0 || _drag.Length > 0) _click = false;
        try { return draw(); }
        finally { _click = keep; }
    }

    /// <summary>A panel's top-left: where it goes by default plus where it was dragged, kept on screen.</summary>
    private static float2 Placed(string id, IGameViewport vp, float2 def, float2 size)
    {
        HudPanelPlace pl = PlaceOf(id);
        float2 p = VP0;
        float x = Math.Clamp(def.X + pl.X, p.X + 2, Math.Max(p.X + 2, p.X + VS.X - size.X - 2));
        float y = Math.Clamp(def.Y + pl.Y, p.Y + 2, Math.Max(p.Y + 2, p.Y + VS.Y - size.Y - 2));
        Rects[id] = (V(x, y), V(x + size.X, y + size.Y), def);
        return V(x, y);
    }

    /// <summary>Where a tooltip beside a panel goes: to its left, or to its right when there is no room (the panel dragged to the left edge).</summary>
    private static float SideTipX(IGameViewport vp, float panelX0, float panelX1, float tipW = 290)
        => panelX0 - tipW >= VP0.X ? panelX0 - tipW : panelX1 + 10;

    /// <summary>After the panels: the unlocked ones outlined, the right-click menu, dragging. True while the mouse is on any of it.</summary>
    private static bool Arrange(IGameViewport vp, ImDrawListPtr dl)
    {
        bool over = false;
        // unlocked: outlined, with how to move it
        foreach (var (id, r) in Rects)
        {
            if (PlaceOf(id).Locked) continue;
            bool dragging = _drag == id;
            Frame(dl, r.a - V(4, 4), r.b + V(4, 4), dragging ? Accent : A(Accent, 170), 12, dragging ? 2.5f : 1.5f);
            string hint = dragging ? "MOVING" : "UNLOCKED  -  drag to move  -  right click: lock";
            float tw = W(hint, 11) + 16;
            float2 ha = V(r.a.X, r.a.Y - 26 < VP0.Y ? r.b.Y + 8 : r.a.Y - 26);
            Box(dl, ha, ha + V(tw, 18), new Col(10, 15, 24, 225), 9);
            Txt(dl, ha + V(8, 2), Accent, hint, 11);
        }
        // the menu (right click on a panel)
        bool menuWasOpen = _menu.Length > 0;
        if (menuWasOpen) over |= Menu(vp, dl);
        else if (_free && _drag.Length == 0 && BaseUi.PlacingWhat.Length == 0 && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            foreach (var (id, r) in Rects)
                if (In(r.a, r.b)) { _menu = id; _menuAt = _mouse; over = true; break; }
        // dragging an unlocked panel with the left button
        if (_drag.Length == 0 && !menuWasOpen && _menu.Length == 0 && _free && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            foreach (var (id, r) in Rects)
                if (!PlaceOf(id).Locked && In(r.a, r.b)) { _drag = id; _dragFrom = _mouse; _dragOrig = V(PlaceOf(id).X, PlaceOf(id).Y); break; }
        if (_drag.Length > 0)
        {
            HudPanelPlace pl = PlaceOf(_drag);
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                pl.X = _dragOrig.X + _mouse.X - _dragFrom.X;
                pl.Y = _dragOrig.Y + _mouse.Y - _dragFrom.Y;
            }
            else
            {
                // let go: kept where it is seen (on screen), and saved
                if (Rects.TryGetValue(_drag, out var r)) { pl.X = r.a.X - r.def.X; pl.Y = r.a.Y - r.def.Y; }
                Config.Save();
                _drag = "";
            }
            over = true;
        }
        return over;
    }

    /// <summary>The right-click menu of a panel: lock / unlock it, put it back where it was, or all of them at once.</summary>
    private static bool Menu(IGameViewport vp, ImDrawListPtr dl)
    {
        HudPanelPlace pl = PlaceOf(_menu);
        bool anyFree = new[] { PResources, PBuild, PColony }.Any(id => !PlaceOf(id).Locked);
        var items = new List<(string text, Action act)>
        {
            pl.Locked ? ("Unlock position (drag to move)", () => pl.Locked = false) : ("Lock position", () => pl.Locked = true),
            ("Reset position", () => { pl.X = 0; pl.Y = 0; pl.Locked = true; }),
            ("Reset the opened panels' places", () => Config.Current.HudLayout.Floats.Clear()),
            ($"Bigger  (size {Config.Current.HudLayout.Scale * 100:0} %)", () => Config.Current.HudLayout.Scale = Math.Min(2f, Config.Current.HudLayout.Scale + 0.1f)),
            ("Smaller", () => Config.Current.HudLayout.Scale = Math.Max(0.5f, Config.Current.HudLayout.Scale - 0.1f)),
            ("Size: automatic", () => Config.Current.HudLayout.Scale = 1f),
            anyFree ? ("Lock all panels", () => { foreach (string id in new[] { PResources, PBuild, PColony }) PlaceOf(id).Locked = true; })
                    : ("Unlock all panels", () => { foreach (string id in new[] { PResources, PBuild, PColony }) PlaceOf(id).Locked = false; }),
        };
        const float w = 250, ih = 28;
        float h = 34 + items.Count * ih + 6;
        float2 p = VP0;
        float2 a = V(Math.Clamp(_menuAt.X, p.X + 2, p.X + VS.X - w - 2), Math.Clamp(_menuAt.Y, p.Y + 2, p.Y + VS.Y - h - 2)), b = a + V(w, h);
        Glass(dl, a, b, 8, Accent);
        Txt(dl, a + V(12, 9), A(Text, 220), _menu + (pl.Locked ? "  -  locked" : "  -  unlocked"), 13);
        bool clicked = _free && ImGui.IsMouseClicked(ImGuiMouseButton.Left);
        for (int i = 0; i < items.Count; i++)
        {
            float2 ia = V(a.X + 6, a.Y + 32 + i * ih), ib = V(b.X - 6, ia.Y + ih - 2);
            bool hov = In(ia, ib);
            if (hov) Box(dl, ia, ib, A(PanelHi, 230), 6);
            Txt(dl, ia + V(10, 6), hov ? Text : Muted, items[i].text, 13);
            if (hov && clicked) { items[i].act(); Config.Save(); _menu = ""; return true; }
        }
        bool inside = In(a, b);
        // closed by a click elsewhere, a right click elsewhere or Esc
        if (ImGui.IsKeyPressed(ImGuiKey.Escape) || clicked && !inside || _free && ImGui.IsMouseClicked(ImGuiMouseButton.Right) && !inside) _menu = "";
        return inside || clicked;
    }

    /// <summary>A panel (11-19: the game look, HudKitGame): cut corners, bevels, brackets, the glow line in its colour.</summary>
    private static void Glass(ImDrawListPtr dl, float2 a, float2 b, float r = 10, Col? accent = null, float glow = 0)
        => GamePanel(dl, a, b, accent ?? Accent, Math.Min(12, r + 2), glow);

    // ------------------------------------------------------------------ panels sliding in (11-19): each panel's vertices faded and lifted while it opens
    private static int _frameN;
    private static readonly Dictionary<string, int> _seen = new();

    private static float Intro(string key)
    {
        if (!_seen.TryGetValue(key, out int f) || f < _frameN - 1) Anim[key] = 0;
        _seen[key] = _frameN;
        float v = Anim.GetValueOrDefault(key);
        v += (1 - v) * Math.Min(1, _dt * 11);
        Anim[key] = v;
        return v;
    }

    private static void FadeIn(ImDrawListPtr dl, int v0, float e, float dy = 10)
    {
        if (e > 0.995f) return;
        Span<ImDrawVert> vs = dl.VtxBuffer.Span;
        float off = (1 - e) * dy;
        for (int i = v0; i < vs.Length; i++)
        {
            vs[i].pos = vs[i].pos + V(0, off);
            uint c = vs[i].col;
            vs[i].col = (uint)((c >> 24) * e) << 24 | (c & 0xFFFFFFu);
        }
    }

    /// <summary>A panel drawn sliding in the first frames it shows (nothing drawn: it starts over next time).</summary>
    private static bool Slide(string key, ImDrawListPtr dl, Func<bool> draw, float dy = 12)
    {
        int v0 = dl.VtxBuffer.Count;
        string id = key.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
        _covered = Covered(id);
        _onBtn = false;
        bool r = draw();
        r |= Grip(id, dl);
        if (dl.VtxBuffer.Count == v0) { _seen.Remove(key); return r; }
        FadeIn(dl, v0, Intro(key), dy);
        return r;
    }

    // ------------------------------------------------------------------ the resource bar
    private static bool Resources(IGameViewport vp, ImDrawListPtr dl)
    {
        float2 p = VP0;
        var bots = Optimus.AllBots().ToList();
        double gen = BasePower.Nets.Sum(n => n.Gen), load = BasePower.Nets.Sum(n => n.Load), st = BasePower.Nets.Sum(n => n.StoredJ), cap = BasePower.Nets.Sum(n => n.CapJ);
        int outN = bots.Count(b => b.At != Optimus.Where.Seat);
        var chips = new List<(string pic, string glyph, Item item, string val, string title, string tip, Col col)>
        {
            ("", "star", Item.None, Econ.Money.On ? Econ.Money.Str(Econ.Money.S.Usd) : "", "COMPANY", CompanyTip(), Good),
            ("", "power", Item.None, gen >= 1e6 ? $"{gen / 1e6:0.00} MW" : $"{gen / 1000:0.0}", "POWER", PowerTip(), gen + 1 >= load ? Warn : Bad),
            ("", "battery", Item.None, cap > 0 ? $"{st / cap * 100:0}%" : "--", "BATTERIES", BatteryTip(gen, load, st, cap), cap > 0 && st / cap < 0.2 ? Bad : Good),
            ("", "robot", Item.None, $"{outN}/{bots.Count}", "ROBOTS", $"{outN} out of {bots.Count}\n{BaseJobs.Jobs.Count} at work\n{bots.Count(b => b.Task.StartsWith("CHARGING"))} charging\nclick: who is doing what", Teal),
        };
        if (!Econ.Money.On || Hud.FlightHud.On) chips.RemoveAt(0);          // the bar over it has the money to the dollar
        // the fluids in the tanks (11-17, user: "unos medidores con T de cada elemento químico que tenemos guardado en los tanques"): tonnes, and
        // a gauge under them (full over the capacity of the spheres that hold it); the detail of each sphere on hover
        var bars = new Dictionary<int, (float fill, Col col)>();
        if (Nuclear.Reactors.Count > 0) { var rc = ReactorChip(); bars[chips.Count] = (rc.fill, rc.col); chips.Add(rc.chip); }
        if (Nuclear.FuelPlants.Count > 0 || Nuclear.Reactors.Values.Any(r => r.Delivered)) chips.Add(FuelChip());
        // Mars' plants' own tanks (428): what there is for the ship
        if (OnMars && MarsBase.MarsGoals.Tanks("Mars") is { plants: > 0 } mt)
        {
            Col mc = BaseFluids.Hud(Fluid.LCH4); double all = mt.lox + mt.ch4;
            bars[chips.Count] = ((float)Math.Clamp(all / mt.full, 0, 1), mc);
            chips.Add(("", "drop", Item.None, $"{all / 1000:0.0} t", "PROPELLANT MADE HERE", string.Join("\n", new[]
            {
                CB(all / mt.full, mc, $"in {mt.plants} plant{(mt.plants == 1 ? "" : "s")}", $"{all / 1000:0.0} / {mt.full / 1000:0.0} t"), CK("oxygen", $"{mt.lox / 1000:0.00} t"), CK("methane", $"{mt.ch4 / 1000:0.00} t"),
                mt.rate > 1 ? CG($"making {mt.rate:#,0} kg/h ({mt.rate * 24 / 1000:0.0} t a day)") : CW("making none now: power short, or its tanks full"), CN("the refuelling robot takes it to the ship"),
            }), mc));
        }
        var tanks = Sites.Where(x => x.Bp.Id == "tank_sphere").Select(x => (site: x, t: BaseFluids.TankOf(x)!)).ToList();
        if (tanks.Count > 0)
            foreach (Fluid f in new[] { Fluid.LOX, Fluid.LCH4, Fluid.LH2, Fluid.Water })
            {
                var mine = tanks.Where(x => x.t.Kg > 1 ? x.t.Fluid == f : x.t.Mode == f).ToList();
                double day = f == Fluid.LOX ? MiningWorld.T2s.Values.Sum(r => r.LoxKg) : f == Fluid.Water ? MiningWorld.T2s.Values.Sum(r => r.WaterKg) : 0;
                if (mine.Count == 0 && day < 1 && f is not (Fluid.LOX or Fluid.Water)) continue;
                double kg = mine.Sum(x => x.t.Kg), capKg = mine.Count(x => x.site.Complete) * BaseFluids.Capacity(f);
                var tip = new List<string>();
                Col fc = BaseFluids.Hud(f);
                if (mine.Count == 0) { tip.Add(CN($"no sphere holds {BaseFluids.Long(f)} yet")); tip.Add("one on AUTO takes the first fluid piped to it"); }
                else
                {
                    tip.Add(CB(capKg > 0 ? kg / capKg : 0, fc, $"in {mine.Count} sphere{(mine.Count == 1 ? "" : "s")}", $"{kg / 1000:0.0} / {capKg / 1000:0} t   {(capKg > 0 ? kg / capKg * 100 : 0):0} %"));
                    tip.Add(CK("liquid", $"{kg / BaseFluids.Density(f):0} m3"));
                    double boil = mine.Sum(x => x.t.Kg > 1 ? x.t.BoilKgH : 0);
                    tip.Add(boil > 0.05 ? CW($"BOILING OFF {boil:0.0} kg/h  ({boil * 24 / 1000:0.00} t a day): coolers short of power") : CG("coolers holding it: no losses"));
                    tip.Add(CH("EACH SPHERE"));
                    foreach (var (site, t) in mine.OrderBy(x => x.t.Order).Take(8))
                        tip.Add(site.Complete ? CB(t.Kg / BaseFluids.Capacity(f), fc, $"{t.Order}. {site.Name}", $"{t.Kg / 1000:0.0} t  {t.Kg / BaseFluids.Capacity(f) * 100:0} %", true) : $"{site.Name}: being built");
                    if (mine.Count > 8) tip.Add($"... {mine.Count - 8} more");
                }
                if (day >= 1) tip.Add(CK("in the refineries' day tanks", $"{day / 1000:0.0} t", fc));
                bars[chips.Count] = ((float)(capKg > 0 ? Math.Clamp(kg / capKg, 0, 1) : 0), BaseFluids.Hud(f));
                chips.Add(("", "drop", Item.None, kg >= 100000 ? $"{kg / 1000:0} t" : $"{kg / 1000:0.0} t", $"{BaseFluids.Name(f).ToUpperInvariant()} IN THE TANKS",
                           string.Join("\n", tip), BaseFluids.Hud(f)));
            }
        foreach (Item it in new[] { Item.O2Bottle, Item.WaterBottle, Item.H2Bottle, Item.IngotFe, Item.IngotAl, Item.IngotTi, Item.IngotSi, Item.Beam, Item.Plate, Item.Footing, Item.PadTiles }.SelectMany(x => OnMars && x == Item.IngotAl ? new[] { Item.IngotCu, x } : new[] { x }))
            chips.Add((PicOf(it), IconOf(it), it, $"{CountItem(it)}", Short(BaseCatalog.Of(it).Name).ToUpperInvariant(), $"{CountStacked(it)} in the stockpiles" + (Stored(it) > 0 ? $", {Stored(it)} in the colony store" : "") + $"\n{BaseCatalog.Of(it).Made}", ColourOf(it)));
        float dx0 = p.X + 14, h = 40;
        float maxX = p.X + VS.X * 0.5f - 90;
        float w = 12;
        var widths = chips.Select(c => 40 + W(c.val)).ToList();
        int n = 0;
        foreach (float cw in widths) { if (dx0 + w + cw + 8 > maxX) break; w += cw + 8; n++; }
        float2 at0 = Placed(PResources, vp, V(dx0, p.Y + 76), V(w, h));
        float x0 = at0.X, y0 = at0.Y;
        Glass(dl, V(x0, y0), V(x0 + w, y0 + h), 10, Teal);
        float x = x0 + 8;
        bool over = In(V(x0, y0), V(x0 + w, y0 + h));
        (string title, string tip, float2 at)? tipShow = null;
        for (int i = 0; i < n; i++)
        {
            var c = chips[i];
            float cw = widths[i];
            float2 a = V(x, y0 + 4), b = V(x + cw, y0 + h - 4);
            bool hov = In(a, b);
            float e = Ease("res" + i, hov);
            bool low = c.col == Bad;
            if (low) CutFill(dl, a, b, 5, A(Bad, (byte)(30 + 50 * Pulse(1.2))));
            if (e > 0.01f) { CutFill(dl, a, b, 5, A(PanelHi, (byte)(200 * e))); CutEdge(dl, a, b, 5, A(c.col, (byte)(170 * e)), 1); }
            float2 ic = V(x + 16, y0 + h / 2);
            CutFill(dl, ic - V(12, 12), ic + V(12, 12), 4, new Col(255, 255, 255, 12));
            Box(dl, V(ic.X - 12, ic.Y + 11), V(ic.X + 12, ic.Y + 12), A(c.col, 170), 0);
            if (i < n - 1) dl.AddLine(V(x + cw + 4, y0 + 10), V(x + cw + 4, y0 + h - 10), new Col(255, 255, 255, 22), 1);
            if (c.item != Item.None) ItemPic(dl, c.item, ic, 13);
            else Icon(dl, c.glyph, ic, 10, c.col);
            Txt(dl, V(x + 33, y0 + h / 2 - 8), Text, c.val, 16);
            if (bars.TryGetValue(i, out var bar))
            {
                // the gauge: a thin bar under the value, in the fluid's colour
                float2 g0 = V(x + 33, y0 + h - 9), g1 = V(x + cw - 6, y0 + h - 6);
                Box(dl, g0, g1, new Col(255, 255, 255, 40), 1.5f);
                if (bar.fill > 0.002f) Box(dl, g0, V(g0.X + (g1.X - g0.X) * bar.fill, g1.Y), bar.col, 1.5f);
            }
            if (hov && c.title == "COMPANY" && Clickable) MissionMenu.OpenAt(2);
            if (hov && c.title == "ROBOTS" && Clickable) _crew = !_crew;           // the CREW panel (11-19)
            if (hov) tipShow = (c.title, c.tip, y0 + h + 150 > p.Y + VS.Y ? V(a.X, y0 - 6 - TipSize(c.title, c.tip).Y) : V(a.X, y0 + h + 6));
            x += cw + 8;
        }
        if (tipShow is var (tt, tp, at)) Tip(dl, at, tt, tp);
        return over;
    }

    private static string CompanyTip()
    {
        if (!Econ.Money.On) return "";
        var l = new List<string> { CK("balance", Econ.Money.Str(Econ.Money.S.Usd), Good), CK("a day", "+" + Econ.Money.Str(Econ.Money.PerDay)) };
        if (Econ.Findings.Waiting >= 1) l.Add(CK("results to send", Econ.Money.Str(Econ.Findings.Waiting), Warn));
        foreach (var c in Econ.Contracts.Active.Take(5)) l.Add(CN(Econ.Contracts.Of(c).Title + ": " + (Econ.Contracts.StepOf(c)?.Text ?? "")));
        l.Add("click: contracts, cargo and accounts");
        return string.Join("\n", l);
    }

    private static string Pw(double w) => Math.Abs(w) >= 1e6 ? $"{w / 1e6:0.00} MW" : $"{w / 1000:0.0} kW";

    /// <summary>The power card (11-17, user: "más menús que expliquen cada cosa, que den números"): each network's generation by source, its loads
    /// by kind (served first, ordinary, spare power only), what is short and why.</summary>
    private static string PowerTip()
    {
        if (BasePower.Nets.Count == 0) return CW("no power network yet") + "\nbuild solar arrays and cable them";
        var l = new List<string>();
        int k = 0;
        var nets = BasePower.Nets.Where(n => n.Parts.Count > 0).OrderByDescending(n => n.Gen + n.Load).ToList();
        foreach (BasePower.Net n in nets)
        {
            if (++k > 2) { l.Add($"... and {nets.Count - 2} more networks"); break; }
            double top = Math.Max(1, Math.Max(n.Gen, n.Load));
            l.Add(CH(nets.Count > 1 ? $"NETWORK {k}" : "THE GRID"));
            l.Add(CB(n.Gen / top, Warn, "generating", Pw(n.Gen)));
            l.Add(CB(n.Load / top, n.Load <= n.Gen + 1 ? Teal : Bad, "using", Pw(n.Load)));
            if (n.CapJ > 0) l.Add(CB(n.StoredJ / n.CapJ, Level(n.StoredJ / n.CapJ), "batteries", $"{n.StoredJ / n.CapJ * 100:0} %   {n.StoredJ / 3.6e6:0} kWh"));
            if (n.Flex > 1) l.Add(CB(n.FlexGot / n.Flex, Accent, "refinery cells (spare power only)", $"{Pw(n.FlexGot)} / {Pw(n.Flex)}"));
            if (n.Ratio < 0.999) l.Add(CW($"SHORT: loads at {n.Ratio * 100:0} %, cryocoolers + habitats at {n.CritRatio * 100:0} %"));
            foreach (int kind in new[] { 0, 1, 2, 3 })
            {
                var g = n.Parts.Where(p => p.kind == kind).GroupBy(p => p.name).Select(x => (name: x.Key, n: x.Count(), w: x.Sum(p => p.w))).OrderByDescending(x => x.w).ToList();
                if (g.Count == 0) continue;
                double sum = Math.Max(1, g.Sum(x => x.w));
                Col c = kind switch { 0 => Warn, 1 => Good, 2 => Teal, _ => Accent };
                l.Add(CH(kind switch { 0 => "MAKES IT", 1 => "SERVED FIRST", 2 => "USES IT", _ => "SPARE POWER ONLY" } + $"   {Pw(g.Sum(x => x.w))}"));
                foreach (var x in g.Take(4)) l.Add(CB(x.w / sum, c, $"{(x.n > 1 ? $"{x.n} x " : "")}{Short(x.name)}", Pw(x.w), true));
                if (g.Count > 4) l.Add($"... {g.Count - 4} more");
            }
        }
        if (nets.Any(n => n.Flex > 1 && n.FlexGot < 1e6)) l.Add(CN("the cells need over 1 MW spare to melt"));
        return string.Join("\n", l);
    }

    private static string BatteryTip(double gen, double load, double st, double cap)
    {
        if (cap <= 0) return CW("no battery bank") + "\nat night (or in shadow) everything stops\nbuild battery banks and cable them to the arrays";
        double f = st / cap, net = gen - load;
        var l = new List<string>
        {
            CB(f, Level(f), "charge", $"{f * 100:0} %"),
            CK("stored", $"{st / 3.6e6:0} / {cap / 3.6e6:0} kWh"),
        };
        if (net < -1) { l.Add(CK("draining", Pw(-net), Bad)); l.Add(CK("empty in", Hours(st / -net), st / -net < 3600 * 6 ? Bad : Warn)); }
        else if (net > 1 && st < cap - 1) { l.Add(CK("charging", Pw(net), Good)); l.Add(CK("full in", Hours((cap - st) / net), Good)); }
        else l.Add(CG(st >= cap - 1 ? "full" : "balanced"));
        l.Add(f > 0.5 ? CN("over half full: the refinery cells draw on them") : "under half: the cells take only spare sun");
        return string.Join("\n", l);
    }

    private static string Hours(double s) => KittenJeb.Util.Dur.Of(s);

    // ------------------------------------------------------------------ rich cards (11-17 user: "más visual, tipo una barrita, los números más claros")
    // A card's body is one row per line. Plain lines are muted text; these draw more:
    //   "#H|text"                        a section header (a thin rule above it)
    //   "#K|label|value|r,g,b"           the label left, the value right in big bright figures
    //   "#B|permille|r,g,b|label|value"  the same with a gauge bar under them;  "#b|..." a slim one (a list of parts)
    //   "#W|text" a warning (red)   "#G|text" good (green)   "#N|text" a note (amber)
    private static string Rgb(Col c) => $"{c.R},{c.G},{c.B}";
    private static Col ParseRgb(string s) { string[] p = s.Split(','); return p.Length == 3 && byte.TryParse(p[0], out byte r) && byte.TryParse(p[1], out byte g) && byte.TryParse(p[2], out byte b) ? new Col(r, g, b) : Text; }
    private static string CH(string t) => "#H|" + t;
    private static string CK(string label, string value, Col? c = null) => $"#K|{label}|{value}|{Rgb(c ?? Text)}";
    private static string CB(double fill, Col c, string label, string value, bool slim = false)
        => $"{(slim ? "#b" : "#B")}|{(int)Math.Round(Math.Clamp(double.IsFinite(fill) ? fill : 0, 0, 1) * 1000)}|{Rgb(c)}|{label}|{value}";
    private static string CW(string t) => "#W|" + t;
    private static string CG(string t) => "#G|" + t;
    private static string CN(string t) => "#N|" + t;
    /// <summary>A fill's colour: green when there is plenty, amber, red when low (or the other way round for something that should stay low).</summary>
    private static Col Level(double f, bool lowIsGood = false) { if (lowIsGood) f = 1 - f; return f >= 0.5 ? Good : f >= 0.2 ? Warn : Bad; }

    private static char Kind(string l) => l.Length > 2 && l[0] == '#' && l[2] == '|' ? l[1] : ' ';
    private static float RowH(string l) => Kind(l) switch { 'B' => 36, 'b' => 23, 'H' => 25, 'K' => 20, _ => 17 };
    private static float RowW(string l)
    {
        string[] p = l.Split('|');
        return Kind(l) switch
        {
            'B' when p.Length >= 5 => Math.Max(W(p[3]) + W(p[4], 15) + 28, 280),
            'b' when p.Length >= 5 => W(p[3]) + W(p[4]) + 28,
            'K' when p.Length >= 3 => W(p[1]) + W(p[2], 15) + 28,
            'H' => W(l[2..], 13) + 6,
            ' ' => W(l),
            _ => W(l[2..]) + 16,
        };
    }

    private static float2 TipSize(string title, string body)
    {
        string[] lines = body.Split('\n');
        return V(Math.Max(CapsW(title, 13) + 30, lines.Max(RowW)) + 24, 34 + lines.Sum(RowH));
    }

    // 11-20 (user's shot: the BATTERIES tip under OBJECTIVES): tips are drawn last, over every panel - gathered here while the panels draw
    private static readonly List<(float2 at, string title, string body, Col? accent)> _tips = new();
    private static bool _tipsNow;
    /// <summary>11-20: where this frame's machine/tank/reactor panel is, for the CREW panel to stand clear of it.</summary>
    private static (float2 a, float2 b)? _sideRect, _goalsRect;

    private static void FlushTips(ImDrawListPtr dl)
    {
        _tipsNow = true;
        try { foreach (var t in _tips) Tip(dl, t.at, t.title, t.body, t.accent); }
        finally { _tipsNow = false; _tips.Clear(); }
    }

    private static void Tip(ImDrawListPtr dl, float2 at, string title, string body, Col? accent = null)
    {
        if (!_tipsNow) { if (_tips.Count < 8) _tips.Add((at, title, body, accent)); return; }
        string[] lines = body.Split('\n');
        float2 sz = TipSize(title, body);
        // kept on screen
        at = V(Math.Clamp(at.X, VP0.X + 2, Math.Max(VP0.X + 2, VP0.X + VS.X - sz.X - 2)), Math.Clamp(at.Y, VP0.Y + 2, Math.Max(VP0.Y + 2, VP0.Y + VS.Y - sz.Y - 2)));
        int v0 = dl.VtxBuffer.Count;
        Col ac = accent ?? Accent;
        GamePanel(dl, at, at + sz, ac, 8);
        Header(dl, at, at + sz, title, ac, "", "", 8, 25);
        Rows(dl, at.X + 12, at.X + sz.X - 12, at.Y + 31, lines);
        FadeIn(dl, v0, Intro("tip:" + title), 6);
    }

    /// <summary>Rich rows (the cards' language, see CH/CK/CB): headers, label-value pairs, gauges, warnings; returns the y under them.</summary>
    private static float Rows(ImDrawListPtr dl, float x0, float x1, float y, IList<string> lines)
    {
        for (int i = 0; i < lines.Count; i++)
        {
            string l = lines[i];
            string[] p = l.Split('|');
            switch (Kind(l))
            {
                case 'H':
                    if (i > 0) Box(dl, V(x0, y + 3), V(x1, y + 4), new Col(120, 150, 185, 60), 0);
                    Box(dl, V(x0, y + 10), V(x0 + 3, y + 20), Teal, 0);
                    Caps(dl, V(x0 + 8, y + 7), l[2..], Teal, 12, 1.2f);
                    break;
                case 'K' when p.Length >= 3:
                    Txt(dl, V(x0, y + 2), Muted, p[1]);
                    Txt(dl, V(x1 - W(p[2], 15), y), p.Length >= 4 ? ParseRgb(p[3]) : Text, p[2], 15);
                    break;
                case 'B' or 'b' when p.Length >= 5:
                {
                    bool big = Kind(l) == 'B';
                    float f = int.TryParse(p[1], out int pm) ? pm / 1000f : 0;
                    Col c = ParseRgb(p[2]);
                    Txt(dl, V(x0, y + (big ? 2 : 1)), big ? Muted : A(Text, 210), p[3]);
                    Txt(dl, V(x1 - W(p[4], big ? 15 : 0), y), big ? Text : c, p[4], big ? 15 : 0);
                    Bar(dl, V(x0, y + (big ? 21 : 17)), x1 - x0, big ? 8 : 3, f, c);
                    break;
                }
                case 'W': Icon(dl, "warn", V(x0 + 6, y + 8), 6, Bad); Txt(dl, V(x0 + 16, y), Bad, l[2..]); break;
                case 'G': Icon(dl, "check", V(x0 + 6, y + 8), 5, Good); Txt(dl, V(x0 + 16, y), Good, l[2..]); break;
                case 'N': Icon(dl, "info", V(x0 + 6, y + 8), 6, Warn); Txt(dl, V(x0 + 16, y), Warn, l[2..]); break;
                default: Txt(dl, V(x0, y), Muted, l); break;
            }
            y += RowH(l);
        }
        return y;
    }

    internal static List<string> Wrap(string s, float width)
    {
        var lines = new List<string>();
        string cur = "";
        foreach (string word in s.Split(' '))
        {
            string t = cur.Length == 0 ? word : cur + " " + word;
            if (W(t) > width && cur.Length > 0) { lines.Add(cur); cur = word; }
            else cur = t;
        }
        if (cur.Length > 0) lines.Add(cur);
        return lines;
    }

    // ------------------------------------------------------------------ the build bar
    private static bool BuildBar(IGameViewport vp, ImDrawListPtr dl)
    {
        float2 p = VP0, sz = new(VS.X, VS.Y);
        const float bw = 84, bh = 78, gap = 6;
        float barW = Cats.Length * (bw + gap) + gap + 8 + 70;          // + the demolish button (11-20)
        float2 b0 = Placed(PBuild, vp, V(p.X + sz.X / 2 - barW / 2, p.Y + sz.Y - 40 - bh - 12 - 22), V(barW, bh + 12 + 22));
        float bx0 = b0.X, by0 = b0.Y + 22, by1 = by0 + bh + 12;
        _barCx = bx0 + barW / 2; _barTop = by0; _barBottom = by1;
        bool over = false;
        Glass(dl, V(bx0, by0), V(bx0 + barW, by1), 14);
        Caps(dl, V(bx0 + 14, by0 - 20), "BUILD", A(Text, 220), 13, 2f);
        over |= In(V(bx0, by0 - 22), V(bx0 + barW, by1));
        for (int i = 0; i < Cats.Length; i++)
        {
            var (cat, glyph, col) = Cats[i];
            float2 a = V(bx0 + 8 + gap + i * (bw + gap), by0 + 6), b = a + V(bw, bh);
            bool hov = In(a, b), on = _open == cat;
            HudMarks["cat:" + cat] = (a, b);
            float e = Ease("cat" + cat, hov || on);
            if (e > 0.01f) { CutFill(dl, a, b, 9, A(PanelHi, (byte)(220 * e))); CutEdge(dl, a, b, 9, A(col, (byte)(150 * e)), 1); }
            float2 c = a + V(bw / 2, 30 - 3 * e);
            // the hexagonal badge, glowing when open
            if (on) dl.AddCircleFilled(c, 30, A(col, 50), 6);
            dl.AddCircleFilled(c, 24, on ? A(col, 90) : new Col(18, 26, 38, 255), 6);
            dl.AddCircle(c, 24, on ? col : A(col, (byte)(120 + 100 * e)), 6, on ? 2.5f : 1.5f);
            Icon(dl, glyph, c, 11, on || hov ? col : A(col, 200));
            Txt(dl, V(a.X + bw / 2 - W(cat, 11) / 2, b.Y - 18), on ? Text : Muted, cat, 11);
            if (hov && _click) _open = on ? "" : cat;
        }
        // the demolish tool (11-20, user: "como puedo destruir algo? ... el signo de una excavadora"): a click arms it, a building clicked twice goes
        {
            float2 da = V(bx0 + barW - 8 - 62, by0 + 6), db = V(bx0 + barW - 8, by0 + 6 + bh);
            dl.AddLine(V(da.X - 5, by0 + 14), V(da.X - 5, by1 - 14), new Col(255, 255, 255, 30), 1);
            bool dOn = BaseUi.PlacingWhat == "demolish", dHov = In(da, db);
            float de = Ease("demolish", dHov || dOn);
            if (dOn) CutFill(dl, da, db, 9, A(Bad, (byte)(60 + 50 * Pulse(1.4))));
            if (de > 0.01f) { CutFill(dl, da, db, 9, A(PanelHi, (byte)(200 * de))); CutEdge(dl, da, db, 9, A(Bad, (byte)(170 * de)), 1); }
            float2 dc = V((da.X + db.X) / 2, da.Y + 28);
            dl.AddCircleFilled(dc, 22, dOn ? A(Bad, 110) : new Col(18, 26, 38, 255), 6);
            dl.AddCircle(dc, 22, dOn ? Bad : A(Bad, (byte)(130 + 100 * de)), 6, dOn ? 2.5f : 1.5f);
            Icon(dl, "dozer", dc, 11, dOn || dHov ? Lighter(Bad) : A(Bad, 220));
            Txt(dl, V(dc.X - W("REMOVE", 11) / 2, db.Y - 18), dOn ? Text : Muted, "REMOVE", 11);
            if (dHov && _click)
            {
                if (dOn) BaseUi.CancelPlacing();
                else { _open = ""; BaseUi.Place("demolish", "REMOVE: click a building, then click it again: the Optimus take it apart (right click: done)"); }
            }
            if (dHov && !dOn) Tip(dl, V(da.X - 150, by0 - 90), "REMOVE", CN("click a building twice to have it taken apart") + "\nthe Optimus wind up its cables and take it down piece by piece\nevery part goes back to the stockpiles - click it twice again to keep it");
        }
        // the tiles above the bar; below it when the bar was moved up near the top (no room above for them and their card)
        _tilesDown = by0 - 30 - 242 - 210 < p.Y;
        if (_open.Length > 0) over |= _tilesDown ? Tiles(vp, dl, bx0 + barW / 2, by1 + 12 + 242) : Tiles(vp, dl, bx0 + barW / 2, by0 - 30);
        return over;
    }

    private static float _barCx, _barTop, _barBottom;
    private static bool _tilesDown;

    /// <summary>The open category's buildings as tiles above the bar, centred on cx, their bottom at y1; the hovered one's card beside them.</summary>
    private static bool Tiles(IGameViewport vp, ImDrawListPtr dl, float cx, float y1)
    {
        var entries = EntriesOf(_open);
        const float tw = 168, th = 196, gap = 10;
        float pw = entries.Count * (tw + gap) + gap, ph = th + 46;
        float x0 = Math.Clamp(cx - pw / 2, VP0.X + 4, Math.Max(VP0.X + 4, VP0.X + VS.X - pw - 4)), y0 = y1 - ph;
        var (_, _, ccol) = AllCats.First(c => c.cat == _open);
        Glass(dl, V(x0, y0), V(x0 + pw, y1), 12, ccol);
        Caps(dl, V(x0 + 16, y0 + 10), _open == "MARS" ? "MARS  (EXPERIMENTAL)" : _open, Text, 16, 2f);
        string hint = "click: place  -  Q/E: turn  -  right click: cancel";
        Txt(dl, V(x0 + pw - 14 - W(hint), y0 + 14), Muted, hint);
        bool over = In(V(x0, y0), V(x0 + pw, y1));
        string hover = "";
        for (int i = 0; i < entries.Count; i++)
        {
            Entry e = entries[i];
            var cost = Cost(e.Id);
            bool can = cost.All(kv => CountItem(kv.Key) >= kv.Value);
            float2 a = V(x0 + gap + i * (tw + gap), y0 + 38), b = a + V(tw, th);
            bool hov = In(a, b), placing = BaseUi.PlacingWhat == e.Id;
            HudMarks["tile:" + e.Id] = (a, b);
            float k = Ease("tile" + e.Id, hov || placing);
            a.Y -= 4 * k; b.Y -= 4 * k;
            // the tile: its picture on a dark plate, its name, its cost
            Shadow(dl, a, b, 6, 60, 5, V(1, 3));
            if (k > 0.02f) CutFill(dl, a - V(3, 3), b + V(3, 3), 13, A(ccol, (byte)(40 * k)));
            CutGrad(dl, a, b, 10, Lerp(new Col(18, 27, 40, 246), new Col(32, 47, 66, 250), k), new Col(10, 15, 23, 248));
            CutEdge(dl, a, b, 10, placing ? Accent : Lerp(new Col(60, 82, 108, 200), ccol, k), placing ? 2.5f : 1 + k);
            float2 ia = a + V(6, 6), ib = V(b.X - 6, a.Y + 6 + 112);
            GradR(dl, ia, ib, new Col(46, 60, 80, 255), new Col(22, 30, 42, 255), 7);
            if (!Image(dl, e.Pic, ia, ib, 255, 7))
                Icon(dl, e.Glyph, (ia + ib) * 0.5f, 26, ccol);
            Frame(dl, ia, ib, new Col(0, 0, 0, 120), 7, 1);
            if (!can && cost.Count > 0) { Box(dl, V(ib.X - 74, ia.Y + 6), V(ib.X - 6, ia.Y + 24), new Col(120, 30, 24, 220), 9); Txt(dl, V(ib.X - 68, ia.Y + 8), Text, "MISSING", 12); }
            if (ResearchTree.Locked(e.Id, out ResearchNode? lk) && lk != null) { Box(dl, V(ia.X + 6, ia.Y + 6), V(ia.X + 98, ia.Y + 24), new Col(40, 50, 64, 235), 9); Txt(dl, V(ia.X + 12, ia.Y + 8), Warn, $"LOCKED T{lk.Tier}", 12); }
            Txt(dl, V(a.X + 10, ib.Y + 6), Text, e.Name.Length > 20 ? e.Name[..20] : e.Name, 14);
            Txt(dl, V(a.X + 10, ib.Y + 23), Muted, e.Sub.Length > 26 ? e.Sub[..26] : e.Sub, 11);
            // the cost: up to four materials with their pictures
            float cy = ib.Y + 42, cxp = a.X + 10;
            if (cost.Count == 0) Txt(dl, V(cxp, cy + 2), Muted, e.Id.StartsWith("zone:") || e.Id.StartsWith("area:") ? "staked out by the robots" : Econ.Orders.Tag(e.Id), 11);
            foreach (var (it, n) in cost.OrderByDescending(x => x.Value).Take(4))
            {
                int have = CountItem(it);
                ItemPic(dl, it, V(cxp + 9, cy + 9), 9);
                string t = $"{n}";
                Txt(dl, V(cxp + 21, cy + 1), have >= n ? Good : Bad, t, 13);
                cxp += 24 + W(t, 13) + 6;
            }
            if (hov) hover = e.Id;
            if (hov && _click) Act(e);
        }
        if (hover.Length > 0) _hover = hover;
        // the hovered tile's card, above the tiles
        if (hover.Length > 0 && entries.FirstOrDefault(x => x.Id == hover) is Entry he)
        {
            float ccx = Math.Clamp(cx, VP0.X + 264, Math.Max(VP0.X + 264, VP0.X + VS.X - 264));
            int cv0 = dl.VtxBuffer.Count;
            Card(dl, he, _tilesDown ? V(ccx, y1 + 10) : V(ccx, y0 - 10), ccol, _tilesDown);
            FadeIn(dl, cv0, Intro("card" + he.Id), 8);
        }
        return over;
    }

    private static Col Lerp(Col a, Col b, float t) => new((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t), (byte)(a.A + (b.A - a.A) * t));

    /// <summary>A building's card: its picture big, its name, what it is for, what it costs (have / need), its stages.</summary>
    private static void Card(ImDrawListPtr dl, Entry e, float2 bottomCentre, Col col, bool below = false)
    {
        var cost = Cost(e.Id);
        const float w = 520;
        var stats = BuildStats(e.Id);
        // one short line, in the player's words (11-19: "menos texto"); the long text only when there is no short one
        List<string> lines = Wrap(HudText.Blurb(e.Id, e.Info), w - 210);
        if (lines.Count > 3) { lines = lines.Take(3).ToList(); lines[2] = lines[2].TrimEnd('.') + " ..."; }
        if (stats.Length > 0) lines.InsertRange(0, new[] { "", "" });
        if (ResearchTree.Locked(e.Id, out _)) lines.Insert(0, "");
        int costRows = (cost.Count + 1) / 2;
        string stages = BaseCatalog.Blueprints.TryGetValue(e.Id, out Blueprint? bp) ? $"{bp.Stages.Count} build stages" : "";
        List<string> stLines = stages.Length > 0 ? Wrap(stages, w - 32) : new List<string>();
        float h = Math.Max(150, 52 + lines.Count * 16) + costRows * 22 + stLines.Count * 15 + 24;
        float top = below ? bottomCentre.Y : bottomCentre.Y - h;        // below: the given point is its top centre
        float2 a = V(bottomCentre.X - w / 2, top), b = V(bottomCentre.X + w / 2, top + h);
        Glass(dl, a, b, 12, col);
        float2 ia = a + V(14, 16), ib = ia + V(176, 126);
        GradR(dl, ia, ib, new Col(46, 60, 80, 255), new Col(22, 30, 42, 255), 8);
        if (!Image(dl, e.Pic, ia, ib, 255, 8)) Icon(dl, e.Glyph, (ia + ib) * 0.5f, 34, col);
        Caps(dl, a + V(204, 14), e.Name.ToUpperInvariant(), Text, 18, 1.2f);
        if (e.Sub.Length > 0) Txt(dl, a + V(204, 38), col, e.Sub, 12);
        // the headline numbers: power, crew, what it makes
        float sx = a.X + 204;
        foreach (var (lab, val, c) in stats)
        {
            float bw = Math.Max(W(lab, 12), W(val, 15)) + 18;
            Box(dl, V(sx, a.Y + 58), V(sx + bw, a.Y + 90), new Col(20, 30, 42, 240), 6);
            Txt(dl, V(sx + 9, a.Y + 59), Muted, lab, 12);
            Txt(dl, V(sx + 9, a.Y + 72), c, val, 15);
            sx += bw + 6;
        }
        if (ResearchTree.Locked(e.Id, out ResearchNode? lockBy) && lockBy != null) Txt(dl, a + V(204, stats.Length > 0 ? 94 : 58), Warn, $"LOCKED: research '{lockBy.Name}' (tier {lockBy.Tier})", 12);
        for (int i = 0; i < lines.Count; i++) if (lines[i].Length > 0) Txt(dl, a + V(204, 58 + i * 16 + (stats.Length > 0 ? 8 : 0)), Text, lines[i], 13);
        float y = a.Y + Math.Max(150, 52 + lines.Count * 16) + 4;
        int k = 0;
        foreach (var (it, n) in cost.OrderByDescending(x => x.Value))
        {
            int have = CountItem(it);
            float x = a.X + 16 + (k % 2) * 250, yy = y + (k / 2) * 22;
            ItemPic(dl, it, V(x + 9, yy + 9), 9);
            Txt(dl, V(x + 24, yy + 1), Text, Short(BaseCatalog.Of(it).Name));
            string hn = $"{have} / {n}";
            Txt(dl, V(x + 236 - W(hn), yy + 1), have >= n ? Good : Bad, hn);
            k++;
        }
        y += costRows * 22 + 4;
        for (int i = 0; i < stLines.Count; i++) Txt(dl, V(a.X + 16, y + i * 15), A(Muted, 200), stLines[i], 11);
    }

    // ------------------------------------------------------------------ the colony panel (right)
    private static bool Colony(IGameViewport vp, ImDrawListPtr dl)
    {
        float2 p = VP0, sz = new(VS.X, VS.Y);
        var machines = Crews.All().ToList();
        var building = Sites.Where(s => !s.Complete && s.Kind != "zone").OrderBy(s => s.Priority).ThenBy(s => s.Id).Take(5).ToList();
        var tanks = Sites.Where(s => s.Bp.Id == "tank_sphere" && s.Complete).OrderBy(s => BaseFluids.TankOf(s)!.Order).ThenBy(s => s.Id).ToList();
        var plants = Sites.Where(s => s.Bp.Id is "nuke_t4" or "fuel_plant").OrderBy(s => s.Bp.Id).ThenBy(s => s.Id).ToList();
        var drills = DrillRows();
        if (machines.Count == 0 && building.Count == 0 && tanks.Count == 0 && plants.Count == 0 && drills.Count == 0) return false;
        const float w = 280;
        float hAll = DrillsH(drills.Count) + (plants.Count > 0 ? 30 + plants.Count * 48 + 10 : 0) + (machines.Count > 0 ? 30 + machines.Count * 70 + 10 : 0) + (tanks.Count > 0 ? 30 + tanks.Count * 40 + 10 : 0) + (building.Count > 0 ? 30 + building.Count * 40 : 0);
        float2 c0 = Placed(PColony, vp, V(p.X + sz.X - w - 14, p.Y + 128), V(w, hAll));
        float x0 = c0.X, y = c0.Y;
        float tipX = SideTipX(vp, x0, x0 + w);
        bool over = false;
        if (machines.Count > 0)
        {
            float h = 30 + machines.Count * 70;
            bool anyBad = machines.Any(m => MachineStatus(m.s, m.w).Item2 == Bad);
            Glass(dl, V(x0, y), V(x0 + w, y + h), 10, Accent, anyBad ? 0.4f + 0.6f * Pulse(0.8) : 0);
            Header(dl, V(x0, y), V(x0 + w, y + h), "PRODUCTION", Accent, "factory", $"{machines.Count(m => m.w.Running)}/{machines.Count} running");
            over |= In(V(x0, y), V(x0 + w, y + h));
            float yy = y + 30;
            foreach (var (s, wk) in machines)
            {
                float2 a = V(x0 + 8, yy), b = V(x0 + w - 8, yy + 64);
                bool hov = In(a, b);
                float e = Ease("m" + s.Id, hov);
                CutFill(dl, a, b, 8, Lerp(new Col(13, 20, 31, 232), new Col(30, 44, 62, 244), e));
                var (st, col) = MachineStatus(s, wk);
                Box(dl, V(a.X, a.Y + 9), V(a.X + 3, b.Y), col, 0);
                if (col == Bad) CutEdge(dl, a, b, 8, A(Bad, (byte)(70 + 150 * Pulse(1.3))), 1.5f);
                else if (e > 0.02f) CutEdge(dl, a, b, 8, A(col, (byte)(140 * e)), 1);
                float2 ia = a + V(8, 6), ib = ia + V(72, 52);
                if (!Image(dl, "bp_" + s.Bp.Id, ia, ib, 255, 5)) Icon(dl, IconOfBp(s.Bp.Id), (ia + ib) * 0.5f, 16, col);
                Txt(dl, V(a.X + 88, a.Y + 5), Text, s.Name, 14);
                Pill(dl, V(b.X - W(st) - 22, a.Y + 5), st, col);
                // the crew: two robots, lit when at work
                for (int k = 0; k < wk.CrewSize; k++) Icon(dl, "robot", V(a.X + 96 + k * 14, a.Y + 33), 5, k < wk.Present ? Good : k < wk.Crew.Count ? Warn : A(Muted, 110));
                string detail = wk is Printer pr ? (pr.Current is Recipe r ? $"{Short(BaseCatalog.Of(r.Out).Name)}" : pr.Queue.Count > 0 ? $"{pr.Queue.Count} in the queue" : "idle")
                              : wk is MiningWorld.Plant pl ? (pl.Furnace == 2 ? "melting" : pl.Furnace == 3 ? "pouring" : pl.ScreenRate > 0.5 ? $"{pl.ScreenRate:0} kg/h" : "")
                              : wk is RefineryT2 t2r ? $"{t2r.O2RateKgH / 1000:0.00} t/h O2"
                              : wk is Farm fm ? $"{fm.Growing} of 4 racks" : wk is RobotFactory rfd ? (rfd.Ordered > 0 ? $"{rfd.Ordered} on order" : $"{rfd.Robots} robots") : "";
                float dx = 96 + wk.CrewSize * 14 + 6;
                Txt(dl, V(a.X + dx, a.Y + 26), Muted, detail.Length > 18 ? detail[..18] : detail, 12);
                double prog = wk is Printer pp && pp.Phase == 2 ? pp.Progress : wk is MiningWorld.Plant pq && pq.Furnace == 2 ? pq.FurnaceRate : wk is Farm { Growing: > 0 } fg && MachineHint(s, wk).Length == 0 ? fg.Beds.Max(o => o.Grow) : wk is RobotFactory { Line.Count: > 0 } rl && rl.Need.Length == 0 ? rl.Line.Max(u => (u.St + u.Done) / 4) : -1;
                if (prog >= 0) Bar(dl, V(a.X + 88, a.Y + 46), b.X - a.X - 96, 7, prog, Teal);
                else if (MachineHint(s, wk) is { Length: > 0 } fix) { Icon(dl, "debug", V(a.X + 94, a.Y + 51), 5, Warn); Txt(dl, V(a.X + 104, a.Y + 43), Warn, fix.Length > 30 ? fix[..29] + "." : fix, 12); }
                if (hov) Tip(dl, V(tipX, yy), s.Name.ToUpperInvariant(), Wrap(wk.Status, 250).Aggregate((p1, p2) => p1 + "\n" + p2) + $"\ncrew {wk.Present}/{wk.CrewSize}  -  power {wk.DemandW / 1000:0.0} kW");
                if (hov && _click) { _machine = _machine == s.Id ? 0 : s.Id; _reactor = 0; }
                if (_machine == s.Id) CutEdge(dl, a, b, 8, Accent, 2);
                yy += 70;
            }
            y += h + 10;
        }
        if (plants.Count > 0) over |= PlantsSection(dl, x0, ref y, w, tipX, plants);
        if (drills.Count > 0) over |= DrillsSection(dl, x0, ref y, w, tipX, drills);
        if (tanks.Count > 0)
        {
            // the tanks (user 11-17): their fluid, how full, the cooler; a click opens the tank's panel
            float h = 30 + tanks.Count * 40;
            Glass(dl, V(x0, y), V(x0 + w, y + h), 10, new Col(90, 170, 255));
            Header(dl, V(x0, y), V(x0 + w, y + h), "STORAGE", new Col(90, 170, 255), "drop", $"{tanks.Count}");
            over |= In(V(x0, y), V(x0 + w, y + h));
            float yy = y + 30;
            foreach (Site s in tanks)
            {
                BaseFluids.Tank t = BaseFluids.TankOf(s)!;
                float2 a = V(x0 + 8, yy), b = V(x0 + w - 8, yy + 34);
                bool hov = In(a, b);
                CutFill(dl, a, b, 6, hov ? new Col(32, 46, 64, 242) : new Col(13, 20, 31, 232));
                Col col = BaseFluids.Hud(t.Kg > 1 ? t.Fluid : t.Mode);
                Txt(dl, V(a.X + 8, a.Y + 3), Text, s.Name, 13);
                string lab = t.Kg > 1 ? $"{BaseFluids.Name(t.Fluid)} {t.Kg / 1000:0} t" : t.Mode == Fluid.None ? "empty (auto)" : $"empty ({BaseFluids.Name(t.Mode)})";
                Txt(dl, V(b.X - 8 - W(lab, 12), a.Y + 3), t.BoilKgH > 0.1 ? Warn : col, lab, 12);
                Bar(dl, V(a.X + 8, a.Y + 22), b.X - a.X - 16, 6, t.Kg > 1 ? t.Kg / BaseFluids.Capacity(t.Fluid) : 0, col);
                if (hov) Tip(dl, V(tipX, yy), s.Name.ToUpperInvariant(), t.Status + "\nclick: its panel (fluid, fill order, cooler)");
                if (hov && _click) { _tank = _tank == s.Id ? 0 : s.Id; _machine = 0; _reactor = 0; }
                if (_tank == s.Id) CutEdge(dl, a, b, 6, Accent, 2);
                yy += 40;
            }
            y += h + 10;
        }
        if (building.Count > 0)
        {
            float h = 30 + building.Count * 40;
            Glass(dl, V(x0, y), V(x0 + w, y + h), 10, Accent);
            Header(dl, V(x0, y), V(x0 + w, y + h), "CONSTRUCTION", Accent, "build", $"{building.Count}");
            over |= In(V(x0, y), V(x0 + w, y + h));
            float yy = y + 30;
            foreach (Site s in building)
            {
                float2 a = V(x0 + 8, yy), b = V(x0 + w - 8, yy + 34);
                bool hov = In(a, b);
                string wait = BaseJobs.Waiting(s);
                CutFill(dl, a, b, 6, hov ? new Col(32, 46, 64, 242) : new Col(13, 20, 31, 232));
                Txt(dl, V(a.X + 8, a.Y + 3), Text, s.Name, 13);
                string stg = (s.Demolish ? "TAKING APART " : "") + $"{s.Stage + 1}/{s.Bp.Stages.Count} {s.Current!.Name}";
                Txt(dl, V(b.X - 8 - W(stg, 11), a.Y + 4), wait.Length > 0 ? Bad : Muted, stg, 11);
                Bar(dl, V(a.X + 8, a.Y + 22), b.X - a.X - 16, 6, BaseUi.Progress(s), wait.Length > 0 ? Bad : Accent);
                if (hov && wait.Length > 0) Tip(dl, V(tipX, yy), "WAITING", wait);
                if (hov && _click) BaseUi.Visible = true;
                yy += 40;
            }
        }
        return over;
    }

    // ------------------------------------------------------------------ a machine's panel (user 11-12: everything of the old BASE window in the HUD, "todo ordenadito, no una ventana")
    private static int _machine;                       // the site whose panel is open (0: none)

    private static bool Clickable => _click && _menu.Length == 0 && _drag.Length == 0;

    /// <summary>A button (11-19, the game look): a cut-corner plate, glowing under the mouse, filled in its colour when on, flashing when pressed.
    /// True when clicked.</summary>
    private static readonly Dictionary<int, float> _btnE = new();
    private static int _flashKey;
    private static double _flashAt;

    private static bool Btn(ImDrawListPtr dl, float2 a, float2 b, string label, Col col, bool on = false, bool enabled = true, float size = 12)
    {
        if (In(a, b)) _onBtn = true;
        bool hov = enabled && In(a, b);
        int key = (int)a.X * 7919 + (int)a.Y * 31 + label.Length;
        float e = _btnE.GetValueOrDefault(key);
        e += ((hov ? 1 : 0) - e) * Math.Min(1, _dt * 16);
        _btnE[key] = e;
        float c = Math.Min(7, (b.Y - a.Y) / 3);
        bool flash = _flashKey == key && Clock - _flashAt < 0.25;
        if (!enabled)
        {
            CutFill(dl, a, b, c, new Col(14, 19, 27, 215));
            CutEdge(dl, a, b, c, new Col(70, 80, 92, 110), 1);
        }
        else
        {
            if (e > 0.02f && !on) CutFill(dl, a - V(3, 3), b + V(3, 3), c + 3, A(col, (byte)(36 * e)));
            Col fill = on ? A(col, 228) : Lerp(new Col(16, 25, 38, 242), new Col((byte)(14 + col.R / 4), (byte)(22 + col.G / 4), (byte)(34 + col.B / 4), 250), e);
            if (flash) fill = Lighter(A(col, 250));
            CutGrad(dl, a, b, c, fill, new Col((byte)(fill.R * 0.62f), (byte)(fill.G * 0.62f), (byte)(fill.B * 0.62f), fill.A));
            CutEdge(dl, a, b, c, on ? Lighter(col) : A(col, (byte)(110 + 145 * e)), on || e > 0.5f ? 1.6f : 1);
            if (!on && e > 0.02f) dl.AddLine(V(a.X + c + 2, b.Y - 1), V(a.X + c + 2 + (b.X - a.X - 2 * c - 4) * e, b.Y - 1), col, 2);
        }
        float tw = W(label, size);
        Col tc = !enabled ? A(Muted, 120) : on || flash ? new Col(8, 12, 18) : hov ? Text : A(Text, 215);
        Txt(dl, V((a.X + b.X) / 2 - tw / 2, (a.Y + b.Y) / 2 - size * 0.62f), tc, label, size);
        if (hov && Clickable) { _flashKey = key; _flashAt = Clock; return true; }
        return false;
    }

    private static string PhaseText(Printer pr) => pr.Waiting.Length > 0 ? $"WAITING FOR {pr.Waiting.ToUpperInvariant()}: none in the stockpiles" : pr.Current == null ? (pr.Auto ? "waiting for something the sites need" : "idle: add parts to the queue")
        : pr.Phase switch { 0 => "gathering and loading the materials", 1 => "start asked at the console", 2 => $"printing  {pr.Progress * 100:0} %{(pr.Supply < 0.95 ? $"   (power {pr.Supply * 100:0} %: slower)" : "")}", _ => "the part waits on the plate" };

    /// <summary>The open machine's panel, beside the PRODUCTION panel: the printer's orders (recipes, +1 / +5, the queue, AUTO) or the refinery's state; its crew.</summary>
    private static bool MachinePanel(IGameViewport vp, ImDrawListPtr dl)
    {
        if (_machine == 0) return false;
        var found = Crews.All().FirstOrDefault(x => x.s.Id == _machine);
        if (found.s == null || !Rects.TryGetValue(PColony, out var cr)) { _machine = 0; return false; }
        Site site = found.s;
        Works wk = found.w;
        Printer? pr = wk as Printer;
        var recipes = pr?.List ?? Printer.Recipes;
        float w = recipes.Length > 20 && pr != null ? 696 : 560;                     // (434: Mars' printer has more: one column more, not one row)
        int cols = w > 600 ? 5 : 4, rows = pr != null ? (recipes.Length + cols - 1) / cols : 0;
        const float tw = 128, th = 132;
        // what it is doing: plain text, or for the refinery T2 two columns of gauges (11-19: "más visual")
        List<string> status = Wrap(wk.Status.Length > 0 ? wk.Status : "-", w - 32);
        if (status.Count > 3) { status = status.Take(3).ToList(); status[2] = status[2].TrimEnd('.') + " ..."; }
        (List<string> l, List<string> r)? t2rows = wk is RefineryT2 t2p ? T2Rows(site, t2p) : null;
        float statusH = status.Count * 17 + 16 + (t2rows is var (t2l, t2r) ? Math.Max(t2l.Sum(RowH), t2r.Sum(RowH)) + 8 : 0);
        int crewRows = (wk.CrewSize + 1) / 2;
        // the refinery's cells: what they make first (user 12-23: it was only in the old window)
        MiningWorld.Plant? cells = wk as MiningWorld.Plant;
        const float cellsH = 58;
        float h = 52 + (pr != null ? 58 + 52 + 24 + rows * (th + 8) : statusH + (cells != null ? cellsH : 0) + FarmExtraH(wk)) + 38 + crewRows * 36;
        float2 p = VP0;
        float x0 = cr.a.X - w - 12 >= p.X + 2 ? cr.a.X - w - 12 : cr.b.X + 12;
        float y0 = Math.Clamp(cr.a.Y, p.Y + 2, Math.Max(p.Y + 2, p.Y + VS.Y - h - 2));
        float2 a = Float("machine", V(x0, y0), V(w, h), 50), b = a + V(w, h);
        _sideRect = (a, b);
        var (st, scol) = MachineStatus(site, wk);
        Glass(dl, a, b, 12, scol);
        Header(dl, a, b, "", scol, "", "", 12, 50);
        bool over = In(a, b);
        // header: picture, name, state, close
        float2 ia = a + V(12, 12);
        GradR(dl, ia, ia + V(52, 34), new Col(46, 60, 80, 255), new Col(22, 30, 42, 255), 5);
        if (!Image(dl, "bp_" + site.Bp.Id, ia, ia + V(52, 34), 255, 5)) Icon(dl, IconOfBp(site.Bp.Id), ia + V(26, 17), 12, scol);
        Caps(dl, a + V(74, 11), site.Name.ToUpperInvariant(), Text, 16, 1.2f);
        Txt(dl, a + V(74, 30), Muted, pr != null ? $"{pr.Made} made  -  power {wk.DemandW / 1000:0.0} kW" : $"power {wk.DemandW / 1000:0.0} kW", 13);
        Pill(dl, V(b.X - 52 - W(st) - 16, a.Y + 14), st, scol);
        if (Btn(dl, V(b.X - 40, a.Y + 12), V(b.X - 12, a.Y + 36), "X", Muted)) { _machine = 0; return true; }
        float y = a.Y + 52;
        (string t, string s, float2 at)? cellTip = null;        // drawn last, over the crew's box
        if (pr != null)
        {
            // now: the part being made
            Box(dl, V(a.X + 12, y), V(b.X - 12, y + 50), new Col(14, 21, 32, 235), 8);
            if (pr.Current is Recipe cur)
            {
                ItemPic(dl, cur.Out, V(a.X + 36, y + 25), 18);
                Txt(dl, V(a.X + 62, y + 6), Text, Short(BaseCatalog.Of(cur.Out).Name), 14);
                Txt(dl, V(a.X + 62, y + 25), Muted, PhaseText(pr), 13);
                Bar(dl, V(a.X + 300, y + 21), b.X - a.X - 324, 8, pr.Phase >= 2 ? pr.Progress : 0, Teal);
            }
            else Txt(dl, V(a.X + 24, y + 17), Muted, PhaseText(pr), 13);
            y += 58;
            // the queue (a click on one takes it out), AUTO, CLEAR
            Txt(dl, V(a.X + 14, y + 2), A(Text, 220), pr.Queue.Count > 0 ? $"QUEUE  ({pr.Queue.Count})" : "QUEUE", 13);
            if (Btn(dl, V(b.X - 176, y - 2), V(b.X - 96, y + 20), "AUTO", Good, pr.Auto)) pr.Auto = !pr.Auto;
            if (Btn(dl, V(b.X - 88, y - 2), V(b.X - 12, y + 20), "CLEAR", Bad, false, pr.Queue.Count > 0)) pr.Queue.Clear();
            float qx = a.X + 14, qy = y + 24;
            if (pr.Queue.Count == 0) Txt(dl, V(qx, qy + 4), Muted, pr.Auto ? "empty  -  on AUTO it prints what the building sites are short of" : "empty  -  add parts with +1 / +5", 13);
            int remove = -1;
            var runs = pr.Runs();
            const int shown = 8;
            const float cw = 58;
            for (int i = 0; i < runs.Count && i < shown; i++)
            {
                var (it, n, last) = runs[i];
                float2 qa = V(qx + i * (cw + 4), qy), qb = qa + V(cw, 24);
                bool hov = In(qa, qb);
                List<string> lack = pr.Of(it) is Recipe qr ? MiningWorld.Missing(pr, qr) : new();
                Box(dl, qa, qb, hov ? new Col(90, 30, 26, 240) : new Col(22, 32, 46, 240), 5);
                if (lack.Count > 0) Frame(dl, qa, qb, Warn, 5, 1);
                ItemPic(dl, it, qa + V(14, 12), 12);
                Txt(dl, qa + V(29, 4), lack.Count > 0 ? Warn : Text, $"x{n}", 13);
                if (hov) Tip(dl, V(qa.X, qb.Y + 6), Short(BaseCatalog.Of(it).Name).ToUpperInvariant(), (lack.Count > 0 ? $"waiting for {string.Join(", ", lack)}: the next that can be made goes first\n" : "") + "click: take one out of the queue");
                if (hov && Clickable) remove = last;
            }
            if (runs.Count > shown) Txt(dl, V(qx + shown * (cw + 4) + 2, qy + 4), Muted, $"+{runs.Skip(shown).Sum(x => x.n)}", 13);
            if (remove >= 0) pr.Queue.RemoveAt(remove);
            y += 52 + 24;
            // the recipes: picture, name, what it takes (have / need), time, +1 / +5
            float gx = a.X + (w - (cols * tw + (cols - 1) * 8)) / 2;
            (string title, string body, float2 at)? rtip = null;
            for (int i = 0; i < recipes.Length; i++)
            {
                Recipe r = recipes[i];
                float2 ta = V(gx + (i % cols) * (tw + 8), y + (i / cols) * (th + 8)), tb = ta + V(tw, th);
                bool hov = In(ta, tb);
                bool can = r.In.All(x => CountItem(x.item) >= x.n);
                Box(dl, ta, tb, hov ? new Col(30, 44, 62, 250) : new Col(16, 23, 34, 245), 9);
                Frame(dl, ta, tb, hov ? Accent : new Col(60, 82, 108, 170), 9, 1);
                GradR(dl, ta + V(6, 6), V(tb.X - 6, ta.Y + 52), new Col(46, 60, 80, 255), new Col(22, 30, 42, 255), 6);
                ItemPic(dl, r.Out, V(ta.X + tw * 0.64f, ta.Y + 29), 20);
                int queued = pr.Queue.Count(q => q == r.Out) + (pr.Order == r.Out ? 1 : 0);
                if (queued > 0) { Box(dl, V(tb.X - 30, ta.Y + 8), V(tb.X - 8, ta.Y + 24), A(Accent, 230), 8); Txt(dl, V(tb.X - 25, ta.Y + 9), Text, $"{queued}", 13); }
                string nm = Short(BaseCatalog.Of(r.Out).Name);
                Txt(dl, V(ta.X + 8, ta.Y + 56), Text, nm.Length > 17 ? nm[..17] : nm, 13);
                float cx = ta.X + 8;
                foreach (var (it, n) in r.In)
                {
                    ItemPic(dl, it, V(cx + 7, ta.Y + 81), 7);
                    string t = $"{n}";
                    Txt(dl, V(cx + 17, ta.Y + 74), CountItem(it) >= n ? Good : Bad, t, 13);
                    cx += 26 + W(t, 12);
                }
                Txt(dl, V(ta.X + 11, ta.Y + 35), Muted, $"{r.Minutes:0} min", 13);          // (on the picture: under it three amounts of two figures take the whole width)
                if (Btn(dl, V(ta.X + 8, tb.Y - 30), V(ta.X + 60, tb.Y - 8), "+1", can ? Accent : Warn)) pr.Queue.Add(r.Out);
                if (Btn(dl, V(ta.X + 68, tb.Y - 30), V(tb.X - 8, tb.Y - 8), "+5", can ? Accent : Warn)) for (int k = 0; k < 5; k++) pr.Queue.Add(r.Out);
                // on hover (user 11-12: "lo pasas por encima ... y no te dice que materiales usa"): what it is, what it takes and what is in stock
                if (hov)
                {
                    var lines = new List<string>();
                    foreach (var (it, n) in r.In)
                    {
                        int have = CountItem(it);
                        lines.Add($"{n} x {BaseCatalog.Of(it).Name}   -   in stock {have}{(have >= n ? "" : $"   (MISSING {n - have})")}");
                    }
                    lines.Add($"{r.Minutes:0} min at full power, {r.PowerW / 1000:0} kW   -   {(r.Sinter ? "laser-sintered regolith (feedstock hopper)" : "liquid metal, drop by drop (induction crucible)")}");
                    lines.Add($"{BaseCatalog.Of(r.Out).MassKg:0} kg each   -   in stock {CountItem(r.Out)}{(queued > 0 ? $"   -   {queued} ordered" : "")}");
                    if (!can) lines.Add("short of materials: it waits in the queue until the stockpiles have them");
                    lines.Add("+1 / +5: add to the queue");
                    rtip = (BaseCatalog.Of(r.Out).Name.ToUpperInvariant(), string.Join("\n", lines), V(ta.X, tb.Y + 6));
                }
            }
            y += rows * (th + 8);
            // the hovered recipe's card on top of every tile (kept on screen)
            if (rtip is var (rt, rb, rat))
            {
                string[] tl = rb.Split('\n');
                float tipW = Math.Max(W(rt, 15), tl.Max(l => W(l))) + 24, tipH = 30 + tl.Length * 17;
                float tx = Math.Clamp(rat.X, VP0.X + 4, Math.Max(VP0.X + 4, VP0.X + VS.X - tipW - 4));
                float ty = rat.Y + tipH > VP0.Y + VS.Y - 4 ? rat.Y - th - 12 - tipH : rat.Y;
                Tip(dl, V(tx, ty), rt, rb);
            }
        }
        else
        {
            for (int i = 0; i < status.Count; i++) Txt(dl, V(a.X + 16, y + 4 + i * 17), Muted, status[i], 13);
            if (t2rows is var (cl, crr))
            {
                float ry = y + status.Count * 17 + 10, mid = (a.X + b.X) / 2;
                Rows(dl, a.X + 16, mid - 12, ry, cl);
                Rows(dl, mid + 12, b.X - 16, ry, crr);
                dl.AddLine(V(mid, ry + 6), V(mid, ry + Math.Max(cl.Sum(RowH), crr.Sum(RowH)) - 4), new Col(120, 150, 185, 50), 1);
            }
            y += statusH;
            if (cells != null)
            {
                Txt(dl, V(a.X + 14, y), A(Text, 220), "THE REFINERY MAKES FIRST", 13);
                string[] names = { "BALANCED", "IRON", "AL / SILICON", "FEEDSTOCK", "PLAGIOCLASE" };
                string[] says =
                {
                    "the cells' time is shared as the ground's own oxides are: some of every metal",
                    "the iron oxide goes in first: more iron, the aluminium and silicon wait",
                    "the aluminium, silicon and titanium oxides go in first: the iron gets what is left",
                    $"sieved soil in crates for the printer, up to {MiningWorld.FeedKeepFirst} in stock (else {MiningWorld.FeedKeep}): less iron",
                    $"plagioclase in crates for the labs, up to {MiningWorld.PlagKeepFirst} in stock (else {MiningWorld.ConcStock}): the cells get what is left",
                };
                Col[] cols3 = { Accent, Warn, Teal, Good, Accent };
                float[] ws = { 98, 66, 116, 106, 116 };
                float bx = a.X + 12;
                int tip = -1;
                for (int i = 0; i < names.Length; i++)
                {
                    float2 ba = V(bx, y + 20), bb = V(bx + ws[i], y + 46);
                    if (Btn(dl, ba, bb, names[i], cols3[i], cells.CellMode == i) && cells.CellMode != i)
                    {
                        cells.CellMode = i;
                        Log.Info($"Mining: {site.Name}: first: {names[i].ToLowerInvariant()}");
                    }
                    if (In(ba, bb)) tip = i;
                    bx += ws[i] + 8;
                }
                cellTip = tip >= 0 ? (names[tip], says[tip], V(a.X + 12, y + 52)) : null;
                y += cellsH;
            }
            y += FarmBody(dl, site, wk, a, b, y);
        }
        // the crew: its places (two, or four for the refinery T2), who is there, AUTO CREW, let them go
        float crewH = 26 + crewRows * 36;
        Box(dl, V(a.X + 12, y), V(b.X - 12, y + crewH), new Col(14, 21, 32, 235), 8);
        Txt(dl, V(a.X + 22, y + 6), A(Text, 220), "CREW", 13);
        for (int k = 0; k < wk.CrewSize; k++)
        {
            string who = k < wk.Crew.Count ? "Optimus " + wk.Crew[k] : "-";
            bool here = k < wk.Present;
            float cx = a.X + 22 + k % 2 * 170, cy = y + 22 + k / 2 * 36;
            Icon(dl, "robot", V(cx + 8, cy + 14), 7, here ? Good : k < wk.Crew.Count ? Warn : A(Muted, 110));
            Txt(dl, V(cx + 22, cy), Text, who, 13);
            Txt(dl, V(cx + 22, cy + 16), Muted, wk.RoleShort(k), 12);
        }
        if (Btn(dl, V(b.X - 200, y + 6), V(b.X - 104, y + 28), "AUTO CREW", Good, wk.AutoCrew)) wk.AutoCrew = !wk.AutoCrew;
        if (Btn(dl, V(b.X - 96, y + 6), V(b.X - 22, y + 28), "RELEASE", Bad, false, wk.Crew.Count > 0)) { wk.Crew.Clear(); wk.AutoCrew = false; Crews.Forget(); BaseUi.Say($"{site.Name}: crew released, free for other work (AUTO CREW gives it a crew again)"); }
        if (wk is Farm { Mode: 1 }) Txt(dl, V(a.X + 74, y + 6), Muted, "a kitten of the crew runs it by hand", 13);
        if (cellTip is var (ct, cs, cat)) Tip(dl, cat, ct, cs);
        FarmTip(dl);
        if (_free && ImGui.IsKeyPressed(ImGuiKey.Escape)) _machine = 0;
        return over;
    }

    /// <summary>The refinery T2 as gauges (11-19): the feed and the cells on the left, what comes out and the power on the right.</summary>
    private static (List<string>, List<string>) T2Rows(Site s, RefineryT2 p)
    {
        var l = new List<string> { CH("FEED") };
        l.Add(CB(p.RawKg / RefineryT2.HopperCapKg, Raw, "bunker", $"{p.RawKg / 1000:0} / {RefineryT2.HopperCapKg / 1000:0} t"));
        l.Add(CK("feed", $"{p.FeedKgH / 1000:0.0} t/h", p.FeedKgH > 1 ? Good : Warn));
        if (p.RomKg > 1) l.Add(CK("stockpile", $"{p.RomKg / 1000:0} t"));
        l.Add(CH("CELLS"));
        for (int k = 0; k < p.Cells.Length; k++)
        {
            RefineryT2.Cell c = p.Cells[k];
            Col cc = c.Frozen ? Teal : c.PowerW > 1 ? (c.AnodeH >= RefineryT2.AnodeLifeH ? Warn : Good) : Muted;
            l.Add(CB(c.PowerW / RefineryT2.CellFullW, cc, $"{k + 1}  {c.State}", $"{c.PowerW / 1e6:0.0} MW  {c.TempC:0} C", true));
        }
        var r = new List<string> { CH("OUTPUT") };
        r.Add(CK("oxygen", $"{p.O2RateKgH * 24 / 1000:0.0} t/day", p.O2RateKgH > 1 ? Good : Muted));
        r.Add(CB(p.LoxKg / RefineryT2.LoxCapKg, BaseFluids.Hud(Fluid.LOX), "LOX day tank", $"{p.LoxKg / 1000:0.0} / {RefineryT2.LoxCapKg / 1000:0} t"));
        r.Add(CB(p.WaterKg / RefineryT2.WaterCapKg, BaseFluids.Hud(Fluid.Water), "water day tank", $"{p.WaterKg / 1000:0.0} / {RefineryT2.WaterCapKg / 1000:0} t"));
        if (!BaseFluids.PortConnected(s, 0)) r.Add(CW("LOX not piped: venting"));
        if (!BaseFluids.PortConnected(s, 1)) r.Add(CW("water not piped"));
        r.Add(CK("ingots cast", $"{p.IngotsCast:0}"));
        r.Add(CH("POWER"));
        r.Add(CB(p.FlexSupply, p.FlexSupply > 0.9 ? Good : p.FlexSupply > 0.3 ? Warn : Bad, "cells (spare power)", $"{p.FlexSupply * p.FlexWant / 1e6:0.0} / {p.FlexWant / 1e6:0.0} MW"));
        r.Add(CK("plant", $"{p.AuxWant / 1e6:0.00} MW"));
        if (p.FlexSupply < 0.5 && p.FlexWant > 1) r.Add(CN("build T3 towers or a reactor"));
        return (l, r);
    }

    /// <summary>The refinery T2's panel lines: each cell, the bunker, the oxygen, the metal, the slag.</summary>
    private static IEnumerable<string> T2Lines(Site s, RefineryT2 p)
    {
        if (p.RomKg > 1) yield return $"run-of-mine stockpile {p.RomKg / 1000:0} t (of {RefineryT2.RomCapKg / 1000:0} t): back into the bunker at up to {RefineryT2.RomReclaimKgH / 1000:0} t/h as it empties";
        yield return $"bunker {p.RawKg / 1000:0.0} of {RefineryT2.HopperCapKg / 1000:0} t   -   feed {p.FeedKgH / 1000:0.0} t/h   -   oxygen {p.O2RateKgH:0} kg/h ({p.O2RateKgH * 24 / 1000:0.0} t/day)";
        for (int k = 0; k < p.Cells.Length; k++)
        {
            RefineryT2.Cell c = p.Cells[k];
            yield return $"cell {k + 1}: {c.State}   {c.PowerW / 1e6:0.0} MW   metal {c.MetalKg / 1000:0.0} t   slag {c.SlagKg / 1000:0.0} t   anodes {Math.Min(100, c.AnodeH / RefineryT2.AnodeLifeH * 100):0} %";
        }
        yield return $"water day tank {p.WaterKg / 1000:0.0} of {RefineryT2.WaterCapKg / 1000:0} t   -   caught {p.WaterMadeKg / 1000:0.00} t, lost {p.WaterLostKg / 1000:0.00} t   -   {(BaseFluids.PortConnected(s, 1) ? "piped" : "NOT PIPED")}";
        yield return $"LOX day tank {p.LoxKg / 1000:0.0} of {RefineryT2.LoxCapKg / 1000:0} t   -   made {p.O2MadeKg / 1000:0.0} t, vented {p.VentedKg / 1000:0.0} t   -   {(BaseFluids.PortConnected(s, 0) ? "piped" : "NOT PIPED")}";
        yield return $"ladle {(p.LadleState == 0 ? "parked" : p.LadleState == 2 ? $"at cell {p.LadleCell + 1}" : p.LadleState == 4 ? "pouring" : "on its way")} {p.LadleKg:0} kg   -   refiner {(p.Refiner == 1 ? $"refining {p.RefineT / RefineryT2.RefineH * 100:0} %" : "ready")}";
        yield return $"sows: Fe {p.StoreFe / 1000:0.0} t, Si {p.StoreSi / 1000:0.0} t, Al {p.StoreAl / 1000:0.0} t, Ti {p.StoreTi / 1000:0.00} t{(p.StoreCu > 0 ? $", Cu {p.StoreCu / 1000:0.00} t" : "")}   -   {p.IngotsCast:0} ingots cast   -   slag pit {p.PitKg / 1000:0} t";
        yield return $"power: {p.AuxWant / 1e6:0.00} MW plant + cells {p.FlexSupply * p.FlexWant / 1e6:0.0} of {p.FlexWant / 1e6:0.0} MW (spare power only: build T3 towers)";
    }

    /// <summary>The sphere under the mouse in the view (BaseUi: 0 none), its card drawn by the cursor.</summary>
    public static int HoverTank;

    /// <summary>What a sphere holds, exactly (its card on hover, 11-17 user: "cuando pase el ratón por encima decirme exactamente lo que tiene").</summary>
    private static List<string> TankLines(Site s, BaseFluids.Tank t)
    {
        var l = new List<string>();
        if (!s.Complete) { double pr = BaseUi.Progress(s); l.Add(CB(pr, Accent, "being built", $"{pr * 100:0} %")); return l; }
        if (t.Kg <= 1)
        {
            l.Add(CB(0, Muted, "EMPTY", $"0 / {BaseFluids.TankVolM3:0} m3"));
            l.Add(t.Mode == Fluid.None ? "on AUTO: it takes the first fluid piped to it" : $"kept for {BaseFluids.Long(t.Mode)}");
        }
        else
        {
            double cap = BaseFluids.Capacity(t.Fluid), f = t.Kg / cap;
            Col fc = BaseFluids.Hud(t.Fluid);
            l.Add(CH($"{BaseFluids.Long(t.Fluid).ToUpperInvariant()}{(t.Mode == Fluid.None ? "  (AUTO)" : "")}"));
            l.Add(CB(f, fc, "filled", $"{t.Kg / 1000:0.00} / {cap / 1000:0} t   {f * 100:0.0} %"));
            l.Add(CK("liquid", $"{t.Kg / BaseFluids.Density(t.Fluid):0.0} / {BaseFluids.TankVolM3:0} m3"));
            l.Add(CK("density", $"{BaseFluids.Density(t.Fluid):0} kg/m3"));
            l.Add(CH("CRYOCOOLER"));
            double sup = t.Cooler ? Math.Clamp(MiningWorld.SupplyOf(s), 0, 1) : 0, cw = BaseFluids.CoolerW(t.Fluid);
            l.Add(CB(sup, Level(sup), t.Cooler ? "power to it" : "OFF", $"{sup * cw / 1000:0.0} / {cw / 1000:0.0} kW"));
            l.Add(CK("heat leaking in", $"{BaseFluids.HeatLeakW(t.Fluid):0} W"));
            if (t.BoilKgH > 0.05)
            {
                l.Add(CK("boiling off", $"{t.BoilKgH:0.0} kg/h", Bad));
                l.Add(CK("a day", $"{t.BoilKgH * 24 / 1000:0.00} t", Bad));
                l.Add(CW(t.Cooler ? "the grid is short (night, batteries empty)" : "the cooler is switched OFF"));
            }
            else l.Add(CG("holding it: no losses"));
        }
        l.Add(CH("THE SPHERE"));
        l.Add(CK("fill order", $"{t.Order}"));
        l.Add(CK("vented so far", t.VentedKg >= 1000 ? $"{t.VentedKg / 1000:0.0} t" : $"{t.VentedKg:0} kg", t.VentedKg > 1 ? Warn : Text));
        l.Add(BaseFluids.PortConnected(s, 0) ? CG("piped") : CW("NOT PIPED"));
        return l;
    }

    // ------------------------------------------------------------------ a tank's panel (user 11-17: "se puede elegir o automático")
    private static int _tank;

    private static bool TankPanel(IGameViewport vp, ImDrawListPtr dl)
    {
        if (_tank == 0) return false;
        Site? site = Sites.FirstOrDefault(x => x.Id == _tank);
        if (site == null || BaseFluids.TankOf(site) is not BaseFluids.Tank t || !Rects.TryGetValue(PColony, out var cr)) { _tank = 0; return false; }
        const float w = 470, h = 196;
        float2 p = VP0;
        float x0 = cr.a.X - w - 12 >= p.X + 2 ? cr.a.X - w - 12 : cr.b.X + 12;
        float y0 = Math.Clamp(cr.a.Y, p.Y + 2, Math.Max(p.Y + 2, p.Y + VS.Y - h - 2));
        float2 a = Float("tank", V(x0, y0), V(w, h), 50), b = a + V(w, h);
        _sideRect = (a, b);
        Col col = BaseFluids.Hud(t.Kg > 1 ? t.Fluid : t.Mode);
        Glass(dl, a, b, 12, col);
        Header(dl, a, b, "", col, "", "", 12, 50);
        bool over = In(a, b);
        if (!Image(dl, "bp_tank_sphere", a + V(12, 12), a + V(64, 46), 255, 5)) Icon(dl, "drop", a + V(38, 29), 12, col);
        Caps(dl, a + V(74, 11), site.Name.ToUpperInvariant(), Text, 16, 1.2f);
        Txt(dl, a + V(74, 30), Muted, $"{BaseFluids.TankVolM3:0} m3   -   cooler {BaseFluids.CoolerW(t.Fluid) / 1000:0.0} kW   -   fill order {t.Order}", 13);
        if (Btn(dl, V(b.X - 40, a.Y + 12), V(b.X - 12, a.Y + 36), "X", Muted)) { _tank = 0; return true; }
        float y = a.Y + 54;
        Bar(dl, V(a.X + 14, y), w - 28, 10, t.Kg > 1 ? t.Kg / BaseFluids.Capacity(t.Fluid) : 0, col);
        y += 16;
        foreach (string l in Wrap(t.Status, w - 30)) { Txt(dl, V(a.X + 14, y), Muted, l, 13); y += 17; }
        // the fluid: AUTO or one fixed (only while it is empty or already holds that fluid: never two in one sphere)
        y = a.Y + 112;
        Txt(dl, V(a.X + 14, y + 4), A(Text, 220), "FLUID", 13);
        float bx = a.X + 70;
        foreach (Fluid f in new[] { Fluid.None, Fluid.LOX, Fluid.LCH4, Fluid.LH2, Fluid.Water })
        {
            bool ok = t.Kg <= 1 || f == Fluid.None || f == t.Fluid;
            string lab = f == Fluid.None ? "AUTO" : BaseFluids.Name(f).ToUpperInvariant();
            if (Btn(dl, V(bx, y), V(bx + 70, y + 24), lab, BaseFluids.Hud(f), t.Mode == f, ok))
            {
                t.Mode = f;
                if (t.Kg <= 1 && f != Fluid.None) t.Fluid = f;
                BaseFluids.MarkDirty();
                BaseUi.Say($"{site.Name}: {(f == Fluid.None ? "AUTO: it takes the first fluid piped to it" : $"kept for {BaseFluids.Long(f)}")}");
            }
            bx += 76;
        }
        y += 36;
        if (Btn(dl, V(a.X + 14, y), V(a.X + 150, y + 26), "FILL FIRST", Accent))
        {
            int min = Sites.Where(x => x.Bp.Id == "tank_sphere").Select(x => BaseFluids.TankOf(x)!.Order).DefaultIfEmpty(0).Min();
            t.Order = min - 1;
            BaseUi.Say($"{site.Name} fills first now (then the others, one after another)");
        }
        if (Btn(dl, V(a.X + 158, y), V(a.X + 300, y + 26), t.Cooler ? "COOLER ON" : "COOLER OFF", t.Cooler ? Good : Bad, t.Cooler)) t.Cooler = !t.Cooler;
        if (_free && ImGui.IsKeyPressed(ImGuiKey.Escape)) _tank = 0;
        return over;
    }

    private static (string, Col) MachineStatus(Site s, Works w)
    {
        if (!s.Complete) return ("BUILDING", Accent);
        if (w.Status.Contains("NO CREW")) return ("NO CREW", Bad);
        if (w.Supply < 0.05) return ("NO POWER", Bad);
        if (w is Farm fm && MachineHint(s, w).Length == 0 && (fm.Growing > 0 || fm.Acts.Count > 0 || fm.Batch > 1)) return (fm.Growing > 0 ? "GROWING" : "WORKING", Good);
        if (w.Acts.Any(a => a.By == null && a.Hand.Length == 0) || w is Printer { Waiting.Length: > 0 }) return ("WAITING", Warn);
        if (MachineHint(s, w).Length > 0 && !w.Running) return ("NEEDS YOU", Warn);
        return w.Running ? ("WORKING", Good) : ("IDLE", Muted);
    }

    // ------------------------------------------------------------------ the messages (11-19, the game look: notifications that slide in, coloured by what they say)
    private static (Col col, string icon) MsgKind(string m)
    {
        string l = m.ToLowerInvariant();
        if (l.StartsWith("objective done")) return (new Col(255, 210, 90), "star");
        if (l.Contains("trip") || l.Contains("scram") || l.Contains("no power") || l.Contains("failed") || l.Contains("lost")) return (Bad, "warn");
        if (l.StartsWith("debug")) return (Muted, "debug");
        if (l.Contains("needs") || l.Contains("cannot") || l.Contains("can't") || l.Contains("no ") || l.Contains("not ") || l.Contains("short") || l.Contains("missing")
            || l.Contains("full") || l.Contains("locked")) return (Warn, "warn");
        if (l.Contains("done") || l.Contains("built") || l.Contains("finished") || l.Contains("ready")) return (Good, "check");
        return (Teal, "info");
    }

    /// <summary>A key as a keycap (the placing banner's hints).</summary>
    private static float Key(ImDrawListPtr dl, float x, float y, string k)
    {
        float w = Math.Max(22, W(k, 12) + 12);
        CutFill(dl, V(x, y), V(x + w, y + 20), 4, new Col(40, 54, 72, 245));
        CutEdge(dl, V(x, y), V(x + w, y + 20), 4, new Col(150, 170, 195, 200), 1);
        Box(dl, V(x + 2, y + 17), V(x + w - 2, y + 19), new Col(0, 0, 0, 90), 0);
        Txt(dl, V(x + w / 2 - W(k, 12) / 2, y + 2), Text, k, 12);
        return x + w;
    }

    private static void Toast(IGameViewport vp, ImDrawListPtr dl)
    {
        float2 p = VP0, sz = new(VS.X, VS.Y);
        float ty = _tilesDown ? _barBottom + 12 + (_open.Length > 0 ? 254 : 0) : _barTop - 50 - (_open.Length > 0 ? 250 : 0);
        double now = Clock;
        // placing: a banner with the keys
        if (BaseUi.PlacingWhat == "demolish")
        {
            // the demolish tool (11-20): red, its own keys
            float w = CapsW("REMOVE MODE", 14) + 300;
            float tx = Math.Clamp(_barCx - w / 2, p.X + 4, Math.Max(p.X + 4, p.X + sz.X - w - 4));
            float2 a = V(tx, ty - 4), b = a + V(w, 36);
            Glass(dl, a, b, 8, Bad, 0.5f + 0.5f * Pulse(0.9));
            Icon(dl, "dozer", a + V(20, 18), 8, Bad);
            Caps(dl, a + V(36, 10), "REMOVE MODE", Lighter(Bad), 14);
            float kx = b.X - 250, ky = a.Y + 8;
            kx = Key(dl, kx, ky, "LMB"); Txt(dl, V(kx + 5, ky + 2), Muted, "x2 remove", 12); kx += 74;
            kx = Key(dl, kx, ky, "RMB"); Txt(dl, V(kx + 5, ky + 2), Muted, "done", 12);
            ty -= 46;
        }
        else if (BaseUi.PlacingWhat.Length > 0)
        {
            string what = BaseUi.PlacingWhat.Replace("zone:", "").Replace("area:", "").Replace("deliver:", "").Replace("_", " ").ToUpperInvariant();
            float w = CapsW("PLACING " + what, 14) + 300;
            float tx = Math.Clamp(_barCx - w / 2, p.X + 4, Math.Max(p.X + 4, p.X + sz.X - w - 4));
            float2 a = V(tx, ty - 4), b = a + V(w, 36);
            Glass(dl, a, b, 8, Accent, 0.5f + 0.5f * Pulse(0.7));
            Icon(dl, "build", a + V(20, 18), 8, Accent);
            Caps(dl, a + V(36, 10), "PLACING", Accent, 14);
            Caps(dl, a + V(36 + CapsW("PLACING ", 14), 10), what, Text, 14);
            float kx = b.X - 262, ky = a.Y + 8;
            kx = Key(dl, kx, ky, "LMB"); Txt(dl, V(kx + 5, ky + 2), Muted, "place", 12); kx += 46;
            kx = Key(dl, kx, ky, "Q"); kx = Key(dl, kx + 3, ky, "E"); Txt(dl, V(kx + 5, ky + 2), Muted, "turn", 12); kx += 40;
            kx = Key(dl, kx, ky, "RMB"); Txt(dl, V(kx + 5, ky + 2), Muted, "cancel", 12);
            ty -= 46;
        }
        // the young messages, newest at the bottom, stacked up; each slides in and fades out at the end
        const double life = 7;
        var young = BaseUi.Feed.Where(f => now - f.At < life).TakeLast(4).ToList();
        for (int i = young.Count - 1; i >= 0; i--)
        {
            var (text, at, n) = young[i];
            double age = now - at;
            float e = (float)Math.Clamp(age / 0.18, 0, 1), fade = (float)Math.Clamp((life - age) / 0.8, 0, 1);
            var (col, icon) = MsgKind(text);
            List<string> lines = Wrap(text, 560);
            if (lines.Count > 2) { lines = lines.Take(2).ToList(); lines[1] = lines[1].TrimEnd('.') + " ..."; }
            float w = lines.Max(l => W(l)) + 64 + (n > 1 ? 34 : 0), h = 14 + lines.Count * 17;
            float tx = Math.Clamp(_barCx - w / 2, p.X + 4, Math.Max(p.X + 4, p.X + sz.X - w - 4));
            float2 a = V(tx, ty - h + 30), b = a + V(w, h);
            int v0 = dl.VtxBuffer.Count;
            Glass(dl, a, b, 6, col, age < 0.6 ? (float)(1 - age / 0.6) : 0);
            CutFill(dl, a + V(1, 1), V(a.X + 34, b.Y - 1), 6, A(col, 40));
            Icon(dl, icon, V(a.X + 17, (a.Y + b.Y) / 2), 8, col);
            for (int k = 0; k < lines.Count; k++) Txt(dl, V(a.X + 44, a.Y + 7 + k * 17), Text, lines[k]);
            if (n > 1) { Pill(dl, V(b.X - 34 - 10, a.Y + h / 2 - 9), $"x{n}", col); }
            // the time left: a thin line along the bottom
            Box(dl, V(a.X + 34, b.Y - 2), V(a.X + 34 + (w - 34) * (float)(1 - age / life), b.Y), A(col, 150), 0);
            FadeIn(dl, v0, e * fade, 14);
            ty -= h + 8;
        }
    }
}
