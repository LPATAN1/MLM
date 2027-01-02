using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.UI;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Sci.SciCatalog;

namespace KittenJeb.Game.Sci;

/// <summary>
/// What a kitten can do with the science kit, by the mouse as the HLS's buttons are (HlsInteract): a ring on each thing within reach, its name and
/// state under the mouse, a click opens what can be done with it (take, load on the cart, set it up, plug the cable, fuel, store samples...).
/// A panel at the bottom says what the kitten holds and offers what that allows here (put it down, scoop, rake, drill, probe, let go of the
/// cart). The locker has its own list. Short reaches (taking, putting down, plugging) move the arms before they happen.
/// </summary>
internal static partial class SciInteract
{
    private const double Reach = 1.9;
    private static readonly ImColor8 Ring = new(120, 230, 160, 200), Lit = new(255, 230, 120, 255), Txt = new(255, 255, 255, 240), Back = new(10, 14, 20, 200);
    private static readonly ImColor8 Muted = new(160, 170, 180, 230);

    private readonly record struct Act(string Label, Action Do, bool Enabled = true, string Why = "");
    private sealed record Target(string Id, double3 Ego, string Name, string State, List<Act> Acts);

    private static readonly List<Target> Targets = new();
    private static (string id, float2 at, List<Act> acts)? _menu;
    public static bool MenuOpen => _menu != null;
    private static Vehicle? _host;

    // ------------------------------------------------------------------ short reaches (the arms go to the spot, then it happens)
    private sealed class Reach_ { public double3 Local; public double T, Dur; public Action Then = null!; public bool Two; }
    private static Reach_? _reach;

    internal static void ReachThen(KittenEva k, double3 localTarget, double dur, Action then, bool twoHands = true)
    {
        _reach = new Reach_ { Local = localTarget, Dur = dur, Then = then, Two = twoHands };
    }

    // ------------------------------------------------------------------ every frame
    public static void Update()
    {
        try
        {
            // the arms of every kitten holding something (the one in control and any other)
            foreach (Vehicle v in Program.VehiclesInFrame)
                if (v is KittenEva kk) Arms(kk);
            if (Program.ControlledVehicle is not KittenEva k) { _menu = null; SciPlace.Cancel(); return; }
            if (_reach != null)
            {
                double t = _reach.T / _reach.Dur, w = Math.Sin(Math.Min(1, t) * Math.PI);
                double3 tgt = _reach.Local;
                var d = SciArms.DimsOf(k);
                double3 rest = new(0, 0.2, d.ShoulderZ - d.Reach);
                double3 p = rest + (tgt - rest) * w;
                SciArms.Set(k, _reach.Two ? p + new double3(-0.08, 0, 0) : null, p + new double3(_reach.Two ? 0.08 : 0, 0, 0), new double3(0, 0.3, -1), new double3(0, 0.3, -1));
                _reach.T += Math.Clamp(ImGui.GetIO().DeltaTime, 0, 0.1);
                if (_reach.T >= _reach.Dur * 0.5 && _reach.Then != null) { var a = _reach.Then; _reach.Then = null!; try { a(); } catch (Exception ex) { Log.Error("science action", ex); } }
                if (_reach.T >= _reach.Dur) _reach = null;
            }
            bool overGame = SciGames.Draw();
            if (SciGames.Active != null) { SciPlace.Cancel(); DrawHud(k, overGame); return; }
            _host = HlsElevator.NearbyHls(k, 80);
            if (_host != null && !SciWorld.Kits.Contains(_host.Id)) _host = null;
            if (SciLamp.UpdateAim(k)) { _menu = null; Targets.Clear(); }
            else if (SciPlace.Update(k, _host)) { _menu = null; Targets.Clear(); }
            else { Build(k); DrawTargets(k); }
            DrawHud(k, false);
        }
        catch (Exception ex) { Log.Debug($"science interact: {ex.Message}"); }
    }

    private static void Arms(KittenEva k)
    {
        if (_reach != null && Program.ControlledVehicle == k) return;
        if (SciGames.Active != null && SciGames.Active.K == k) return;
        if (SciCart.PushedBy(k.Id) != null) { var (l, r) = SciDraw.CartHands(k); SciArms.Set(k, l, r, new double3(0, 1, -0.3), new double3(0, 1, -0.3)); return; }
        if (SciWorld.Held(k.Id) is Thing t)
        {
            SciDraw.Pose p = SciDraw.HoldPose(k, t);
            SciArms.Set(k, p.L, p.R, p.DirL, p.DirR);
        }
    }

    // ------------------------------------------------------------------ where the kitten is
    /// <summary>On the HLS's lower deck (the airlock chamber or the cabin side), standing on its floor.</summary>
    private static bool InAirlock(KittenEva k) =>
        _host != null && HlsDecks.NoseLocal(_host, k) is var (h, y, z) && h > SciFrames.Deck0 && h < SciFrames.Deck0 + 2.4 && y * y + z * z < HlsDecks.HullR(h) * HlsDecks.HullR(h);

    private static bool OnGround(KittenEva k) => k.Parent is Celestial && (_host == null || !SciFrames.OnCage(_host, k) && !SciPlace.InShip(_host, k));

    private static double3 NoseToEgo(Camera cam, double h, double y, double z) =>
        SciFrames.NoseToEgo(cam, _host!) is double4x4 n2e ? double3.Transform(new double3(h + SciFrames.NoseX0, y, z), n2e) : default;

    private static double3 CcfEgo(Camera cam, Celestial b, double3 ccf) => SciFrames.Pos(SciFrames.CcfToEgo(cam, b, ccf, doubleQuat.Identity));

