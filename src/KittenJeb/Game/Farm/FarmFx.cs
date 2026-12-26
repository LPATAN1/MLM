using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;
using KSA.Rendering.Lighting;
using static KittenJeb.Game.Base.BaseWorld;
using G = KittenJeb.Game.Base.BaseGeo;
using L = KittenJeb.Game.Base.FarmLayout;
using R = KittenJeb.Game.Base.FridgeLayout;
using F = KittenJeb.Game.Base.FactoryLayout;
using A = KittenJeb.Game.OptimusAnim;

namespace KittenJeb.Game.Base;

/// <summary>
/// What moves in the farm, the cold stores and the robot factories (user 12-25: "currados tipo lvl dios"): the plants as they grow, tier by tier, the lamps,
/// the drip, the washer's drum, the mixer's paddle, the camera on its rail, the fans, the sliding doors, the farmer at work with its paws; the food behind the
/// cold store's glass and its doors; the robots hanging down the line as they are put together, the press, the winder, the arms, the sparks, the scan ring.
/// </summary>
internal static class FarmFx
{
    private static readonly double3 One = new(1, 1, 1), X = new(1, 0, 0), Y = new(0, 1, 0), Z = new(0, 0, 1);
    private static doubleQuat Rot(double3 axis, double a) => doubleQuat.CreateFromAxisAngle(axis, a);
    private static readonly doubleQuat Q0 = doubleQuat.Identity;
    private static readonly Random Rng = new();
    private static int _frame = -1;
    private static double _wall = double.NaN, _dt;
    private static readonly float3 Warm = new(1.0f, 0.94f, 0.84f), Pink = new(1.0f, 0.38f, 0.78f), White = new(0.92f, 0.96f, 1.0f), Arc = new(0.65f, 0.80f, 1.0f), Cyan = new(0.35f, 0.85f, 1.0f);

    private sealed class FarmLook { public double Fan, Drum, Paddle, Inner, Outer, Led; public double CamX = 1, CamTo = 1, CamWait; }
    private sealed class FacLook { public readonly double[] Yaw = new double[3], Sh = new double[3], El = new double[3]; public readonly bool[] Weld = new bool[3]; public double Spool, Ram, Ring; public readonly double[] Led = new double[F.Docks]; }
    private static readonly Dictionary<int, FarmLook> Looks = new();
    private static readonly Dictionary<int, FacLook> Facs = new();
    private static A? _hang;

    public static bool Is(Site s) => s.Bp.Id is "farm" or "fridge" or "robot_factory" or RobotChargers.BpId;
    private static double Ease(double v, double to, double rate) => v + Math.Clamp(to - v, -rate * _dt, rate * _dt);
    private static bool Built(Site s, int model)
    {
        for (int i = 0; i < s.Bp.Stages.Count && i <= s.Stage; i++)
            for (int k = 0; k < s.Bp.Stages[i].Elements.Count; k++)
                if (s.Bp.Stages[i].Elements[k].Model == model) return s.Elements[i][k].Done;
        return false;
    }

    public static void Draw(Camera cam, IViewport vp, int frame)
    {
        if (frame != _frame)
        {
            _frame = frame;
            double wall = Environment.TickCount64 / 1000.0;
            _dt = double.IsNaN(_wall) ? 0 : Math.Clamp(wall - _wall, 0, 0.1);
            StepAll(wall, _dt);
        }
        foreach (Site s in Sites)
        {
            if (!Is(s) || BodyOf(s) is not Celestial body || BaseDraw.SiteToEgo(cam, s, body) is not double4x4 w) continue;
            double far = new double3(w.M41, w.M42, w.M43).Length();
            if (far > 2500) continue;
            try
            {
                if (Farms.Of(s) is Farm f) FarmDraw(cam, s, body, f, w, vp, frame, far);
                else if (Fridges.Of(s) is Fridge fr) FridgeDraw(s, fr, w, vp, frame, far);
                else if (Factories.Of(s) is RobotFactory rf) FactoryDraw(s, rf, w, vp, frame, far);
                else if (RobotChargers.Is(s)) ChargerDraw(s, w, vp, frame, far);
            }
            catch (Exception ex) { Log.Debug($"farm draw: {ex.Message}"); }
        }
    }

