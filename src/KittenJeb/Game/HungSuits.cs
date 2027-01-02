using System;
using System.Collections.Generic;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Game.Base;
using KittenJeb.Game.Sci;
using KittenJeb.Util;
using KSA;
using RenderCore.Systems;

namespace KittenJeb.Game;

/// <summary>
/// The suits hanging at their stations (user 12-26: "donde cuelgan los trajes"): the very suits the kittens wear, empty, on the mounts of the HLS's airlock deck and
/// of the habitat - the first station has the lunar one with its pack, the second the cabin one, as HlsHelmet.Station has them - with their helmets on the shelf;
/// and the cabin helmets of the lab's crew on their rack. The meshes come from tools/hls/blender/suit_hang.py in the mount's frame (X along the wall, Y out, Z up).
/// KSA empties its lists of these meshes just before it draws the kittens of each picture (ClearBuckets, after CelestialSystem.UpdateRenderData where our part
/// models go in), so everything of this kind is drawn right after that.
/// </summary>
internal static class HungSuits
{
    // printed by suit_hang.py: each helmet's own frame (cm, X its side, Y up, Z ahead) on the mount's shelf
    private const double ShelfY = 0.345, LunarZ = 1.3807, CabinZ = 1.3696, ShelfTop = 1.3325;
    // the HLS's mounts: tools/hls/iva_decks.py SUIT_A, and the wall at its foot (rw(D0) - 0.01)
    private static readonly double[] HlsAngle = { 196.0, 208.5 };
    private const double HlsWall = 4.29, FarM = 60;

    private static StaticMeshRenderable? _lunar, _cabin, _lunarHelmet, _cabinHelmet, _lunarVisor, _cabinVisor;
    private static bool _loaded, _failed;
    private static readonly List<(IViewport vp, ulong frame, Action draw)> Late = new();

    public static void Apply(Harmony h)
    {
        try { h.Patch(AccessTools.Method(typeof(SuperMeshRenderSystem), nameof(SuperMeshRenderSystem.ClearBuckets)), postfix: new HarmonyMethod(typeof(HungSuits), nameof(ClearPostfix))); }
        catch (Exception ex) { _failed = true; Log.Error("suits: nothing hangs at the stations", ex); }
    }

    /// <summary>A kitten that is only drawn (the lab's, the farm's), asked for with the part models: drawn when KSA draws its own.</summary>
    public static void Later(IViewport vp, Action draw)
    {
        Late.RemoveAll(l => l.frame != Program.FrameNumber);
        Late.Add((vp, Program.FrameNumber, draw));
    }

    private static void ClearPostfix(IViewport viewport)
    {
        for (int i = 0; i < Late.Count; i++)
        {
            var (vp, frame, draw) = Late[i];
            if (!ReferenceEquals(vp, viewport)) continue;
            Late.RemoveAt(i--);
            if (frame == Program.FrameNumber) draw();                 // each catches its own errors
        }
        if (_failed || Universe.CurrentSystem == null || Program.Editor != null || !viewport.HasAny(ViewportOptionFlags.RenderPartModels)) return;
        try
        {
            bool ours = Config.Current.KittenSuits;
            HlsInterior.OldSuits(!ours);
            if (ours) using (Perf.T("draw.hungsuits")) Draw(viewport);
            Rovers(viewport, viewport.GetCamera());                   // they have no older models to fall back to
        }
        catch (Exception ex) { _failed = true; HlsInterior.OldSuits(true); Log.Error("suits: nothing hangs at the stations any more", ex); }
    }

    /// <summary>The Nomad's lock: the cabin suit to the left, the one for outside to the right (user 01-01-2027). Seen from inside, through its open door, or close by through its windows.</summary>
    private static void Rovers(IViewport vp, Camera cam)
    {
        foreach (Vehicle v in Program.VehiclesInFrame)
        {
            if (v.IsDisposed || v is KittenEva || !Rover.RoverOps.Is(v)) continue;
            double3 ego = cam.GetPositionEgo(v), com = v.CenterOfMassAsmb; double far = ego.Length();
            if (!(far < 40)) continue;
            doubleQuat q = v.Asmb2Ego;
            if (far > 8 && !(Rover.RoverOps.Of(v).Clips["door"].T > 0) && !Rover.RoverScreens.Inside((-ego).Transform(q.Inverse()) + com)) continue;
            double4x4 w = double4x4.CreateTranslation(-com) * double4x4.CreateFromQuaternion(q) * double4x4.CreateTranslation(ego);
            bool probe = Program.ReceivesVesselReflectionProbe(vp, v);
            for (int e = -1; e <= 1; e += 2) Station(vp, e < 0, InRover(e) * w, probe);
        }
    }

