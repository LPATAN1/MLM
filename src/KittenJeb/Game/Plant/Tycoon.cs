using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using Brutal;
using Brutal.GltfApi;
using Brutal.Numerics;
using Brutal.Render.Mesh;
using Brutal.VulkanApi.Abstractions;
using Core;
using HarmonyLib;
using KittenJeb.Game.GroundCrew;
using KittenJeb.Util;
using KSA;
using KSA.Rendering;
using RenderCore;
using RenderCore.Animation;
using RenderCore.Gltf;
using RenderCore.Systems;
using Camera = KSA.Camera;

namespace KittenJeb.Game.Starfactory;

/// <summary>
/// The boss: a kitten who owns the place and strolls about the Starfactory by himself (user 12-27). Only drawn: no vehicle, not in the roster, in nobody's way.
/// He is KSA's own kitten - skeleton, walk, eyes - with our clothes and hair (Parts/Tycoon) and his own head: the mesh of the player's KSA is read once more and
/// each of its points put elsewhere (head.bin: how far each one goes; no mesh of KSA's is in the mod). His short coat is drawn with KSA's fur shader, the head
/// again and again a little further out, along normals that lean the way the hair lies. The walk itself: Stroll.cs.
/// KSA keeps all skinned meshes in one store that never grows: he only comes when there is room for him and for what KSA itself may still put there.
/// </summary>
internal static class Tycoon
{
    private const double SeenM = 320, LoadM = 600, Floor = 0.12;
    private const string Kitten = "PolarisKitten";
    /// <summary>What he takes of that store, and what must stay free after him, once all that KSA and we have for that store is in it.</summary>
    private const int Points = 74000, Leave = 5000;

    /// <summary>One mesh in KSA's draw lists.</summary>
    private sealed class Piece { public GlobalMeshBucketHandle Colour, Depth; public int Material; }

    private static KittenRenderable? _him;
    private static CharacterAvatar? _avatar;
    private static readonly List<(Piece p, bool main)> Extra = new();                          // the smile, the whiskers
    private static readonly List<Piece> Cards = new();
    private static Piece? _coat, _paw;
    private static readonly Dictionary<int, Piece> Own = new();                                 // KSA's mesh number -> ours in its place
    private static int _step;
    private static bool _failed;
    private static Stroll? _walk;
    private static ulong _frame;
    private static double _last;
    /// <summary>His own look, over whatever KSA does with a kitten's face.</summary>
    private static Look? _look;

    private static bool _apart;
    private static AccessTools.FieldRef<KittenRenderable, CharacterAvatar>? _avatarF;
    private static AccessTools.FieldRef<KittenRenderable, CatEarAnim>? _earsF;
    private static AccessTools.FieldRef<AnimatedRenderable, int[]>? _materialsF;

    /// <summary>Not a kitten for our suits (Suits).</summary>
    public static bool Is(KittenRenderable r) => ReferenceEquals(r, _him);
    /// <summary>Where he is on the site, null when he is not about.</summary>
    public static (Pt at, double head)? Where => !Config.Current.Boss || _failed || _walk is not { Able: true } w || _step < Done ? null : (PlantSite.ToSite(w.At.F, w.At.L), w.Yaw + PlantSite.Turned);

