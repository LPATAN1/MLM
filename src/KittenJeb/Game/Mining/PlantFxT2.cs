using System;
using System.Linq;
using Brutal.Numerics;
using KSA;
using G = KittenJeb.Game.Base.BaseGeo;
using L = KittenJeb.Game.Base.RefineryT2Layout;
using static KittenJeb.Game.Base.MiningWorld;
using static KittenJeb.Game.Base.MiningMachines;

namespace KittenJeb.Game.Base;

/// <summary>The MRE refinery T2 and the haulage at work (user 11-17: "animaciones"; "los camiones que se les vea llenos y realistas tipo cuando
/// descargan"): the ladle car running on its rail to a cell, the tap's stream down the launder into the ladle, the ladle tipped into the vacuum
/// refiner; the slag pot car, the slag tapped into its pot and tipped into the pit (its heap growing); the chain caster's moulds running round,
/// the fresh ingots glowing on its table; the sows stacking up in the yard; regolith falling from the feed chutes into the cells and from the
/// elevator's head into the preheater; the cells' glow, the taps' and the pour's light, the beacons, the dump's traffic light and floodlights.
/// The trucks: the load heaped in the body (as full as it is), the stream off the tipped body; the bucket-wheel excavator's chute pouring into
/// the truck under it, the spill off its wheel.</summary>
internal static partial class PlantFx
{
    private static double3 T2L(double x, double y, double z) => new(x, y, z);
    private static readonly double3 OneV = new(1, 1, 1);
    private static doubleQuat RotXq(double a) => doubleQuat.CreateFromAxisAngle(new double3(1, 0, 0), a);

    // ------------------------------------------------------------------ particles
    private static void EmitHaul(double dt)
    {
        foreach (Machine m in All)
        {
            if (BodyOf(m) is not Celestial body) continue;
            double3 up = double3.Normalize(m.Pos), fwd = m.Fwd, right = double3.Normalize(double3.Cross(fwd, up));
            if (m.Kind == "truck" && m.State == "dump" && m.BedTip > 0.55 && m.LoadKg > 1)
            {
                // the load sliding off the tipped body's rear: a thick stream down onto the bunker's grizzly
                double3 lip = m.Pos + up * 1.35 - fwd * 3.55;
                for (int k = Count(90, dt); k > 0; k--)
                    Spawn(body, lip + right * U(-1.0, 1.0) + up * U(0, 0.35), -fwd * U(0.3, 1.1) + up * U(-0.5, 0.1) + right * U(-0.15, 0.15), 1.2, (float)U(0.8, 1.6));
            }
            if (m.Kind == "hauler" && m.State == "dump" && m.BedTip > 0.55 && m.LoadKg > 1)
            {
                double3 lip = m.Pos + up * (0.42 + m.BedLift) - fwd * 0.66;
                for (int k = Count(45, dt); k > 0; k--)
                    Spawn(body, lip + right * U(-0.28, 0.28) + up * U(0, 0.10), -fwd * U(0.15, 0.5) + up * U(-0.3, 0.05), 0.4 + m.BedLift * 0.5, (float)U(0.3, 0.7));
            }
            if (m.Kind == "bwe")
            {
                if (m.State == "dig")
                {
                    double3 wdir = Turn(m.Fwd, up, m.BwSlew);
                    double3 wheel = m.Pos + wdir * (2.2 + BwReach) + up * 0.6;
                    for (int k = Count(30, dt); k > 0; k--)
                        Spawn(body, wheel + double3.Normalize(double3.Cross(wdir, up)) * U(-0.7, 0.7) + up * U(0, 1.6), up * U(0.0, 0.5) + wdir * U(-0.3, 0.2), 0.6 + U(0, 1.0), (float)U(0.5, 1.1));
                }
                Machine? tr = All.FirstOrDefault(t => t.Kind == "truck" && t.State == "loading" && t.LoadingId == m.Id);
                if (tr != null && m.LoadKg > 1 && tr.LoadKg < TruckCapKg - 20)
                {
                    double3 chute = ChutePoint(m, body) + up * 2.5;
                    for (int k = Count(80, dt); k > 0; k--)
                        Spawn(body, chute + right * U(-0.25, 0.25) + fwd * U(-0.25, 0.25), up * U(-0.6, 0.0) + right * U(-0.1, 0.1), 1.3, (float)U(0.7, 1.3));
                }
            }
        }
    }