    internal static void StepAll(double wall, double dt)
    {
        _wall = wall; _dt = dt;
        foreach (Site s in Sites)
            if (Is(s)) try { Advance(s); } catch (Exception ex) { Log.Debug($"farm fx: {ex.Message}"); }
    }

    /// <summary>One of the three as it stands now, seen from far metres (the benches: body null).</summary>
    internal static void One_(Site s, double4x4 w, double far)
    {
        if (Farms.Of(s) is Farm f) FarmDraw(null!, s, null!, f, w, null!, 0, far);
        else if (Fridges.Of(s) is Fridge fr) FridgeDraw(s, fr, w, null!, 0, far);
        else if (Factories.Of(s) is RobotFactory rf) FactoryDraw(s, rf, w, null!, 0, far);
        else if (RobotChargers.Is(s)) ChargerDraw(s, w, null!, 0, far);
    }

    /// <summary>Somebody within r of a point of the site: the doors open for them.</summary>
    private static bool Near(Site s, double2 p, double r)
    {
        double3 at = s.ToCcf(new double3(p.X, p.Y, 0));
        foreach (var b in Optimus.AllBots()) if (b.Body is KittenEva k && !k.IsDisposed && b.At == Optimus.Where.Out && (Optimus.CcfOf(k) - at).Length() < r) return true;
        return Program.ControlledVehicle is KittenEva me && !me.IsDisposed && (Optimus.CcfOf(me) - at).Length() < r;
    }

    private static void Advance(Site s)
    {
        if (Farms.Of(s) is Farm f)
        {
            if (!Looks.TryGetValue(s.Id, out FarmLook? k)) Looks[s.Id] = k = new FarmLook();
            bool on = s.Complete && f.Supply > 0.3;
            if (on) k.Fan += _dt * 9;
            if (on && f.Batch == 2) k.Drum += _dt * 2.2;
            if (on && f.Batch == 4) k.Paddle += _dt * 3.1;
            // the airlock: one pair at a time (the inner waits for the outer to shut, and the other way round)
            bool wantO = Near(s, L.OuterDoor, 1.5), wantI = Near(s, L.InnerDoor, 1.2) && !wantO;
            k.Outer = Ease(k.Outer, wantO && k.Inner < 0.5 ? 1 : 0, 1.4);
            k.Inner = Ease(k.Inner, wantI && k.Outer < 0.5 ? 1 : 0, 1.4);
            // the camera on the rail: from plant to plant, a look at each
            if (on)
            {
                if (k.CamWait > 0) k.CamWait -= _dt;
                else if (Math.Abs(k.CamTo - k.CamX) < 0.01) { k.CamWait = 2 + Rng.NextDouble() * 4; k.CamTo = Rng.NextDouble() < 0.15 ? -5.5 : -2.8 + Rng.NextDouble() * 9.8; }
                else k.CamX = Ease(k.CamX, k.CamTo, 0.45);
            }
        }
        else if (Factories.Of(s) is RobotFactory rf)
        {
            if (!Facs.TryGetValue(s.Id, out FacLook? k)) Facs[s.Id] = k = new FacLook();
            bool on = s.Complete && rf.Supply > 0.05;
            for (int st = 0; st < 3; st++)
            {
                bool work = on && rf.Line.Any(u => u.St == st && u.Loaded && u.T < RobotFactory.StationHours);
                // it picks at the machine behind, swings to the robot on the rail, works there in short strokes, goes back for the next piece
                double c = (_wall * 0.13 + st * 0.37) % 1.0;
                bool fetch = c < 0.28;
                double2 from = new(F.StationX[st] + F.ArmDx, F.ArmY), mach = st == 0 ? F.Press : st == 1 ? F.Winder : F.Power;
                double3 t = !work ? new(from.X, from.Y + 0.75, 1.15)
                    : fetch ? new(from.X + (mach.X - from.X) * 0.68, from.Y + (mach.Y - from.Y) * 0.68, 1.05)
                    : new(F.StationX[st] - 0.20, F.LineY + 0.10 * Math.Sin(_wall * 1.3 + st), (st == 0 ? 1.12 : st == 1 ? 0.92 : 1.05) + (st == 1 ? 0.28 : 0.13) * Math.Sin(_wall * 0.8 + st * 2));
                var (yaw, sh, el) = Aim(st, t);
                k.Yaw[st] = Ease(k.Yaw[st], yaw, 1.6); k.Sh[st] = Ease(k.Sh[st], sh, 1.1); k.El[st] = Ease(k.El[st], el, 1.4);
                k.Weld[st] = work && !fetch && Math.Abs(k.Yaw[st] - yaw) < 0.1 && (_wall * 0.7 + st * 0.3) % 1.0 < 0.55;
            }
            bool w0 = on && rf.Line.Any(u => u.St == 0 && u.Loaded && u.T < RobotFactory.StationHours), w1 = on && rf.Line.Any(u => u.St == 1 && u.Loaded && u.T < RobotFactory.StationHours), w3 = on && rf.Line.Any(u => u.St == 3 && u.Loaded);
            double ph = _wall * 0.45 % 1.0;
            k.Ram = Ease(k.Ram, w0 ? (ph < 0.12 ? ph / 0.12 : ph < 0.35 ? 1 : Math.Max(0, 1 - (ph - 0.35) / 0.3)) : 0, 6);
            if (w1) k.Spool += _dt * 14;
            k.Ring = Ease(k.Ring, w3 ? 0.5 + 0.5 * Math.Sin(_wall * 0.8) : 1, 0.7);
            for (int d = 0; d < F.Docks; d++) k.Led[d] = 0;
            foreach (var b in Optimus.LunarOf(s.Id)) if (b.Task == "CHARGING (PORT)" && Optimus.DockOf(b) is >= 0 and var dk) k.Led[dk] = 1;
            if (BodyOf(s) is Celestial body && Universe.GetSimulationSpeed() < 10.5)
                for (int st = 0; st < 3; st++)
                    if (k.Weld[st]) PlantFx.Sparks(body, s, Tip(st, k), 60 * _dt);
        }
    }

