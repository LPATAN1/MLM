using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Base.HudKit;
using Col = KittenJeb.Game.Base.Col;

namespace KittenJeb.Game.Payload;

/// <summary>
/// The payload's builder: KSA's own editor with the Starship V3 Cargo's nose in it (user 12-31: "que con un boton saliera como la bay de esa ship bien montado, y poder ahi construir con piezas de KSA"). What it
/// weighs, costs and whether it fits and can leave is worked out twice a second. Its window is MissionMenu.PayloadWindow. A whole ship V3 Cargo in the VAB gets the same figures.
/// </summary>
internal static class PayloadEditor
{
    internal sealed class Info
    {
        public bool Any, DoorsOpen, Loose;
        public PayloadRoom? Room;
        public PayloadBay.Mass Mass;
        public PayloadBay.Bill Bill;
        public string Verdict = "";
        public bool Fits = true;
        public List<(string text, bool bad)> Notes = new();
        public Dictionary<Part, PayloadRoom.Fault> Bad = new();
    }

    /// <summary>Opened by our button, with the bay alone: our window in place of KSA's LAUNCH.</summary>
    public static bool Session => _ours != null && Program.IsEditorOpen && ReferenceEquals(Program.Editor, _ours);
    private static VehicleEditor? _ours;
    public static bool List, Limits = true, Typing;
    public static ImInputString NameBuf = new(48, "Payload 1");
    public static string Said = "";
    public static bool SaidBad;
    public static Info State = new();
    private static double _saidAt, _lookAt;
    private static Part? _nose;
    private static int _aim;

    private static VehicleEditor? Editor => Program.IsEditorOpen ? Program.Editor : null;
    private static PartTree? Tree => Editor?.EditingSpace?.Parts;

    /// <summary>Something for our window: the bay is in the editor.</summary>
    public static bool Shows => Editor != null && _nose != null && _nose.Tree != null;

    public static void Begin(string name)
    {
        _ours = Program.Editor; List = false; Typing = false; Limits = true; Said = ""; _aim = 20; _lookAt = 0;
        NameBuf = new ImInputString(48, name);
        State = new Info();
        _nose = PayloadBay.Nose(Tree);
    }

    /// <summary>Every frame of the editor, before the window is drawn.</summary>
    public static void Frame()
    {
        if (Editor is not { } ed) { _nose = null; return; }
        double wall = Environment.TickCount64 / 1000.0;
        if (Typing) ed.IsUserTyping = true;
        else if (Session) ed.IsUserTyping = false;
        if (wall - _saidAt > 8) Said = "";
        if (wall < _lookAt && _nose?.Tree != null) { Aim(ed); return; }
        _nose = Tree is { } t ? PayloadBay.Nose(t) : null;
        if (_nose == null) foreach (PartTree u in ed.UnattachedPartTrees) if ((_nose = PayloadBay.Nose(u)) != null) break;
        Aim(ed);
    }

    /// <summary>The camera in front of the open doors, for the first frames only: then it is the player's.</summary>
    private static void Aim(VehicleEditor ed)
    {
        if (!Session || _aim <= 0 || _nose == null) return;
        _aim--;
        ed.CameraOffset = (_nose.PositionVehicleAsmb + new double3(1.0, 0, 0).Transform(_nose.Asmb2VehicleAsmb)).Transform(ed.EditingSpace.Asmb2Ecl);
        ed.EditingSpace.OrbitView.DistancePower = 26;
        ed.EditingSpace.OrbitView.Azimuth = ViewAz;
        ed.EditingSpace.OrbitView.Elevation = ViewEl;
    }
    internal static double ViewAz = Math.PI / 2 - 0.35, ViewEl = 0.12;

    // ------------------------------------------------------------------ the figures
    public static void Look()
    {
        double wall = Environment.TickCount64 / 1000.0;
        if (wall < _lookAt || _nose?.Tree is not { } tree) return;
        _lookAt = wall + 0.4;
        try { State = Read(tree, _nose); } catch (Exception ex) { Log.Debug($"payload editor: {ex.Message}"); }
    }