    /// <summary>The drills (12-23): the ore pouring down the chute into what stands under it; the cuttings thrown up round the hole.</summary>
    private static void EmitDrills(double dt)
    {
        foreach (BaseWorld.Site s in BaseWorld.Sites)
        {
            if (Drills.Of(s) is not Drills.Drill d || !s.Complete || BaseWorld.BodyOf(s) is not Celestial body) continue;
            bool t2 = Drills.IsT2(s);
            double3 up = s.Up;
            if (d.Running && !d.Up)
                for (int k = Count(t2 ? 26 : 9, dt); k > 0; k--)
                {
                    double a = U(0, 2 * Math.PI), r = t2 ? 0.45 : 0.22;
                    double3 o = s.Right * Math.Cos(a) + s.Fwd * Math.Sin(a);
                    Spawn(body, s.ToCcf(new double3(t2 ? 0.8 * (int)U(-1.5, 1.5) : 0, 0, 0.1)) + o * r, o * U(0.2, 0.6) + up * U(0.4, 1.0), 0.2, (float)U(0.3, t2 ? 0.9 : 0.6));
                }
            if (d.BinKg <= 1 || !All.Any(m => m.State == "loading" && m.LoadingId == -s.Id)) continue;
            double2 c = t2 ? DrillLayout.T2Chute : DrillLayout.T1Chute;
            double z = t2 ? DrillLayout.T2ChuteZ : DrillLayout.T1ChuteZ, w = t2 ? 0.28 : 0.10;
            for (int k = Count(t2 ? 80 : 40, dt); k > 0; k--)
                Spawn(body, s.ToCcf(new double3(c.X + U(-w, w), c.Y + U(-w, w), z)), up * U(-0.5, 0.0) + s.Right * U(-0.08, 0.08), t2 ? 1.3 : 0.35, (float)U(t2 ? 0.7 : 0.3, t2 ? 1.3 : 0.6));
        }
    }