    private static double3 ThingEgo(Camera cam, Thing t, double3 local)
    {
        switch (t.W)
        {
            case Where.Ground when SciWorld.BodyOf(t) is Celestial b:
                return double3.Transform(local, SciFrames.CcfToEgo(cam, b, t.At, SciFrames.GroundRot(t.At, t.Yaw)));
            case Where.Deck when SciFrames.NoseToEgo(cam, _host!) is double4x4 n2e:
                return double3.Transform(local, SciFrames.NoseModel(t.Local.X, t.Local.Y, t.Local.Z, t.Yaw) * n2e);
            case Where.Cage when SciFrames.CageToEgo(cam, _host!) is double4x4 c2e:
                return double3.Transform(local, SciFrames.CageModel(t.Local, t.Yaw) * c2e);
        }
        return new double3(double.NaN, 0, 0);
    }

    private static string Short(Thing t) => Of(t.K).Name;

    /// <summary>What a case holds, for its label.</summary>
    private static string CaseNote(Thing t) => IsCase(t.K) ? (SciWorld.Content(t) is Thing c ? $" ({Of(c.K).Name})" : " (empty)") : "";

    /// <summary>What can be done with a case standing somewhere (the deck, the cage, the ground): its lid, what is in it.</summary>
    private static void CaseActs(KittenEva k, Thing c, Thing? held, List<Act> acts)
    {
        Thing? inside = SciWorld.Content(c);
        if (!c.Open) acts.Add(new("Open the case (undo the latches)", () => ReachThen(k, new double3(0, 0.40, 0.22), 0.8, () => c.Open = true),
            c.Tip == 0 && !SciPlace.Loaded(c), c.Tip != 0 ? "stand it upright first" : "something is on top of it"));
        else
        {
            if (inside != null) acts.Add(new($"Take {Short(inside)} out of the case", () => ReachThen(k, new double3(0, 0.40, 0.25), 0.9, () => SciWorld.Take(inside, k)), held == null, "your hands are full"));
            if (inside == null && held != null && CaseOf(held.K) == c.K)
                acts.Add(new($"Put {Short(held)} in the case", () => ReachThen(k, new double3(0, 0.40, 0.25), 0.9, () => { held.W = Where.InCase; held.CaseId = c.Id; held.Holder = ""; })));
            acts.Add(new("Close the case", () => ReachThen(k, new double3(0, 0.40, 0.25), 0.8, () => c.Open = false)));
        }
    }

    /// <summary>Taking what stands on a deck or in the cage, or moving it to another spot without taking it first.</summary>
    private static void TakeActs(KittenEva k, Thing t, List<Act> acts)
    {
        bool ok = !SciPlace.Loaded(t);
        acts.Add(new($"Take {Short(t)}", () => ReachThen(k, new double3(0, 0.42, 0.22), 0.8, () => SciWorld.Take(t, k)), ok, "something is on top of it"));
        acts.Add(new("Move or turn", () => SciPlace.Start(k, t), ok, "something is on top of it"));
    }

    /// <summary>An instrument that needs no setting up works as soon as it stands on the ground.</summary>
    internal static void SetOut(Thing t)
    {
        KindDef d = Of(t.K);
        if (d.Instrument && d.Setup == Setup.None) { t.Deployed = t.K != Kind.Rtg || t.Fuelled; t.Quality = 1; }
    }

