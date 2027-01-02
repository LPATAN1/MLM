using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Game.Econ;
using KittenJeb.Game.GroundCrew;
using KittenJeb.Game.Poll;
using KittenJeb.Game.Starfactory;
using KittenJeb.Core.Math;
using KittenJeb.Modules;
using KittenJeb.Util;
using KittenJeb.Game.Payload;
using KSA;

namespace KittenJeb.Game.Control;

/// <summary>
/// Starbase's mission control (user 12-28: "la sala de control de Starbase con pantallas interactivas para ver el lanzamiento y diferentes camaras"), on the roof of the offices. The player goes in and out
/// by a button, looks about with the right mouse button, and moves from place to place only when they press for it. The screens are drawn over the picture (Glassboard), so each place draws only those
/// nothing stands before (ControlPlan.Live; checked by the bench). The three pictures of the wall are live views of KittenCam; KSA has four in all.
/// </summary>
internal static class ControlRoom
{
    private static ControlPlan? _plan;
    private static bool _asked, _failed;
    public static ControlPlan? Plan
    {
        get
        {
            if (_asked) return _plan;
            _asked = true;
            string file = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(typeof(ControlRoom).Assembly.Location) ?? ".") ?? ".", "KittenJebParts", "KJCTRL", "control.json");
            try { if (File.Exists(file)) _plan = ControlPlan.Load(file); } catch (Exception ex) { Log.Error("control room: its plan cannot be read", ex); }
            Log.Info($"control room: {(_plan == null ? "not in the parts pack" : $"{_plan.Panes.Count} screens, {_plan.Seats.Count} seats")}");
            return _plan;
        }
    }

    public static bool On => GroundCam.Inside != null;
    public static string Where { get; private set; } = "flight";
    internal static readonly RoomData Data = new();
    internal static readonly Director Dir = new();
    private static Timeline Line = new();
    public static string WhyNot => _failed ? "it cannot be shown" : Plan == null ? "it is not in the parts pack" : GroundCam.WhyNot;

    // ------------------------------------------------------------------ going in, about, and out
    private static C3 _at, _from;
    private static double _yaw, _pitch, _fov, _yaw0, _pitch0, _fov0, _move = 1, _wall, _tall;
    private static bool _drag;

    public static void Enter()
    {
        if (WhyNot.Length > 0) { Money.Say($"Mission control: {WhyNot}.", false); return; }
        if (On) return;
        GroundCam.OpenInside(Pose);
        if (!On) return;
        _move = 1;
        Go("flight");
        _move = 1;
        _readAt = 0;
        Log.Info("control room: in");
    }

    /// <summary>Goes to a place: "flight", "desk", "wall", "window", "terrace", or a console, "C0".."C8".</summary>
    public static void Go(string eye)
    {
        if (Plan is not { } p || !p.Eyes.TryGetValue(eye, out Eye? e)) return;
        bool first = _fov <= 0;
        (_from, _yaw0, _pitch0, _fov0) = first ? (e.At, e.Yaw, e.Pitch, e.Fov) : (Here() - new C3(0, 0, _tall), _yaw, _pitch, _fov);
        Where = eye;
        _at = e.At;
        (_yaw, _pitch, _fov) = (e.Yaw, e.Pitch, e.Fov);
        if (eye is "window" or "terrace" && Bearing(e.At) is var (yaw, _)) _yaw = yaw;          // to the pad
        _move = first ? 1 : 0;
    }

    /// <summary>Which way the pad is from a place in the room (degrees to the right).</summary>
    internal static (double yaw, double dist) Bearing(C3 at)
    {
        var (f, l, _) = Plan!.ToPlant(at);
        Pt pad = ControlCams.Pad == 1 ? new Pt(365.99, -96.92) : new Pt(0, 0);
        FL q = PlantSite.FromSite(pad.E, pad.N);
        double df = q.F - f, dl = q.L - l;
        return ((ControlPlan.Head - Math.Atan2(dl, df)) * 180 / Math.PI, Math.Sqrt(df * df + dl * dl));
    }

    private static double Ease => _move >= 1 ? 1 : _move * _move * (3 - 2 * _move);
    private static C3 Here() => _from + (_at - _from) * Ease + new C3(0, 0, _tall);

    /// <summary>The player's eye, on the planet (GroundCam puts the camera there).</summary>
    private static (double3 at, double3 look, double3 up, double fov) Pose()
    {
        ControlPlan p = Plan!;
        double k = Ease;
        C3 l = ControlPlan.Look(_yaw0 + (_yaw - _yaw0) * k, _pitch0 + (_pitch - _pitch0) * k);
        ControlSite.Axes(p, out double3 o, out double3 right, out double3 ahead, out double3 up);
        C3 h = Here();
        return (o + right * h.X + ahead * h.Y + up * h.Z, right * l.X + ahead * l.Y + up * l.Z, up, _fov0 + (_fov - _fov0) * k);
    }

    /// <summary>Once a frame while in: the mouse and the keys.</summary>
    public static void Hands(bool overUi)
    {
        double wall = Environment.TickCount64 / 1000.0, dt = Math.Clamp(wall - _wall, 0, 0.1);
        _wall = wall;
        if (_move < 1) { _move = Math.Min(1, _move + dt / 0.6); return; }
        ImGuiIOPtr io = ImGui.GetIO();
        bool free = Where is "window" or "terrace";
        if (!overUi && io.MouseWheel != 0) _fov = _fov0 = Math.Clamp(_fov * Math.Pow(0.9, io.MouseWheel), free ? 2 : 12, 80);
        // the head: held right button, or left where there is nothing to press; the arrows; R and F stand taller or lower
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) _drag = !overUi && !_onScreen;
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) _drag = false;
        if (!io.WantCaptureKeyboard)
        {
            double K(ImGuiKey plus, ImGuiKey minus) => ((ImGui.IsKeyDown(plus) ? 1 : 0) - (ImGui.IsKeyDown(minus) ? 1 : 0)) * dt;
            _yaw = Math.Clamp(_yaw + K(ImGuiKey.RightArrow, ImGuiKey.LeftArrow) * _fov, free ? -1e4 : -100, free ? 1e4 : 100);
            _pitch = Math.Clamp(_pitch + K(ImGuiKey.UpArrow, ImGuiKey.DownArrow) * _fov * 0.7, -60, 75);
            _tall = Math.Clamp(_tall + K(ImGuiKey.R, ImGuiKey.F) * 0.8, -0.2, 1.4);
        }
        if (!overUi && (_drag || ImGui.IsMouseDown(ImGuiMouseButton.Right)))
        {
            double q = _fov / 60 * 0.16;
            _yaw += io.MouseDelta.X * q;
            _pitch = Math.Clamp(_pitch - io.MouseDelta.Y * q, -60, 75);
            if (free) _yaw = Math.IEEERemainder(_yaw, 360); else _yaw = Math.Clamp(_yaw, -100, 100);
        }
        if (io.WantCaptureKeyboard) return;
        if (ImGui.IsKeyPressed(ImGuiKey.W)) Go(Where == "flight" ? "wall" : "flight");
        else if (ImGui.IsKeyPressed(ImGuiKey.S)) Go(Where == "flight" ? "desk" : "flight");
        else if (ImGui.IsKeyPressed(ImGuiKey.D)) Next(1);
        else if (ImGui.IsKeyPressed(ImGuiKey.A)) Next(-1);
    }

    private static void Next(int by)
    {
        int n = Plan!.Seats.Count(s => s.Name != "FLIGHT"), at = Where.StartsWith('C') ? int.Parse(Where[1..]) : by > 0 ? -1 : 0;
        Go("C" + ((at + by) % n + n) % n);
    }

    internal static void Left() { _fov = 0; Log.Info("control room: out"); }

    // ------------------------------------------------------------------ the screens, every frame
    public static void Frame(IGameViewport vp)
    {
        if (!On || _failed || Plan is not { } p || !GroundSite.Ready(out Celestial c)) return;
        try
        {
            double wall = Environment.TickCount64 / 1000.0;
            if (wall >= _readAt) { _readAt = wall + 0.2; Read(); }
            if (Where is "window" or "terrace") return;
            Dir.Step(wall, Shows(), Data.Cams);
            Camera cam = vp.GetCamera();
            doubleQuat c2e = c.GetCcf2Cce();
            double3 body = cam.EclToEgo(c.GetPositionEcl());
            ControlSite.Axes(p, out double3 o, out double3 right, out double3 ahead, out double3 up);
            Glassboard.Begin(ImGui.GetBackgroundDrawList(ImGui.GetMainViewport()), HlsScreens.UiFont());
            float2 mouse = ImGui.GetIO().MousePos;
            bool click = ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !ImGui.GetIO().WantCaptureMouse;
            string duty = Where.StartsWith('C') ? p.Seats[int.Parse(Where[1..])].Name : "";
            C3 eye = Here(), look = ControlPlan.Look(_yaw, _pitch);
            Glassboard.Down = ImGui.IsMouseDown(ImGuiMouseButton.Left);
            try { GlobeFeed.Step(wall); } catch (Exception ex) { if (!_globeTold) { _globeTold = true; Log.Error("control room: the globe", ex); } }
            Span<float2> at = stackalloc float2[4];
            Pages.Pressed = "";
            _onScreen = false;
            foreach (Pane q in p.Live(Where))
            {
                if (_move < 1 && Array.IndexOf(ControlPlan.Wall, q.Id) < 0) continue;          // on the way there things do stand before the desk's
                bool ok = C3.Dot(eye - q.C, q.N) > 0.02;
                for (int i = 0; i < 4 && ok; i++)
                {
                    C3 k = q.At(i is 1 or 2 ? 1 : 0, i >= 2 ? 1 : 0);
                    if (C3.Dot(k - eye, look) < 0.03) { ok = false; break; }
                    double3 ccf = o + right * k.X + ahead * k.Y + up * k.Z;
                    at[i] = vp.Position + cam.EgoToScreen(ccf.Transform(c2e) + body);
                }
                if (!ok || !Glassboard.Pane(q.VW, q.VH, at, mouse, click)) continue;
                _onScreen |= Glassboard.In(0, 0, q.VW, q.VH);
                Pages.Draw(q.Id, Data, Dir, Picture, i => _why[i], duty);
            }
            if (Pages.Pressed.Length > 0) Press(Pages.Pressed, wall);
        }
        catch (Exception ex) { _failed = true; Log.Error("control room: its screens stay dark", ex); }
    }

    private static bool _onScreen;
    private static readonly string[] _why = { "", "", "" };

    /// <summary>One of the wall's three live pictures. The view stays the same while its camera changes: opening one costs KSA a hitch.</summary>
    private static ImTextureRef? Picture(int i)
    {
        string id = Dir.Now[i], key = "ksc_wall" + i;
        _why[i] = "";
        if (id.Length == 0) { _why[i] = "NO CAMERA"; return null; }
        if (id is Globe.Id or Globe.MoonId) return null;          // drawn, not seen by a camera
        if (!HlsScreens.LiveFeeds.Available) { _why[i] = "THE CAMERAS NEED KITTENCAM"; return null; }
        if (ControlCams.With(id) is not { } v) { _why[i] = id[0] == 's' && !id.StartsWith("s:test", StringComparison.Ordinal) ? "NO SIGNAL" : "CAMERA OFF"; return null; }
        if (i == 0) HlsScreens.LiveFeeds.Shape(key, 1280, 720);
        if (!HlsScreens.LiveFeeds.Want(key, v, () => ControlCams.Pose(id), i == 0 ? 0 : 1 / 12.0)) { _why[i] = "ALL OF THE GAME'S VIEWS ARE IN USE"; return null; }
        return HlsScreens.LiveFeeds.Texture(key);
    }

    private static void Press(string what, double wall)
    {
        string[] a = what.Split(' ', 3);
        Vehicle? v = V(Data.One.Booster ? _boost : _ship);
        switch (a[0])
        {
            case "cam": Dir.Put(int.Parse(a[1]), a[2]); break;
            case "turn": Dir.Turn(int.Parse(a[1]), int.Parse(a[2]), Data.Cams); break;
            case "swap": { int i = int.Parse(a[1]); string id = Dir.Now[i]; if (id.Length > 0) Dir.Put(0, id); break; }
            case "free": Dir.Switch(); Log.Info($"control room: AUTO {(Dir.Auto ? "on" : "off")}"); break;
            case "warp": if (a[1] == "+") Universe.IncreaseSimulationSpeed(); else Universe.DecreaseSimulationSpeed(); break;
            case "call": if (V(a[1] == "boost" ? _boost : _ship) is Vehicle cv && Autopilots.TryGet(cv, out var ca) && ca != null) { Log.Info($"'{cv.Id}': '{a[2]}' for the catch, from mission control"); ca.Landing.Answer(a[2]); } break;
            case "order":
            {
                if (a[1] == "tower") { string said = CraftOrders.PressTower(ControlCams.Pad, a[2]); if (said.Length > 0) Notices.Say(said); break; }
                Side s = a[1] == "boost" ? Data.Boost : Data.Ship;
                if (V(s.Name) is not { } ov) break;
                try { string said = CraftOrders.Press(ov, s.Booster, a[2]); if (said.Length > 0) s.Answer = said; }
                catch (Exception ex) { s.Answer = "Not done: " + ex.Message; Log.Error($"control room: '{ov.Id}' '{a[2]}'", ex); }
                break;
            }
            case "follow": { string[] w = what[7..].Split('|'); Choose(w[0], w[1]); break; }
            case "poll": if (v != null) LaunchPoll.Press(v, a[1]); break;
            case "launch": if (v != null) LaunchPoll.Start(v); break;
            case "abort": if (v != null) { Log.Info($"'{v.Id}': the count stopped from mission control"); if (LaunchPoll.Running(v)) LaunchPoll.CallOff(v, false); else PadLaunch.Abort(v); } break;
        }
        _readAt = 0;
    }

    // ------------------------------------------------------------------ what they show, five times a second
    private static double _readAt, _trailAt, _t0 = double.NaN;
    private static string _ship = "", _boost = "";
    private static Vehicle? V(string craft) => Fleet.Named(craft) is { } c ? MissionMenu.World(c) : null;

    /// <summary>What was seen of a flight while it was followed, for when the player comes back to it.</summary>
    private sealed record Kept(Timeline Line, List<(float, float)> Ship, List<(float, float)> Boost, double T0);
    private static readonly Dictionary<string, Kept> _kept = new();
    private static double _lastNow;

    /// <summary>Follows another flight: a ship, a booster, or both. The other's story waits; with AUTO off the pictures stay as they are.</summary>
    internal static void Follow(string ship, string boost)
    {
        if (ship == _ship && boost == _boost || ship.Length + boost.Length == 0) return;
        if (_ship.Length + _boost.Length > 0) _kept[_ship.Length > 0 ? _ship : _boost] = new(Line, Data.Ship.Trail.ToList(), Data.Boost.Trail.ToList(), _t0);
        (_ship, _boost) = (ship, boost);
        Data.Ship.Trail.Clear(); Data.Boost.Trail.Clear();
        if (_kept.Remove(ship.Length > 0 ? ship : boost, out Kept? k)) { Line = k.Line; Line.Resume(); Data.Ship.Trail.AddRange(k.Ship); Data.Boost.Trail.AddRange(k.Boost); _t0 = k.T0; }
        else { Line = new(); _t0 = double.NaN; }
        Dir.Cut();
        _readAt = 0;
        Log.Info($"control room: follows {string.Join(" + ", new[] { ship, boost }.Where(s => s.Length > 0))}");
    }

    /// <summary>The flight that is followed: all the mod's windows are about it while the room is open (user 01-01-2027).</summary>
    internal static Vehicle? Subject => On ? V(_ship) ?? V(_boost) : null;

    /// <summary>The player picks a flight: it takes the controls too, unless the one that has them is being flown (KSA turns and burns only the craft that is flown).</summary>
    internal static void Choose(string ship, string boost)
    {
        Follow(ship, boost);
        if (Subject is not { } v || ReferenceEquals(Program.ControlledVehicle, v)) return;
        if (Program.ControlledVehicle is { IsDisposed: false } old && Busy(old)) { Log.Info($"control room: '{old.Id}' keeps the controls, it is being flown"); return; }
        Log.Info($"control room: '{v.Id}' has the controls now");
        Program.ControlledVehicle = v;
    }
    private static bool Busy(Vehicle v) => PadLaunch.Running(v) || RendezvousMission.Get(v) != null || VehicleControl.EngineOn(v) && VehicleControl.Throttle(v) > 0 || Autopilots.TryGet(v, out var ap) && ap is { DriverKind: not DriverKind.None };

    /// <summary>Those that can be followed: not what is kept in the Gigabay, ship or booster (user 12-31: "aunque esten en los bays me salen"). On a pad, a stand or the road, at Massey's, caught or flying: yes.</summary>
    internal static List<Craft> Followed(List<Craft> all, Func<string, bool> inBay) => all.Where(c => !inBay(c.Vehicle)).ToList();
    private static bool InBay(string vehicle) => vehicle.Length > 0 && (Starfactory.PlantOps.Works?.PlaceOf(vehicle) >= 0 || Starfactory.PlantOps.MoveOf(vehicle) is { Hangs: true });

    /// <summary>All our flights: a ship and its booster are one while they stand together, and after they part until either is on the ground again. Each one's last flight names the other.</summary>
    internal static List<(string ship, string boost)> Pairs(List<Craft> all)
    {
        static string Mate(Craft c) => c.Story.FindLast(l => l.What.StartsWith("flight ", StringComparison.Ordinal))?.What is { } w && w.IndexOf(", with ", StringComparison.Ordinal) is var i and > 0 ? w[(i + 7)..] : "";
        var l = new List<(string, string)>();
        var used = new HashSet<Craft>();
        foreach (Craft b in all.Where(c => c.Booster))
        {
            Craft? s = all.Find(c => !c.Booster && !used.Contains(c) && c.Vehicle == b.Vehicle)
                ?? all.Find(c => !c.Booster && !used.Contains(c) && c.State is "flight" or "arms" && b.State is "flight" or "arms" && !c.Booster && Mate(c) == b.Name && Mate(b) == c.Name);
            if (s != null) used.Add(s);
            l.Add((s?.Name ?? "", b.Name));
        }
        foreach (Craft s in all.Where(c => !c.Booster && !used.Contains(c))) l.Add((s.Name, ""));
        return l;
    }

    private static Scene Shows()
    {
        Craft1 One(Side s, Vehicle? v) => new(s.There, s.Ground, s.Alt, s.Vert, s.Down, ControlCams.Seen(v));
        return new Scene(Data.T, Data.Apart, One(Data.Ship, ControlCams.Ship), One(Data.Boost, ControlCams.Boost), Data.Test, ControlCams.CrewUp(ControlCams.Pad), V(_ship) is { } bay && Payload.PayloadDeploy.IsRunning(bay));
    }

    private static void Read()
    {
        RoomData d = Data;
        double now = KsaBridge.Now;
        if (now < _lastNow - 5) { _kept.Clear(); Line = new(); d.Ship.Trail.Clear(); d.Boost.Trail.Clear(); _t0 = double.NaN; }          // another saved game
        _lastNow = now;
        // every craft that is somewhere to be seen, at the stands too (user 12-28); first those on a pad, then those that fly
        static int Rank(Craft c) => c.State switch { "pad" => 0, "flight" => 1, "arms" => 2, _ => 3 };
        var out_ = Fleet.Crafts.Where(c => MissionMenu.World(c) != null).OrderBy(Rank).ThenBy(c => c.Name, StringComparer.Ordinal).ToList();
        var pairs = Pairs(Followed(out_, InBay)).OrderBy(p => Math.Min(p.ship.Length > 0 ? Rank(Fleet.Named(p.ship)!) : 9, p.boost.Length > 0 ? Rank(Fleet.Named(p.boost)!) : 9)).ToList();
        // whom to follow: whoever was chosen, with whatever is on it or left it now; if it is gone what the player flies, else the first of the list
        int mine = pairs.FindIndex(p => _ship.Length > 0 && p.ship == _ship);
        if (mine < 0) mine = pairs.FindIndex(p => _boost.Length > 0 && p.boost == _boost);
        if (mine < 0)
        {
            string id = Program.ControlledVehicle?.Id ?? "";
            mine = pairs.FindIndex(p => Fleet.Named(p.ship)?.Vehicle == id || Fleet.Named(p.boost)?.Vehicle == id);
            if (mine < 0 && pairs.Count > 0) mine = 0;
            if (mine >= 0) Follow(pairs[mine].ship, pairs[mine].boost); else (_ship, _boost) = ("", "");
        }
        else (_ship, _boost) = pairs[mine];
        Vehicle? sv = V(_ship), bv = V(_boost);
        bool apart = sv != null && bv != null && !ReferenceEquals(sv, bv);
        d.Apart = apart || _boost.Length > 0 && _ship.Length > 0 && (sv == null) != (bv == null);
        Fill(d.Ship, sv, _ship); Fill(d.Boost, bv, _boost);
        Vehicle? one = sv ?? bv;
        d.Title = string.Join(" + ", new[] { _ship, _boost }.Where(s => s.Length > 0));
        if (d.Title.Length == 0) d.Title = "STARBASE";
        if (d.Ship.Ride is { } rm) d.Title += "  " + rm.Name.ToUpperInvariant();
        d.Flights.Clear();
        foreach (var (s, b) in pairs)
        {
            Craft c = Fleet.Named(s.Length > 0 ? s : b)!;
            d.Flights.Add(($"{s}|{b}", string.Join(" + ", new[] { s, b }.Where(q => q.Length > 0)), new[] { s, b }.Any(Calling) ? "GO / NO GO?" : MissionMenu.Where(c), s == _ship && b == _boost));
        }

        // the clock
        double tm = one != null ? PadLaunch.TMinus(one) : double.NaN;
        if (tm > 0) d.T = -tm;
        else
        {
            if (one != null && !d.One.Ground)
            {
                double t0 = out_.Where(c => c.Name == _ship || c.Name == _boost).SelectMany(c => c.Story).Where(l => l.What.StartsWith("flight", StringComparison.Ordinal)).Select(l => l.T).DefaultIfEmpty(double.NaN).Max();
                if (!double.IsNaN(t0) && now >= t0) { if (t0 != _t0 && !double.IsNaN(_t0)) { d.Ship.Trail.Clear(); d.Boost.Trail.Clear(); Line.Again(); } _t0 = t0; }
            }
            bool resting = d.One.Ground && !d.One.Caught;
            d.T = double.IsNaN(_t0) || resting && d.One.Trail.Count == 0 ? double.NaN : now - _t0;
        }

        // the poll, the launch
        d.Rows.Clear(); d.Buttons.Clear(); d.Dots.Clear(); d.Dots2.Clear(); d.Verdict = ""; d.VerdictLevel = -1;
        d.Counting = one != null && PadLaunch.Running(one);
        bool stands = one != null && d.One.Ground && !d.Counting && !LaunchPoll.Running(one) && PadLaunch.Detect(one) && PadLaunch.Enabled(one);
        d.NoLaunch = stands ? GroundOps.WhyNoLaunch(one!) : "";
        if (stands && RendezvousLaunch.LaunchOf(one!)) d.NoLaunch = "it waits for its moment: " + RendezvousLaunch.Status;
        d.CanLaunch = stands && d.NoLaunch.Length == 0;
        d.ToDepot = one != null && RendezvousLaunch.ToDepot(one);
        d.Stop = sv == null ? null : CraftOrders.StopOf(RendezvousLaunch.LaunchOf(sv) ? RendezvousLaunch.Status : null, RendezvousMission.Get(sv)?.Status, Autopilots.TryGet(sv, out var climb) && climb is { DriverKind: DriverKind.Ascent });
        if (one != null && LaunchPoll.Seen(one) is { } poll)
        {
            d.Rows.AddRange(poll.Rows); d.Buttons.AddRange(poll.Buttons); d.Dots.AddRange(poll.Dots); d.Dots2.AddRange(poll.Dots2);
            (d.Verdict, d.VerdictLevel) = poll.Verdict;
        }
        d.Status = one == null ? "" : LaunchPoll.Running(one) ? LaunchPoll.Status(one) : d.Counting ? PadLaunch.Status(one) : d.One.Say;
        d.Where = one == null ? "" : d.One.Where;

        // the site and its cameras
        int pad = one != null ? StarbasePad.PadOf(one) : -1;
        if (apart && bv != null && d.Boost.Alt < 30000) pad = Near(bv); else if (apart && sv != null && d.Ship.Vert < 0 && d.Ship.Alt < 30000) pad = Near(sv);
        if (pad >= 0) ControlCams.Pad = pad;
        (ControlCams.Ship, ControlCams.Boost, ControlCams.Apart, ControlCams.Ground) = (sv, bv, d.Apart, one == null || d.One.Ground);
        ControlCams.Tall = sv != null || one == null;
        (ControlCams.ShipName, ControlCams.BoostName) = (_ship, _boost);
        ControlCams.Crafts = out_.Where(ControlCams.Used).OrderBy(c => c.Name == _boost || c.Name == _ship ? 0 : 1).Select(c => new ControlCams.Out(c.Name, c.Booster, MissionMenu.World(c)!)).ToList();
        d.Test = one != null && ControlCams.AtMassey(one.Id) != null;
        d.Cams = ControlCams.All();
        d.Pad = GroundOps.PadName(ControlCams.Pad);
        Vehicle? tower = GroundOps.TowerAt(ControlCams.Pad) ?? (pad >= 0 ? one : null);
        d.ArmsThere = tower != null && Tower.MechazillaOf(tower) != null;
        d.ArmsOpen = tower != null && PadLaunch.ArmsClear(tower);
        d.Fuelling = one != null && PadFueling.IsOn(one);
        ReadTower(d.Tower, ControlCams.Pad, now);
        d.Ship.Filling = sv != null && PadFueling.IsOn(sv); d.Boost.Filling = bv != null && PadFueling.IsOn(bv);
        d.Warp = Universe.GetSimulationSpeed();
        CraftOrders.Look();
        d.FinAt = bv != null && GridFins.Get(bv) is { HasFins: true } g0 ? g0.Fins.Select(q => FinPlace(q)).ToList() : new();
        d.FlapAt = sv != null && Flaps.Get(sv) is { } f0 ? f0.Units.Select(u => (u.Part.PositionVehicleAsmb.Y > 0, (u.Part.Template.Id ?? "").Contains("FWD", StringComparison.Ordinal))).ToList() : new();
        try { d.Tower.Orders = CraftOrders.OfTower(ControlCams.Pad, d.Tower); } catch (Exception ex) { Log.Debug($"control room, the tower's orders: {ex.Message}"); }
        d.Fins = bv != null && GridFins.Get(bv) is { HasFins: true } g1 ? g1.Deflections.ToArray() : Array.Empty<double>();
        d.FinMax = bv != null && GridFins.Get(bv) is { HasFins: true } g2 ? g2.Fins[0].MaxDeflection : 0.6;
        var fl = sv != null ? Flaps.Get(sv) : null;
        d.Flaps = fl?.Units.Select(u => u.Command).ToArray() ?? Array.Empty<double>();
        d.FlapRange = fl?.Units.Select(u => ((double)u.Def.Lo, (double)u.Def.Hi)).ToArray() ?? Array.Empty<(double, double)>();
        d.Sky.Clear();
        foreach (Craft c in out_.Where(c => c.State == "flight")) if (MissionMenu.World(c) is { } f) d.Sky.Add($"{c.Name}: {MissionMenu.Where(c)}, {Pages.Dist(Math.Max(0, f.GetRadarAltitude()))} up");

        GlobeFeed.Read(out_, now);

        // what has happened
        if (one != null) Line.Step(double.IsNaN(d.T) ? 0 : d.T, d.Apart, Look(d.Ship), Look(d.Boost));
        d.Events = Line.Events;
        if (now >= _trailAt || now < _trailAt - 5)
        {
            _trailAt = now + 1;
            foreach (Side s in new[] { d.Ship, d.Boost })
            {
                if (s.There && !s.Ground) { s.Past.Add(((float)s.Alt, (float)s.Speed)); if (s.Past.Count > 180) s.Past.RemoveAt(0); }
                if (!s.There || s.Ground || s.Alt > 2e6) continue;
                s.Trail.Add(((float)(s.Down / 1000), (float)(s.Alt / 1000)));
                if (s.Trail.Count > 700) for (int i = s.Trail.Count - 2; i > 0; i -= 2) s.Trail.RemoveAt(i);          // half of it, evenly
            }
        }
    }

    private static Timeline.Look Look(Side s)
    {
        var (against, jam, away) = V(s.Name) is { } v && Autopilots.TryGet(v, out var ap) && ap != null ? ap.Landing.CatchTold : (false, false, false);
        return new(s.There, s.Ground, s.Burns, s.Alt, s.Vert, s.Caught, against, jam, away);
    }

    private static double _liftAt, _lift = double.NaN, _armsWas = double.NaN;
    private static int _liftPad = -1;
    /// <summary>The real tower's arms, carriage and holds, and what they carry.</summary>
    private static void ReadTower(TowerLook t, int pad, double now)
    {
        t.There = false; t.Hangs = t.Job = "";
        try
        {
            if (GroundArms.Of(pad) is not { } a || GroundOps.TowerAt(pad) is not { } tv || Tower.MechazillaOf(tv) is not { } mz) return;
            double Half(string clip) { double g = Tower.GapAt(mz, a.Clip(clip)); return double.IsNaN(g) ? 11.5 : g / 2; }
            t.LeftClip = a.Clip("ArmLeft"); t.RightClip = a.Clip("ArmRight"); t.Left = Half("ArmLeft"); t.Right = Half("ArmRight"); t.Carriage = ArmsLogic.Carriage(a);
            double arms = a.Clip("ArmLeft") + a.Clip("ArmRight"), dt = now - _liftAt;
            if (pad != _liftPad || !(dt >= 0) || dt > 30) { _liftPad = pad; _lift = t.Carriage; _armsWas = arms; _liftAt = now; t.LiftV = 0; t.ArmsMove = false; }
            else if (dt > .15) { t.LiftV = (t.Carriage - _lift) / dt; t.ArmsMove = Math.Abs(arms - _armsWas) > 5e-4; _lift = t.Carriage; _armsWas = arms; _liftAt = now; }
            t.ShipArm = t.Clamps = double.NaN;
            foreach (Part p in tv.Parts.Parts)
            {
                if (p.Template.Id.StartsWith("KJGSE_QD", StringComparison.Ordinal)) t.ShipArm = Tower.Current(p, "Slew");
                else if (p.Template.Id.StartsWith("KJGSE_PAD", StringComparison.Ordinal)) t.Clamps = Tower.Current(p, "Clamps");
            }
            GroundOps.Pad on = GroundOps.Look(pad);
            t.Booster = on.Booster.Length > 0 ? GroundOps.OneName(on.Booster, true) : ""; t.Ship = on.Ship.Length > 0 ? GroundOps.OneName(on.Ship, false) : "";
            t.ShipKind = KindOf(t.Ship); t.Yaw = 0;
            if (GroundOps.JobAt(pad) is { } j)
            {
                t.Yaw = j.Yaw; t.Job = j.Say.Length > 0 ? j.Say : j.Stage.ToString().ToLowerInvariant();
                if (j.Hangs && a.See(j, out GPose at, out Shape shape)) { t.Hangs = GroundOps.OneName(j.Vehicle, j.Booster); t.HangsBooster = j.Booster; t.HangsBase = at.Z - a.Mount.Z - shape.Base; if (j.Booster) t.Booster = ""; else t.Ship = ""; }
            }
            else if (on.Caught.Length > 0 && GroundOps.Find(on.Caught) is { } cv && Body.Of(cv) is { } b)
            {
                t.Hangs = GroundOps.OneName(on.Caught, b.Booster); t.HangsBooster = b.Booster; t.HangsBase = GroundSite.Of(cv, b.Ref).Z - a.Mount.Z - b.Base; t.Job = "holding what it caught";
                if (b.Booster) t.Booster = ""; else t.Ship = "";
            }
            t.HangsKind = t.HangsBooster ? "booster" : KindOf(t.Hangs);
            t.Filling = PadFueling.IsOn(tv);
            t.There = true;
        }
        catch (Exception ex) { if (!_towerTold) { _towerTold = true; Log.Error("control room: the tower's console", ex); } }
    }
    private static bool _towerTold;
    private static bool Calling(string craft) => craft.Length > 0 && V(craft) is { } v && Autopilots.TryGet(v, out var ap) && ap is { DriverKind: Modules.DriverKind.Landing } && ap.Landing.CallOpen;
    private static (float, float) FinPlace(KittenJeb.Core.Physics.FinGeometry f) => ((float)f.Hinge.Y, (float)f.Hinge.Z);

    /// <summary>What the telemetry shows beyond the flight's own numbers.</summary>
    private static void More(Side s, Vehicle v)
    {
        var hers = PropTransfer.Hers(v, s.Kind == "depot", out _);
        var tanks = v.Parts.Own<Tank>().ToArray().Where(t => t.FullPart.Template.Id is var id && !id.StartsWith("KJGSE_", StringComparison.Ordinal) && id.StartsWith("KJV3_BOOSTER", StringComparison.Ordinal) == s.Booster && (hers == null || hers(t.FullPart))).ToArray();
        (s.Lox, s.Ch4, s.LoxT, s.Ch4T) = PropTransfer.Load(v, tanks);
        s.Thrust = s.Burns ? PadLaunch.Thrust(v).thrust : 0;
        s.Pitch = 90; s.Mach = double.NaN; s.Q = 0;
        int pad = StarbasePad.PadOf(v);
        s.At = !s.Ground ? "" : pad >= 0 ? GroundOps.PadName(pad) : ControlCams.AtMassey(v.Id) != null ? "Massey's" : "";
        if (s.Ground) return;
        s.Pitch = 90 - Math.Acos(Math.Clamp(Vec3.Dot(KsaBridge.ThrustAxis(v), LocalFrame.At(KsaBridge.V(v.Orbit.StateVectors.PositionCci)).Up), -1, 1)) * 180 / Math.PI;
        if (s.Alt < 90000 && v.Orbit.Parent?.GetPhysicalAtmosphere() is { } air)
        {
            s.Q = v.ComputeDynamicPressure();
            double sound = air.Mixture.ComputeSpeedOfSound(air.ComputeConditionsAtAltitude(s.Alt).Temperature);
            if (sound > 1) s.Mach = s.Speed / sound;
        }
    }

    private static void Fill(Side s, Vehicle? v, string name)
    {
        if (s.Name != name) { s.Past.Clear(); s.Answer = ""; s.Orders = new(); s.Call = null; }
        s.Name = name;
        s.There = v != null;
        if (v == null) { s.Dots.Clear(); s.Burns = false; s.Orders.Clear(); s.Call = null; return; }
        Hud.FlightHud.Info i = Hud.FlightHud.Of(v);
        s.Ground = i.Ground || GroundHold.Is(v); s.Speed = s.Ground ? 0 : i.Speed; s.Alt = s.Ground ? 0 : i.Alt; s.Vert = s.Ground ? 0 : i.Vertical; s.Throttle = i.Throttle;
        bool waits = KindOf(name) == "depot";          // docked: the depot's page is about the depot, the ship's about the ship
        if (waits) Hud.FlightHud.Propellant(v, i, true);
        s.Prop = s.Booster ? i.Booster : i.Ship; s.PropT = i.PropT; s.Ap = i.Ap; s.Pe = i.Pe; s.Say = i.Status.Length > 0 ? i.Status : i.Situation; s.Where = i.Situation;
        s.Caught = Fleet.Named(name)?.State == "arms";
        // each its own engines: while they fly together the ship's do not burn
        if (s.Booster) EngineModes.Dots(v, i.EnginesOn, s.Dots); else EngineModes.ShipDots(v, i.EnginesOn, s.Dots, waits);
        s.Engines = s.Dots.Count; s.Lit = s.Dots.Count(q => q.State == 2); s.Burns = i.EnginesOn && s.Lit > 0;
        if (!s.Burns) s.Throttle = 0;
        s.Kind = s.Booster ? "booster" : KindOf(name);
        try { Orders(s, v); } catch (Exception ex) { s.Orders.Clear(); if (!_ordersTold) { _ordersTold = true; Log.Error("control room: the orders", ex); } }
        try { More(s, v); } catch (Exception ex) { if (!_moreTold) { _moreTold = true; Log.Error("control room: the telemetry", ex); } }
        s.Down = 0;
        if (v.Orbit?.Parent is Celestial { Id: "Earth" } c && GroundSite.Ready(out _))
        {
            double3 r = v.Orbit.StateVectors.PositionCci.Transform(c.GetCcf2Cci(Universe.GetElapsedTime()).Inverse()).Normalized();
            GPose m = StarbasePad.Home(ControlCams.Pad);
            s.Down = s.Ground ? 0 : Math.Acos(Math.Clamp(double3.Dot(r, GroundSite.Point(m.E, m.N, 0).Normalized()), -1, 1)) * GroundSite.Radius;
        }
    }

    private static bool _moreTold, _ordersTold, _globeTold;
    internal static string KindOf(string craft) => Fleet.Named(craft)?.Kind switch { Fleet.Upper.Hls => "hls", Fleet.Upper.Cargo => "cargo", Fleet.Upper.Depot => "depot", _ => "ship" };

    /// <summary>What it is doing, what it can be asked, and whether its catch is asked about.</summary>
    private static void Orders(Side s, Vehicle v)
    {
        bool alone = Data.Apart || _ship.Length == 0 || _boost.Length == 0;
        s.Doing = CraftOrders.Doing(v);
        s.Orders = CraftOrders.For(v, s.Booster, s.Ground, alone);
        s.Call = Autopilots.TryGet(v, out var ap) && ap != null && StarshipControl.IsBooster(v) == s.Booster ? ap.Landing.Called() : null;
        s.Sats = s.Booster ? 0 : Starlink.Count(v);
        s.Rack = CraftOrders.Rack(v, s.Sats);
        s.Ride = s.Booster ? null : RideOf(v);
    }
    /// <summary>The rideshare column aboard, null: there is none.</summary>
    private static RideView? RideOf(Vehicle v)
    {
        if (Rideshare.RideOps.Column(v) is not { } col || Rideshare.RideOps.Aboard(v) is not { } r) return null;
        int k = Rideshare.RideOps.KindOf(col), levels = Rideshare.RideClock.Col(k).Levels, n = Rideshare.RideClock.Count(k); double t = Rideshare.RideOps.Clock(col); int gone = Rideshare.RideClock.Out(k, t);
        var there = new bool[n];
        for (int i = 0; i < n; i++) { var (f, l, _) = Rideshare.RideClock.Nth(k, i); there[f * levels + l] = i >= gone; }
        double turned = Rideshare.RideClock.Angle(k, t);
        Contract? c = Money.On ? Money.S.Contracts.Find(q => q.Kind == Contracts.Ride && q.What == r.Name && q.State is "active" or "done" && q.What == r.Name) : null;
        var (home, last) = Rideshare.RideOps.Homes(r.N);
        return new RideView(r.Name, Rideshare.RideBook.Client(r), r.Orbit, k, there, (int)Math.Round(-turned / 60) % 6, turned, c?.Reward ?? 0, c?.State == "done", Payload.PayloadDeploy.Held(v), Payload.PayloadDeploy.IsRunning(v), gone, home,
            gone > 0 && home < gone ? Dur.Of(last - KsaBridge.Now) : "");
    }
    private static int Near(Vehicle v)
    {
        double3 at = v.GetPositionEcl();
        if (!GroundSite.Ready(out Celestial c)) return -1;
        double Far(int p) { GPose m = StarbasePad.Home(p); return (ControlCams.Ecl(c, GroundSite.Point(m.E, m.N, 90)) - at).Length(); }
        double a = Far(0), b = Far(1);
        return Math.Min(a, b) > 60000 ? -1 : a <= b ? 0 : 1;
    }

    /// <summary>Each console's word: 1 GO, 2 GO with something to know, 3 NO GO, 0 being looked at, -1 nobody asks (ControlSite: its lamp).</summary>
    internal static int Word(string seat)
    {
        string line = ControlPlan.Duty.FirstOrDefault(q => q.seat == seat).line ?? "";
        foreach (PollRow r in Data.Rows) if (r.Label == line) return r.Level;
        return -1;
    }
    internal static bool Asking => Data.Rows.Count > 0;
}
