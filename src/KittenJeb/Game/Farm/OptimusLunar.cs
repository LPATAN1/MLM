using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Game.Base;
using KittenJeb.Util;
using KSA;
using O = KittenJeb.Game.OptimusGeo;

namespace KittenJeb.Game;

/// <summary>
/// The lunar robots (user 12-25: "unos Optimus pero especiales hechos con los materiales lunares ... tendrían menos capacidad, serían más lentos y menos
/// batería"): made by a robot factory (RobotFactory), they live at its charging docks instead of in a crate and do every job an Optimus does. 0.7 of its walking
/// pace, 0.65 of its working pace, half its load, a 1.2 kWh battery of lunar sodium-ion cells. Tools come from the nearest Optimus crate's racks (CrateId).
/// Their list is kept in Crates under "F" + the factory's site.
/// </summary>
internal static partial class Optimus
{
    public const double LunarCapJ = 1.2 * 3.6e6, LunarWalk = 0.7, LunarWork = 0.65, LunarLoad = 0.5, DockW = 1200;
    public const int MaxLunar = 400;                 // of one factory (a guard for saves and names; the real limit is RobotFactory.Slots)
    private static readonly List<(Bot bot, double3 ccf, double3 fwd)> LunarSpawns = new();

    public static double Cap(Bot b) => b.Lunar ? LunarCapJ * Research.M(Stat.RobotBattery) : CapJ;
    public static double Pace(Bot b) => b.Lunar ? LunarWalk : 1;
    public static string HomeKey(int site) => "F" + site;
    public static IEnumerable<Bot> LunarOf(int site) => Crates.TryGetValue(HomeKey(site), out Bot[]? l) ? l : Array.Empty<Bot>();

    /// <summary>Robot k of a factory (made if it is not there): the first eight have a dock of their own, the rest charge where there is room.</summary>
    private static Bot LunarAt(int site, int k)
    {
        Bot[] list = Crates.GetValueOrDefault(HomeKey(site)) ?? Array.Empty<Bot>();
        if (list.FirstOrDefault(x => x.Seat == k) is Bot had) return had;
        var b = new Bot(site * 100 + 50 + k) { Name = $"L{site}-{k + 1}", CrateNumber = 1000 + site, Seat = k, Lunar = true, HomeSite = site, Task = "AT THE FACTORY" };
        Crates[HomeKey(site)] = list.Append(b).OrderBy(x => x.Seat).ToArray();
        return b;
    }

    /// <summary>Off the end of the line: real where it stands, on its own from here.</summary>
    public static Bot? AddLunar(BaseWorld.Site s, double3 local, double3 fwdLocal)
    {
        int k = Enumerable.Range(0, MaxLunar).FirstOrDefault(i => LunarOf(s.Id).All(b => b.Seat != i), -1);
        if (k < 0) return null;
        Bot b = LunarAt(s.Id, k);
        b.Battery = 0.8;
        LunarSpawns.Add((b, s.ToCcf(local), s.Right * fwdLocal.X + s.Fwd * fwdLocal.Y));
        b.SpawnAsked = Environment.TickCount64;
        return b;
    }

    /// <summary>The factory dock a robot has (on its way to it, or on it), or -1.</summary>
    public static int DockOf(Bot b) => !b.Lunar || b.ChargeSite != 0 || !(b.ToPort || b.Backing || b.Task == "CHARGING (PORT)") ? -1 : b.DockK >= 0 ? b.DockK : b.Seat < FactoryLayout.Docks ? b.Seat : -1;

    /// <summary>A dock for it: the one it has, its own, or any free one; -1: all taken.</summary>
    private static int PickDock(Bot b)
    {
        if (DockOf(b) is >= 0 and var had) return had;
        bool Free(int k) => LunarOf(b.HomeSite).All(o => o == b || DockOf(o) != k);
        if (b.Seat < FactoryLayout.Docks && Free(b.Seat)) return b.Seat;
        for (int k = 0; k < FactoryLayout.Docks; k++) if (Free(k)) return k;
        return -1;
    }

    /// <summary>Where it stands when it is made again at the factory: in front of its dock, those without one in rows behind.</summary>
    private static double3 HomeSpot(Bot b)
    {
        double2 d = FactoryLayout.Dock(b.Seat % FactoryLayout.Docks);
        return new double3(d.X, d.Y - 0.8 - b.Seat / FactoryLayout.Docks, 0);
    }

