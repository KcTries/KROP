using HarmonyLib;
using UnityEngine;

namespace QOL_Realisim_Fixes.Patches
{
    // ConstantSpeedProp.PropAnimate() runs every frame from Update() and mixes
    // prop-disc blur/blade rotation with propAudio's pitch/volume (it
    // disables the source beyond ~2 km or below 1 RPM). Vanilla runs
    // untouched; EngineLoopCapture delays whatever it set. propAudio swaps
    // to an interior clip in cockpit view, so it's left to vanilla for the
    // local aircraft then.
    //
    // On a turboprop, propAudio commonly shares its GameObject with the
    // TurbineEngine's turbineAudio -- each must accept the other as a
    // sibling, or ApplyCockpitOnlyLowpass's cross-contamination guard skips
    // filtering both (only matters with Engine Sound Propagation off).
    [HarmonyPatch(typeof(ConstantSpeedProp), "PropAnimate")]
    internal static class ConstantSpeedPropAnimatePatch
    {
        private static void Prefix(AudioSource ___propAudio)
        {
            EngineLoopCapture.Restore(___propAudio);
        }

        private static void Postfix(AudioSource ___propAudio)
        {
            if (___propAudio == null)
            {
                return;
            }
            AudioSource[] siblings = EngineAudioConfig.DelayEnabled.Value
                ? null
                : EngineLoopCapture.GameObjectSiblings(___propAudio);
            EngineLoopCapture.Capture(___propAudio, vanillaInterior: true, siblings);
        }
    }
}
