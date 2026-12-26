using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;
using RenderCore;
using RenderCore.Animation;

namespace KittenJeb.Game.Sci;

/// <summary>
/// The kittens' arms for the science kit (user 12-14: "el kitten coger el objeto con los brazos"): an animation processor of our own in each
/// kitten's CharacterModel (KSA runs them after its walk / idle animation, before skinning) that bends each arm with two-bone IK so the hand
/// reaches a target given in the kitten's frame (feet, X right, Y facing, Z up, metres) - the sides of a box in its arms, the cart's handle, a
/// tool's grip, a knob of an instrument - and turns the hand to point where the grip wants. Blends in and out over a quarter of a second.
/// The kitten skeleton (Content/Core/Characters/Kitten/KSA_Cat.gltf): Shoulder_L/R - Elbow_L/R - Wrist_L/R - MiddleFinger1_L/R.
/// </summary>
internal static class SciArms
{
    /// <summary>A pose wanted this frame: hand targets (null: that arm free), where each hand points, the elbows' pull.</summary>
    public sealed class Goal
    {
        public double3? L, R;
        public double3 DirL = new(0, 1, 0), DirR = new(0, 1, 0);
        public ulong Frame;
    }

    /// <summary>The kitten's measured arm (its frame, metres): shoulders and reach (shoulder to wrist, straight).</summary>
    public sealed class Dims
    {
        public double3 ShoulderL = new(-0.16, 0, 0.72), ShoulderR = new(0.16, 0, 0.72);
        public double Reach = 0.26, Hand = 0.12;
        public bool Measured;
        public double ShoulderZ => (ShoulderL.Z + ShoulderR.Z) / 2;
        public double HalfWidth => (ShoulderR.X - ShoulderL.X) / 2;
    }

    private static readonly Dictionary<string, Goal> Goals = new();
    private static readonly Dictionary<string, Dims> Measured = new();
    private static readonly ConditionalWeakTable<KittenRenderable, Proc> Attached = new();
    private static AccessTools.FieldRef<KittenRenderable, CharacterAvatar>? _avatar;
    private static bool _failed;

    public static Dims DimsOf(KittenEva k) => Measured.TryGetValue(k.Id, out Dims? d) ? d : new Dims();

    /// <summary>Ask for a pose this frame (call every frame while it holds; with none for a few frames the arms go back to the animation).</summary>
    public static void Set(KittenEva k, double3? left, double3? right, double3? dirL = null, double3? dirR = null)
    {
        Ensure(k);
        if (!Goals.TryGetValue(k.Id, out Goal? g)) Goals[k.Id] = g = new Goal();
        g.L = left;
        g.R = right;
        g.DirL = dirL ?? new double3(0, 1, 0);
        g.DirR = dirR ?? new double3(0, 1, 0);
        g.Frame = Program.FrameNumber;
    }

    /// <summary>Our processor in this kitten's model (once per renderable: KSA makes a new one when the kitten changes).</summary>
    public static void Ensure(KittenEva k) => Ensure(k.Renderable, k.Id);

    /// <summary>The same for a kitten that is only drawn (the farm's: LabFx.DrawKitten).</summary>
    public static void Set(Base.ScienceLab.Sci k, double3? left, double3? right)
    {
        if (k.Renderable is not KittenRenderable r) return;
        string id = "drawn " + RuntimeHelpers.GetHashCode(k);
        Ensure(r, id);
        if (!Goals.TryGetValue(id, out Goal? g)) Goals[id] = g = new Goal();
        g.L = left; g.R = right;
        g.DirL = g.DirR = new double3(0, 1, 0);
        g.Frame = Program.FrameNumber;
    }

    private static void Ensure(KittenRenderable r, string id)
    {
        if (_failed) return;
        try
        {
            if (r == null || Attached.TryGetValue(r, out _)) return;
            _avatar ??= AccessTools.FieldRefAccess<KittenRenderable, CharacterAvatar>("_characterAvatar");
            CharacterAvatar av = _avatar(r);
            if (av == null) return;
            AnimatedRenderable model = av.Core.CharacterModel;
            var p = new Proc(id, av.Core.Scale, model);
            if (!p.Ok) { Attached.Add(r, p); Log.Warn($"science arms: '{id}': arm bones not found - no arm poses"); return; }
            model.AnimProcessors.Add(p);
            Attached.Add(r, p);
            Log.Info($"science arms: '{id}' ready (scale {av.Core.Scale})");
        }
        catch (Exception ex) { _failed = true; Log.Error("science arms: could not attach", ex); }
    }