    // ------------------------------------------------------------------ each picture
    public static void Draw(IViewport viewport, Celestial c, int frame, PlantWorks? works)
    {
        if (_failed || !Config.Current.Boss || PlantSite.Map is not { } map || !GroundSite.Ready(out _)) return;
        try
        {
            Camera cam = viewport.GetCamera();
            doubleQuat c2e = c.GetCcf2Cce();
            Pt o = PlantSite.ToSite(0, 0);
            GroundSite.Axes(o.E, o.N, PlantSite.Turned, out double3 u, out double3 f, out double3 l);
            u = u.Transform(c2e); f = f.Transform(c2e); l = l.Transform(c2e);
            double3 zero = GroundSite.Point(o.E, o.N, 0).Transform(c2e) + cam.EclToEgo(c.GetPositionEclFromCce(double3.Zero));
            if (_walk == null)
            {
                if ((zero + f * 200 - l * 50).Length() > LoadM + 300 || GroundOps.Yard?.Net is not { } net) return;
                _walk = Begin(map, net, Environment.TickCount);
                if (!_walk.Able) { _failed = true; Log.Warn("boss: no way about the factory was found, he stays at home"); return; }
                Log.Info($"boss: about the Starfactory, {_walk.Stops.Count} places to look at, now at f {_walk.At.F:0} l {_walk.At.L:0}, {_walk.Doing}");
            }
            double3 at = zero + f * _walk.At.F + l * _walk.At.L + u * Floor;
            double off = at.Length();
            if (off > LoadM) return;
            if (_frame != Program.FrameNumber)
            {
                _frame = Program.FrameNumber;
                double wall = Environment.TickCount64 / 1000.0, dt = Math.Clamp(wall - _last, 0, 0.1);
                _last = wall;
                // at his own pace also under warp; the game stopped: he stops
                double3 eye = -zero;
                FL? near = off < 6 ? new FL(double3.Dot(eye, f), double3.Dot(eye, l)) : null;
                if (Universe.GetSimulationSpeed() > 0) _walk.Step(dt, Carts(works), near);
                if (_step < Done) { Load(); return; }
                at = zero + f * _walk.At.F + l * _walk.At.L + u * Floor;
            }
            if (_step < Done || off > SeenM || _him == null) return;
            double3 ahead = f * Math.Cos(_walk.Yaw) + l * Math.Sin(_walk.Yaw), right = double3.Cross(ahead, u);
            var m = new float4x4((float)ahead.X, (float)ahead.Y, (float)ahead.Z, 0, (float)right.X, (float)right.Y, (float)right.Z, 0, (float)-u.X, (float)-u.Y, (float)-u.Z, 0, (float)at.X, (float)at.Y, (float)at.Z, 1);
            float speed = (float)_walk.Speed;
            HungSuits.Later(viewport, () => { try { Show(viewport, frame, m, speed, off); } catch (Exception ex) { Stop(ex); } });
        }
        catch (Exception ex) { Stop(ex); }
    }

    private static void Stop(Exception ex) { _failed = true; Log.Error("boss: he stays at home", ex); }

    /// <summary>The stations that are something to look at, by the yard's own map of what is in the way.</summary>
    internal static Stroll Begin(PlantMap map, GroundNet net, int seed) =>
        new(p => net.Free(PlantSite.ToSite(p.F, p.L)), map.Stations.Select(s => (s.At, s.Name)), map.Lane.Values, seed);

    private static readonly List<FL> _carts = new();
    private static List<FL> Carts(PlantWorks? w)
    {
        _carts.Clear();
        if (w != null) foreach (PJob j in w.Jobs) foreach (PSection s in j.Secs) if (w.CartAt(j, s) is { } p) _carts.Add(p);
        if (GroundOps.Yard is { } y) foreach (Rig r in y.Rigs) { FL p = PlantSite.FromSite(r.E, r.N); if (p.F > 30) _carts.Add(p); }
        return _carts;
    }

    private static void Show(IViewport viewport, int frame, float4x4 at, float speed, double off)
    {
        KittenRenderable r = _him!;
        CharacterAvatar a = _avatar!;
        AnimatedRenderable m = a.Core.CharacterModel;
        _earsF!(r).ExpressionWeight = 0f;
        _look!.Hang = speed < 0.05f;
        // KSA runs a kitten's clips by the game's time: his go by the clock, also under warp
        double fast = Universe.GetSimulationSpeed() * Universe.GetAchivedSpeedFraction(), dt = fast > 1e-3 ? Math.Min(Program.GetPlayerDeltaTime(), 0.1) / fast : 0;
        var loco = new LocomotionState { Mode = LocomotionMode.Grounded, GroundSpeed = speed, GravityMagnitude = 9.81f, UprightAlignment = 1f, SupportRatio = 1f };
        var inputs = new KittenAnimInputs { MoveHeld = speed > 0.05f };
        r.UpdateRenderData(viewport, frame, dt, at, double3.Zero, double3.Zero, in loco, in inputs);

        SuperMeshRenderSystem s = Program.Instance.SuperMeshRenderSystem;
        ViewHandle view = s.ViewForViewport(viewport);
        var data = new InstanceData { model = m.Transform };
        void Put(Piece p, float z, float w, bool pre, bool main)
        {
            data.data = new float4(p.Material, ReflectionProbeSkinBit.Apply(m.AnimationIndex, m.ReceivesReflectionProbe), z, w);
            if (pre) s.PassBucketSystem.DrawMeshInstance(in p.Colour, data, view, MeshPass.OpaquePrePass);
            if (main) s.PassBucketSystem.DrawMeshInstance(in p.Colour, data, view, MeshPass.MainOpaque);
        }
        bool other = Program.RenderedViewport != Program.MainViewport;
        if (off < 60) foreach (var (p, _) in Extra) Put(p, 1f, 0f, true, other);
        foreach (Piece p in Cards) Put(p, 0f, 0f, true, true);
        int shells = Shells(off);
        for (int k = shells; k >= 1; k--)
        {
            float q = (float)k / shells;
            Put(_coat!, Deep * q, Gap * q, true, true);
            if (off < 12) Put(_paw!, Deep * q, Gap * q, true, true);
        }
    }

