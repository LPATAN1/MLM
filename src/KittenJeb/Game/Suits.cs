using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;
using RenderCore.Systems;

namespace KittenJeb.Game;

/// <summary>
/// The kittens' own suits (user 12-26, docs/TRAJES.md): a slim white cabin suit with a helmet that wraps the head, and a lunar suit with its
/// bubble helmet and life-support pack. KSA's kitten stays as it is - skeleton, animations, face, fur, seats - and only the mesh of its suit is
/// changed for ours (Parts/Suits, skinned to the same bones), with our helmet, visor and pack hung where KSA hangs its own.
/// Each kitten has its suit (HlsHelmet.InCabinSuit) and keeps it, standing, seated or flying, until the player changes it at a suit station or in the menu;
/// its helmet goes on and off apart: KSA's own switch on foot, and in a seat on while the engines burn or the ship falls through air. The lunar pack is left
/// out in the seats. KSA's jet pack is never drawn with our suits (user 12-26). The lab's drawn kittens wear the cabin suit.
/// </summary>
internal static class Suits
{
    private enum Wear { Kitten, Cabin, LunarSeat, Lunar }

    /// <summary>A suit's skinned mesh in KSA's draw buckets: registered once for the whole game and shared by every kitten.</summary>
    private sealed class Body
    {
        public GlobalMeshBucketHandle Colour, Depth;
        public GlobalMeshBucketHandle? Raytraced;             // only with KSA's ray tracing on (it has no such renderer otherwise)
        public IMeshAsset Mesh = null!;
        public int Material;
    }

    /// <summary>One kitten's wardrobe: KSA's own things, as they were, and ours.</summary>
    private sealed class Kit
    {
        public Wear On = Wear.Kitten;
        public int Mesh = -1, Chest = -1;
        public GlobalMeshBucketHandle Colour, Raytraced, Depth;
        public int Material;
        public StaticMeshRenderable? Helmet, Visor, CabinHelmet, CabinVisor, LunarHelmet, LunarVisor, Pack;
        public float4x4 HelmetAt, VisorAt;
        public SuitArms? Arms;
        public float Fur = -1;
        public bool Bad;
    }

    private static readonly ConditionalWeakTable<CharacterAvatar, Kit> Kits = new();
    private static AccessTools.FieldRef<KittenRenderable, CharacterAvatar>? _avatar;
    private static AccessTools.FieldRef<KittenRenderable, CatEarAnim>? _ears;
    private static AccessTools.FieldRef<KittenRenderable, bool>? _seated;
    private static AccessTools.FieldRef<AnimatedRenderable, int[]>? _materials;
    private static Body? _cabin, _lunar;
    private static readonly List<StaticMeshRenderable> Anchors = new();      // one of each kept for ever: a mesh whose last user goes away leaves the buckets mid-frame
    private static bool _loaded, _failed;
    private static KittenEva? _eva;                                          // the kitten on foot or flying that is being drawn
    private static IVASeat? _seat;                                           // the seat whose kitten is being drawn

    public static void Apply(Harmony h)
    {
        try
        {
            _avatar = AccessTools.FieldRefAccess<KittenRenderable, CharacterAvatar>("_characterAvatar");
            _ears = AccessTools.FieldRefAccess<KittenRenderable, CatEarAnim>("_catEarAnim");
            _seated = AccessTools.FieldRefAccess<KittenRenderable, bool>("_seated");
            _materials = AccessTools.FieldRefAccess<AnimatedRenderable, int[]>("MaterialIndices");
            h.Patch(AccessTools.Method(typeof(KittenRenderable), "UpdateRenderData"), prefix: new HarmonyMethod(typeof(Suits), nameof(DrawPrefix)), postfix: new HarmonyMethod(typeof(Suits), nameof(DrawPostfix)));
            h.Patch(AccessTools.Method(typeof(IVASeat), "UpdateSeatedRenderable"), prefix: new HarmonyMethod(typeof(Suits), nameof(SeatPrefix)) { priority = Priority.First }, finalizer: new HarmonyMethod(typeof(Suits), nameof(SeatFinalizer)));
            h.Patch(AccessTools.Method(typeof(KittenEva), "UpdateRenderData"), prefix: new HarmonyMethod(typeof(Suits), nameof(EvaPrefix)), finalizer: new HarmonyMethod(typeof(Suits), nameof(EvaFinalizer)));
            h.Patch(AccessTools.Method(typeof(CharacterAvatar), "Dispose"), prefix: new HarmonyMethod(typeof(Suits), nameof(DisposePrefix)));
        }
        catch (Exception ex) { _failed = true; Log.Error("suits: KSA's kitten not as expected - they keep KSA's suit", ex); }
    }

