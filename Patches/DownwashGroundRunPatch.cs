using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace QOL_Realisim_Fixes.Patches
{
    // Vanilla rotor/prop wash (Downwash) scales each source's dust by its
    // current thrust: strength = thrust / maxThrust, and nothing at all below
    // 10%. Sitting on the ground with the collective down, a rotor at full
    // RPM makes almost no thrust -- so no dust, even though a spinning rotor
    // on the ground blows plenty of it in reality.
    //
    // This replaces DownwashSource.GetSurfaceContact with the vanilla code
    // (unchanged: same casts, water/terrain checks and opacity falloff) except
    // that for rotors and propellers (RotorShaft, ConstantSpeedProp -- Ibis,
    // Chicane, Tarantula, Cricket) the strength is
    //     max(thrust / maxThrust, GroundRunStrength * smoothstep(rpm ratio))
    // i.e. it's driven by rotor RPM as well as thrust. Jet / fan downwash
    // sources keep vanilla behaviour.
    [HarmonyPatch]
    internal static class DownwashGroundRunPatch
    {
        // Dust strength a rotor at full RPM gives with zero thrust; vanilla
        // hover near the ground is ~0.5-0.7 opacity.
        private const float GroundRunStrength = 0.6f;
        private const float RpmStart = 0.3f;
        private const float RpmFull = 1f;

        private static readonly System.Type SourceType = AccessTools.Inner(typeof(Downwash), "DownwashSource");
        private static readonly FieldInfo ThrustSourceField = AccessTools.Field(SourceType, "thrustSource");
        private static readonly FieldInfo CastTransformField = AccessTools.Field(SourceType, "castTransform");
        private static readonly FieldInfo MaxThrustField = AccessTools.Field(SourceType, "maxThrust");

        private static MethodBase TargetMethod()
        {
            return AccessTools.Method(SourceType, "GetSurfaceContact");
        }

        private static bool Prefix(object __instance, float range, float radarAlt,
            out Vector3 contactPoint, out Vector3 contactNormal, out bool hitWater, out bool hitGround, out float opacity)
        {
            hitWater = false;
            hitGround = false;
            opacity = 0f;
            contactNormal = Vector3.up;
            contactPoint = Vector3.zero;

            IThrustSource thrustSource = ThrustSourceField.GetValue(__instance) as IThrustSource;
            Transform castTransform = CastTransformField.GetValue(__instance) as Transform;
            float maxThrust = (float)MaxThrustField.GetValue(__instance);
            if (thrustSource == null || castTransform == null)
            {
                // Something's off -- let vanilla handle (or throw) as usual.
                return true;
            }

            float strength = thrustSource.GetThrust() / maxThrust;
            if (RotorcraftEffectsConfig.GroundRunDust.Value)
            {
                strength = Mathf.Max(strength, GroundRunStrength * RpmFactor(thrustSource));
            }

            // ---- vanilla from here, with `strength` for thrust/maxThrust ----
            float reach = range * strength;
            contactPoint = castTransform.position - castTransform.forward * reach;
            if (!(strength > 0.1f) || !(radarAlt < reach) || !(castTransform.position.y > Datum.LocalSeaY))
            {
                return false;
            }
            if (Datum.WaterPlane().Raycast(new Ray(castTransform.position, -castTransform.forward), out float enter) && enter < reach && enter > 0f)
            {
                contactPoint = castTransform.position - enter * castTransform.forward;
                opacity = strength * (1f - Vector3.Distance(contactPoint, castTransform.position) / range);
                hitWater = true;
            }
            if (Physics.Linecast(castTransform.position, contactPoint, out RaycastHit hitInfo, (int)PhysicsLayers.StaticsMask | (int)PhysicsLayers.ShipsMask)
                && hitInfo.point.y > Datum.LocalSeaY - 0.1f)
            {
                contactPoint = hitInfo.point;
                contactNormal = hitInfo.normal;
                hitGround = hitInfo.collider.sharedMaterial == GameAssets.i.terrainMaterial;
                if (hitGround)
                {
                    opacity = strength * (1f - Vector3.Distance(contactPoint, castTransform.position) / range);
                }
                hitWater = false;
            }
            return false;
        }

        private static float RpmFactor(IThrustSource source)
        {
            float rpmRatio;
            if (source is RotorShaft shaft)
            {
                rpmRatio = shaft.GetRPMRatio();
            }
            else if (source is ConstantSpeedProp prop)
            {
                rpmRatio = prop.GetRPMRatio();
            }
            else
            {
                return 0f;
            }
            return Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(RpmStart, RpmFull, rpmRatio));
        }
    }
}