    /// <summary>The coat: how far its last layer is out at its longest (m; the model's own scale does the rest) and how much of the hairs is left there. tycoon_sim.py: GAP * 2.2, DEEP.</summary>
    private const float Gap = 0.0286f, Deep = 0.40f;
    internal static int Shells(double off) => off < 4 ? 18 : off < 10 ? 12 : off < 25 ? 7 : off < 70 ? 4 : 0;

    // ------------------------------------------------------------------ getting him dressed, a piece a picture
    private const int Done = 8;
    private static void Load()
    {
        switch (_step)
        {
            // first all the others who live in that store, so that none finds it full later: KSA's parachute, our suits
            case 0: Glb("ParachuteCanopyGlb"); if (Config.Current.KittenSuits) Glb("KJ_Suit_dragon"); break;
            case 1: if (Config.Current.KittenSuits) Glb("KJ_Suit_lunar"); break;
            case 2:
                Reach();
                _him = new KittenRenderable(Kitten);
                if (Room() is var room && room < Points + Leave) { _failed = true; _him = null; Log.Warn($"boss: KSA has room for {room} more points of moving meshes and he needs {Points + Leave}: he stays at home"); return; }
                _avatar = _avatarF!(_him);
                Plain();
                break;
            case 3: Body(); break;
            case 4: Cards.AddRange(Glb("KJ_Tyc_fur").Select(q => Fur(q.mesh, "kj_tyc_fur_A", "kj_tyc_fur_M", "kj_tyc_all"))); break;
            case 5: _paw = Fur(Glb("KJ_Tyc_paw")[0].mesh, "kj_tyc_wear_A", "kj_tyc_hairs", "kj_tyc_even"); break;
            case 6: Head(); break;
            case 7: Dress(); Log.Info($"boss: he is out ({Own.Count} of KSA's pieces ours, {Cards.Count} of hair; room left for {Room()} points)"); break;
        }
        _step++;
    }

    private static void Reach()
    {
        if (_apart) return;
        _avatarF = AccessTools.FieldRefAccess<KittenRenderable, CharacterAvatar>("_characterAvatar");
        _earsF = AccessTools.FieldRefAccess<KittenRenderable, CatEarAnim>("_catEarAnim");
        _materialsF = AccessTools.FieldRefAccess<AnimatedRenderable, int[]>("MaterialIndices");
        _apart = true;
    }

    /// <summary>How many more points KSA's store of skinned meshes takes.</summary>
    internal static int Room()
    {
        var sys = Program.Instance.SuperMeshRenderSystem.MeshIndirectSystemSkinned;
        long Free(string field) => AccessTools.Field(sys.GetType(), field)?.GetValue(sys) is LinearBufferPartitioner p ? (long)(ulong)p.FreeSpace : 0;
        long points = Math.Min(Free("_vertexAllocator") / Marshal.SizeOf<InterleavedVertexSkinned>(), Free("_vertexPosAllocator") / 12);
        return (int)Math.Min(points, Free("_indexAllocator") / 4 / 3);
    }

