using System;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Core.Guidance;
using KittenJeb.Core.Math;
using KittenJeb.Core.Orbital;
using KittenJeb.Game;
using KittenJeb.Modules;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.UI;

/// <summary>The KittenJeb window: one tab per module.</summary>
internal static partial class MainWindow
{
    private static string _message = "";
    private static double _messageTime = double.NegativeInfinity;

    public static void DrawMenu()
    {
        if (Program.IsEditorOpen) return;
        if (!ImGui.BeginMenu("KittenJeb")) return;
        Lang.Begin();
        try
        {
            if (ImGui.BeginMenu("Language / Idioma"))
            {
                if (ImGui.MenuItem("English", "", !Lang.Es)) Lang.Set("en");
                if (ImGui.MenuItem("Español", "", Lang.Es)) Lang.Set("es");
                ImGui.EndMenu();
            }
            bool visible = Config.Current.WindowVisible;
            if (ImGui.MenuItem(Lang.S("Flight computer window"), "", ref visible))
            {
                Config.Current.WindowVisible = visible;
                Config.Save();
            }
            bool traj = Config.Current.Trajectories.WindowVisible;
            if (ImGui.MenuItem(Lang.S("Trajectories"), "", ref traj))
            {
                Config.Current.Trajectories.WindowVisible = traj;
                Config.Save();
            }
            bool inGameLog = Config.Current.ShowInGameLog;
            if (ImGui.MenuItem(Lang.S("Show messages on screen (game log)"), "", ref inGameLog))
            {
                Config.Current.ShowInGameLog = inGameLog;
                Log.InGame = inGameLog;
                Config.Save();
            }
            bool noHud = Config.Current.KeepWindowsOnF2;
            if (ImGui.MenuItem(Lang.S("Keep KittenJeb visible when the HUD is hidden (F2)"), "", ref noHud))
            {
                Config.Current.KeepWindowsOnF2 = noHud;
                Config.Save();
            }
            bool suits = Config.Current.KittenSuits;
            if (ImGui.MenuItem(Lang.S("Kittens wear our suits (cabin and lunar)"), "", ref suits))
            {
                Config.Current.KittenSuits = suits;
                Config.Save();
            }
            bool boss = Config.Current.Boss;
            if (ImGui.MenuItem(Lang.S("The boss strolls about the Starfactory"), "", ref boss))
            {
                Config.Current.Boss = boss;
                Config.Save();
            }
            if (Game.Radio.RadioOps.Installed)
            {
                bool voices = Config.Current.Voices, song = Config.Current.CatchSong;
                if (ImGui.MenuItem(Lang.S("SpaceX voices during the flight"), "", ref voices)) { Config.Current.Voices = voices; Config.Save(); }
                if (Game.Radio.RadioOps.SongInstalled && ImGui.MenuItem(Lang.S("Baby Come Back at the ship's catch"), "", ref song)) { Config.Current.CatchSong = song; Config.Save(); }
            }
            bool checks = Config.Current.LaunchChecks;
            if (ImGui.MenuItem(Lang.S("GO / NO GO before a launch"), "", ref checks))
            {
                Config.Current.LaunchChecks = checks;
                Config.Save();
            }
            bool catches = Config.Current.CatchChecks;
            if (ImGui.MenuItem(Lang.S("GO / NO GO for the catch"), "", ref catches))
            {
                Config.Current.CatchChecks = catches;
                Config.Save();
            }
            if (suits && Program.ControlledVehicle is KittenEva kitten && !Optimus.Is(kitten))
            {
                bool cabin = HlsHelmet.InCabinSuit(kitten);
                if (ImGui.MenuItem(Lang.S("This kitten wears the cabin suit"), "", ref cabin)) HlsHelmet.WearCabinSuit(kitten, cabin);
                bool lamps = SuitLamps.On(kitten.Id);
                if (ImGui.MenuItem(Lang.S("Lunar helmet lamps"), "U", ref lamps, SuitLamps.Has(kitten))) SuitLamps.Switch(kitten);
            }
            if (ImGui.MenuItem(Lang.S("Release all autopilots")))
            {
                Autopilots.ReleaseAll("released from the menu");
            }
        }
        finally
        {
            Lang.End();
            ImGui.EndMenu();
        }
    }