    // ------------------------------------------------------------------ what it wears
    private static void SeatPrefix(IVASeat __instance) => _seat = __instance;
    private static void SeatFinalizer() => _seat = null;
    private static void EvaPrefix(KittenEva __instance) => _eva = __instance;
    private static void EvaFinalizer() => _eva = null;

    private static void DrawPrefix(KittenRenderable __instance, LocomotionState locomotionState)
    {
        if (_failed || Optimus.Draws(__instance) || Starfactory.Tycoon.Is(__instance)) return;
        try
        {
            CharacterAvatar a = _avatar!(__instance);
            if (a?.Core.CharacterModel == null) return;
            bool seated = _seated!(__instance);
            bool rough = seated && _seat != null && Rough(_seat);
            bool cabin = _eva != null ? Rover.RoverHouse.Indoors(_eva) || HlsHelmet.InCabinSuit(_eva) : _seat != null && Rover.RoverWalk.Of(_seat) is { } on_foot ? !on_foot.Helmet
                : !seated || _seat == null || Universe.KittenRoster.Find(_seat.AssignedKittenHash)?.Name is not string name || HlsHelmet.InCabinSuit(name, false);
            Wear w = !Config.Current.KittenSuits ? Wear.Kitten : cabin ? Wear.Cabin : seated ? Wear.LunarSeat : Wear.Lunar;
            if (w == Wear.Kitten && !Kits.TryGetValue(a, out _)) return;
            if (!_loaded) Load();
            Kit k = Kits.GetValue(a, static x => Measure(x));
            if (k.Bad) return;
            if (k.On != w) Dress(a, k, w);
            if (seated)
            {
                bool on = rough && w != Wear.Kitten;
                a.Attachments.Helmet.Enabled = on;
                _ears!(__instance).ExpressionWeight = on ? 1f : 0f;
            }
            if (k.Arms is { } arms)
            {
                arms.InCabin = w == Wear.Cabin;
                arms.Hang = w != Wear.Kitten && _eva != null && !seated && locomotionState.Mode == LocomotionMode.Grounded && locomotionState.GroundSpeed < 0.05f;
            }
            // the fur stands 2 cm out and came through the helmet and the neck ring: flattened under a helmet of ours
            if (a.Fur.CatFurRenderable is { } fur)
            {
                if (k.Fur < 0) k.Fur = fur.ShellDepth;
                fur.ShellDepth = w != Wear.Kitten && a.Attachments.Helmet.Enabled ? k.Fur * 0.35f : k.Fur;
            }
            // looking out of its own eyes: no helmet of ours in front of them
            if (w != Wear.Kitten && a.Attachments.Helmet.HelmetMesh is { } hm && a.Attachments.Helmet.VisorMesh is { } vm) hm.Visible = vm.Visible = !__instance.HideHead;
        }
        catch (Exception ex) { _failed = true; Log.Error("suits: stopped", ex); }
    }

    /// <summary>For the lunar helmet's lamps: where the helmet has just been drawn.</summary>
    private static void DrawPostfix(KittenRenderable __instance, IViewport viewport)
    {
        if (_failed || _lampsFailed || _eva == null) return;
        try
        {
            if (_avatar!(__instance) is { } a && Kits.TryGetValue(a, out Kit? k) && k.On == Wear.Lunar && a.Attachments.Helmet.Enabled && k.LunarHelmet is { } h)
                SuitLamps.Note(_eva, h.Transform, __instance.HideHead, viewport);
        }
        catch (Exception ex) { _lampsFailed = true; Log.Error("suits: the helmet lamps stopped", ex); }
    }
    private static bool _lampsFailed;

    private sealed class RoughUntil { public double At = double.NegativeInfinity; }
    private static readonly ConditionalWeakTable<Vehicle, RoughUntil> Roughs = new();