    // ------------------------------------------------------------------ what can be done, and where
    private static void Build(KittenEva k)
    {
        Targets.Clear();
        Camera cam = Program.MainViewport.GetCamera();
        double3 kEgo = cam.GetPositionEgo(k);
        Thing? held = SciWorld.Held(k.Id);
        bool free = held == null;
        bool inAir = InAirlock(k), onCage = _host != null && SciFrames.OnCage(_host, k);
        Celestial? body = k.Parent as Celestial;
        double3 kccf = body != null ? SciFrames.Ccf(k) : default;
        bool Near(double3 ego) => (ego - kEgo).Length() < Reach && !double.IsNaN(ego.X);

        // the cabinets' compartments (their doors)
        if (inAir && _host != null && SciFrames.NoseToEgo(cam, _host) is double4x4 n2e)
            foreach (SciStow.Comp cp in SciStow.Comps(_host.Id))
            {
                SciStow.Cabinet cab = cp.Cab;
                double4x4 f = SciFrames.NoseModel(SciFrames.Deck0, cab.Y, cab.Z, cab.Yaw) * n2e;
                double3 fl = SciStow.CompFloor(cp);
                double3 at = double3.Transform(new double3(fl.X, -SciStow.Cabinet.D / 2 - 0.05, fl.Z + cab.RowH * 0.55), f);
                if (!Near(at)) continue;
                int di = SciStow.DoorIndex(cp);
                bool open = cab.DoorOpen[di];
                var inside = SciWorld.Things.Where(x => x.W == Where.Locker && x.Host == _host.Id && x.Slot == cp.Index).OrderBy(x => x.Id).ToList();
                var acts = new List<Act>();
                double3 reach = SciGames.InKitten(k, SciFrames.Ccf(k)) + new double3(0, 0.35, Math.Min(0.6, fl.Z + 0.15));
                if (!open) acts.Add(new("Open the compartment", () => ReachThen(k, new double3(0.1, 0.35, Math.Min(0.55, fl.Z + cab.RowH * 0.5)), 0.7, () => cab.DoorOpen[di] = true, false)));
                else
                {
                    foreach (Thing t in inside)
                        acts.Add(new($"Take out {Short(t)}{CaseNote(t)}", () => ReachThen(k, new double3(0, 0.38, Math.Min(0.5, fl.Z + 0.15)), 0.9, () => SciWorld.Take(t, k)), free, "your hands are full"));
                    if (held != null && held.K != Kind.Cart)
                    {
                        Vehicle host = _host;
                        bool room = SciStow.Room(cp, held);
                        acts.Add(new($"Put {Short(held)} here", () => ReachThen(k, new double3(0, 0.38, Math.Min(0.5, fl.Z + 0.15)), 0.9, () => SciWorld.PutInLocker(held, host, cp.Index)), room, "it does not fit"));
                    }
                    acts.Add(new("Close the compartment", () => ReachThen(k, new double3(0.1, 0.35, Math.Min(0.55, fl.Z + cab.RowH * 0.5)), 0.7, () => cab.DoorOpen[di] = false, false)));
                }
                string what = inside.Count == 0 ? "empty" : string.Join(", ", inside.Take(3).Select(t => Short(t) + CaseNote(t))) + (inside.Count > 3 ? $" and {inside.Count - 3} more" : "");
                Targets.Add(new Target($"comp{cp.Index}", at, $"Science cabinet · compartment {cp.Index + 1}", (open ? "open: " : "shut: ") + what, acts));
            }
        // the carts (on the deck, the cage or the ground)
        foreach (Thing c in SciWorld.Things.Where(x => x.K == Kind.Cart && x.W != Where.Held))
        {
            if (c.W != Where.Ground && (_host == null || c.Host != _host.Id)) continue;
            double3 grip = ThingEgo(cam, c, new double3(0, SciCart.HandleY, SciCart.HandleZ) * KS);
            if (!Near(grip)) continue;
            var acts = new List<Act>();
            if (free) acts.Add(new("Push the cart", () => SciCart.Grab(k, c)));
            if (held != null && held.K != Kind.Cart)
                acts.Add(new($"Load {Short(held)} on the cart", () => ReachThen(k, new double3(0, 0.40, 0.22), 0.8, () => { if (!SciWorld.PutOnCart(held, c)) SciWorld.Say("It does not fit on the cart: make another trip."); }),
                    SciCart.Fits(c, held), "it does not fit"));
            if (free)
                foreach (Thing t in SciWorld.OnCart(c.Id).ToList())
                    acts.Add(new($"Take off the cart: {Short(t)}", () => ReachThen(k, new double3(0, 0.40, 0.22), 0.8, () => SciWorld.Take(t, k))));
            var (_, fit) = SciCart.Layout(c);
            int load = SciWorld.OnCart(c.Id).Count();
            Targets.Add(new Target($"cart{c.Id}", grip, "Tool cart", $"{load} things loaded{(c.W == Where.Cage ? " (in the cage)" : "")}", acts));
        }
        // the kit standing on the lower deck
        if (_host != null)
            foreach (Thing t in SciWorld.Things.Where(x => x.W == Where.Deck && x.Host == _host.Id && x.K != Kind.Cart))
            {
                double3 at = ThingEgo(cam, t, new double3(0, 0, 0.25));
                if (!Near(at)) continue;
                var acts = new List<Act>();
                if (IsCase(t.K)) CaseActs(k, t, held, acts);
                if (t.K == Kind.Air && _host is Vehicle ship)
                    acts.Add(new("Fill it from the ship", () => ReachThen(k, new double3(0, 0.42, 0.3), 1.0, () => SciAir.FillFrom(ship, t)), t.O2 < SciAir.O2Full * 0.995 || t.H2O < SciAir.H2OFull * 0.995 || t.Co2 < SciAir.Co2Full * 0.995, "it is full"));
                if (free && !(IsCase(t.K) && t.Open)) TakeActs(k, t, acts);
                else if (held != null && held.K != Kind.Cart) acts.Add(new($"Take {Short(t)}", () => { }, false, "your hands are full"));
                Targets.Add(new Target($"deck{t.Id}", at, Short(t) + CaseNote(t), IsCase(t.K) ? (t.Open ? "open" : "shut") : t.K == Kind.Air ? SciAir.State(t) : SciLamp.Is(t) ? SciLamp.State(t) : SciCatalog.Of(t.K).What.Split('.')[0], acts));
            }
        // things on the cage
        if (_host != null)
            foreach (Thing t in SciWorld.Things.Where(x => x.W == Where.Cage && x.Host == _host.Id && x.K != Kind.Cart))
            {
                double3 at = ThingEgo(cam, t, new double3(0, 0, 0.15 * KS));
                if (!Near(at)) continue;
                var acts = new List<Act>();
                if (IsCase(t.K)) CaseActs(k, t, held, acts);
                if (free && !(IsCase(t.K) && t.Open)) TakeActs(k, t, acts);
                Targets.Add(new Target($"cage{t.Id}", at, Short(t) + CaseNote(t), "in the cage", acts));
            }
        // on the ground
        if (body != null)
        {
            foreach (Thing t in SciWorld.Things.Where(x => x.W == Where.Ground && x.Body == body.Id && x.K != Kind.Cart))
            {
                if ((t.At - kccf).Length() > Reach + 0.6) continue;
                double3 at = ThingEgo(cam, t, new double3(0, 0, 0.18 * KS));
                if (!Near(at)) continue;
                Targets.Add(GroundTarget(k, t, at, held, cam, body));
            }
            // in the rover: its airlock's floor, and nothing of the ground under it
            if (Rover.RoverHouse.HostOf(k) is Vehicle home) { Targets.Clear(); RoverInside(k, home, held, cam); return; }
            // the drills: cores, dispensers, bottles (12-23)
            DrillTargets(k, held, body, c => CcfEgo(cam, body, c), Near);
            FarmTargets(k, body, c => CcfEgo(cam, body, c), Near);
            // stones
            Vehicle? rover = Rover.RoverStow.NearRover(k);
            if (rover != null) RoverTargets(k, rover, held, cam, Near);
            if ((_host ?? rover) is Vehicle by && by.Parent == body)
                foreach (RockSpot r in SciWorld.Stones(body, by))
                {
                    if ((r.At - kccf).Length() > 1.8) continue;
                    double3 at = CcfEgo(cam, body, r.At + double3.Normalize(r.At) * 0.05);
                    var acts = new List<Act>();
                    if (held?.K == Kind.Tongs)
                    {
                        bool gnomon = SciWorld.Things.Any(g => g.K == Kind.Gnomon && g.W == Where.Ground && (g.At - r.At).Length() < 1.5);
                        RockSpot rr = r;
                        acts.Add(new("Document and pick up with the tongs", () => SciGames.Start(new SciGames.Tongs(rr, gnomon), k, rr.At)));
                    }
                    Targets.Add(new Target($"rock{r.Key}", at, "Stone", held?.K == Kind.Tongs ? "ready to pick up" : "take the tongs to pick it up", acts));
                }
        }
    }