    private static Info Read(PartTree tree, Part nose)
    {
        var s = new Info { DoorsOpen = PayloadBay.Doors(nose) is { TimeGoal: > 0 }, Loose = Editor is { } ed && Loose(ed) != null };
        if (tree.Root != nose && PayloadBay.Node(nose)?.Connection is { } c && nose.TreeParent != null && c.OtherPart(nose).FullPart == nose.TreeParent) tree.Reroot(nose);       // the player began from the payload
        // hanging from the ship itself and not from the adapter: it would stay aboard
        int stuck = 0;
        foreach (Part p in nose.TreeChildren) if (p != PayloadBay.Payload(tree) && !(p.Template?.Id ?? "").StartsWith("KJV3_SHIP", StringComparison.Ordinal)) stuck += PayloadBay.PartsOf(p).Count;
        if (PayloadBay.Payload(tree) is not { } root)
        {
            if (stuck > 0) s.Notes.Add(($"{stuck} part{(stuck == 1 ? " is" : "s are")} fixed to the ship, not to the adapter", true));
            return s;
        }
        s.Any = true;
        s.Room = PayloadBay.Measure(nose, root, s.Bad);
        s.Mass = PayloadBay.MassOf(root);
        s.Bill = PayloadBay.Cost(root);
        s.Verdict = PayloadBook.Verdict(s.Room, s.Mass.Kg);
        s.Fits = s.Verdict.Length == 0;
        s.Notes.AddRange(s.Room.Say().Skip(s.Mass.Kg > PayloadRoom.MaxKg ? 0 : 1).Select(t => (t, true)));
        if (stuck > 0) s.Notes.Add(($"{stuck} part{(stuck == 1 ? " is" : "s are")} fixed to the ship: {(stuck == 1 ? "it stays" : "they stay")} aboard", true));
        if (PayloadBay.All<Avionics>(root).Count == 0 && PayloadBay.All<Habitat>(root).Count == 0) s.Notes.Add(("No computer: nobody will be able to steer it", false));
        if (PayloadBay.All<Battery>(root).Count == 0) s.Notes.Add(("No battery", false));
        else if (PayloadBay.All<SolarPanel>(root).Count == 0 && PayloadBay.All<Generator>(root).Count == 0) s.Notes.Add(("Nothing charges its battery", false));
        if (PayloadBay.All<Antenna>(root).Count == 0) s.Notes.Add(("No antenna", false));
        return s;
    }

    private static PartTree? Loose(VehicleEditor ed)
    {
        if (_nose?.Tree is not { } tree) return null;
        if (ed.EditingSpace.Parts is { } focus && focus != tree) return focus;
        return ed.UnattachedPartTrees.FirstOrDefault(t => t != tree && t.Root is { Grabbed: false });
    }

    private static void Tell(string s, bool bad = false) { Said = s; SaidBad = bad; _saidAt = Environment.TickCount64 / 1000.0; if (bad) Log.Info($"payload editor: {s}"); }

    // ------------------------------------------------------------------ what the buttons do
    public static void Doors()
    {
        if (PayloadBay.Doors(_nose) is not { } d) return;
        d.TimeGoal = d.TimeGoal > 0 ? 0 : d.Shared.Duration;
        _lookAt = 0;
    }

    public static void Turn()
    {
        if (Editor is not { } ed || _nose?.Tree is not { } ship || PayloadBay.Payload(ship) == null) return;
        PayloadBay.Turn(ship, 1);
        ship.HasUnsavedChanges = true;
        ed.MarkHistoryStep(EditorHistoryAction.LoadVehicle);
        _lookAt = 0;
    }

    /// <summary>What lies about in the editor goes on the adapter, as it is.</summary>
    public static void PutOn()
    {
        if (Editor is not { } ed || _nose?.Tree is not { } ship || Loose(ed) is not { } load) return;
        if (ed.EditingSpace.Parts != ship) ed.SetFocusedTree(ship);
        Join(ed, ship, load);
    }

    private static void Join(VehicleEditor ed, PartTree ship, PartTree load)
    {
        Part[] parts = load.Parts.ToArray();
        string no = PayloadBay.PutOn(ship, load);
        if (no.Length > 0) { Tell("Not put on: " + no, true); return; }
        ed.UnattachedPartTrees.Remove(load);
        foreach (Part p in parts) { p.FakeTranslucent = false; p.Grabbed = false; }
        ship.HasUnsavedChanges = true;
        ed.MarkHistoryStep(EditorHistoryAction.LoadVehicle);
        _lookAt = 0;
        bool turned = false;
        if (PayloadBay.NoseOf(ship) is { } nose && PayloadBay.Payload(ship) is { } root && !PayloadBay.Measure(nose, root).Fits)
        {
            // long one way: it goes out when it is turned
            PayloadBay.Turn(ship, 1);
            if (!(turned = PayloadBay.Measure(nose, root).Fits)) PayloadBay.Turn(ship, -1);
        }
        Tell(turned ? "On the adapter, turned to go through the doors" : "It is on the adapter");
        Log.Info($"payload editor: {parts.Length} part(s) put on the adapter, first {PayloadBay.Payload(ship)?.Template.Id}");
    }