    /// <summary>A short message in the KittenJeb window (8 s), from game code.</summary>
    public static void Notify(string message)
    {
        _message = message;
        _messageTime = KsaBridge.Now;
    }

    private static void Say(string message)
    {
        _message = message;
        _messageTime = KsaBridge.Now;
        Log.Info(message);
    }

    /// <summary>For the tests' photographs: the STARSHIP tab in front.</summary>
    internal static bool TestStarship, TestWhere;

    public static void Draw()
    {
        Gui.SaveIfDirty();
        Game.GpuMeter.Step();
        HlsPoll.DrawWindow();
        Game.Poll.PollDraw.All();
        Game.Base.BaseUi.DrawWindow();
        Game.MissionMenu.Draw();
        if (!Config.Current.WindowVisible) return;

        ImGui.SetNextWindowSize(new float2(470, 640), ImGuiCond.FirstUseEver);
        bool open = true;
        if (ImGui.Begin("KittenJeb Flight Computer", ref open) & WinSize.Keep("kj"))
        {
            if (TestWhere) { TestWhere = false; Log.Info($"PAYTEST window at {ImGui.GetWindowPos()}, {ImGui.GetWindowSize()}, folded {ImGui.IsWindowCollapsed()}"); }
            Lang.Begin();
            try
            {
                LanguageButtons();
                DrawBody();
            }
            catch (Exception ex)
            {
                Gui.TextColored(in Gui.Red, "UI error: " + ex.Message);
                Log.Debug("UI error: " + ex);
            }
            finally { Lang.End(); }
        }
        ImGui.End();
        if (!open)
        {
            Config.Current.WindowVisible = false;
            Config.Save();
        }
    }

    /// <summary>EN | ES at the window's top right corner: the language of the KittenJeb windows.</summary>
    private static void LanguageButtons()
    {
        float w = ImGui.GetWindowWidth();
        float2 at = ImGui.GetCursorPos();
        ImGui.SetCursorPosX(Math.Max(at.X, w - 78));
        One("EN", "en", "The KittenJeb windows in English");
        ImGui.SameLine();
        One("ES", "es", "Las ventanas de KittenJeb en español");
        ImGui.SetCursorPos(at);

        static void One(string label, string code, string tip)
        {
            bool on = Config.Current.Language == code;
            if (on) ImGui.PushStyleColor(ImGuiCol.Button, new float4(0.15f, 0.5f, 0.2f, 1f));
            if (ImGui.SmallButton(label + "##kj_lang")) Lang.Set(code);
            if (on) ImGui.PopStyleColor();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
        }
    }

    private static void DrawBody()
    {
        Vehicle? v = Game.Control.ControlRoom.Subject ?? Program.ControlledVehicle;          // in the control room: the flight chosen there
        if (v is KittenEva k && !k.IsDisposed && HlsElevator.NearbyHls(k) is Vehicle hls)
        {
            // a kitten by an HLS: its elevator from here (user 10-28: "ya sea en el propio ascensor o un kitten")
            Gui.TextColored(in Gui.Cyan, k.Id);
            ImGui.Separator();
            DrawElevator(hls, true);
            return;
        }
        if (v == null || v is KittenEva || v.IsDisposed)
        {
            ImGui.Text(Lang.S("No vehicle under control."));
            DrawOtherAutopilots(null);
            return;
        }

        var ap = Autopilots.For(v);
        Gui.TextColored(in Gui.Cyan, v.Id);
        ImGui.SameLine();
        if (ap.Driver != null)
        {
            Gui.TextColored(in Gui.Green, $"[{ap.DriverKind.ToString().ToUpperInvariant()}]");
            ImGui.SameLine();
            if (ImGui.SmallButton(Lang.S("DISENGAGE"))) ap.Disengage("pilot");
            Gui.TextWrapped(ap.Driver?.Status ?? "");   // DISENGAGE just above clears the driver this same frame
        }
        else
        {
            Gui.TextColored(in Gui.Muted, "[manual]");
        }
        if (!Patches.TickHooked)
        {
            Gui.TextColored(in Gui.Red, "Physics hook missing: autopilots disabled (see log).");
        }
        if (KsaBridge.Now - _messageTime < 8 && _message.Length > 0)
        {
            Gui.TextColored(in Gui.Yellow, _message);
        }
        ImGui.Separator();

        if (ImGui.BeginTabBar("##kj_tabs"))
        {
            if (ImGui.BeginTabItem(Lang.Id("FLIGHT"))) { DrawFlight(v, ap); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem(Lang.Id("ATTITUDE"))) { DrawAttitude(v, ap); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem(Lang.Id("ASCENT"))) { DrawAscent(v, ap); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem(Lang.Id("MANEUVER"))) { DrawManeuver(v, ap); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem(Lang.Id("RENDEZVOUS"))) { DrawRendezvous(v, ap); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem(Lang.Id("DOCKING"))) { DrawDocking(v, ap); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem(Lang.Id("LANDING"))) { DrawLanding(v, ap); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem(Lang.Id("STARSHIP"), TestStarship ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None)) { DrawStarship(v, ap); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem(Lang.Id("STARLINK"))) { DrawStarlink(v); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem(Lang.Id("LIFE"))) { DrawLife(v); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem(Lang.Id("SCIENCE"))) { DrawScience(v); ImGui.EndTabItem(); }
            ImGui.EndTabBar();
        }
    }