    /// <summary>Nothing of a space kitten on him.</summary>
    private static void Plain()
    {
        CharacterAvatar a = _avatar!;
        AnimatedRenderable m = a.Core.CharacterModel;
        if (m.Skeleton.BoneCount != 242 || m.ColourMeshBucketHandles.Length != 9) throw new Exception($"KSA's kitten is another one now ({m.Skeleton.BoneCount} bones, {m.ColourMeshBucketHandles.Length} meshes)");
        a.Attachments.Helmet.Enabled = false;
        a.Attachments.Mmu.Enabled = false;
        a.Attachments.CosmeticAttachments.Clear();
        a.Fur.CatFurRenderable.Visible = false;
        m.AnimProcessors.Add(_look = new Look(m.Skeleton, Path.Combine(Folder, "face.json")));
    }

    private static string Folder => Path.Combine(Path.GetDirectoryName(typeof(Tycoon).Assembly.Location) ?? ".", "Parts", "Tycoon");

    private static List<(IMeshAsset mesh, int material)> Glb(string id)
    {
        GltfPbrAssetRef g = Program.Instance.SuperMeshRenderSystem.GltfSystemSkinned.GetOrLoad(id);
        return g.Meshes.Select((q, i) => (q, g.Materials[g.MaterialIndices[i]].Handle)).ToList();
    }

    private static Piece Skin(IMeshAsset mesh, int material, IMeshRenderer<InstanceData>? pre = null)
    {
        SuperMeshRenderSystem s = Program.Instance.SuperMeshRenderSystem;
        return new Piece
        {
            Colour = s.PassBucketSystem.RegisterMesh(mesh, s.GetColourPassRenderer(s.MeshRendererSkinnedPbr, pre ?? s.MeshRendererSkinnedPrePass, isOpaque: true)),
            Depth = s.PassBucketSystem.RegisterMesh(mesh, s.ShadowPassRendererSkinned), Material = material,
        };
    }

    /// <summary>A mesh for KSA's fur shader: its colours, the map of hairs (four times as fine), and where the coat is (red) and how long (green).</summary>
    private static Piece Fur(IMeshAsset mesh, string colour, string hairs, string coat)
    {
        SuperMeshRenderSystem s = Program.Instance.SuperMeshRenderSystem;
        CharacterRenderResources res = Program.Instance.CharacterRenderResources;
        int Tex(string id) => s.TextureSystem.GetOrLoad(id).BindlessHandle;
        AssetName name = $"KJ_Tyc_{colour}_{hairs}_{coat}";
        s.MaterialSystem.CreateObject(name, new MaterialData
        {
            ExtraData = new float4(Tex(hairs), res.FurSampler.BindlessIndex, Tex(coat), 0f), NormalTexture = Tex("kj_tyc_plain_N"), RoughnessMetalScale = float4.One, AlbedoTexture = Tex(colour),
            RoughMetallicAOTexture = Tex("kj_tyc_plain_ORM"), AlbedoColor = float4.One, Sampler = s.TextureSystem.SamplerRepeatHandle, EmissiveTexture = s.TextureSystem.DefaultBlackTexture.BindlessHandle,
        });
        return new Piece { Colour = s.PassBucketSystem.RegisterMesh(mesh, s.GetColourPassRenderer(res.FurRenderer, res.FurPrePassRenderer, isOpaque: true)), Material = s.MaterialSystem.GetOrLoad(name).Handle };
    }

    private static void Body()
    {
        var g = Glb("KJ_Tyc_wear");
        Own[4] = Skin(g[0].mesh, g[0].material);
        for (int i = 1; i < g.Count; i++) Extra.Add((Skin(g[i].mesh, g[i].material), true));
    }