    /// <summary>The player's saved vehicles, payloads first, without our own ships.</summary>
    public static List<(string name, bool mine)> Saved()
    {
        double wall = Environment.TickCount64 / 1000.0;
        if (_saved != null && wall - _savedAt < 3) return _saved;
        _savedAt = wall;
        var mine = new HashSet<string>(PayloadBook.All.Select(e => e.Save));
        var l = new List<(string, bool)>();
        if (AccessTools.Property(typeof(VehicleSaves), "Saves")?.GetValue(null) is LookupCollection<VehicleSave> saves)
            foreach (VehicleSave s in saves.AsSpan())
            {
                string id = s.Id;
                if (id.StartsWith("KJ_", StringComparison.Ordinal) || id.StartsWith("KJTEST_", StringComparison.Ordinal) || Ours.Contains(id) || id.StartsWith("STARLINK ", StringComparison.Ordinal)) continue;
                l.Add((id, mine.Contains(id)));
            }
        return _saved = l.OrderBy(x => x.Item2 ? 0 : 1).ThenBy(x => x.Item1, StringComparer.OrdinalIgnoreCase).ToList();
    }
    private static List<(string name, bool mine)>? _saved;
    private static double _savedAt;
    private static readonly HashSet<string> Ours = new() { "HLS_STACK", "HLS_FULL_STACK", "PADB", "FULLSTACK", "FULLSTACK2", "FULL STACK", "FULLSTACKACTIVE", "FULLSTACKPASIVE", "STARSHIP", "STARSHIP40", "STARSHIPFULL", "LUNARTEST" };

    /// <summary>A saved vehicle into the bay; with something there already it is left beside, to be joined by hand.</summary>
    public static void LoadIn(string name)
    {
        if (Editor is not { } ed || _nose?.Tree is not { } ship) return;
        try
        {
            if (PayloadBook.All.FirstOrDefault(e => e.Save == name) is { } known && PayloadBay.Payload(ship) == null)
            {
                string no = PayloadBook.Into(ship, known.Name, false);
                if (no.Length > 0) { Tell("Not loaded: " + no, true); return; }
                ship.ApplyTankAssignments();
                ship.HasUnsavedChanges = true;
                ed.MarkHistoryStep(EditorHistoryAction.LoadVehicle);
                _lookAt = 0;
                NameBuf = new ImInputString(48, known.Name);
                Tell(known.Name + " is on the adapter");
                return;
            }
            if (AccessTools.Property(typeof(VehicleSaves), "Saves")?.GetValue(null) is not LookupCollection<VehicleSave> saves || !saves.TryGet(name, out VehicleSave save) || save.Load(Program.MainViewport) is not { } tree) { Tell($"'{name}' did not load (see the log)", true); return; }
            tree.ApplyTankAssignments();
            if (PayloadBay.Payload(ship) == null) { Join(ed, ship, tree); if (!SaidBad && Said.Contains("on the adapter", StringComparison.Ordinal)) NameBuf = new ImInputString(48, PayloadBook.Clean(name)); return; }
            ed.LoadVehicle(tree);
            Tell($"{name} is beside the bay: drag it where you want");
        }
        catch (Exception ex) { Tell($"'{name}' did not load ({ex.Message})", true); Log.Error("payload editor: loading", ex); }
    }

    public static bool Save(out PayloadBook.Entry? e)
    {
        e = null;
        if (_nose?.Tree is not { } ship) return false;
        string no;
        try { no = PayloadBook.Keep(ship, NameBuf.ToString(), out e); }
        catch (Exception ex) { Log.Error("payload editor: saving", ex); no = $"not saved ({ex.Message})"; }
        _saved = null;
        if (no.Length > 0) { Tell(no, true); return false; }
        ship.MarkSaved();
        Tell(e!.Good ? $"{e.Name} is saved" : $"{e.Name} is saved, but it cannot fly yet", !e.Good);
        return true;
    }

