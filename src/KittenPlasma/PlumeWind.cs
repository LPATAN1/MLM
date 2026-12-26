using System;
using KSA;

namespace KittenPlasma;

/// <summary>
/// A plume pointing into the wind (landing burns). KSA folds it 170 degrees back over itself where the air stops it, a clean umbrella; 12-24 user: "la llama se
/// pliega sobre si misma hacia fuera". Here it stays straight and ends sooner the faster the air comes, opening out and torn (the opening is in the shader).
/// Kept apart from the game's hooks: tools/plumelook compiles this same file.
/// </summary>
internal static class PlumeWind
{
    /// <summary>The same balance of pushes as ExhaustDeformation.ComputePlumeFold, before the shape is widened to a whole cluster.</summary>
    public static void Shorten(ref ExhaustInstance e, bool merged, float axialWindSpeed, float airDensity, float exitDensity)
    {
        float against = -axialWindSpeed;
        if (e.coreLength <= 0.001f || against <= 1f || airDensity <= 1e-12f) return;
        float push = MathF.Sqrt(exitDensity * e.exhaustSpeed * e.exhaustSpeed / (airDensity * against * against)), across = 2f * e.nozzleRadius;
        float end = MathF.Max(4.5f * push, merged ? 8f : 17f) * across;
        if (!(end < e.coreLength)) return;
        e.axialFadeOutStart = MathF.Min(e.axialFadeOutStart, 0.4f * end);
        e.axialFadeOutEnd = MathF.Min(e.axialFadeOutEnd, end);
        e.boundingLength = MathF.Min(e.boundingLength, end);
        if (e.visualExpansionLength >= e.boundingLength) e.visualExpansionLength = 0.5f * e.boundingLength;
    }
}
