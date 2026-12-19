using HarmonyLib;
using UnityEngine;

namespace QOL_Realisim_Fixes.Patches
{
    // TurbineEngine.Animate(bool running) runs every frame from Update() and
    // sets turbineAudio's pitch/volume (or disables it beyond ~1 km, where
    // Aircraft's own distant source takes over -- see
    // AircraftEngineAudioPatch). Vanilla's formula runs untouched;
    // EngineLoopCapture delays whatever it set. TurbineEngine has no
    // interior clip of its own (its SetCockpitSounds is empty), so it's
    // never exempt from the cockpit filter.
    //
    // On helicopters (Ibis/Chicane/Knockout), this turbine hum reaches the
    // cabin much more directly than a fixed-wing jet's sealed canopy allows
    // -- GetHelicopterTurbineMuffleMultiplier() halves the cockpit filter's
    // effect specifically for this sound when the local player is seated in
    // one of those three, while their rotor/fan/mechanical sounds keep the
    // normal filter (see AirframeCockpitOpenings.GetTurbineMuffleMultiplier).
    //
    // On a turboprop, turbineAudio commonly shares its GameObject with the
    // ConstantSpeedProp's propAudio -- each must be an accepted sibling of
    // the other, or ApplyCockpitOnlyLowpass's cross-contamination guard
    // skips filtering both (reported symptom: turboprop whine staying
    // unmuffled in the cockpit).
    [HarmonyPatch(typeof(TurbineEngine), "Animate")]
    internal static class TurbineEngineAnimatePatch
    {
        private static void Prefix(AudioSource ___turbineAudio)
        {
            EngineLoopCapture.Restore(___turbineAudio);
        }

        private static void Postfix(AudioSource ___turbineAudio)
        {
            if (___turbineAudio == null)
            {
                return;
            }
            AudioSource[] siblings = EngineAudioConfig.DelayEnabled.Value
                ? null
                : EngineLoopCapture.GameObjectSiblings(___turbineAudio);
            EngineLoopCapture.Capture(
                ___turbineAudio, vanillaInterior: false, siblings, SoundPropagation.GetHelicopterTurbineMuffleMultiplier());
        }
    }
}
