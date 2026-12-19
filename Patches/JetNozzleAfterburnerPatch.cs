using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace QOL_Realisim_Fixes.Patches
{
    // JetNozzle.Afterburner is a PRIVATE class nested inside a PUBLIC class
    // (same situation as SonicBoomManager.ManagedSonicBoom) -- can't be
    // named with typeof(), so it's resolved via AccessTools.Inner and
    // patched manually from Plugin.Awake() instead of the normal
    // [HarmonyPatch(Type, string)] attribute.
    //
    // Since 0.35 each afterburner has two loops: `source` (the close-range
    // roar, swapped to an interior clip in cockpit view) and
    // `distantSource` (the far-field version, faded in with Lerp beyond
    // ~1 km). Run() handles both, including the "afterburner off" path that
    // zeroes and disables them without reaching Audio(), so it's wrapped as
    // a whole: EngineLoopCapture restores both volumes before it and delays
    // whatever it set after. (JetNozzle itself no longer has a thrust loop
    // of its own -- JetNozzle.AudioEffects() now only computes camFacing.)
    internal static class JetNozzleAfterburnerPatch
    {
        internal static void ApplyManualPatch(Harmony harmony)
        {
            Type afterburnerType = AccessTools.Inner(typeof(JetNozzle), "Afterburner");
            MethodInfo runMethod = AccessTools.Method(afterburnerType, "Run");
            harmony.Patch(
                runMethod,
                prefix: new HarmonyMethod(typeof(JetNozzleAfterburnerPatch), nameof(Prefix)),
                postfix: new HarmonyMethod(typeof(JetNozzleAfterburnerPatch), nameof(Postfix)));
        }

        private static void Prefix(AudioSource ___source, AudioSource ___distantSource)
        {
            EngineLoopCapture.Restore(___source);
            EngineLoopCapture.Restore(___distantSource);
        }

        private static void Postfix(object __instance, AudioSource ___source, AudioSource ___distantSource)
        {
            AudioSource[] siblings = EngineAudioConfig.DelayEnabled.Value
                ? null
                : EngineLoopCapture.Siblings(__instance, ___source, ___distantSource);
            EngineLoopCapture.Capture(___source, vanillaInterior: true, siblings);
            EngineLoopCapture.Capture(___distantSource, vanillaInterior: false, siblings);
        }
    }
}
