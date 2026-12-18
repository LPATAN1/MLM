using System;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// old radial crossfeed in KSA. In the old part format a part attached to the SIDE of a tank draws from it (radial engines,
/// engines hung on a structural bay bolted to a tank...). KSA never moves propellant through a surface attachment:
/// the connection pairs a connector with the other part's body, and the body declares no BulkFluid capability, so
/// such engines see only the tanks on their own side and never ignite. Off by default (Config.RadialCrossfeed). This lets bulk propellant cross surface
/// attachments like the old part format does, except through decouplers (radial boosters keep their own propellant, as with the old part format's
/// crossfeed off) and decoupler joints. RCS service plumbing is untouched.
/// </summary>
internal static class RadialCrossfeed
{
    public static bool Hooked { get; private set; }

    private static Func<ResourceManager, ConnectorCapability>? _required;

    public static void Apply(Harmony harmony)
    {
        try
        {
            var m = AccessTools.Method(typeof(ResourceManager), "CanFlowAcross", new[] { typeof(Part.Connection), typeof(Part), typeof(Part) });
            var req = AccessTools.PropertyGetter(typeof(ResourceManager), "RequiredCapability");
            if (m == null || req == null)
            {
                Log.Warn("radial crossfeed: ResourceManager.CanFlowAcross not found - surface-mounted engines need fuel lines");
                return;
            }
            _required = rm => (ConnectorCapability)req.Invoke(rm, null)!;
            harmony.Patch(m, postfix: new HarmonyMethod(typeof(RadialCrossfeed), nameof(Postfix)));
            Hooked = true;
            Log.Info("radial crossfeed: active");
        }
        catch (Exception ex)
        {
            Log.Error("radial crossfeed: hook failed", ex);
        }
    }

    private static void Postfix(ResourceManager __instance, Part.Connection connection, Part from, Part to, ref bool __result)
    {
        if (__result || !Config.Current.RadialCrossfeed) return;
        try
        {
            if (_required == null || _required(__instance) != ConnectorCapability.BulkFluid) return;
            Part.Connection.IConnector a = connection.Connectors[0], b = connection.Connectors[1];
            // a surface attachment: one end is a connector, the other the host part's body
            Part.Connector? mount = a as Part.Connector ?? b as Part.Connector;
            bool bodyEnd = a is Part || b is Part;
            if (mount == null || !bodyEnd) return;
            if (connection.HasEitherCapability(ConnectorCapability.DecouplerJoint)) return;
            Part child = mount.Parent.FullPart;
            Part host = (a is Part pa ? pa : (Part)b).FullPart;
            if (child.SubtreeModules.Get<Decoupler>().Length > 0 || host.SubtreeModules.Get<Decoupler>().Length > 0) return;
            __result = true;
        }
        catch
        {
            // leave KSA's answer
        }
    }
}