    // ------------------------------------------------------------------------------------------------
    // FLIGHT
    // ------------------------------------------------------------------------------------------------

    private static void DrawFlight(Vehicle v, VehicleAutopilot ap)
    {
        Orbit orbit = v.Orbit;
        IParentBody body = orbit.Parent;
        var planet = KsaBridge.Planet(body);
        Vec3 r = KsaBridge.V(orbit.StateVectors.PositionCci);
        Vec3 vel = KsaBridge.V(orbit.StateVectors.VelocityCci);
        Vec3 vSurf = vel - planet.SurfaceVelocity(r);
        var frame = LocalFrame.At(r);
        double alt = r.Length - body.MeanRadius;
        var el = OrbitMath.Elements(r, vel, body.Mu);
        double rho = planet.DensityAt(alt);
        double pressure = v.PhysicsEnvironment.AtmosphericPressure;
        var (thrust, flow) = KsaBridge.EnginePerformance(v, 1.0, pressure);
        double mass = v.TotalMass;
        double g = body.Mu / (r.Length * r.Length);
        double ve = flow > 0 ? thrust / flow : 0;
        double dvLeft = MathUtil.DeltaV(ve, mass, Math.Max(mass - v.PropellantMass, 1));
        Vec3 axis = KsaBridge.ThrustAxis(v);
        var (lat, lon) = KsaBridge.LatLonOf(body, r);
        var (active, dry) = KsaBridge.EngineStatus(v);

        ImGui.SeparatorText(Lang.S("Position"));
        Gui.Row("Body", ((IObjectId)body).Id);
        Gui.Row("Latitude / longitude", $"{Gui.F(lat, "0.0000")}°  {Gui.F(lon, "0.0000")}°");
        Gui.Row("Altitude (sea level)", Gui.Dist(alt));
        Gui.Row("Radar altitude", Gui.Dist(v.GetRadarAltitude()));
        Gui.Row("Situation", KsaBridge.OnGround(v) ? "on the ground" : "flying");

        ImGui.SeparatorText(Lang.S("Velocity"));
        Gui.Row("Vertical speed", Gui.F(Vec3.Dot(vSurf, frame.Up), "0.0") + " m/s");
        Gui.Row("Surface speed", Gui.F(vSurf.Length, "0.0") + " m/s");
        Gui.Row("Horizontal speed", Gui.F(vSurf.RejectFrom(frame.Up).Length, "0.0") + " m/s");
        Gui.Row("Orbital speed", Gui.F(vel.Length, "0.0") + " m/s");
        Gui.Row("Dynamic pressure", Gui.F(0.5 * rho * vSurf.LengthSquared / 1000, "0.00") + " kPa");

        ImGui.SeparatorText(Lang.S("Orbit"));
        Gui.Row("Apoapsis", el.IsBound ? Gui.Dist(el.ApoapsisRadius - body.MeanRadius) : "escape");
        Gui.Row("Periapsis", Gui.Dist(el.PeriapsisRadius - body.MeanRadius));
        Gui.Row("Time to apoapsis", el.IsBound ? Gui.Time(OrbitMath.TimeToApoapsis(r, vel, body.Mu)) : "-");
        Gui.Row("Time to periapsis", el.IsBound ? Gui.Time(OrbitMath.TimeToPeriapsis(r, vel, body.Mu)) : "-");
        Gui.Row("Inclination (equator)", Gui.F(el.Inclination * MathUtil.Rad2Deg, "0.00") + "°");
        Gui.Row("Eccentricity", Gui.F(el.Eccentricity, "0.0000"));
        Gui.Row("Period", el.IsBound ? Gui.Time(el.Period) : "-");

        ImGui.SeparatorText(Lang.S("Vehicle"));
        Gui.Row("Mass", Gui.F(mass / 1000, "0.000") + " t");
        Gui.Row("Thrust available", Gui.F(thrust / 1000, "0.0") + " kN");
        {
            var st = ap.HasState ? ap.LastState : KsaBridge.Capture(v);
            double prop = st.PropellantMass;
            double thrFrac = VehicleControl.EngineOn(v) ? st.CurrentThrottle : 0;
            double flowNow = st.MassFlowMax * thrFrac;
            Gui.Row("Stage propellant", $"{prop / 1000:0.0} t");
            Gui.Row("Consumption", flowNow > 0 ? $"{flowNow / 1000:0.00} t/s now ({st.MassFlowMax / 1000:0.00} t/s at full)" : $"{st.MassFlowMax / 1000:0.00} t/s at full throttle");
            double tEmpty = flowNow > 0 ? prop / flowNow : (st.MassFlowMax > 0 ? prop / st.MassFlowMax : double.NaN);
            if (double.IsFinite(tEmpty)) Gui.Row(flowNow > 0 ? "Empty in" : "Full-throttle burn time", Gui.Time(tEmpty));
        }
        Gui.Row("TWR", Gui.F(mass > 0 ? thrust / (mass * g) : 0, "0.00"));
        {
            var mem = KsaBridge.MemoryOf(v);
            double gLim = KsaBridge.StructuralGLimit(v);
            if (gLim > 0)
            {
                double gNow = mem.FilteredAccel.IsFinite ? mem.FilteredAccel.Length / 9.80665 : 0;
                double auto = Config.Current.StructuralSafety.Enabled ? Config.Current.StructuralSafety.Margin * gLim : gLim;
                var col = gNow > 0.9 * gLim ? Gui.Red : gNow > 0.7 * gLim ? Gui.Yellow : Gui.Green;
                Gui.Row("G load / structural limit", $"{gNow:0.0} g / {gLim:0.0} g (autopilots {auto:0.0} g)", col);
                if (mem.ThrustCap < 0.999) Gui.TextColored(Gui.Yellow, $"  thrust limited to {mem.ThrustCap * 100:0}% so the vehicle does not break");
            }
        }
        Gui.Row("Min throttle", Gui.F(v.GetMinThrottle() * 100, "0") + " %");
        Gui.Row("Isp", Gui.F(ve / MathUtil.G0, "0") + " s");
        Gui.Row("Delta-v (active engines)", Gui.F(dvLeft, "0") + " m/s");
        Gui.Row("Engines active / dry", $"{active} / {dry}");
        Gui.Row("Heading / pitch", $"{Gui.F(frame.HeadingDeg(axis), "0.0")}°  {Gui.F(frame.PitchDeg(axis), "0.0")}°");
        Gui.Row("Engine / throttle", $"{(VehicleControl.EngineOn(v) ? "ON" : "off")}  {Gui.F(VehicleControl.Throttle(v) * 100, "0")} %");
        Gui.Row("Stage (sequence)", v.Parts?.SequenceList != null ? v.Parts.SequenceList.ActiveSequence.ToString() : "-");
        Gui.Row("Leg offset (CoM to bottom)", Gui.F(KsaBridge.BottomOffset(v), "0.00") + " m");

        ImGui.Spacing();
        if (ImGui.Button(Lang.S("STAGE"))) VehicleControl.ActivateNextStage(v);
        ImGui.SameLine();
        bool armed = ap.Staging.Armed;
        if (ImGui.Checkbox(Lang.S("Auto-stage"), ref armed))
        {
            ap.Staging.Armed = armed;
            if (armed) Autopilots.MarkActive(ap);
        }
        Gui.Tip("Stage on flame-out, first ignition and spent boosters. Never stages while landing.");
        if (ap.Staging.Armed) Gui.TextColored(in Gui.Muted, ap.Staging.Status);
        ImGui.SameLine();
        if (ImGui.Button(Lang.S("Kill rotation")))
        {
            ap.Attitude.SetMode(AttitudeMode.Hold);
            ap.Engage(DriverKind.Attitude);
        }

        DrawOtherAutopilots(v);
    }