    /// <summary>The Nomad's lockers and the floor of its airlock.</summary>
    private static void RoverTargets(KittenEva k, Vehicle v, Thing? held, Camera cam, Func<double3, bool> near)
    {
        Rover.RoverOps.State s = Rover.RoverOps.Of(v);
        double3 com = v.CenterOfMassAsmb, ego = cam.GetPositionEgo(v); doubleQuat q = v.Asmb2Ego;
        for (int c = 0; c < Rover.RoverStow.Count; c++)
        {
            double3 at = ego + (Rover.RoverStow.At(c) - com).Transform(q);
            if (!near(at)) continue;
            int cc = c; var clip = s.Clips[Rover.RoverStow.ClipOf(c)]; bool air = c == Rover.RoverStow.Lock, open = clip.T > 0.9;
            var inside = Rover.RoverStow.In(v.Id, c).ToList(); var acts = new List<Act>(); var hand = new double3(0.1, 0.38, 0.35);
            if (!clip.Out) acts.Add(new(air ? "Open the door" : "Open the locker", () => ReachThen(k, hand, 0.7, () => { if (air) Rover.RoverCrew.Open(s); else clip.Out = true; }, false), !s.Drive.Busy, "the rover is moving"));
            else
            {
                foreach (Thing t in inside) acts.Add(new($"Take out {Short(t)}{CaseNote(t)}", () => ReachThen(k, hand, 0.9, () => SciWorld.Take(t, k)), held == null && open, open ? "your hands are full" : "it is opening"));
                if (held != null && held.K != Kind.Cart) acts.Add(new($"Put {Short(held)} here", () => ReachThen(k, hand, 0.9, () => SciWorld.PutInLocker(held, v, cc)), open && Rover.RoverStow.Room(v.Id, c, held), open ? "it does not fit here" : "it is opening"));
                acts.Add(new(air ? "Close the door" : "Close the locker", () => ReachThen(k, hand, 0.7, () => { if (air) Rover.RoverCrew.Close(s); else clip.Out = false; }, false)));
            }
            Targets.Add(new Target($"rover{v.Id}:{c}", at, $"{v.Id} · {Rover.RoverStow.NameOf(c).ToLowerInvariant()}", (clip.Out ? "open: " : "shut: ") + (inside.Count == 0 ? "empty" : string.Join(", ", inside.Select(t => Short(t) + CaseNote(t)))), acts));
        }
    }

    /// <summary>From inside: what stands on the airlock's floor, each thing where it is, and room for what is in the hands (user 01-01-2027: a mast with a lamp in there nobody could take).</summary>
    private static void RoverInside(KittenEva k, Vehicle v, Thing? held, Camera cam)
    {
        if (Rover.RoverHouse.Of(k) is not { } g || g.Y < Rover.RoverWalk.BackY - 0.1) return;
        double3 com = v.CenterOfMassAsmb, ego = cam.GetPositionEgo(v); doubleQuat q = v.Asmb2Ego; var hand = new double3(0.1, 0.38, 0.35);
        bool there = Rover.RoverWalk.InLock(g.Y) || Rover.RoverOps.Of(v).Clips["hatch"].T > 0.9 && g.Y < Rover.RoverGeo.Bulk + 0.9; if (!there) return;
        const int floor = Rover.RoverStow.Lock;
        foreach (var p in Rover.RoverStow.Layout(floor, Rover.RoverStow.In(v.Id, floor)).places)
        {
            double3 at = new(p.M.M41, p.M.M42, p.M.M43); at.X = Math.Max(at.X, 1.45); Thing t = p.T;
            Targets.Add(new Target($"rover{v.Id}:in{t.Id}", ego + (at - com).Transform(q), Short(t) + CaseNote(t), "on the airlock's floor", new List<Act> { new($"Take {Short(t)}", () => ReachThen(k, hand, 0.9, () => SciWorld.Take(t, k)), held == null, "your hands are full") }));
        }
        if (held != null && held.K != Kind.Cart) Targets.Add(new Target($"rover{v.Id}:in", ego + (new double3(1.35, -1.58, 0) - com).Transform(q), $"{v.Id} · the airlock's floor", "", new List<Act> { new($"Put {Short(held)} here", () => ReachThen(k, hand, 0.9, () => SciWorld.PutInLocker(held, v, floor)), Rover.RoverStow.Room(v.Id, floor, held), "it does not fit here") }));
    }

