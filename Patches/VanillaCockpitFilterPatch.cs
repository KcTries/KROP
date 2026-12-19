using HarmonyLib;

namespace QOL_Realisim_Fixes.Patches
{
    // 0.35 added a cockpit muffle of its own: Aircraft.UpdateCanopyAudioFilter()
    // sets a lowpass (down to 8 kHz) plus a 30% volume cut on the whole
    // Effects mixer group while the camera is in the cockpit, eased off by
    // canopy opening and glass damage. With KROP's own "1st Person Audio
    // Filter" on, both would stack -- KROP's (stronger, per-source, already
    // canopy-aware) muffle plus vanilla's extra volume drop -- so while it's
    // on, vanilla's is held fully open and KROP's stays the only one. Turning
    // KROP's off hands cockpit muffling straight back to vanilla's.
    [HarmonyPatch(typeof(AudioMixerVolume), nameof(AudioMixerVolume.SetEffectsAudioFilterStrength))]
    internal static class VanillaCockpitFilterPatch
    {
        private const float OpenCutoffHz = 22000f;
        private const float OpenVolume = 1f;

        private static void Prefix(ref float cutoff, ref float volume)
        {
            if (CockpitLowpassConfig.Enabled.Value)
            {
                cutoff = OpenCutoffHz;
                volume = OpenVolume;
            }
        }

        // Re-applies straight away when the setting is flipped mid-flight,
        // rather than waiting for vanilla's next update (camera switch,
        // canopy movement, glass damage).
        internal static void OnSettingChanged()
        {
            if (SoundManager.i == null)
            {
                return;
            }
            if (CockpitLowpassConfig.Enabled.Value)
            {
                AudioMixerVolume.SetEffectsAudioFilterStrength(OpenCutoffHz, OpenVolume);
            }
            else if (GameManager.GetLocalAircraft(out Aircraft aircraft) && aircraft != null)
            {
                aircraft.UpdateCanopyAudioFilter();
            }
        }
    }
}