    /// <summary>The head of the player's own KSA, read again and bent.</summary>
    private static void Head()
    {
        SuperMeshRenderSystem s = Program.Instance.SuperMeshRenderSystem;
        CharacterRenderResources res = Program.Instance.CharacterRenderResources;
        AnimatedRenderable m = _avatar!.Core.CharacterModel;
        int[] materials = _materialsF!(m);
        string file = (ModLibrary.Get<Gltf2Reference>(m.GltfAssetRef.Id.ToString())?.Source?.Value ?? throw new Exception("KSA's kitten has no file")).ModPath;
        int Mat(string id) => s.MaterialSystem.GetOrLoad(id).Handle;
        using var gl = new GltfLoader(file);
        var bones = new Dictionary<Node, int>(gl.GltfJson.Nodes.Length);
        using Skeleton? sk = gl.ExtractSkeleton(bones);
        foreach (var (n, to) in Bends(File.ReadAllBytes(Path.Combine(Folder, "head.bin"))))
        {
            IMeshAsset Bent(bool leaning)
            {
                using MeshAsset mesh = BentMesh(gl, bones, n, to, leaning);
                var id = new AssetName($"KJ_Tyc_head_{n}{(leaning ? "_coat" : "")}");
                if (!s.MeshIndirectSystemSkinned.AddMesh(id, mesh)) throw new Exception($"{id} not taken");
                return s.MeshIndirectSystemSkinned.GetOrLoad(id);
            }
            IMeshAsset plain = Bent(false);
            if (n == 5) { Own[n] = Skin(plain, Mat("kj_tyc_head_Mat"), res.SkinPrePassRenderer); _coat = Fur(Bent(true), "kj_tyc_head_A", "kj_tyc_hairs", "kj_tyc_coat"); }
            else if (n is 6 or 7) Own[n] = new Piece { Colour = s.PassBucketSystem.RegisterMesh(plain, s.GetColourPassRenderer(res.EyeRenderer, null, isOpaque: true)), Depth = s.PassBucketSystem.RegisterMesh(plain, s.ShadowPassRendererSkinned), Material = materials[n] };
            else Own[n] = Skin(plain, n < 2 ? Mat("kj_tyc_eye_Mat") : materials[n]);
        }
    }

    /// <summary>One of KSA's meshes as KSA itself loads it (GltfPbrSystem.CreateAsset), bent.</summary>
    internal static MeshAsset BentMesh(GltfLoader gl, Dictionary<Node, int> bones, int n, To to, bool leaning)
    {
        using MeshAsset src = GltfUtils.LoadMeshAssetForPrim(gl, gl.GltfJson.Meshes[n].Primitives[0], ~GltfUtils.VertexImportFlags.VertexColors);
        GltfUtils.SetSkinIndicesToSkeleton(gl, src.GetVertexSpan<int4>(MeshAttribute.SkinIndices), bones);
        Bend(src.GetVertexSpan<float3>(MeshAttribute.Position), src.GetVertexSpan<float3>(MeshAttribute.Normal), to, leaning);
        var mesh = new MeshAsset();
        mesh.SetIndicesFromData(src.IndexBuffer!.AsSpan<int>());                    // its own: the other one goes away here
        var all = mesh.EnsureVertexBuffer(MeshAttribute.Interleaved, src.VertexCount, ByteSize.Of<InterleavedVertexSkinned>());
        src.PackInterleaved(all.AsSpan<InterleavedVertexSkinned>(), InterleavedVertexSkinned.GetAttributes());
        mesh.SetVerticesFromData(MeshAttribute.Position, src.GetVertexSpan<float3>(MeshAttribute.Position));
        mesh.Update();
        return mesh;
    }

    internal sealed class To { public double[] Sum = new double[3]; public float[] All = Array.Empty<float>(); }

    /// <summary>head.bin: for each of KSA's meshes how far each point goes, its normal then, and the one that leans with the hair.</summary>
    internal static Dictionary<int, To> Bends(byte[] b)
    {
        using var r = new BinaryReader(new MemoryStream(b));
        if (r.ReadUInt32() != 0x48544A4B) throw new InvalidDataException("head.bin");
        var d = new Dictionary<int, To>();
        for (int k = r.ReadInt32(); k > 0; k--)
        {
            int n = r.ReadInt32(), points = r.ReadInt32();
            var t = new To { Sum = new[] { r.ReadDouble(), r.ReadDouble(), r.ReadDouble() }, All = new float[points * 9] };
            for (int i = 0; i < t.All.Length; i++) t.All[i] = r.ReadSingle();
            d[n] = t;
        }
        return d;
    }