    // ------------------------------------------------------------------ the farm
    private static void FarmDraw(Camera cam, Site s, Celestial body, Farm f, double4x4 w, IViewport vp, int frame, double far)
    {
        void P(int m, double3 at, doubleQuat q) => BaseDraw.PutModel(m, BaseDraw.Local(at, q, One) * w, vp, frame);
        void PS(int m, double3 at, doubleQuat q, double3 sc) => BaseDraw.PutModel(m, BaseDraw.Local(at, q, sc) * w, vp, frame);
        FarmLook k = Looks.GetValueOrDefault(s.Id) ?? new FarmLook();
        if (Built(s, G.FarmModule) && s.Stage > s.StageIndex(x => x.Name == "Module"))
        {
            foreach (double y in new[] { -0.8, 0.8 }) P(G.FarmFan, L.P(-7.8, y, 2.62 - L.FZ), Rot(X, k.Fan));
            foreach (var (x, o) in new[] { (8.12, k.Inner), (9.9, k.Outer) })
            {
                P(G.FarmDoor, L.P(x, 0.62 * o, 0), Q0);
                P(G.FarmDoor, L.P(x, -0.62 * o, 0), Rot(Z, Math.PI));
            }
        }
        if (far > 160) return;
        if (Built(s, G.FarmWash)) P(G.FarmWashDrum, L.P(-6.45, 2.17, 0.98), Rot(X, k.Drum));
        if (Built(s, G.FarmMixer)) P(G.FarmMixerPaddle, L.P(-4.45, 2.2, 0.86), Rot(Z, k.Paddle));
        if (Built(s, G.FarmTank) && f.WaterKg > 1) PS(G.FarmLevel, L.P(-7.0, -1.876, 0.42), Q0, new double3(1, 1, Math.Clamp(f.WaterKg / Farm.TankCap, 0.01, 1)));
        if (!s.Complete) return;
        P(G.FarmCarriage, L.P(k.CamX, 1.25, 2.53 - L.FZ), Q0);
        PlantFx.Held(f, KsaBridge.Now, w, vp, frame);
        bool lit = f.Supply > 0.3;
        for (int b = 0; b < 4; b++)
        {
            Farm.Bed bed = f.Beds[b];
            Act? lay = f.ActOf($"lay{b}"), sow = f.ActOf($"sow{b}"), cut = f.ActOf($"cut{b}");
            double x = L.RackX[b];
            bool leds = lit && bed.State is Farm.BedState.Growing or Farm.BedState.Ripe;
            if (lit && leds) P(G.FarmLed, L.P(x, L.RackY, 0), Q0);
            CropDef c = Farm.Crops[bed.Crop];
            for (int t = 0; t < 3; t++)
            {
                double turn = (t + 0.5) / 3;
                double z = L.Tier[t];
                if (bed.State != Farm.BedState.Empty || lay != null && lay.T > turn) P(G.FarmSoil, L.P(x, L.RackY, z), Q0);
                // planted tray by tray, cut tray by tray
                double g = bed.State switch { Farm.BedState.Growing => bed.Grow, Farm.BedState.Ripe => cut != null && cut.T > turn ? -1 : 1, Farm.BedState.Seedlings => sow != null && sow.T > turn ? 0 : -1, _ => -1 };
                if (g < 0) continue;
                g = Math.Clamp(g + (t - 1) * 0.03, 0, 1);
                double3 at = L.P(x, L.RackY, z + 0.015);
                if (g < 0.22) PS(G.CropSprout, at, Q0, new double3(1, 1, 0.55 + g / 0.22 * 0.9));
                else if (g < 0.62) { double u = 0.62 + (g - 0.22) / 0.40 * 0.40; PS(c.Mid, at, Q0, new double3(1, 0.85 + 0.15 * u, u)); }
                else { double u = 0.78 + (g - 0.62) / 0.38 * 0.22; PS(c.Full, at, Q0, new double3(1, 0.9 + 0.1 * u, u)); }
                // the drip, a minute in four
                if (leds && bed.State == Farm.BedState.Growing && far < 40 && (_wall / 15 + b * 0.25) % 1.0 < 0.25)
                {
                    double fall = _wall * 1.6 % 1.0;
                    P(G.FarmDrops, L.P(x, L.RackY, z + 0.05 * (1 - fall)), Q0);
                }
            }
        }
        if (f.Mode == 1 && Farm.Habitat && far < 120 && body != null) Farmer(cam, s, body, f, w, vp, frame);
    }