    /// <summary>Engines lit, or falling through air: helmets on, and for 20 s more.</summary>
    private static bool Rough(IVASeat seat)
    {
        if (seat.Parent?.FullPart?.Tree?.OwningVehicle is not Vehicle v) return false;
        RoughUntil r = Roughs.GetValue(v, static _ => new RoughUntil());
        double now = KsaBridge.Now;
        if (r.At > now + 60) r.At = double.NegativeInfinity;                 // an older save loaded
        if (VehicleControl.EngineOn(v) && VehicleControl.Throttle(v) > 0 || InAir(v)) r.At = now + 20;
        return now < r.At;
    }

    private static bool InAir(Vehicle v)
    {
        var p = KsaBridge.Planet(v.Orbit.Parent);
        return p.HasAtmosphere && !KsaBridge.OnGround(v) && KsaBridge.Capture(v).Position.Length - p.Radius < Math.Min(p.AtmosphereHeight, 100_000);
    }

    // ------------------------------------------------------------------ dressing
    private static void Load()
    {
        _loaded = true;
        _cabin = LoadBody("KJ_Suit_dragon");
        _lunar = LoadBody("KJ_Suit_lunar");
        foreach (string s in new[] { "KJ_Suit_dragon_Helmet", "KJ_Suit_lunar_Helmet", "KJ_Suit_lunar_Pack" }) Anchors.Add(Solid(s));
        foreach (string s in new[] { "KJ_Suit_dragon_Visor", "KJ_Suit_lunar_Visor" }) Anchors.Add(Glass(s));
        Log.Info("suits: cabin and lunar suits loaded");
    }

    private static Body LoadBody(string id)
    {
        SuperMeshRenderSystem s = Program.Instance.SuperMeshRenderSystem;
        GltfPbrAssetRef g = Program.Instance.CharacterRenderSystem._meshRenderSystem.GltfSystemSkinned.GetOrLoad(id);
        var mesh = g.Meshes[0];
        return new Body
        {
            Colour = s.PassBucketSystem.RegisterMesh(mesh, s.GetColourPassRenderer(s.MeshRendererSkinnedPbr, s.MeshRendererSkinnedPrePass, isOpaque: true)),
            Mesh = mesh,
            Depth = s.PassBucketSystem.RegisterMesh(mesh, s.ShadowPassRendererSkinned),
            Material = g.Materials[g.MaterialIndices[0]].Handle,
        };
    }

    internal static StaticMeshRenderable Solid(string id)
    {
        SuperMeshRenderSystem s = Program.Instance.SuperMeshRenderSystem;
        return new StaticMeshRenderable(s.MeshRendererStaticPbr, id, s.MeshRendererStaticPrePass);
    }

    internal static StaticMeshRenderable Glass(string id) =>
        new(Program.Instance.CharacterRenderResources.GlassRenderer, id, Program.Instance.SuperMeshRenderSystem.MeshRendererStaticTransparentPrePass, isOpaque: false) { CastShadows = false };

    private static Kit Measure(CharacterAvatar a)
    {
        AnimatedRenderable m = a.Core.CharacterModel;
        var k = new Kit { Chest = m.Skeleton.BoneNames?.IndexOf("Chest_M") ?? -1 };
        if (a.Core.SuitMeshIndices.Count == 1) k.Mesh = a.Core.SuitMeshIndices[0];
        if (k.Mesh < 0 || k.Mesh >= m.ColourMeshBucketHandles.Length || k.Chest < 0 || m.Skeleton.BoneCount != 242 || a.Attachments.Helmet.HelmetMesh == null || a.Attachments.Helmet.VisorMesh == null)
        {
            k.Bad = true;
            Log.Warn($"suits: '{a.Name}' is not KSA's usual kitten ({m.Skeleton.BoneCount} bones, suit mesh {k.Mesh}): it keeps its own suit");
            return k;
        }
        k.Colour = m.ColourMeshBucketHandles[k.Mesh];
        k.Depth = m.DepthMeshBucketHandles[k.Mesh];
        if (m.RaytracedMeshBucketHandles.Length != 0) k.Raytraced = m.RaytracedMeshBucketHandles[k.Mesh];
        k.Material = _materials!(m)[k.Mesh];
        k.Helmet = a.Attachments.Helmet.HelmetMesh;
        k.Visor = a.Attachments.Helmet.VisorMesh;
        k.HelmetAt = a.Attachments.Helmet.HelmetTransform;
        k.VisorAt = a.Attachments.Helmet.VisorTransform;
        if (a.Attachments.Mmu.MmuMesh is { } mmu) for (int i = 0; i < mmu.ColourMeshBucketHandles.Length; i++) mmu.MaskedMeshIndices.Add(in i);
        m.AnimProcessors.Add(k.Arms = new SuitArms(m.Skeleton));
        return k;
    }