    private static BaseWorld.Site? HomeOf(Bot b) => b.Lunar ? BaseWorld.Sites.FirstOrDefault(s => s.Id == b.HomeSite && s.Bp.Id == "robot_factory" && s.Complete && !s.Demolish) : null;

    /// <summary>Its place to charge: its dock at the factory; with that gone (or taken apart), a free port on the nearest crate; an Optimus' own port.</summary>
    private static double3? PortCcf(Bot b, Vehicle? crate, bool approach)
    {
        if (RobotChargers.SiteOf(b) is BaseWorld.Site cs) return cs.ToCcf(RobotChargers.Place(b.ChargeK, approach));
        if (!b.Lunar) return crate == null ? null : CrateToCcf(crate, approach ? PortApproach(b.Seat) : PortDock(b.Seat));
        if (HomeOf(b) is BaseWorld.Site s)
        {
            if ((b.DockK = PickDock(b)) < 0) return null;
            double2 d = FactoryLayout.Dock(b.DockK);
            return s.ToCcf(new double3(d.X, d.Y - (approach ? 0.8 : 0), 0));
        }
        if (crate == null) return null;
        if (b.PortK < 0)
            b.PortK = Enumerable.Range(0, OptimusCrate.Seats).FirstOrDefault(k => !AllBots().Any(o => o != b && (o.Lunar ? o.PortK == k && o.CrateId == b.CrateId : o.CrateId == crate.Id && o.Seat == k && o.At == Where.Out && (o.ToPort || o.Backing || o.Task.StartsWith("CHARGING")))), -1);
        if (b.PortK < 0) return null;
        return CrateToCcf(crate, approach ? PortApproach(b.PortK) : PortDock(b.PortK));
    }

    /// <summary>J it can take now from where it is plugged in.</summary>
    private static double PlugJ(Bot b, Vehicle? crate, double want, double dt)
    {
        if (b.ChargeSite != 0)
        {
            if (RobotChargers.SiteOf(b) is BaseWorld.Site cs) return Math.Min(want, ChargeW * MiningWorld.SupplyOf(cs) * dt);
            b.ChargeSite = 0;                        // taken apart under it: free, and to another place when it needs one
            b.Task = "IDLE";
            return 0;
        }
        if (HomeOf(b) is BaseWorld.Site s) return Math.Min(want, DockW * (Factories.Of(s)?.Supply ?? 0) * dt);
        if (crate == null) return 0;
        OptimusCrate.State st = OptimusCrate.Of(crate);
        double take = Math.Min(want, st.BankJ);
        st.BankJ -= take;
        return take;
    }

    /// <summary>Its own port would give it nothing now: its crate's bank is empty, its factory without power.</summary>
    private static bool PortDry(Bot b, Vehicle? crate) => HomeOf(b) is BaseWorld.Site s ? (Factories.Of(s)?.Supply ?? 0) < 0.05 : crate == null || OptimusCrate.Of(crate).BankJ < 1e5;

    /// <summary>Once a frame: the crate whose racks it uses; one whose body is not there (a save from another moment) made again at its dock.</summary>
    private static void UpdateLunar(Dictionary<string, Vehicle> crates)
    {
        foreach (Bot[] list in Crates.Values)
            foreach (Bot b in list)
            {
                if (!b.Lunar) continue;
                if (b.At != Where.Inside && b.ToolWant == null && (!crates.ContainsKey(b.CrateId) || Environment.TickCount64 - b.CrateLookAt > 20000))
                {
                    b.CrateLookAt = Environment.TickCount64;
                    double3 at = b.Body is KittenEva k && !k.IsDisposed ? CcfOf(k) : BaseWorld.Sites.FirstOrDefault(x => x.Id == b.HomeSite)?.Origin ?? default;
                    string body = b.Body is KittenEva kb && !kb.IsDisposed ? kb.Parent?.Id ?? "" : "";
                    b.CrateId = crates.Values.Where(c => body.Length == 0 || c.Parent?.Id == body).OrderBy(c => (CcfOf(c) - at).Length()).FirstOrDefault()?.Id ?? "";
                }
                if (b.At == Where.Seat && b.Body == null && Environment.TickCount64 - b.SpawnAsked > 5000 && HomeOf(b) is BaseWorld.Site s && !LunarSpawns.Any(x => x.bot == b))
                {
                    LunarSpawns.Add((b, s.ToCcf(HomeSpot(b)), -s.Fwd));
                    b.SpawnAsked = Environment.TickCount64;
                }
            }
    }

