using HarmonyLib;
using UnityEngine;

namespace QOL_Realisim_Fixes.Patches
{
    // New in 0.35: Aircraft.UpdateAudio() (every FixedUpdate) drives
    // aircraft-level engine sound on top of each engine's own loops --
    //   jets ("directional audio"): turbineAirAudio (swapped to an interior
    //     clip in cockpit view), intakeAirAudio/exhaustAirMinAudio/
    //     exhaustAirMaxAudio within ~1 km, and intakeAirDistantAudio/
    //     exhaustAirDistantAudio (Lerp-faded) out to ~8 km;
    //   everything else: a single distantAudio (Lerp-faded) out to ~8 km.
    // The distant ones are how far-off aircraft are heard at all now, so
    // they're exactly the sounds that need the speed-of-sound delay most.
    // Fields an aircraft doesn't use are simply null, which Capture skips.
    [HarmonyPatch(typeof(Aircraft), nameof(Aircraft.UpdateAudio))]
    internal static class AircraftEngineAudioPatch
    {
        private static void Prefix(
            AudioSource ___turbineAirAudio, AudioSource ___intakeAirAudio, AudioSource ___intakeAirDistantAudio,
            AudioSource ___exhaustAirMinAudio, AudioSource ___exhaustAirMaxAudio, AudioSource ___exhaustAirDistantAudio,
            AudioSource ___distantAudio)
        {
            EngineLoopCapture.Restore(___turbineAirAudio);
            EngineLoopCapture.Restore(___intakeAirAudio);
            EngineLoopCapture.Restore(___intakeAirDistantAudio);
            EngineLoopCapture.Restore(___exhaustAirMinAudio);
            EngineLoopCapture.Restore(___exhaustAirMaxAudio);
            EngineLoopCapture.Restore(___exhaustAirDistantAudio);
            EngineLoopCapture.Restore(___distantAudio);
        }

        private static void Postfix(
            AudioSource ___turbineAirAudio, AudioSource ___intakeAirAudio, AudioSource ___intakeAirDistantAudio,
            AudioSource ___exhaustAirMinAudio, AudioSource ___exhaustAirMaxAudio, AudioSource ___exhaustAirDistantAudio,
            AudioSource ___distantAudio)
        {
            EngineLoopCapture.Capture(___turbineAirAudio, vanillaInterior: true);
            EngineLoopCapture.Capture(___intakeAirAudio, vanillaInterior: false);
            EngineLoopCapture.Capture(___intakeAirDistantAudio, vanillaInterior: false);
            EngineLoopCapture.Capture(___exhaustAirMinAudio, vanillaInterior: false);
            EngineLoopCapture.Capture(___exhaustAirMaxAudio, vanillaInterior: false);
            EngineLoopCapture.Capture(___exhaustAirDistantAudio, vanillaInterior: false);
            EngineLoopCapture.Capture(___distantAudio, vanillaInterior: false);
        }
    }
}