    // ------------------------------------------------------------------ the processor
    private sealed class Proc : IAnimProcessor
    {
        private readonly string _id;
        private readonly float4x4 _m2b, _b2m;            // the model's frame to the kitten body's (KittenRenderable.ModelToBodyMatrix) and back
        private readonly floatQuat _r2b;                  // our kitten frame to the body's
        private readonly int _sL, _eL, _wL, _fL, _sR, _eR, _wR, _fR;
        private float _wgtL, _wgtR;
        private float3 _tL, _tR, _dL, _dR;
        public readonly bool Ok;

        public float Priority => 10f;
        public bool ShouldUpdate { get; set; } = true;
        public bool CanCacheAnimation => false;

        public Proc(string id, float scale, AnimatedRenderable model)
        {
            _id = id;
            _m2b = float4x4.CreateScale(scale) * float4x4.CreateRotationX(-MathF.PI / 2) * float4x4.CreateRotationZ(-MathF.PI / 2);
            float4x4.Invert(_m2b, out _b2m);
            _r2b = floatQuat.Pack(SciFrames.RobotToBody);
            List<string>? names = model.Skeleton.BoneNames;
            int F(string n) => names == null ? -1 : names.IndexOf(n);
            _sL = F("Shoulder_L"); _eL = F("Elbow_L"); _wL = F("Wrist_L"); _fL = F("MiddleFinger1_L");
            _sR = F("Shoulder_R"); _eR = F("Elbow_R"); _wR = F("Wrist_R"); _fR = F("MiddleFinger1_R");
            Ok = _sL >= 0 && _eL >= 0 && _wL >= 0 && _sR >= 0 && _eR >= 0 && _wR >= 0;
        }

        private float3 ToModel(double3 robot) => float3.Transform(float3.Transform(float3.Pack(in robot), _r2b), _b2m);
        private float3 DirToModel(double3 robot) => float3.Normalize(float3.TransformNormal(float3.Transform(float3.Pack(in robot), _r2b), _b2m));
        private double3 ToRobot(float3 model)
        {
            float3 body = float3.Transform(model, _m2b);
            return double3.Unpack(in body).Transform(SciFrames.RobotToBody.Inverse());
        }

        public void UpdateLocalPose(float4x4 transform, Skeleton skeleton, Span<TransformTRS> localPose, float dt) { }

        public void UpdateSkeleton(float4x4 transform, Skeleton sk, float dt)
        {
            if (!Ok) return;
            try
            {
                Span<float4x4> w = sk.WorldTransforms;
                // measure the arms (once, in the animation's own pose: the shoulders don't move much)
                if (!Measured.TryGetValue(_id, out Dims? d) || !d.Measured)
                {
                    d = new Dims
                    {
                        ShoulderL = ToRobot(w[_sL].Translation), ShoulderR = ToRobot(w[_sR].Translation),
                        Reach = (ToRobot(w[_eR].Translation) - ToRobot(w[_sR].Translation)).Length() + (ToRobot(w[_wR].Translation) - ToRobot(w[_eR].Translation)).Length(),
                        Hand = _fR >= 0 ? (ToRobot(w[_fR].Translation) - ToRobot(w[_wR].Translation)).Length() : 0.1,
                        Measured = true,
                    };
                    Measured[_id] = d;
                    Log.Info($"science arms: '{_id}': shoulders at {d.ShoulderZ:0.00} m, {2 * d.HalfWidth:0.00} m apart, reach {d.Reach:0.00} m + hand {d.Hand:0.00} m");
                }
                Goals.TryGetValue(_id, out Goal? g);
                bool live = g != null && Program.FrameNumber - g.Frame <= 2;
                float k = Math.Min(1f, dt * 6f);
                _wgtL += ((live && g!.L != null ? 1f : 0f) - _wgtL) * k;
                _wgtR += ((live && g!.R != null ? 1f : 0f) - _wgtR) * k;
                if (live && g!.L is double3 l) { _tL = ToModel(l); _dL = DirToModel(g.DirL); }
                if (live && g!.R is double3 r) { _tR = ToModel(r); _dR = DirToModel(g.DirR); }
                // the elbows pull out, down and a little back
                if (_wgtL > 0.01f) Arm(sk, _sL, _eL, _wL, _fL, _tL, DirToModel(new double3(-0.7, -0.35, -0.6)), _dL, _wgtL);
                if (_wgtR > 0.01f) Arm(sk, _sR, _eR, _wR, _fR, _tR, DirToModel(new double3(0.7, -0.35, -0.6)), _dR, _wgtR);
            }
            catch (Exception ex) { Log.Debug($"science arms: {ex.Message}"); }
        }