    /// <summary>The farmer: the lab's way of drawing a kitten without its suit's helmet, its arms bent to what it does (SciArms).</summary>
    private static void Farmer(Camera cam, Site s, Celestial body, Farm f, double4x4 w, IViewport vp, int frame)
    {
        FarmHand h = f.Hand;
        var (name, ch) = FarmHand.Names[Math.Abs(s.Id) % FarmHand.Names.Length];
        if (h.Renderable is not ScienceLab.Sci k) h.Renderable = k = new ScienceLab.Sci { Name = name, Character = ch };
        k.Pos = new double3(h.Pos.X, h.Pos.Y, L.FZ);
        k.Yaw = h.Yaw; k.Speed = h.Speed; k.Task = h.Task;
        double2 fw = new(-Math.Sin(h.Yaw), Math.Cos(h.Yaw)), rt = new(Math.Cos(h.Yaw), Math.Sin(h.Yaw));
        string key = h.Doing?.Key.TrimEnd('0', '1', '2', '3') ?? "";
        double hz = 0.56;
        if (h.Working)
        {
            double a = Math.Sin(_wall * 3.1), b = Math.Cos(_wall * 2.3);
            (double z, double y, double wide, double dz, double dy) = key switch
            {
                "care" or "sow" or "cut" or "lay" => (0.52 + 0.14 * Math.Sin(_wall * 0.5), 0.27, 0.13, 0.05, 0.04),
                "load" or "tomix" => (0.62, 0.26, 0.15, 0.06, 0.03),
                "pack" => (0.50, 0.26, 0.14, 0.05, 0.05),
                _ => (0.54, 0.27, 0.12, 0.04, 0.03),
            };
            Sci.SciArms.Set(k, new double3(-wide + 0.02 * b, y + dy * a, z + dz * b), new double3(wide + 0.02 * a, y - dy * a, z - dz * b));
        }
        else if (Carries(key))
        {
            Sci.SciArms.Set(k, new double3(-0.15, 0.24, hz), new double3(0.15, 0.24, hz));
            double3 at = k.Pos + new double3(fw.X * 0.30, fw.Y * 0.30, hz + 0.02);
            doubleQuat q = Rot(Z, h.Yaw);
            if (key == "sow")
            {
                BaseDraw.PutModel(G.FarmSoil, BaseDraw.Local(at, q, new double3(0.17, 0.45, 1)) * w, vp, frame);
                BaseDraw.PutModel(G.CropSprout, BaseDraw.Local(at + Z * 0.012, q, new double3(0.17, 0.45, 0.9)) * w, vp, frame);
            }
            else BaseDraw.PutModel(G.FarmSoil, BaseDraw.Local(at, q, new double3(0.17, 0.5, 1.6)) * w, vp, frame);
        }
        LabFx.DrawKitten(cam, s, body, k, vp, frame);
    }