    private static Target GroundTarget(KittenEva k, Thing t, double3 at, Thing? held, Camera cam, Celestial body)
    {
        KindDef def = Of(t.K);
        var acts = new List<Act>();
        string state = t.Deployed ? "set up" : "not set up";
        bool free = held == null;
        double3 tl = SciGames.InKitten(k, t.At);
        // set it up
        if (!t.Deployed && def.Setup != Setup.None && free)
        {
            SciGames.Mini? g = def.Setup switch
            {
                Setup.Level => new SciGames.Level(t, t.K == Kind.Seismo),
                Setup.AimEarth => new SciGames.Aim(t, "Earth", t.K == Kind.Retro),
                Setup.SunDial => new SciGames.Aim(t, "Sol", true),
                Setup.Booms => new SciGames.Booms(t),
                Setup.Water => new SciGames.Plants(t),
                Setup.Station => new SciGames.StationSetup(t),
                _ => null,
            };
            if (g != null) acts.Add(new($"Set up: {g.Title}", () => SciGames.Start(g, k, t.At)));
        }
        if (t.Deployed && free)
        {
            if (t.K == Kind.Station && Econ.Money.On)
            {
                bool live = SciWorld.Nets.Any(n => n.Station == t && n.Live), some = Econ.Findings.Waiting >= 1;
                acts.Add(new(some ? $"Send the results to NASA (+{Econ.Money.Str(Econ.Findings.Waiting)})" : "Send the results to NASA", () => { if (Econ.Findings.Send("central station") is > 0 and var usd) SciWorld.Say($"Results sent to NASA: +{Econ.Money.Str(usd)}."); }, live && some, live ? "nothing new yet" : "the station has no power"));
            }
            if (t.K == Kind.Station) acts.Add(new("Point the antenna at the Earth again", () => SciGames.Start(new SciGames.Aim(t, "Earth", false), k, t.At)));
            if (t.K is Kind.Solar or Kind.SolarWind) acts.Add(new("Turn to the Sun again", () => SciGames.Start(new SciGames.Aim(t, "Sol", false), k, t.At)));
            if (t.K == Kind.Leaf && t.Water < 0.6) acts.Add(new("Top up the water", () => SciGames.Start(new SciGames.Plants(t), k, t.At)));
        }
        // the work lights
        if (SciLamp.Is(t))
        {
            string lies = t.Tip != 0 ? "stand it upright first" : "";
            if (t.K == Kind.Lamp && !t.Deployed)
                acts.Add(new("Unfold the light", () => ReachThen(k, tl + new double3(0, 0, 0.4), 1.2, () => SciLamp.Unfold(t)), free && lies == "", lies != "" ? lies : "your hands are full"));
            else if (!SciLamp.Busy(t))
            {
                acts.Add(new(t.Lit ? "Switch it off" : t.K == Kind.Flood ? "Switch it on and aim it" : "Switch it on", () => ReachThen(k, tl + new double3(0, 0, 0.2), 0.5, () => SciLamp.Switch(k, t), false), lies == "", lies));
                acts.Add(new("Aim the light", () => SciLamp.StartAim(k, t), lies == "", lies));
                acts.Add(new($"Brightness: {SciLamp.NextBright(t)}", () => ReachThen(k, tl + new double3(0, 0, 0.2), 0.5, () => t.Bright = (t.Bright + 1) % 3, false)));
                if (t.K == Kind.Lamp) acts.Add(new("Fold it up", () => ReachThen(k, tl + new double3(0, 0, 0.4), 1.0, () => SciLamp.StartFold(t)), free, "your hands are full"));
            }
            state = SciLamp.State(t);
        }
        // the air and water station
        if (t.K == Kind.Air)
        {
            SciAir.Hose? mine = SciAir.Of(k.Id);
            double3 at0 = tl + new double3(0, 0, 0.2);
            if (mine != null && mine.Station == t.Id) acts.Add(new("Disconnect the hose", () => ReachThen(k, at0, 0.6, () => { if (SciAir.Of(k.Id) is SciAir.Hose h) SciAir.Disconnect(h, ""); })));
            else acts.Add(new("Connect the hose to the suit", () => ReachThen(k, at0, 1.0, () => SciAir.Connect(k, t)), mine == null && t.Tip == 0 && SciAir.FreeSide(t) != 0,
                mine != null ? "you are on another station's hose" : t.Tip != 0 ? "stand it upright first" : "both hoses are in use"));
            BottleToAir(k, t, held, at0, acts);
            state = SciAir.State(t);
        }
        // fuel the RTG
        if (t.K == Kind.Rtg && !t.Fuelled && free)
        {
            Thing? cask = SciWorld.Things.FirstOrDefault(c => c.K == Kind.RtgCask && c.W == Where.Ground && !c.CaskEmpty && (c.At - t.At).Length() < 3);
            acts.Add(new("Load the fuel (from the cask)", () => SciGames.Start(new SciGames.Fuel(t, cask!), k, t.At), cask != null, "the fuel cask has to be on the ground less than 3 m away"));
            state = "no fuel";
        }
        if (t.K == Kind.Rtg && t.Fuelled) state = $"{SciWorld.RtgW * Math.Clamp((KsaBridge.Now - t.FuelledAt) / SciWorld.RtgWarmS, 0, 1):0} W";
        // cables
        if (held?.K == Kind.Reel && SciPorts.HasPort(t))
        {
            Cable? laying = SciWorld.Laying(k.Id);
            double3 sockL = SciGames.InKitten(k, SciPorts.Ccf(t, t.K == Kind.Station ? Math.Max(0, SciPorts.FreeStationPort(t, Kind.Seismo)) : -1));
            if (laying == null)
                acts.Add(new("Plug the cable in here (start laying it)", () => ReachThen(k, sockL, 1.0, () => SciWorld.StartCable(k, held, t), false), t.K != Kind.Station || SciPorts.FreeStationPort(t, Kind.Seismo) >= 0, "no free sockets"));
            else if (laying.A != t.Id)
                acts.Add(new("Plug the cable in here (finish)", () => ReachThen(k, sockL, 1.0, () => SciWorld.EndCable(laying, t), false)));
        }
        // samples into boxes
        if (t.K is Kind.SampleBox or Kind.ColdBox)
        {
            var bags = SciWorld.Bags(k.Id).ToList();
            if (bags.Count > 0)
                acts.Add(new($"Put {bags.Count} bag(s) in the box", () => ReachThen(k, tl + new double3(0, 0, 0.3), 0.9, () =>
                {
                    foreach (Sample s in bags) { s.Holder = ""; s.Box = t.Id; t.Samples.Add(s.No); }
                    SciWorld.Say($"{bags.Count} bag(s) in box {t.Number} ({t.Samples.Count} samples, {t.Samples.Sum(n => SciWorld.Samples.FirstOrDefault(x => x.No == n)?.Kg ?? 0):0.00} kg). To bring them home: the box into the HLS's cabinets.");
                })));
            state = $"{t.Samples.Count} samples";
        }
        // the core tube in the ground
        if (t.K == Kind.CoreTube && t.InGround)
        {
            state = $"driven {t.Depth * 100:0} cm";
            if (held?.K == Kind.Hammer) acts.Add(new("Drive it with the hammer and take the core", () => SciGames.Start(new SciGames.Hammer(t), k, t.At)));
            else acts.Add(new("Drive it with the hammer", () => { }, false, "take the hammer"));
        }
        // states worth reading
        switch (t.K)
        {
            case Kind.Station when t.Deployed:
                SciWorld.Net? net = SciWorld.Nets.FirstOrDefault(n => n.Station == t);
                state = net == null ? "no network" : net.Live ? $"{net.GenW:0} W / {net.LoadW:0} W, {net.Members.Count - 1} connected" : "NO POWER";
                break;
            case Kind.Magneto when t.Deployed: state = t.Calibrated ? "measuring" : $"calibrating: stay 15 m away ({Math.Max(0, t.CalibS):0} s)"; break;
            case Kind.HeatFlow: state = $"{t.Holes.Count}/2 probes in their holes"; break;
            case Kind.Leaf when t.Deployed: state = $"plants {t.Growth * 100:0} %, water {t.Water * 100:0} %"; break;
            case Kind.Battery: state = $"{t.ChargeJ / SciWorld.BatteryJ * 100:0} %"; break;
            case Kind.LdaBox: state = $"{t.Spots.Count} measurements"; break;
            case Kind.Dust when t.Deployed: state = $"{t.Dust * 1000:0.00} µg/cm² of dust"; break;
            case Kind.Retro when t.Deployed: state = $"aimed {t.Quality * 100:0} %"; break;
        }
        if (t.Deployed && t.K != Kind.Retro && t.K != Kind.Station && !SciLamp.Is(t) && def.Cable) state += t.Linked ? " · connected" : t.Powered ? " · powered, NO STATION (sends no data)" : " · NOT CONNECTED";
        if (IsCase(t.K)) { CaseActs(k, t, held, acts); state = t.Open ? "open" : "shut"; }
        if (free && !t.Deployed && !SciAir.InUse(t) && !(t.K == Kind.CoreTube && t.InGround) && !(IsCase(t.K) && t.Open)) acts.Add(new("Move or turn", () => SciPlace.Start(k, t)));
        // take it (last)
        if (free && !SciAir.InUse(t) && !(t.K == Kind.CoreTube && t.InGround) && !(IsCase(t.K) && t.Open))
            acts.Add(new(t.Deployed && def.Instrument ? $"Take down and pick up {Short(t)}" : $"Take {Short(t)}", () => ReachThen(k, tl + new double3(0, 0, 0.15), 0.9, () => { t.Deployed = t.K is Kind.Rtg && t.Fuelled; SciWorld.Take(t, k); })));
        return new Target($"g{t.Id}", at, Short(t) + CaseNote(t), state, acts);
    }