    public static void Leave() => Editor?.RequestExit();

    // ------------------------------------------------------------------ drawn over the picture
    /// <summary>The way out through the doors as a frame of light, and a mark on each part that does not fit.</summary>
    public static void Overlay(IGameViewport vp)
    {
        if (Editor is not { EditorCamera: { } cam } ed || _nose is not { } nose || !Limits) return;
        double4x4 m = ed.EditingSpace.GetMatrixAsmb2Ego(cam);
        ImDrawListPtr dl = ImGui.GetBackgroundDrawList(ImGui.GetMainViewport());
        doubleQuat q = nose.Asmb2VehicleAsmb; double3 at = nose.PositionVehicleAsmb;
        bool On(double3 local, out float2 s)
        {
            double3 ego = (at + local.Transform(q)).Transform(m);
            s = vp.Position + cam.EgoToScreen(ego, false);
            return double3.Dot(ego, cam.GetForwardEcl()) > 0.5;
        }
        void Run(IEnumerable<double3> pts, Col c, float t) { bool had = false; float2 last = default; foreach (double3 p in pts) { bool ok = On(p, out float2 s); if (ok && had) dl.AddLine(last, s, c, t); last = s; had = ok; } }
        bool wide = State.Any && !State.Room!.Leaves, walls = State.Any && !State.Room!.Inside;
        var way = wide ? new Col(244, 86, 72, 230) : new Col(96, 222, 128, 170);
        // the door frame, at the middle of the bay and at the hull
        foreach (double z in new[] { 0.0, -V3CargoGeo.Room[0][1] })
        {
            var ring = new List<double3>();
            for (double x = V3CargoGeo.DoorLow; x < V3CargoGeo.DoorTop; x += 0.12) ring.Add(new double3(x, PayloadRoom.Half(x), z));
            for (double x = V3CargoGeo.DoorTop; x > V3CargoGeo.DoorLow; x -= 0.12) ring.Add(new double3(x, -PayloadRoom.Half(x), z));
            ring.Add(ring[0]);
            Run(ring, z == 0 ? new Col(way.R, way.G, way.B, 90) : way, z == 0 ? 1.2f : 2);
        }
        if (walls) foreach (double x in new[] { V3CargoGeo.Deck, 0.8, V3CargoGeo.Roof }) { var ring = new List<double3>(); for (int k = 0; k <= 48; k++) { double w = k * Math.PI / 24, r = PayloadRoom.Radius(x); ring.Add(new double3(x, r * Math.Cos(w), r * Math.Sin(w))); } Run(ring, new Col(244, 86, 72, 170), 1.5f); }
        foreach (var (p, f) in State.Bad)
        {
            if (p.Tree != nose.Tree || !On((p.PositionVehicleAsmb - at).Transform(doubleQuat.Inverse(q)), out float2 s)) continue;
            string t = (f & (PayloadRoom.Fault.Walls | PayloadRoom.Fault.Deck | PayloadRoom.Fault.Roof)) != 0 ? "into the wall" : (f & PayloadRoom.Fault.Wide) != 0 ? "too wide for the doors" : (f & PayloadRoom.Fault.High) != 0 ? "too high for the doors" : "under the doors' edge";
            dl.AddCircle(s, 12, new Col(244, 86, 72, 255), 24, 2);
            float w = W(t, 13);
            dl.AddRectFilled(s + V(16, -10), s + V(24 + w, 10), new Col(9, 11, 14, 220), 0);
            Txt(dl, s + V(20, -8), new Col(255, 170, 160, 255), t, 13);
        }
    }

    // ------------------------------------------------------------------ hooks
    public static void InstallHooks(Harmony h)
    {
        var m = AccessTools.Method(typeof(VehicleEditor), nameof(VehicleEditor.DrawLaunchUi));
        if (m == null) { Log.Warn("payload editor: DrawLaunchUi not found"); return; }
        h.Patch(m, prefix: new HarmonyMethod(typeof(PayloadEditor), nameof(LaunchPrefix)));
    }

    /// <summary>A bay without its ship is not launched: KSA's LAUNCH window stays away while our builder is on.</summary>
    private static bool LaunchPrefix() => !Session;
}