    /// <summary>In KSA's input events, as the others (SpawnPostfix).</summary>
    private static void SpawnLunar()
    {
        if (LunarSpawns.Count == 0) return;
        var list = LunarSpawns.ToList();
        LunarSpawns.Clear();
        foreach (var (b, ccf, fwd) in list)
            try { if (b.Body == null) MakeLunar(b, ccf, fwd); }
            catch (Exception ex) { Log.Error($"Optimus {b.Name}: could not become real", ex); }
    }

    private static void MakeLunar(Bot b, double3 ccf, double3 fwd)
    {
        if (BaseWorld.Sites.FirstOrDefault(x => x.Id == b.HomeSite) is not BaseWorld.Site home || BaseWorld.BodyOf(home) is not Celestial body) return;
        PartTemplate? tpl = ModLibrary.Get<PartTemplate>(O.Part);
        if (tpl == null) { Message = "the Optimus part is not installed"; return; }
        var root = new Part(tpl.Id, tpl);
        PartTree tree = root.CreateOwnTree();
        tree.ResetCachedPosMatrixValues();
        tree.ReinitializeDerivedValues();
        double3 up = double3.Normalize(ccf), ground = MiningWorld.Ground(body, ccf);
        ground += up * Solids.FloorOver(ground);
        b.RailPos = ground + up * 0.69;
        b.RailFwd = Flat(fwd, up, home.Right);
        doubleQuat body2Ccf = KittenJeb.Modules.DockJets.FromAxes(b.RailFwd, double3.Cross(b.RailFwd, up), -up);
        UniverseTime now = Universe.GetElapsedTime();
        doubleQuat ccf2Cci = VehicleReferenceFrameEx.CcfStatesToCci(body, now, b.RailPos, double3.Zero, out double3 posCci, out double3 velCci);
        doubleQuat body2Cce = doubleQuat.Concatenate(body2Ccf.Concatenate(ccf2Cci), body.GetCci2Cce());
        Orbit orbit = Orbit.CreateFromStateCci(body, now, posCci, velCci, new byte4(160, 170, 180, 255));
        var k = new KittenEva(Universe.CurrentSystem!, Character, body2Cce, double3.Zero, body, b.VehicleId, root, orbit);
        k.Teleport(orbit, body2Cce, double3.Zero);
        body.Children.Add(k);
        k.UpdatePerFrameData();
        k.UpdateAfterPartTreeModification();
        b.Body = k;
        b.At = Where.Out;
        b.Goal = null;
        b.Task = "IDLE";
        b.Since = Clock;
        ByVehicle[k.Id] = b;
        ByRenderable[k.Renderable] = b;
        if (Frozen) LandOnRails(b, k, body);
        Log.Info($"Optimus {b.Name}: a lunar robot, real{(Frozen ? " (on rails)" : "")}");
    }

    private static void LandOnRails(Bot b, KittenEva k, Celestial body)
    {
        try
        {
            PhysicsStates rs = k.GetPhysicsStatesMutable();
            rs.Props.Situation = Situation.Landed;
            rs.Kinematic.VelocityPhys = double3.Zero;
            rs.Kinematic.AngularVelocityPhys = double3.Zero;
            PhysicsStates.GetStatesCcf(in rs.Origin, in rs.Kinematic, out double3 rp, out double3 _, out doubleQuat rq);
            rs.UpdateFromSurface(Universe.GetElapsedTime(), body, rp, rq, rs.Props.Situation);
            HlsPark.LookNow();
        }
        catch (Exception ex) { Log.Warn($"Optimus {b.Name}: could not be put on rails at once: {ex.Message}"); }
    }

    /// <summary>Its 15 segments: the lunar robot's own models (LunPelvis.. near, LufPelvis.. far).</summary>
    private static void DrawLunar(OptimusAnim a, float4x4 robot2Ego, IViewport viewport, int frameIndex)
    {
        float dist = robot2Ego.Translation.Length() / (float)BaseDraw.Lens(viewport.GetCamera());
        if (dist > (BaseDraw.Lens(viewport.GetCamera()) > 2 ? CullM * 4 : CullM)) return;
        int first = dist < Lod1M ? BaseGeo.LunPelvis : BaseGeo.LufPelvis;
        double4x4 r = double4x4.Unpack(in robot2Ego);
        for (int i = 0; i < OptimusAnim.Count; i++)
        {
            if (i == OptimusAnim.Head && a.HideHead) continue;
            BaseDraw.PutModel(first + i, a.Seg[i].Matrix() * r, viewport, frameIndex);
        }
    }
}
