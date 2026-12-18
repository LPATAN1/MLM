using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KSA;
using KSA.Rendering.Lighting;
using G = KittenJeb.Game.Base.BaseGeo;
using L = KittenJeb.Game.Base.NukeLayout;

namespace KittenJeb.Game.Base;

/// <summary>The T4 power unit and the fuel salt plant at work (user 11-18: "con sus animaciones"): the module's doors folding down into
/// platforms once the Optimus open them, the six rod position indicators rising out of their housings as the rods are withdrawn (and dropping
/// at a SCRAM), the Earth-link dish turned to the Earth, the ball mill turning, the fuel casks waiting in the yard; the lights: the module's
/// status beacon (green at power, amber starting, red tripped), the turbine bays lit at power, the strobe on the comms mast, the hot cell's
/// windows while it casts.</summary>
internal static partial class PlantFx
{
    private static readonly Dictionary<int, double> DoorAng = new();
    private static doubleQuat RotX4(double a) => doubleQuat.CreateFromAxisAngle(new double3(1, 0, 0), a);
    private static readonly double3 One4 = new(1, 1, 1);

    /// <summary>An element of a named stage done (or the stage passed).</summary>
    private static bool ElDone(BaseWorld.Site s, string stage, Func<ElementDef, bool> which)
    {
        int si = s.StageIndex(x => x.Name == stage);
        if (si < 0) return false;
        if (s.Stage > si) return true;
        if (s.Stage < si) return false;
        var els = s.Bp.Stages[si].Elements;
        for (int i = 0; i < els.Count; i++) if (which(els[i])) return s.Elements[si][i].Done;
        return false;
    }

    private static bool ElDoneAll(BaseWorld.Site s, string stage, Func<ElementDef, bool> which)
    {
        int si = s.StageIndex(x => x.Name == stage);
        if (si < 0 || s.Stage < si) return false;
        if (s.Stage > si) return true;
        var els = s.Bp.Stages[si].Elements;
        for (int i = 0; i < els.Count; i++) if (which(els[i]) && !s.Elements[si][i].Done) return false;
        return true;
    }

    /// <summary>The Earth's direction in a site's frame (X right, Y forward, Z up), or null.</summary>
    private static double3? EarthLocal(BaseWorld.Site s)
    {
        try
        {
            if (BaseWorld.BodyOf(s) is not Celestial body || !Universe.CurrentSystem!.All.TryGet("Earth", out Astronomical? e) || e == null) return null;
            double3 ccf = body.GetPositionCceFromEcl(e.GetPositionEcl()).Transform(body.GetCcf2Cce().Inverse()) - s.Origin;
            return s.ToLocal(s.Origin + double3.Normalize(ccf));
        }
        catch { return null; }
    }

    private static void NukeDraw(BaseWorld.Site s, Reactor r, double4x4 w, IViewport vp, int frame, double wallDt)
    {
        doubleQuat mq = Yaw(L.ModYaw);
        bool module = ElDone(s, "Reactor module", e => e.Delivery);
        if (module)
        {
            // the doors: closed as delivered, folded down once the Optimus have opened them
            bool open = ElDoneAll(s, "Reactor module", e => e.Name == "open the doors");
            double ang = DoorAng.TryGetValue(s.Id, out double d) ? d : 0;
            ang += Math.Clamp((open ? Math.PI / 2 * 0.97 : 0) - ang, -0.6 * wallDt, 0.6 * wallDt);
            DoorAng[s.Id] = ang;
            foreach (int side in new[] { -1, 1 })
            {
                double3 hinge = L.M(1.25, side * (1.25 + 0.03), L.CradleH + 0.14);
                doubleQuat q = doubleQuat.Concatenate(RotX4(ang), doubleQuat.Concatenate(Yaw(side > 0 ? Math.PI : 0), mq));
                BaseDraw.PutModel(G.NkDoor, BaseDraw.Local(hinge, q, One4) * w, vp, frame);
            }
        }
        // the red-hot parts (user 11-19): the hot leg, the turbines' inlets and volutes, the turbine casings a shade darker - glowing from the
        // Draper point (525 C) up, as hot as the secondary loop runs (the salt's temperature and the power)
        if (module)
        {
            var (hot, cas) = Heat(r);
            double4x4 mw = BaseDraw.Local(L.M(0, 0, L.CradleH), mq, One4) * w;
            if (hot > 0) BaseDraw.PutModel(hot == 1 ? G.NkHeatHot1 : hot == 2 ? G.NkHeatHot2 : G.NkHeatHot3, mw, vp, frame);
            if (cas > 0) BaseDraw.PutModel(cas == 1 ? G.NkHeatCase1 : cas == 2 ? G.NkHeatCase2 : G.NkHeatCase3, mw, vp, frame);
        }
        // the rod position indicators out of the housings on the lid
        if (ElDone(s, "Shielding", e => e.Model == G.NkShieldLid))
        {
            double top = L.LidZ + L.LidT + L.HousingH;
            for (int k = 0; k < 6; k++)
            {
                double2 rp = L.Rod(k);
                BaseDraw.PutModel(G.NkRod, BaseDraw.Local(L.M(rp.X, rp.Y, top - 1.0 + Math.Clamp(r.Rod, 0, 1) * 1.0), mq, One4) * w, vp, frame);
            }
        }
        // the Earth-link dish on its mast, turned to the Earth
        if (ElDone(s, "Switchyard", e => e.Name == "Earth-link dish"))
        {
            double az = 0, el = 0.1;
            if (EarthLocal(s) is double3 e) { az = Math.Atan2(-e.X, e.Y); el = Math.Asin(Math.Clamp(e.Z, -1, 1)); }
            el = Math.Clamp(el, -0.05, 1.4);
            doubleQuat q = doubleQuat.Concatenate(RotX4(el), Yaw(az));
            BaseDraw.PutModel(G.NkDish, BaseDraw.Local(new double3(L.Comms.X, L.Comms.Y, L.DishZ + 0.35), q, One4) * w, vp, frame);
        }
    }

