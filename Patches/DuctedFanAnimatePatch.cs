using HarmonyLib;
using UnityEngine;

namespace QOL_Realisim_Fixes.Patches
{
    // DuctedFan only calls its private Animate() (which sets fanSource's
    // pitch/volume) from Update() while the aircraft is within ~1 km; past
    // that vanilla just leaves the source at its last volume. Wrapping
    // Update() rather than Animate() keeps fanSource sampled every frame
    // either way, so the delayed clone follows the aircraft instead of
    // freezing at the last spot Animate() ran. fanSource swaps to an
    // interior clip in cockpit view, so it's left to vanilla for the local
    // aircraft then.
    [HarmonyPatch(typeof(DuctedFan), "Update")]
    internal static class DuctedFanAnimatePatch
    {
        private static void Prefix(AudioSource ___fanSource)
        {
            EngineLoopCapture.Restore(___fanSource);
        }

        private static void Postfix(AudioSource ___fanSource)
        {
            EngineLoopCapture.Capture(___fanSource, vanillaInterior: true);
        }
    }
}