    /// <summary>Acts it walks to with a tray in its paws.</summary>
    private static bool Carries(string key) => key is "sow" or "lay" or "tomix";

    // ------------------------------------------------------------------ the robots' charging station: a place lights up round the robot charging on it
    private static void ChargerDraw(Site s, double4x4 w, IViewport vp, int frame, double far)
    {
        if (far > 200 || !s.Complete || SupplyAt(s) < 0.05) return;
        foreach (var b in Optimus.AllBots())
            if (b.ChargeSite == s.Id && RobotChargers.Charging(b) && b.ChargeK is >= 0 and < RobotChargers.Places)
                BaseDraw.PutModel(G.FacDockLed, BaseDraw.Local(RobotChargers.Place(b.ChargeK, false), Rot(Z, b.ChargeK < 2 ? 0 : Math.PI), One) * w, vp, frame);
    }

    // ------------------------------------------------------------------ the cold store
    private static void FridgeDraw(Site s, Fridge f, double4x4 w, IViewport vp, int frame, double far)
    {
        if (!Built(s, G.FridgeBox)) return;
        double a = 1.50 * f.Open * f.Open * (3 - 2 * f.Open);
        BaseDraw.PutModel(G.FridgeDoor, BaseDraw.Local(new double3(-1.36, -1.03, 0.33), Rot(Z, -a), One) * w, vp, frame);
        BaseDraw.PutModel(G.FridgeDoor, BaseDraw.Local(new double3(1.36, -1.03, 0.33), Rot(Z, Math.PI + a), One) * w, vp, frame);
        if (far > 80 || !s.Complete) return;
        int n = f.Meals <= 0 ? 0 : Math.Clamp((int)Math.Ceiling(f.Meals / Fridge.CapMeals * 40), 1, 40);
        // the front of each shelf first, from the eye's height down
        if (far > 25) n = Math.Min(n, 20);                    // the back row cannot be told from afar
        for (int i = 0; i < n; i++)
        {
            int d = i / 20, sh = new[] { 2, 1, 3, 0 }[i % 20 / 5], c = new[] { 2, 1, 3, 0, 4 }[i % 5];
            BaseDraw.PutModel(G.ItemFood, BaseDraw.Local(new double3(-1.06 + c * 0.53, d == 0 ? -0.45 : 0.05, 0.31 + sh * 0.42), Q0, One) * w, vp, frame);
        }
        if (Fridges.Shelf(s) is { Item: Item.FoodCrate, Count: > 0 } sl)
            for (int i = 0; i < Math.Min(2, sl.Count); i++) BaseDraw.PutModel(G.ItemFood, BaseDraw.Local(new double3(R.Deliver.X, R.Deliver.Y, 0.44 + i * 0.298), Q0, One) * w, vp, frame);
    }

    // ------------------------------------------------------------------ the robot factory
    private const double Up = 0.85, Fore = 0.72, Shoulder = 0.72;

    /// <summary>The arm's joints for its tip at a point of the hall: turret, shoulder, elbow (bent upwards).</summary>
    private static (double yaw, double sh, double el) Aim(int st, double3 t)
    {
        double dx = t.X - F.StationX[st] - F.ArmDx, dy = t.Y - F.ArmY, h = t.Z - F.FZ - Shoulder, r = Math.Sqrt(dx * dx + dy * dy);
        double d = Math.Clamp(Math.Sqrt(r * r + h * h), 0.35, Up + Fore - 0.02);
        double el = Math.Acos(Math.Clamp((Up * Up + Fore * Fore - d * d) / (2 * Up * Fore), -1, 1)) - Math.PI;
        double sh = Math.Atan2(h, r) + Math.Acos(Math.Clamp((Up * Up + d * d - Fore * Fore) / (2 * Up * d), -1, 1));
        return (Math.Atan2(-dx, dy), sh, el);
    }

