using System;
using System.Collections.Generic;
using Brutal.Numerics;
using KSA;
using RenderCore;
using RenderCore.Animation;

namespace KittenJeb.Game;

/// <summary>
/// A kitten standing still in one of our suits lets its arms hang by its sides, elbows a little bent (user 12-26, from the photos of the real suits), instead of
/// KSA's arms held wide open. Only the turn of the arm and hand bones is changed, eased in and out; walking, ladders, flying and seats keep KSA's animation,
/// and the work poses of SciArms come after this one. The angles: tools/hls/blender/suit_arms.py.
/// </summary>
internal sealed class SuitArms : IAnimProcessor
{
    private readonly int[] _bones;
    private float _w;

    public bool Hang, InCabin;

    public float Priority => 3f;
    public bool ShouldUpdate { get; set; } = true;
    public bool CanCacheAnimation => false;

    public SuitArms(Skeleton sk)
    {
        List<string>? names = sk.BoneNames;
        _bones = new int[Cabin.Length];
        for (int i = 0; i < _bones.Length; i++) _bones[i] = names?.IndexOf(Cabin[i].Bone) ?? -1;
    }

    public void UpdateLocalPose(float4x4 transform, Skeleton skeleton, Span<TransformTRS> pose, float dt)
    {
        float step = Math.Clamp(dt, 0f, 0.1f) / 0.35f;
        _w = Hang ? Math.Min(1f, _w + step) : Math.Max(0f, _w - step);
        if (_w <= 0f) return;
        float t = _w * _w * (3f - 2f * _w);
        var to = InCabin ? Cabin : Lunar;
        for (int i = 0; i < _bones.Length; i++)
            if (_bones[i] >= 0 && _bones[i] < pose.Length) pose[_bones[i]].Rotation = floatQuat.Slerp(pose[_bones[i]].Rotation, to[i].Q, t);
    }

    public void UpdateSkeleton(float4x4 transform, Skeleton skeleton, float dt) { }

    private static readonly (string Bone, floatQuat Q)[] Cabin =
    {
        ("Shoulder_L", new floatQuat(-0.13204f, 0.44186f, 0.03939f, 0.88644f)),
        ("Elbow_L", new floatQuat(0.06579f, -0.01484f, 0.22550f, 0.97191f)),
        ("Wrist_L", new floatQuat(0.08300f, 0.14784f, -0.02470f, 0.98521f)),
        ("IndexFinger1_L", new floatQuat(-0.01451f, 0.23843f, 0.24238f, 0.94032f)),
        ("IndexFinger2_L", new floatQuat(0.14249f, 0.18182f, 0.09900f, 0.96791f)),
        ("MiddleFinger1_L", new floatQuat(0.03517f, 0.34842f, -0.02427f, 0.93637f)),
        ("MiddleFinger2_L", new floatQuat(0.03158f, 0.22732f, -0.00120f, 0.97331f)),
        ("PinkyFinger1_L", new floatQuat(0.12597f, 0.29500f, -0.05544f, 0.94554f)),
        ("PinkyFinger2_L", new floatQuat(0.00615f, 0.13257f, -0.03013f, 0.99070f)),
        ("Shoulder_R", new floatQuat(-0.13204f, 0.44186f, 0.03939f, 0.88644f)),
        ("Elbow_R", new floatQuat(0.06579f, -0.01484f, 0.22550f, 0.97191f)),
        ("Wrist_R", new floatQuat(0.08300f, 0.14784f, -0.02470f, 0.98521f)),
        ("IndexFinger1_R", new floatQuat(-0.01451f, 0.23843f, 0.24238f, 0.94032f)),
        ("IndexFinger2_R", new floatQuat(0.14249f, 0.18182f, 0.09900f, 0.96791f)),
        ("MiddleFinger1_R", new floatQuat(0.03517f, 0.34842f, -0.02427f, 0.93637f)),
        ("MiddleFinger2_R", new floatQuat(0.03158f, 0.22732f, -0.00120f, 0.97331f)),
        ("PinkyFinger1_R", new floatQuat(0.12597f, 0.29500f, -0.05544f, 0.94553f)),
        ("PinkyFinger2_R", new floatQuat(0.00615f, 0.13257f, -0.03013f, 0.99070f)),
    };
    private static readonly (string Bone, floatQuat Q)[] Lunar =
    {
        ("Shoulder_L", new floatQuat(-0.12867f, 0.38664f, 0.04097f, 0.91229f)),
        ("Elbow_L", new floatQuat(0.10164f, -0.01699f, 0.24557f, 0.96389f)),
        ("Wrist_L", new floatQuat(0.09842f, 0.16238f, -0.03426f, 0.98121f)),
        ("IndexFinger1_L", new floatQuat(-0.00628f, 0.23376f, 0.23212f, 0.94416f)),
        ("IndexFinger2_L", new floatQuat(0.15087f, 0.17535f, 0.08917f, 0.96879f)),
        ("MiddleFinger1_L", new floatQuat(0.04566f, 0.34486f, -0.03357f, 0.93694f)),
        ("MiddleFinger2_L", new floatQuat(0.04412f, 0.22420f, -0.00769f, 0.97352f)),
        ("PinkyFinger1_L", new floatQuat(0.13881f, 0.29371f, -0.06176f, 0.94375f)),
        ("PinkyFinger2_L", new floatQuat(0.01965f, 0.13096f, -0.03510f, 0.99058f)),
        ("Shoulder_R", new floatQuat(-0.12867f, 0.38664f, 0.04097f, 0.91229f)),
        ("Elbow_R", new floatQuat(0.10164f, -0.01699f, 0.24557f, 0.96389f)),
        ("Wrist_R", new floatQuat(0.09842f, 0.16238f, -0.03426f, 0.98121f)),
        ("IndexFinger1_R", new floatQuat(-0.00628f, 0.23376f, 0.23212f, 0.94416f)),
        ("IndexFinger2_R", new floatQuat(0.15087f, 0.17535f, 0.08917f, 0.96879f)),
        ("MiddleFinger1_R", new floatQuat(0.04566f, 0.34486f, -0.03357f, 0.93694f)),
        ("MiddleFinger2_R", new floatQuat(0.04412f, 0.22420f, -0.00769f, 0.97352f)),
        ("PinkyFinger1_R", new floatQuat(0.13881f, 0.29371f, -0.06176f, 0.94374f)),
        ("PinkyFinger2_R", new floatQuat(0.01965f, 0.13096f, -0.03510f, 0.99058f)),
    };
}