    // ------------------------------------------------------------------ rings, labels, the menu
    private static void DrawTargets(KittenEva k)
    {
        if (UI.Gui.Hidden) return;
        IGameViewport vp = Program.MainViewport;
        Camera cam = vp.GetCamera();
        ImDrawListPtr dl = ImGuiHelper.GetOverlayDrawList(vp);
        float2 mouse = HlsCrew.Pointer();
        bool mouseFree = !ImGui.GetIO().WantCaptureMouse;
        Target? hot = null;
        float2 hotAt = default;
        float best = 28 * 28;
        foreach (Target t in Targets)
        {
            if (!SciFrames.Project(cam, vp, t.Ego, out float2 s)) continue;
            dl.AddCircle(s, 10, Ring, 20, 2);
            float2 d = s - mouse;
            float d2 = d.X * d.X + d.Y * d.Y;
            if (d2 < best) { best = d2; hot = t; hotAt = s; }
        }
        if (_menu is var (mid, mat, macts))
        {
            float w = Math.Max(240, macts.Max(a => a.Label.Length + (a.Enabled ? 0 : a.Why.Length + 3)) * 7.4f + 20);
            float2 p = mat;
            bool clickedSomething = false;
            for (int i = 0; i < macts.Count; i++)
            {
                Act a = macts[i];
                float2 r0 = p + new float2(0, i * 24), r1 = r0 + new float2(w, 23);
                bool over = mouse.X >= r0.X && mouse.X <= r1.X && mouse.Y >= r0.Y && mouse.Y <= r1.Y;
                dl.AddRectFilled(r0, r1, over && a.Enabled ? new ImColor8(50, 90, 140, 235) : Back);
                dl.AddText(r0 + new float2(8, 4), a.Enabled ? Txt : Muted, a.Enabled ? a.Label : $"{a.Label} ({a.Why})");
                if (over && a.Enabled && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) { clickedSomething = true; _menu = null; a.Do(); break; }
            }
            if (!clickedSomething && (ImGui.IsMouseClicked(ImGuiMouseButton.Left) || ImGui.IsKeyPressed(ImGuiKey.Escape)) && _menu != null)
            {
                float2 r1 = mat + new float2(w, macts.Count * 24);
                if (!(mouse.X >= mat.X && mouse.X <= r1.X && mouse.Y >= mat.Y && mouse.Y <= r1.Y)) _menu = null;
            }
            return;
        }
        if (hot is Target h)
        {
            dl.AddCircle(hotAt, 14, Lit, 24, 3);
            string l1 = h.Name, l2 = h.State + (h.Acts.Count > 0 ? "   [click]" : "");
            float2 at = hotAt + new float2(18, -12);
            dl.AddRectFilled(at - new float2(6, 4), at + new float2(7.2f * Math.Max(l1.Length, l2.Length) + 8, 38), Back);
            dl.AddText(at, Lit, l1);
            dl.AddText(at + new float2(0, 18), Txt, l2);
            if (mouseFree && h.Acts.Count > 0 && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                var en = h.Acts.Where(a => a.Enabled).ToList();
                if (h.Acts.Count == 1 && en.Count == 1) en[0].Do();
                else _menu = (h.Id, mouse + new float2(12, 8), h.Acts);
            }
        }
    }