    private static double3 Tip(int st, FacLook k)
    {
        double y = Up * Math.Cos(k.Sh[st]) + Fore * Math.Cos(k.Sh[st] + k.El[st]), z = Up * Math.Sin(k.Sh[st]) + Fore * Math.Sin(k.Sh[st] + k.El[st]);
        return new double3(F.StationX[st] + F.ArmDx - Math.Sin(k.Yaw[st]) * y, F.ArmY + Math.Cos(k.Yaw[st]) * y, F.FZ + Shoulder + z);
    }

    private static void FactoryDraw(Site s, RobotFactory f, double4x4 w, IViewport vp, int frame, double far)
    {
        void P(int m, double3 at, doubleQuat q) => BaseDraw.PutModel(m, BaseDraw.Local(at, q, One) * w, vp, frame);
        if (far > 260) return;
        FacLook k = Facs.GetValueOrDefault(s.Id) ?? new FacLook();
        if (Built(s, G.FacPress)) P(G.FacPressRam, new double3(F.Press.X, F.Press.Y, F.FZ + 1.02 - 0.30 * k.Ram), Q0);
        if (Built(s, G.FacWinder)) P(G.FacWinderSpool, new double3(F.Winder.X, F.Winder.Y - 0.12, F.FZ + 0.98), Rot(X, k.Spool));
        if (Built(s, G.FacGate)) P(G.FacRing, new double3(F.Gate.X, F.Gate.Y, 0.5 + 1.4 * k.Ring), Q0);
        if (s.Stage >= s.StageIndex(x => x.Name == "Line"))
            for (int st = 0; st < 3; st++)
            {
                if (!ArmBuilt(s, st)) continue;
                double4x4 T = BaseDraw.Local(new double3(F.StationX[st] + F.ArmDx, F.ArmY, F.FZ + Shoulder), Rot(Z, k.Yaw[st]), One);
                BaseDraw.PutModel(G.FacArmTurret, T * w, vp, frame);
                double4x4 U = BaseDraw.Local(double3.Zero, Rot(X, k.Sh[st]), One) * T;
                BaseDraw.PutModel(G.FacArmUpper, U * w, vp, frame);
                BaseDraw.PutModel(G.FacArmFore, BaseDraw.Local(new double3(0, Up, 0), Rot(X, k.El[st]), One) * U * w, vp, frame);
            }
        if (!s.Complete) return;
        for (int d = 0; d < F.Docks; d++) if (k.Led[d] > 0) { double2 p = F.Dock(d); P(G.FacDockLed, new double3(p.X, p.Y, 0.02), Q0); }
        if (far > 140) return;
        PlantFx.Held(f, KsaBridge.Now, w, vp, frame);
        if (_hang == null) { _hang = new A(7); for (int i = 0; i < 30; i++) _hang.Update(0.2, double3.Zero, 0, true, A.Pose.Stand); }
        foreach (RobotFactory.Unit u in f.Line)
        {
            double go = Math.Clamp(u.Move / RobotFactory.MoveS, 0, 1);
            go = go * go * (3 - 2 * go);
            double from = u.St == 0 ? -7.4 : F.StationX[u.St - 1], x = from + (F.StationX[u.St] - from) * go;
            double sway = u.Move < RobotFactory.MoveS ? 0.03 * Math.Sin(_wall * 2.4) : 0;
            P(G.FacHanger, new double3(x, F.LineY, F.RailZ), Q0);
            // its segments, one after the other as its station goes on
            double4x4 r = BaseDraw.Local(new double3(x, F.LineY, F.RailZ - 1.34 - OptimusGeo.Shoulder.Z - 0.05), doubleQuat.Concatenate(Rot(X, sway), Rot(Z, Math.PI)), One) * w;
            double done = u.Loaded ? u.Done : 0;
            for (int i = 0; i < A.Count; i++)
                if (Has(i, u.St, done)) BaseDraw.PutModel((far < 14 ? G.LunPelvis : G.LufPelvis) + i, _hang.Seg[i].Matrix() * r, vp, frame);
        }
    }