    internal static void Bend(Span<float3> p, Span<float3> n, To to, bool leaning)
    {
        double x = 0, y = 0, z = 0;
        foreach (float3 q in p) { x += q.X; y += q.Y; z += q.Z; }
        if (p.Length * 9 != to.All.Length || n.Length != p.Length || Math.Abs(x - to.Sum[0]) + Math.Abs(y - to.Sum[1]) + Math.Abs(z - to.Sum[2]) > 0.05) throw new Exception("KSA's kitten has another head now");
        for (int i = 0; i < p.Length; i++)
        {
            int k = i * 9, q = k + (leaning ? 6 : 3);
            p[i] += new float3(to.All[k], to.All[k + 1], to.All[k + 2]);
            n[i] = new float3(to.All[q], to.All[q + 1], to.All[q + 2]);
        }
    }

    private static void Dress()
    {
        AnimatedRenderable m = _avatar!.Core.CharacterModel;
        int[] materials = _materialsF!(m);
        foreach (var (i, p) in Own)
        {
            m.ColourMeshBucketHandles[i] = p.Colour;                         // KSA's own stay registered: other kittens wear them
            m.DepthMeshBucketHandles[i] = p.Depth;
            if (i < m.RaytracedMeshBucketHandles.Length) m.RaytracedMeshBucketHandles[i] = p.Colour;     // seen from a cabin with ray tracing: he is drawn as always
            materials[i] = p.Material;
        }
    }

    // ------------------------------------------------------------------ his face
    /// <summary>His look - half-shut eyes, one corner of the mouth up - laid over KSA's face each picture, his own blinks, and the arms hanging when he stands (as SuitArms).</summary>
    internal sealed class Look : IAnimProcessor
    {
        private readonly (int bone, TransformTRS look, TransformTRS shut)[] _face;
        private readonly SuitArms _arms;
        private readonly Random _r = new();
        private double _t, _next = 2;

        public bool Hang;
        public float Priority => 10f;
        public bool ShouldUpdate { get; set; } = true;
        public bool CanCacheAnimation => false;

        public Look(Skeleton sk, string file)
        {
            List<string> names = sk.BoneNames ?? throw new Exception("no bone names");
            _arms = new SuitArms(sk) { InCabin = true };
            _face = Read(File.ReadAllText(file)).Select(q => (names.IndexOf(q.bone), Trs(q.v, 0), Trs(q.v, 7))).ToArray();
            if (_face.Length < 100 || _face.Any(q => q.Item1 < 0)) throw new Exception("the face's bones are others now");
        }

        internal static List<(string bone, float[] v)> Read(string json)
        {
            using var d = JsonDocument.Parse(json);
            return d.RootElement.EnumerateArray().Select(e => (e[0].GetString()!, e.EnumerateArray().Skip(1).Select(v => v.GetSingle()).ToArray())).ToList();
        }

        private static TransformTRS Trs(float[] v, int k) => new() { Translation = new float3(v[k], v[k + 1], v[k + 2]), Rotation = new floatQuat(v[k + 3], v[k + 4], v[k + 5], v[k + 6]) };

        /// <summary>0 open .. 1 shut, t seconds into a blink.</summary>
        internal static float Lid(double t) => t < 0 || t > 0.26 ? 0f : t < 0.08 ? (float)(t / 0.08) : t < 0.12 ? 1f : (float)(1 - (t - 0.12) / 0.14);

        public void UpdateLocalPose(float4x4 transform, Skeleton skeleton, Span<TransformTRS> pose, float dt)
        {
            _arms.Hang = Hang;
            _arms.UpdateLocalPose(transform, skeleton, pose, dt);
            _t = Environment.TickCount64 / 1000.0;
            if (_next < _t - 1) _next = _t + 1.5 + 5 * _r.NextDouble();
            float lid = Lid(_t - _next);
            foreach (var (b, look, shut) in _face)
            {
                TransformTRS q = lid <= 0 ? look : TransformTRS.Lerp(look, shut, lid);
                pose[b].Translation = q.Translation; pose[b].Rotation = q.Rotation;
            }
        }

        public void UpdateSkeleton(float4x4 transform, Skeleton skeleton, float dt) { }
    }
}