    // ------------------------------------------------------------------ the panel at the bottom
    private static void DrawHud(KittenEva k, bool overGame)
    {
        if (UI.Gui.Hidden) return;
        Thing? held = SciWorld.Held(k.Id);
        Thing? cart = SciCart.PushedBy(k.Id);
        var bags = SciWorld.Bags(k.Id).ToList();
        Cable? laying = SciWorld.Laying(k.Id);
        bool show = held != null || cart != null || bags.Count > 0 || laying != null || SciWorld.MsgFresh || SciPlace.Active || SciAir.Of(k.Id) != null;
        if (!show) return;
        IGameViewport vp = Program.MainViewport;
        SciAir.Hose? hose = SciAir.Of(k.Id);
        float2 size = new(440, hose != null ? 194 : 150);
        float2 pos = vp.Position + new float2(20, vp.Size.Y - size.Y - 24);
        if (SciGames.Active != null) pos = vp.Position + new float2(20, vp.Size.Y - size.Y - 24);
        ImGui.SetNextWindowPos(pos);
        ImGui.SetNextWindowSize(size);
        ImGui.SetNextWindowBgAlpha(0.78f);
        if (ImGui.Begin("##kj_sci_hud", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoFocusOnAppearing))
        {
            if (hose != null) SciAir.Hud(hose);
            if (SciWorld.MsgFresh) Gui.TextWrapped(SciWorld.Msg);
            if (cart != null)
            {
                Gui.TextColored(in Gui.Cyan, $"Pushing the cart ({SciWorld.OnCart(cart.Id).Count()} things)");
                if (ImGui.Button("LET GO OF THE CART")) SciCart.Release(k, cart);
            }
            if (SciPlace.Active) SciPlace.Hud();
            else if (held != null)
            {
                string extra = held.K == Kind.Reel ? $" - {held.ReelLeft:0} m left" : held.K == Kind.DeepCore ? $" {held.Number} - to the bench of a habitat or the science module" : IsBottle(held.K) ? $" ({held.O2:0.#} kg)" : "";
                Gui.TextColored(in Gui.Cyan, $"Holding: {Of(held.K).Name}{extra}");
                if (SciGames.Active == null) Buttons(k, held, laying);
            }
            else if (laying != null)
            {
                Gui.TextColored(in Gui.Yellow, "Laying cable without the reel in your hands");
            }
            if (bags.Count > 0) Gui.TextColored(in Gui.Muted, $"Sample bags on the suit: {bags.Count} ({bags.Sum(b => b.Kg):0.00} kg) - put them in a box");
        }
        ImGui.End();
    }