        private static void Arm(Skeleton sk, int s, int e, int wr, int f, float3 target, float3 pole, float3 handDir, float weight)
        {
            Span<float4x4> w = sk.WorldTransforms;
            float3 S = w[s].Translation, E = w[e].Translation, W = w[wr].Translation;
            float3 T = float3.Lerp(W, target, weight);
            float a = (E - S).Length(), b = (W - E).Length();
            if (a < 1e-5f || b < 1e-5f) return;
            float3 st = T - S;
            float dist = Math.Clamp(st.Length(), Math.Abs(a - b) + 1e-4f, (a + b) * 0.999f);
            float3 dir = float3.Normalize(st);
            float cosA = Math.Clamp((a * a + dist * dist - b * b) / (2 * a * dist), -1f, 1f);
            float sinA = MathF.Sqrt(1 - cosA * cosA);
            float3 bend = pole - dir * float3.Dot(pole, dir);
            if (bend.Length() < 1e-5f) bend = (E - S) - dir * float3.Dot(E - S, dir);
            if (bend.Length() < 1e-6f) return;
            bend = float3.Normalize(bend);
            float3 E2 = S + dir * (a * cosA) + bend * (a * sinA);
            Rotate(sk, s, S, FromTo(E - S, E2 - S));
            w = sk.WorldTransforms;
            float3 E1 = w[e].Translation, W1 = w[wr].Translation;
            float3 T1 = S + dir * dist;
            Rotate(sk, e, E1, FromTo(W1 - E1, T1 - E1));
            if (f >= 0)
            {
                w = sk.WorldTransforms;
                float3 Wn = w[wr].Translation, Fn = w[f].Translation;
                float3 want = float3.Normalize(float3.Lerp(float3.Normalize(Fn - Wn), handDir, weight));
                Rotate(sk, wr, Wn, FromTo(Fn - Wn, want));
            }
        }

        private static floatQuat FromTo(float3 a, float3 b)
        {
            float la = a.Length(), lb = b.Length();
            if (la < 1e-7f || lb < 1e-7f) return floatQuat.Identity;
            a /= la; b /= lb;
            float c = Math.Clamp(float3.Dot(a, b), -1f, 1f);
            float3 ax = float3.Cross(a, b);
            float s = ax.Length();
            if (s < 1e-6f) return floatQuat.Identity;
            return floatQuat.CreateFromAxisAngle(ax / s, MathF.Atan2(s, c));
        }

        /// <summary>Turn a bone (and so everything under it) about a point, in the model's frame.</summary>
        private static void Rotate(Skeleton sk, int idx, float3 pivot, floatQuat q)
        {
            Span<float4x4> w = sk.WorldTransforms;
            float4x4 turn = float4x4.CreateTranslation(-pivot) * float4x4.CreateFromQuaternion(q) * float4x4.CreateTranslation(pivot);
            float4x4 wn = w[idx] * turn;
            float4x4 parent = sk.GetParentTransform(idx);
            if (!float4x4.Invert(parent, out float4x4 inv)) return;
            sk.LocalTransforms[idx] = wn * inv;
            sk.UpdateWorldTransforms(idx);
        }
    }
}