    private static void EmitT2(double dt)
    {
        foreach (BaseWorld.Site s in BaseWorld.Sites)
        {
            if (T2Of(s) is not RefineryT2 p || BaseWorld.BodyOf(s) is not Celestial body) continue;
            double3 up = s.Up;
            if (p.FeedKgH > 50)
            {
                // the elevator's head into the preheater's top bin; the feed chutes into the cells being fed
                double3 head = s.ToCcf(T2L(L.Elev.X + 2.9, L.Elev.Y, 12.6));
                for (int k = Count(25, dt); k > 0; k--) Spawn(body, head + s.Fwd * U(-0.3, 0.3), s.Right * U(0.2, 0.6) + up * U(-0.3, 0), 0.8, (float)U(0.7, 1.2));
                for (int c = 0; c < p.Cells.Length; c++)
                {
                    if (p.Cells[c].O2KgH < 1) continue;
                    double3 ch = s.ToCcf(T2L(L.CellsX[c], L.CellY, L.ScrewZ - 1.5));
                    for (int k = Count(12, dt); k > 0; k--) Spawn(body, ch + s.Right * U(-0.12, 0.12) + s.Fwd * U(-0.12, 0.12), up * U(-0.4, -0.1), 0.95, (float)U(0.5, 0.9));
                }
                // the apron feeder's pans and the belt: clods along it
                for (int k = Count(8, dt); k > 0; k--) Spawn(body, s.ToCcf(T2L(L.Feeder.X + 1.5, L.Feeder.Y + U(-0.3, 0.3), 1.05)), s.Right * U(0.2, 0.4) + up * U(-0.1, 0.1), 0.6, (float)U(0.7, 1.1));
            }
            // sparks off the taps and the pour
            if (p.LadleState == 2 && p.ActOf("tap") is { By: not null } ta && ta.T is > 0.15 and < 0.9)
            {
                double3 hit = s.ToCcf(T2L(L.CellsX[p.LadleCell], L.LadleY, L.TrunnionZ + 0.45));
                for (int k = Count(40, dt); k > 0; k--) Spawn(body, hit, up * U(0.6, 1.8) + s.Right * U(-0.7, 0.7) + s.Fwd * U(-0.7, 0.7), 1.0, (float)U(0.5, 1.1), G.FxGlow, U(0.4, 1.0));
            }
            if (p.LadleState == 4 && p.LadleTilt > 0.6)
            {
                double3 cup = s.ToCcf(T2L(L.Refiner.X, L.Refiner.Y - 1.35, 2.35));
                for (int k = Count(35, dt); k > 0; k--) Spawn(body, cup, up * U(0.5, 1.5) + s.Right * U(-0.6, 0.6) + s.Fwd * U(-0.6, 0.6), 2.0, (float)U(0.5, 1.0), G.FxGlow, U(0.4, 0.9));
            }
            if (p.SlagState == 4 && p.SlagTilt > 1.0)
            {
                double3 lip = s.ToCcf(T2L(p.SlagX, L.SlagY - 1.4, 1.1));
                for (int k = Count(25, dt); k > 0; k--) Spawn(body, lip, up * U(0.2, 1.0) + s.Fwd * U(-0.9, -0.2) + s.Right * U(-0.4, 0.4), 1.1, (float)U(0.6, 1.2), G.FxGlow, U(0.6, 1.4));
            }
        }
    }