    private static void Buttons(KittenEva k, Thing held, Cable? laying)
    {
        bool ground = OnGround(k) && k.Parent is Celestial;
        Celestial? body = k.Parent as Celestial;
        bool first = true;
        bool B(string label)
        {
            if (!first) ImGui.SameLine();
            first = false;
            return ImGui.Button(label);
        }
        var (feet, rot) = body != null ? SciFrames.KittenCcf(k) : (default, doubleQuat.Identity);
        double3 front = feet + new double3(0, 0.6, 0).Transform(rot);
        double yaw = body != null ? SciFrames.YawOf(front, new double3(0, 1, 0).Transform(rot)) : 0;
        if (laying != null && B("CANCEL THE CABLE")) { SciWorld.CancelCable(laying); return; }
        bool inShip = _host != null && (SciFrames.OnCage(_host, k) || SciPlace.InShip(_host, k));
        if (body != null && Rover.RoverHouse.HostOf(k) == null && (inShip || ground && held.K is not (Kind.CoreTube or Kind.Flag)) && held.K != Kind.Cart && B("PLACE...")) { SciPlace.Start(k, held); return; }
        if (_host != null && SciFrames.OnCage(_host, k) && held.K != Kind.Cart && B("DROP IN THE CAGE"))
        {
            int n = SciWorld.Things.Count(x => x.W == Where.Cage && x.Host == _host.Id);
            double3 slot = new(SciFrames.CageFloorX, -0.7 + (n % 4) * 0.45, n / 4 == 0 ? -0.4 : 0.35);
            Vehicle host = _host;
            ReachThen(k, new double3(0, 0.45, 0.2), 0.8, () => SciWorld.PutOnCage(held, host, slot));
            return;
        }
        if (body == null || Rover.RoverHouse.HostOf(k) != null) return;                 // (in the rover: only its airlock's floor, RoverInside)
        // inside the HLS: down on the deck in front of the kitten (12-14: it fell through to the Moon)
        if (_host != null && SciPlace.InShip(_host, k) && held.K != Kind.Cart && HlsElevator.NosePart(_host) is Part np && HlsDecks.NoseLocal(_host, k) is var (kh, ky, kz))
        {
            var (no, nr) = SciFrames.PartCci(_host, np);
            doubleQuat r2c = doubleQuat.Concatenate(SciFrames.RobotToBody, doubleQuat.Concatenate(StarAnt.Body2Ccf(k), doubleQuat.Concatenate(body.GetCcf2Cce(), body.GetCci2Cce().Inverse())));
            double3 f = new double3(0, 1, 0).Transform(r2c).Transform(nr.Inverse());
            double fl = Math.Sqrt(f.Y * f.Y + f.Z * f.Z);
            if (fl > 1e-3 && B("DROP ON THE DECK"))
            {
                double fy = f.Y / fl, fz = f.Z / fl;
                var (sx, sy, _) = Size(held.K);
                double d = 0.30 + 0.5 * Math.Max(sx, sy);
                Vehicle host = _host;
                ReachThen(k, new double3(0, 0.40, 0.15), 0.9, () =>
                {
                    // wherever it lands in front of the kitten, nearer if there is no floor there (the ladder's hole, the hull)
                    foreach (double near in new[] { 1.0, 0.6, 0.3, 0.0 })
                    {
                        double py = ky + fy * d * near, pz = kz + fz * d * near, floor = HlsDecks.FloorAt(kh, py, pz);
                        if (double.IsNaN(floor) || floor < kh - 1.0) continue;
                        SciWorld.PutOnDeck(held, host, py, pz, Math.Atan2(-fy, -fz));
                        held.Local = new double3(floor, py, pz);
                        return;
                    }
                    SciWorld.Say("There is no floor here to leave it on.");
                });
            }
            return;
        }
        if (!ground) return;
        if (held.K == Kind.CoreTube && B("DRIVE THE TUBE HERE"))
        {
            ReachThen(k, new double3(0, 0.6, 0.1), 0.8, () => { SciWorld.PutOnGround(held, body, front, yaw); held.InGround = true; held.Depth = 0.03; SciWorld.Say("The tube is standing in the ground: take the hammer and drive it."); }, false);
            return;
        }
        if (held.K == Kind.Flag && B("PLANT THE FLAG HERE")) { ReachThen(k, new double3(0, 0.6, 0.1), 0.8, () => SciWorld.PutOnGround(held, body, front, yaw), false); return; }
        if (held.K == Kind.Scoop && B("SCOOP REGOLITH HERE"))
        {
            bool icy = SciWorld.RocksNear(body, feet).Any(r => r.R == Rock.Ice && (r.At - feet).Length() < 12) || !Base.MiningMachines.SunUp(body, feet) && Math.Abs(SciFrames.Compass(feet).up.Z) > 0.98;
            SciGames.Start(new SciGames.Scoop(icy), k, front);
        }
        if (held.K == Kind.Rake && B("RAKE HERE")) SciGames.Start(new SciGames.Rake(), k, front);
        if (held.K == Kind.Lda && B("MEASURE HERE"))
        {
            Thing? box = SciWorld.Things.Where(x => x.K == Kind.LdaBox && x.W == Where.Ground && x.Body == body.Id).OrderBy(x => (x.At - feet).Length()).FirstOrDefault();
            if (box == null || (box.At - feet).Length() > 40) SciWorld.Say("The probe needs its unit on the ground less than 40 m away.");
            else SciGames.Start(new SciGames.Probe(box), k, front);
        }
        if (held.K == Kind.Drill && CoreButton(k, held, body, front, B)) return;
        if (StockButton(k, held, feet, B)) return;
        if (held.K == Kind.Drill && B("DRILL HERE"))
        {
            Thing? hf = SciWorld.Things.Where(x => x.K == Kind.HeatFlow && x.W == Where.Ground && x.Body == body.Id).OrderBy(x => (x.At - feet).Length()).FirstOrDefault();
            if (hf == null || (hf.At - front).Length() > 10) SciWorld.Say("Drill less than 10 m from the heat flow box (its probes have 10 m of cable).");
            else if ((hf.At - front).Length() < 1.5 || hf.Holes.Any(h => (h - front).Length() < 3)) SciWorld.Say("Too close: stay 1.5 m from the box and 3 m from the other hole.");
            else if (hf.Holes.Count >= 2) SciWorld.Say("The heat flow experiment already has its two holes.");
            else SciGames.Start(new SciGames.Drill(hf, SciFrames.Ground(body, front)), k, front);
        }
        if (held.K != Kind.Cart && held.K != Kind.CoreTube && held.K != Kind.Flag && B("DROP ON THE GROUND"))
        {
            ReachThen(k, new double3(0, 0.55, 0.15), 0.9, () =>
            {
                SciWorld.PutOnGround(held, body, front, yaw + Math.PI);          // its front (-Y) toward the kitten
                SetOut(held);
            });
        }
    }

}