    private static bool ArmBuilt(Site s, int st)
    {
        int i = s.StageIndex(x => x.Name == "Line"), n = 0;
        if (s.Stage > i) return true;
        if (s.Stage < i) return false;
        for (int e = 0; e < s.Bp.Stages[i].Elements.Count; e++) if (s.Bp.Stages[i].Elements[e].Model == G.FacArmBase && n++ == st) return s.Elements[i][e].Done;
        return false;
    }

    /// <summary>The order it is put together in: torso and pelvis; hips to knees and the upper arms; the rest of the limbs; the head last, with its electronics.</summary>
    private static bool Has(int seg, int st, double done) => seg switch
    {
        A.Torso => st > 0 || done > 0.25,
        A.Pelvis => st > 0 || done > 0.6,
        A.ThR or A.ThL => st > 1 || st == 1 && done > 0.15,
        A.ShR or A.ShL => st > 1 || st == 1 && done > 0.35,
        A.UaR or A.UaL => st > 1 || st == 1 && done > 0.55,
        A.FaR or A.FaL => st > 1 || st == 1 && done > 0.75,
        A.FtR or A.FtL => st > 2 || st == 2 && done > 0.2,
        A.HdR or A.HdL => st > 2 || st == 2 && done > 0.45,
        _ => st > 2 || st == 2 && done > 0.75,
    };

    // ------------------------------------------------------------------ lights
    private static readonly List<(double far, Site s, double4x4 w)> Near_ = new();
    public static void Lights(Camera cam, IViewport vp)
    {
        double wall = Environment.TickCount64 / 1000.0;
        Near_.Clear();
        foreach (Site s in Sites)
            if (Is(s) && s.Complete && BodyOf(s) is Celestial body && BaseDraw.SiteToEgo(cam, s, body) is double4x4 m && new double3(m.M41, m.M42, m.M43).Length() is var far && far < 90) Near_.Add((far, s, m));
        Near_.Sort((p, q) => p.far.CompareTo(q.far));
        // KSA draws few lights: the nearest building has all of its own, the next three one each
        for (int i = 0; i < Near_.Count && i < 4; i++)
        {
            var (_, s, w) = Near_[i];
            int left = i == 0 ? 9 : 1;
            void Lt(double3 local, float range, float power, float3 col)
            {
                if (left-- > 0) Program.LightSystem.CreateLightInstance(Light.CreatePointLight(double3.Transform(local, w), range, col, power, ELightFlags.CastsShadows | ELightFlags.SoftShadows), vp);
            }
            if (Farms.Of(s) is Farm f && f.Supply > 0.3)
            {
                Lt(L.P(-4.4, 0, 2.65), 8f, 2.6f, Warm);
                Lt(L.P(2.6, -0.6, 2.65), 9f, 2.4f, Warm);
                if (f.Beds[0].State == Farm.BedState.Growing || f.Beds[1].State == Farm.BedState.Growing) Lt(L.P(-0.6, 1.55, 1.35), 4.5f, 1.7f, Pink);
                if (f.Beds[2].State == Farm.BedState.Growing || f.Beds[3].State == Farm.BedState.Growing) Lt(L.P(4.6, 1.55, 1.35), 4.5f, 1.7f, Pink);
            }
            else if (RobotChargers.Is(s) && SupplyAt(s) > 0.05) { Lt(new double3(0, -1.0, 1.72), 4f, 1.1f, White); Lt(new double3(0, 1.0, 1.72), 4f, 1.1f, White); }
            else if (Fridges.Of(s) != null && SupplyAt(s) > 0.3) Lt(new double3(0, -0.75, 1.95), 4.5f, 1.3f, White);
            else if (Factories.Of(s) is RobotFactory rf && rf.Supply > 0.05)
            {
                Lt(new double3(-4, -1.2, 3.3), 10f, 3f, White);
                Lt(new double3(4, -1.2, 3.3), 10f, 3f, White);
                if (Facs.TryGetValue(s.Id, out FacLook? k))
                    for (int st = 0; st < 3; st++)
                        if (k.Weld[st]) { Lt(Tip(st, k), 5f, 2.2f * (float)(0.5 + 0.5 * Math.Abs(Math.Sin(wall * 37 + st) * Math.Sin(wall * 53))), Arc); break; }
            }
        }
    }

    private static double SupplyAt(Site s) => MiningWorld.SupplyOf(s);
}