    /// <summary>KSA's handles are only set aside (still registered), so putting them back leaves the kitten as KSA made it.</summary>
    private static void Dress(CharacterAvatar a, Kit k, Wear w)
    {
        AnimatedRenderable m = a.Core.CharacterModel;
        Body? b = w == Wear.Cabin ? _cabin : w == Wear.Kitten ? null : _lunar;
        m.ColourMeshBucketHandles[k.Mesh] = b?.Colour ?? k.Colour;
        m.DepthMeshBucketHandles[k.Mesh] = b?.Depth ?? k.Depth;
        if (m.RaytracedMeshBucketHandles.Length != 0)
        {
            SuperMeshRenderSystem s = Program.Instance.SuperMeshRenderSystem;
            if (b != null && b.Raytraced == null && s.MeshRendererSkinnedPbrRaytraced is { } rt) b.Raytraced = s.PassBucketSystem.RegisterMesh(b.Mesh, s.GetSinglePassRenderer(MeshPass.MainOpaque, rt));
            m.RaytracedMeshBucketHandles[k.Mesh] = b?.Raytraced ?? k.Raytraced;
        }
        _materials!(m)[k.Mesh] = b?.Material ?? k.Material;

        ref CharacterAvatar.Helmet h = ref a.Attachments.Helmet;
        if (w == Wear.Kitten) { h.HelmetMesh = k.Helmet; h.VisorMesh = k.Visor; h.HelmetTransform = k.HelmetAt; h.VisorTransform = k.VisorAt; }
        else
        {
            if (w == Wear.Cabin) { h.HelmetMesh = k.CabinHelmet ??= Solid("KJ_Suit_dragon_Helmet"); h.VisorMesh = k.CabinVisor ??= Glass("KJ_Suit_dragon_Visor"); }
            else { h.HelmetMesh = k.LunarHelmet ??= Solid("KJ_Suit_lunar_Helmet"); h.VisorMesh = k.LunarVisor ??= Glass("KJ_Suit_lunar_Visor"); }
            h.HelmetTransform = h.VisorTransform = float4x4.Identity;        // the exporter wrote them on the bone
        }

        List<CharacterAvatar.CosmeticAttachment> l = a.Attachments.CosmeticAttachments;
        if (k.Pack != null) l.RemoveAll(c => ReferenceEquals(c.Mesh, k.Pack));
        if (w == Wear.Lunar) l.Add(new CharacterAvatar.CosmeticAttachment { Mesh = k.Pack ??= Solid("KJ_Suit_lunar_Pack"), SocketIndex = k.Chest, Transform = float4x4.Identity });
        if (a.Attachments.Mmu.MmuMesh is { } mmu) mmu.HideMaskedMeshes = w != Wear.Kitten;
        k.On = w;
    }

    private static void DisposePrefix(CharacterAvatar __instance)
    {
        try
        {
            if (!Kits.TryGetValue(__instance, out Kit? k) || k.Bad) return;
            Dress(__instance, k, Wear.Kitten);
            foreach (StaticMeshRenderable? s in new[] { k.CabinHelmet, k.CabinVisor, k.LunarHelmet, k.LunarVisor, k.Pack }) s?.Dispose();
            k.CabinHelmet = k.CabinVisor = k.LunarHelmet = k.LunarVisor = k.Pack = null;
            Kits.Remove(__instance);
        }
        catch (Exception ex) { Log.Error("suits: taking one off", ex); }
    }

    /// <summary>For the bench: what this kitten has on.</summary>
    public static string Wearing(KittenRenderable? r) => r != null && _avatar?.Invoke(r) is { } a && Kits.TryGetValue(a, out Kit? k) ? k.Bad ? "bad" : k.On.ToString() : "nothing of ours";
}