    /// <summary>The secondary hot leg's temperature: the salt's less the heat exchanger's ~30 K, more of the core's rise the higher the power
    /// (C). The salt cold in the drain tank heats nothing.</summary>
    internal static double HotLegC(Reactor r) => r.InCore ? r.SaltC + (Reactor.ToutRatedC - Reactor.TavgRatedC) * Math.Clamp(r.N, 0, 1) - 30 : -50;

    /// <summary>How red the hot parts glow (0 none, 1 dull red, 2 dark cherry, 3 cherry): the hot leg / turbine inlets, the casings ~60 K cooler.</summary>
    private static (int hot, int cas) Heat(Reactor r)
    {
        static int Lv(double c) => c < 525 ? 0 : c < 595 ? 1 : c < 650 ? 2 : 3;
        double t = HotLegC(r);
        return (Lv(t), Lv(t - 60));
    }

    private static void FuelDraw(BaseWorld.Site s, FuelPlant f, double4x4 w, IViewport vp, int frame)
    {
        if (ElDone(s, "Process", e => e.Name == "ball mill drum"))
            BaseDraw.PutModel(G.NkFpMill, BaseDraw.Local(new double3(L.FpMill.X, L.FpMill.Y, L.FpMillZ), RotX4(f.Spin), One4) * w, vp, frame);
        // the fuel salt canisters waiting in the yard are the site's slots (BaseDraw draws them, the Optimus carry them to the reactors)
    }

    private static void NukeLights(BaseWorld.Site s, Reactor r, double4x4 w, IViewport vp, double wall)
    {
        void Lt(double3 local, float range, float power, float3 col)
        {
            double3 ego = double3.Transform(local, w);
            Program.LightSystem.CreateLightInstance(Light.CreatePointLight(ego, range, col, power, ELightFlags.CastsShadows | ELightFlags.SoftShadows), vp);
        }
        if (!ElDone(s, "Reactor module", e => e.Delivery)) return;
        // the status beacon on the module's roof (the power half)
        float3 col = r.Trip.Length > 0 ? new float3(1.0f, 0.15f, 0.1f) : r.Phase == Reactor.Ph.Power && r.N > 0.02 ? new float3(0.3f, 1.0f, 0.4f) : r.Phase is Reactor.Ph.Cold or Reactor.Ph.Drained or Reactor.Ph.Shutdown ? new float3(0.4f, 0.85f, 1.0f) : new float3(1.0f, 0.65f, 0.1f);
        bool steady = r.Phase == Reactor.Ph.Power && r.N > 0.02 && r.Trip.Length == 0;
        if (steady || (wall % 1.2) < 0.6) Lt(L.M(2.0, 0, L.CradleH + 3.2), 3f, 1.2f, col);
        // the turbine bays lit while the alternators turn
        if (r.GrossW > 1e5 && DoorAng.TryGetValue(s.Id, out double d) && d > 0.5)
            foreach (int side in new[] { -1, 1 }) Lt(L.M(1.4, side * 0.6, L.CradleH + 2.2), 4f, 1.6f, new float3(0.95f, 0.95f, 1.0f));
        // the red-hot turbines' glow on the bay's floor and walls (dull red: little light, but in the lunar night it shows)
        double hl = HotLegC(r);
        if (hl > 525 && DoorAng.TryGetValue(s.Id, out double dg) && dg > 0.3)
        {
            float k = (float)Math.Clamp((hl - 525) / 175, 0.08, 1.0);
            float3 red = new(1.0f, 0.22f + 0.14f * k, 0.04f + 0.03f * k);
            foreach (int side in new[] { -1, 1 }) Lt(L.M(0.55, side * 0.95, L.CradleH + 1.2), 3.5f, 0.25f + 1.1f * k * k, red);
        }
        // the strobe on the comms mast
        if (ElDone(s, "Switchyard", e => e.Model == G.NkComms) && (wall % 1.5) < 0.15) Lt(new double3(L.Comms.X + 0.3, L.Comms.Y + 0.3, 8.3), 4f, 2.0f, new float3(1.0f, 0.15f, 0.1f));
    }

    private static void FuelLights(BaseWorld.Site s, FuelPlant f, double4x4 w, IViewport vp, double wall)
    {
        if (!s.Complete) return;
        void Lt(double3 local, float range, float power, float3 col)
        {
            double3 ego = double3.Transform(local, w);
            Program.LightSystem.CreateLightInstance(Light.CreatePointLight(ego, range, col, power, ELightFlags.CastsShadows | ELightFlags.SoftShadows), vp);
        }
        // the hot cell's windows: its sodium lamps inside while it casts the salt
        if (f.RateKgH > 1)
            foreach (double x in new[] { -1.8, 0.0, 1.8 }) Lt(new double3(L.FpHot.X + x, L.FpHot.Y - 2.3, 1.5), 3f, 0.9f, new float3(1.0f, 0.75f, 0.35f));
        bool on = (wall % 1.2) < 0.6;
        Lt(new double3(L.FpControl.X - 1.2, L.FpControl.Y + 0.8, 4.7), 2f, 0.8f, f.RateKgH > 1 ? new float3(0.3f, 1.0f, 0.4f) : on ? new float3(1.0f, 0.65f, 0.1f) : new float3(0, 0, 0));
    }
}