    /// <summary>Other vehicles currently flown by KittenJeb (e.g. boosters landing on their own).</summary>
    private static void DrawOtherAutopilots(Vehicle? current)
    {
        bool sepHeader = false;
        foreach (var sep in Separation.Recent)
        {
            if (sep.Vehicle == current || sep.Vehicle.IsDisposed) continue;
            if (Autopilots.TryGet(sep.Vehicle, out var sap) && sap != null && sap.Busy) continue;
            if (!sepHeader)
            {
                ImGui.SeparatorText(Lang.S("Separated stages"));
                sepHeader = true;
            }
            ImGui.PushID("sep_" + sep.Vehicle.Id);
            Gui.TextColored(in Gui.Yellow, sep.Vehicle.Id);
            ImGui.SameLine();
            double alt = sep.Vehicle.Orbit.StateVectors.PositionCci.Length() - sep.Vehicle.Orbit.Parent.MeanRadius;
            ImGui.Text(Lang.S($"{Gui.Dist(alt)}, released {Gui.Time(KsaBridge.Now - sep.Time)} ago"));
            if (ImGui.SmallButton(Lang.S("Control")))
                Program.GetMainCamera().SetFollow(sep.Vehicle, tidalLocking: true, changeControl: true);
            if (ImGui.IsItemHovered()) Gui.SetTooltip("Fly this stage (boostback, LAND, whatever you decide).");
            ImGui.SameLine();
            if (ImGui.SmallButton(Lang.S("LAND")))
            {
                var bap = Autopilots.For(sep.Vehicle);
                if (current != null && Autopilots.TryGet(current, out var cap) && cap != null) bap.Landing.CopyTargetFrom(cap.Landing);
                if (!bap.Engage(DriverKind.Landing)) Say($"LAND on '{sep.Vehicle.Id}': {bap.Landing.Status}");
                else Autopilots.MarkActive(bap);
            }
            if (ImGui.IsItemHovered()) Gui.SetTooltip("Hand this stage to LAND (boostback / entry / landing burn) with the current landing target. KSA only simulates stages near the camera: follow it with Control.");
            ImGui.PopID();
        }

        var list = Autopilots.Driving();
        bool header = false;
        foreach (var other in list)
        {
            if (other.Vehicle == current) continue;
            if (!header)
            {
                ImGui.SeparatorText(Lang.S("Other vehicles on autopilot"));
                header = true;
            }
            ImGui.PushID(other.Vehicle.Id);
            string what = other.DriverKind == DriverKind.Landing
                ? $"LANDING {other.Landing.Guidance.Phase}"
                : !double.IsNaN(other.Landing.PendingEngageAt) ? "LAND pending" : other.DriverKind.ToString();
            Gui.TextColored(in Gui.Cyan, other.Vehicle.Id);
            ImGui.SameLine();
            ImGui.Text(Lang.S(what));
            if (other.Driver != null) Gui.TextWrapped(other.Driver.Status);
            if (ImGui.SmallButton(Lang.S("Control")))
            {
                Program.GetMainCamera().SetFollow(other.Vehicle, tidalLocking: true, changeControl: true);
            }
            ImGui.SameLine();
            if (ImGui.SmallButton(Lang.S("Abort")))
            {
                other.Landing.PendingEngageAt = double.NaN;
                if (other.DriverKind == DriverKind.Landing) other.Landing.Abort();
                other.Disengage("aborted from another vehicle");
            }
            ImGui.PopID();
        }
    }
}