    /// <summary>A bay of the rover's lock (X along the wall, Y out of it, Z up) in the rover's frame: tools/rover/cabin.py suit_at. 1 left, -1 right.</summary>
    internal static double4x4 InRover(int e) => new(0, -e, 0, 0, 0, 0, -e, 0, 1, 0, 0, 0, Rover.RoverGeo.SuitX, Rover.RoverGeo.SuitY, Rover.RoverGeo.SuitZ * e, 1);

    private static void Draw(IViewport vp)
    {
        Camera cam = vp.GetCamera();
        if (HlsInterior.Seen(vp))
            foreach (Vehicle v in Program.VehiclesInFrame)
            {
                if (v.IsDisposed || v is KittenEva || cam.GetPositionEgo(v).Length() > FarM + 40 || !HlsAirlock.Has(v) || HlsElevator.NosePart(v) is not Part np) continue;
                double4x4 nose = double4x4.CreateFromQuaternion(np.Asmb2VehicleAsmb) * double4x4.CreateTranslation(np.PositionVehicleAsmb) * v.GetMatrixAsmb2Ego(cam);
                bool probe = Program.ReceivesVesselReflectionProbe(vp, v);
                for (int i = 0; i < 2; i++) Station(vp, i == 0, OnHls(HlsAngle[i]) * nose, probe);
            }
        foreach (BaseWorld.Site s in BaseWorld.Sites)
        {
            bool hab = s.Bp.Habitat;
            ScienceLab? sl = !hab && s.Complete && Labs.IsLab(s) ? Labs.SciOf(s) : null;
            if (!hab && sl == null || BaseWorld.BodyOf(s) is not Celestial body || BaseDraw.SiteToEgo(cam, s, body, 0, FarM) is not double4x4 w) continue;
            if (hab)
            {
                int st = s.StageIndex(x => x.Name == "Interior"), n = 0;
                if (st < 0 || s.Stage < st) continue;
                var els = s.Bp.Stages[st].Elements;
                for (int i = 0; i < els.Count && n < 2; i++)
                {
                    if (els[i].Model != BaseGeo.HabSuit) continue;
                    bool lunar = n++ == 0;
                    if (s.Complete || s.Stage > st || s.Elements[st][i].Done) Station(vp, lunar, BaseDraw.Local(els[i].At, els[i].Rot, new double3(1, 1, 1)) * w, false);
                }
            }
            else
                for (int i = 0; i < sl!.Crew.Count; i++)
                    if (!sl.Crew[i].Helmet) Helmet(vp, false, double4x4.CreateTranslation(LabLayout.HelmetShelf(i) - new double3(0, 0, ShelfTop)) * w, false);
        }
    }

    /// <summary>A mount of the HLS (X along the wall, Y toward the ship's axis, Z up the ship) in its nose part's frame.</summary>
    internal static double4x4 OnHls(double degrees)
    {
        double c = Math.Cos(degrees * Math.PI / 180), s = Math.Sin(degrees * Math.PI / 180);
        return new double4x4(0, -s, c, 0, 0, -c, -s, 0, 1, 0, 0, 0, SciFrames.Deck0 + SciFrames.NoseX0, HlsWall * c, HlsWall * s, 1);
    }

    private static void Station(IViewport vp, bool lunar, double4x4 mount, bool probe)
    {
        Load();
        Put(vp, lunar ? _lunar! : _cabin!, mount, probe);
        Helmet(vp, lunar, mount, probe);
    }

    private static void Helmet(IViewport vp, bool lunar, double4x4 mount, bool probe)
    {
        Load();
        double4x4 m = new double4x4(-0.01, 0, 0, 0, 0, 0, 0.01, 0, 0, 0.01, 0, 0, 0, ShelfY, lunar ? LunarZ : CabinZ, 1) * mount;
        Put(vp, lunar ? _lunarHelmet! : _cabinHelmet!, m, probe);
        Put(vp, lunar ? _lunarVisor! : _cabinVisor!, m, probe);
    }

    private static void Put(IViewport vp, StaticMeshRenderable r, double4x4 m, bool probe)
    {
        r.Transform = float4x4.Pack(in m);
        r.ReceivesReflectionProbe = probe;
        r.Draw(Program.Instance.SuperMeshRenderSystem.ViewForViewport(vp));        // the place is copied: one of each serves every station
    }

    private static void Load()
    {
        if (_loaded) return;
        _loaded = true;
        _lunar = Suits.Solid("KJ_Hang_lunar"); _cabin = Suits.Solid("KJ_Hang_dragon");
        _lunarHelmet = Suits.Solid("KJ_Suit_lunar_Helmet"); _cabinHelmet = Suits.Solid("KJ_Suit_dragon_Helmet");
        _lunarVisor = Suits.Glass("KJ_Suit_lunar_Visor"); _cabinVisor = Suits.Glass("KJ_Suit_dragon_Visor");
        _lunar.CastShadows = _cabin.CastShadows = _lunarHelmet.CastShadows = _cabinHelmet.CastShadows = false;      // always indoors
        Log.Info("suits: hanging at their stations");
    }
}
