using HarmonyLib;
using UnityEngine;

namespace QOL_Realisim_Fixes.Patches
{
    // Since 0.35 Turbofan.Animate() (called from Update) drives two loops that play from spawn:
    // turbineSpoolAudio (the RPM spool -- swapped to an interior clip in
    // cockpit view) and turbineIntakeAudio (intake roar, scaled by how much
    // the camera faces the intake; disabled in cockpit view). Vanilla's own
    // formulas run untouched; EngineLoopCapture delays whatever they set.
    // Animate() runs every frame, so both sources are sampled continuously.
    [HarmonyPatch(typeof(Turbofan), "Animate")]
    internal static class TurbofanAnimatePatch
    {
        private static void Prefix(AudioSource ___turbineSpoolAudio, AudioSource ___turbineIntakeAudio)
        {
            EngineLoopCapture.Restore(___turbineSpoolAudio);
            EngineLoopCapture.Restore(___turbineIntakeAudio);
        }

        private static void Postfix(Turbofan __instance, AudioSource ___turbineSpoolAudio, AudioSource ___turbineIntakeAudio)
        {
            AudioSource[] siblings = EngineAudioConfig.DelayEnabled.Value
                ? null
                : EngineLoopCapture.Siblings(__instance, ___turbineSpoolAudio, ___turbineIntakeAudio);
            EngineLoopCapture.Capture(___turbineSpoolAudio, vanillaInterior: true, siblings);
            EngineLoopCapture.Capture(___turbineIntakeAudio, vanillaInterior: false, siblings);
        }
    }
}