    // ------------------------------------------------------------------ the drawing
    private static void T2Draw(BaseWorld.Site s, RefineryT2 p, double t, double4x4 w, IViewport vp, int frame)
    {
        Held(p, t, w, vp, frame);
        bool metal = StageBuilt(s, "Metal and slag");
        if (metal)
        {
            // the ladle car and its ladle (tipped about its trunnions toward +Y for the pour), the melt in it
            BaseDraw.PutModel(G.Rt2Ladle, BaseDraw.Local(T2L(p.LadleX, L.LadleY, 0), doubleQuat.Identity, OneV) * w, vp, frame);
            double3 piv = T2L(p.LadleX, L.LadleY, L.TrunnionZ);
            doubleQuat lq = RotXq(-p.LadleTilt);
            BaseDraw.PutModel(G.Rt2LadlePot, BaseDraw.Local(piv, lq, OneV) * w, vp, frame);
            double fill = Math.Clamp(p.LadleKg / RefineryT2.LadleCapKg, 0, 1);
            if (p.LadleState == 2 && p.ActOf("tap") is { By: not null } ta) fill = Math.Clamp(ta.T, 0, 1) * Math.Clamp(p.Cells[p.LadleCell].MetalKg / RefineryT2.LadleCapKg, 0.3, 1);
            if (p.LadleState == 4 && p.ActOf("pour") is Act pa) fill *= 1 - Math.Clamp((pa.T - 0.2) / 0.6, 0, 1);
            if (fill > 0.02)
                BaseDraw.PutModel(G.FxPool, BaseDraw.Local(piv + new double3(0, 0, -0.45 + 0.9 * fill), doubleQuat.Identity, new double3(0.55 + 0.1 * fill, 0.55 + 0.1 * fill, 1)) * w, vp, frame);
            // the tap: down the launder, then falling into the ladle
            if (p.LadleState == 2 && p.ActOf("tap") is { By: not null } tp && tp.T is > 0.12 and < 0.92)
            {
                double cx = L.CellsX[p.LadleCell];
                double3 hole = T2L(cx, L.CellY + L.CellHy + 0.32, L.CellPlinth + 0.48), lend = T2L(cx, L.LadleY - 0.25, L.CellPlinth + 0.2);
                Stream(hole, lend, 0.05, w, vp, frame);
                Stream(lend, T2L(cx, L.LadleY, L.TrunnionZ + 0.3), 0.045, w, vp, frame);
            }
            // the pour into the refiner's cup
            if (p.LadleState == 4 && p.LadleTilt > 0.6)
            {
                double3 lip = piv + new double3(0, 0.75, 0.52).Transform(lq);
                Stream(lip, T2L(L.Refiner.X, L.Refiner.Y - 1.35, 2.35), 0.06, w, vp, frame);
            }
            // the slag car and its pot (tipped toward -Y over the pit), the slag in it glowing
            BaseDraw.PutModel(G.Rt2Slagcar, BaseDraw.Local(T2L(p.SlagX, L.SlagY, 0), doubleQuat.Identity, OneV) * w, vp, frame);
            double3 sp = T2L(p.SlagX, L.SlagY, L.SlagPotZ);
            doubleQuat sq = RotXq(p.SlagTilt);
            BaseDraw.PutModel(G.Rt2SlagPot, BaseDraw.Local(sp, sq, OneV) * w, vp, frame);
            double sfill = Math.Clamp(p.PotKg / RefineryT2.PotCapKg, 0, 1);
            if (p.SlagState == 2 && p.ActOf("slag") is { By: not null } sa) sfill = Math.Clamp(sa.T, 0, 1) * Math.Clamp(p.Cells[p.SlagCell].SlagKg / RefineryT2.PotCapKg, 0.3, 1);
            if (p.SlagState == 4) sfill *= 1 - Math.Clamp((p.SlagTilt - 0.8) / 1.0, 0, 1);
            if (sfill > 0.02 && p.SlagTilt < 0.9)
                BaseDraw.PutModel(G.FxPool, BaseDraw.Local(sp + new double3(0, 0, -0.45 + 0.95 * sfill), doubleQuat.Identity, new double3(0.7 + 0.25 * sfill, 0.7 + 0.25 * sfill, 1)) * w, vp, frame);
            if (p.SlagState == 2 && p.ActOf("slag") is { By: not null } sb && sb.T is > 0.12 and < 0.92)
            {
                double cx = L.CellsX[p.SlagCell] - 0.9;
                Stream(T2L(cx, L.CellY - L.CellHy - 1.95, L.CellPlinth + 1.15), T2L(cx, L.SlagY + 0.1, L.SlagPotZ + 0.55), 0.06, w, vp, frame);
            }
            if (p.SlagState == 4 && p.SlagTilt > 1.0)
            {
                double3 lip = sp + new double3(0, -0.98, 0.56).Transform(sq);
                Stream(lip, T2L(p.SlagX + 0.6, L.SlagY - 2.6, 0.3), 0.08, w, vp, frame);
            }
            // the slag heap in its pit, as big as what was tipped there
            if (p.PitKg > 200)
            {
                double k = Math.Clamp(Math.Cbrt(p.PitKg / 2500), 0.3, 2.3);
                BaseDraw.PutModel(G.MinePile, BaseDraw.Local(T2L(L.SlagPit.X + 0.3, L.SlagPit.Y, 0.05), doubleQuat.Identity, new double3(k, k * 0.85, k * 0.6)) * w, vp, frame);
            }
            // the run-of-mine stockpile, as big as what is on it
            if (p.RomKg > 500)
            {
                double k = Math.Clamp(Math.Cbrt(p.RomKg / 2500), 0.4, 9.5);
                BaseDraw.PutModel(G.MinePile, BaseDraw.Local(T2L(L.Rom.X, L.Rom.Y, 0.05), doubleQuat.Identity, new double3(k, k, k * 0.55)) * w, vp, frame);
            }
            // the sows stacked in the yard (500 kg each, three to a layer, layers turned): up to 60 shown
            int sows = (int)Math.Min(60, Math.Floor(p.StoreKg / RefineryT2.SowKg));
            for (int i = 0; i < sows; i++)
            {
                int stack = i / 15, layer = i % 15 / 3, pos = i % 3;
                bool turn = layer % 2 == 1;
                double bx = L.Sows.X - 3.0 + stack * 1.6, by = L.Sows.Y;
                double3 at = turn ? T2L(bx + (pos - 1) * 0.42, by, layer * 0.21) : T2L(bx, by + (pos - 1) * 0.4, layer * 0.21);
                BaseDraw.PutModel(G.Rt2Sow, BaseDraw.Local(at, turn ? doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), Math.PI / 2) : doubleQuat.Identity, OneV) * w, vp, frame);
            }
            // the chain caster's moulds round the chain (running while it casts), the stream into the first from the tundish
            const int n = 16;
            double len = 6.4 - 0.7, per = 2 * len + 2 * Math.PI * 0.36;
            double off = p.Casting == 2 ? (KsaBridge.Now * 0.18) % per : 0;
            for (int i = 0; i < n; i++)
            {
                double d = (off + i * per / n) % per;
                double x, z, a;
                if (d < len) { x = -len / 2 + d; z = 1.05 + 0.42; a = 0; }
                else if (d < len + Math.PI * 0.36) { double u = (d - len) / 0.36; x = len / 2 + Math.Sin(u) * 0.42; z = 1.05 + Math.Cos(u) * 0.42; a = -u; }
                else if (d < 2 * len + Math.PI * 0.36) { x = len / 2 - (d - len - Math.PI * 0.36); z = 1.05 - 0.42; a = Math.PI; }
                else { double u = (d - 2 * len - Math.PI * 0.36) / 0.36; x = -len / 2 - Math.Sin(u) * 0.42; z = 1.05 - Math.Cos(u) * 0.42; a = Math.PI - u; }
                BaseDraw.PutModel(G.Rt2Mould, BaseDraw.Local(T2L(L.Caster.X + x, L.Caster.Y, z), doubleQuat.CreateFromAxisAngle(new double3(0, 1, 0), a), OneV) * w, vp, frame);
                if (p.Casting == 2 && d < len && d > 0.4)
                    BaseDraw.PutModel(G.FxIngotHot, BaseDraw.Local(T2L(L.Caster.X + x, L.Caster.Y, z + 0.1), doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), Math.PI / 2), new double3(0.9, 0.95, 0.8)) * w, vp, frame);
            }
            if (p.Casting == 2) Stream(T2L(L.Caster.X - 3.2 + 0.75, L.Caster.Y, 1.3), T2L(L.Caster.X - 3.2 + 0.75, L.Caster.Y, 1.5), 0.03, w, vp, frame);
        }
    }

    private static void T2Lights(BaseWorld.Site s, RefineryT2 p, double4x4 w, IViewport vp, double wall, double t)
    {
        void Lt(double3 local, float range, float power, float3 col)
        {
            double3 ego = double3.Transform(local, w);
            Program.LightSystem.CreateLightInstance(KSA.Rendering.Lighting.Light.CreatePointLight(ego, range, col, power, KSA.Rendering.Lighting.ELightFlags.CastsShadows | KSA.Rendering.Lighting.ELightFlags.SoftShadows), vp);
        }
        float Fl(double a, double b) => (float)(0.85 + 0.15 * Math.Sin(wall * a) * Math.Sin(wall * b));
        bool powered = p.AuxSupply > 0.05 && BasePower.JunctionUp(s);
        if (StageBuilt(s, "Cells"))
            for (int k = 0; k < p.Cells.Length; k++)
            {
                RefineryT2.Cell c = p.Cells[k];
                double cx = L.CellsX[k];
                if (c.TempC > 900) Lt(T2L(cx, L.CellY + L.CellHy + 0.6, L.CellPlinth + 0.7), 3.5f, (float)(0.6 + 1.4 * Math.Clamp((c.TempC - 900) / 700, 0, 1)) * Fl(7 + k, 3.1), Hot);
                // the status lamps on the lid: green making oxygen, amber heating or waiting, red blinking frozen / no power
                float3 lc = c.O2KgH > 1 ? Green : c.TempC > 300 ? Amber : Red;
                if (c.O2KgH > 1 || (wall % 1.2) < 0.6) Lt(T2L(cx + L.CellHx - 0.3, L.CellY, L.CellPlinth + L.CellH + 0.5), 1.4f, 0.5f, lc);
            }
        if (p.LadleState == 2 && p.ActOf("tap") is { By: not null } ta && ta.T is > 0.12 and < 0.92)
            Lt(T2L(L.CellsX[p.LadleCell], L.LadleY, L.TrunnionZ + 0.8), 5f, 3.5f * Fl(17, 5.1), Melt);
        if (p.LadleKg > 10) Lt(T2L(p.LadleX, L.LadleY, L.TrunnionZ + 0.9), 2.5f, 1.2f * Fl(9, 2.3), Melt);
        if (p.LadleState == 4 && p.LadleTilt > 0.6) Lt(T2L(L.Refiner.X, L.Refiner.Y - 1.35, 2.8), 5f, 3.5f * Fl(15, 4.2), Melt);
        if (p.Refiner == 1) Lt(T2L(L.Refiner.X, L.Refiner.Y, 3.0), 3.5f, 1.8f * Fl(11, 3.3), Melt);
        if (p.PotKg > 10 || p.SlagState == 2) Lt(T2L(p.SlagX, L.SlagY, L.SlagPotZ + 1.0), 3f, 1.4f * Fl(8, 2.7), Hot);
        if (p.SlagState == 4) Lt(T2L(p.SlagX + 0.6, L.SlagY - 2.6, 1.0), 5f, 2.5f * Fl(13, 4.4), Hot);
        if (p.Casting == 2) Lt(T2L(L.Caster.X, L.Caster.Y, 2.0), 4f, 1.8f * Fl(10, 3.7), Melt);
        if (p.HeldAt[RefineryT2.CasterTable].Count > 0)
        {
            double hot = p.HeldAt[RefineryT2.CasterTable].Select(x => 1 - (t - x) / Works.CoolS).DefaultIfEmpty(0).Max();
            if (hot > 0) Lt(T2L(L.Caster.X + 3.9, L.Caster.Y, 1.3), 2.5f, (float)(1.6 * hot), Hot);
        }
        // the truck dump: its floodlights while powered; its traffic light: green free, red while a truck tips
        if (powered)
            foreach (int sy in new[] { -1, 1 }) Lt(T2L(L.Dump.X - 3.6, L.Dump.Y + sy * 3.25, 4.9), 16f, 6f, new float3(1.0f, 0.95f, 0.85f));
        bool tipping = All.Any(m => m.Kind == "truck" && m.State == "dump" && m.PlantId == s.Id);
        Lt(T2L(L.Dump.X - 3.7, L.Dump.Y + 3.25, tipping ? 3.55 : 3.07), 1.6f, 0.9f, tipping ? Red : Green);
        // the beacons on the tall things
        if ((wall % 1.5) < 0.4)
        {
            Lt(T2L(L.Elev.X + 0.15, L.Elev.Y, 15.3), 2.5f, 1.0f, Red);
            Lt(T2L(L.Pre.X - 2.1, L.Pre.Y - 2.1, 13.3), 2.5f, 1.0f, Red);
            Lt(T2L(L.Cold.X - 1.0, L.Cold.Y - 1.0, 9.9), 2.5f, 1.0f, Red);
        }
    }
}
