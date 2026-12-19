using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace QOL_Realisim_Fixes
{
    // One shared path for every continuously-driven engine loop since the
    // 0.35 engine audio rework (turbine spool/intake, afterburner near/
    // distant, props, fans, and Aircraft's own intake/exhaust/distant
    // sources). Vanilla now keeps all of these playing from spawn and just
    // writes volume/pitch/enabled every frame, so instead of re-deriving each
    // class's formulas, the vanilla method runs untouched and this captures
    // what it set:
    //
    //   Prefix  -> Restore(): puts back the volume vanilla set last frame
    //              (the real source was silenced after capture), so vanilla
    //              code that smooths from its own previous value -- the
    //              distant sources all Lerp toward their target -- still
    //              sees the right starting point.
    //   Postfix -> Capture(): records that frame's volume/pitch/position
    //              into SoundPropagation's delayed engine clone (keyed by the
    //              AudioSource itself), then silences the real source.
    //
    // A disabled/stopped source records as silent, so a near/distant hand-off
    // (vanilla swaps sources at fixed distance bands) fades out on the old
    // clone after its own delay while the new one fades in after its own --
    // SoundPropagation drops a clone once it's silent and caught up, and
    // never creates one for a source that's silent to begin with.
    //
    // The local aircraft's own engines while vanilla is playing its
    // cockpit-interior clips (0.35's SetCockpitSounds) are left completely
    // alone: those clips are already the game's own designed "heard from
    // inside" sound, propagation delay is ~0 at that distance, and running
    // them through the cockpit filter again would muffle them twice.
    internal static class EngineLoopCapture
    {
        private sealed class LoopState
        {
            public float IntendedVolume;
            public bool Captured;
        }

        private sealed class OwnerBox
        {
            public Aircraft Aircraft;
        }

        private static readonly ConditionalWeakTable<AudioSource, LoopState> _loops =
            new ConditionalWeakTable<AudioSource, LoopState>();
        private static readonly ConditionalWeakTable<AudioSource, OwnerBox> _owners =
            new ConditionalWeakTable<AudioSource, OwnerBox>();
        private static readonly ConditionalWeakTable<object, AudioSource[]> _siblingSets =
            new ConditionalWeakTable<object, AudioSource[]>();

        private static readonly AccessTools.FieldRef<Aircraft, bool> UsingCockpitSoundsRef =
            AccessTools.FieldRefAccess<Aircraft, bool>("usingCockpitSounds");

        private static int _localCheckFrame = -1;
        private static Aircraft _localInteriorAircraft;

        internal static void Restore(AudioSource source)
        {
            if (source != null && _loops.TryGetValue(source, out LoopState state) && state.Captured)
            {
                source.volume = state.IntendedVolume;
            }
        }

        // vanillaInterior: this source is one vanilla swaps to an interior
        // clip in cockpit view. siblings/cockpitMuffleMultiplier only matter
        // with Engine Sound Propagation off, where the real source is
        // filtered in place instead (see ApplyCockpitOnlyLowpass).
        internal static void Capture(
            AudioSource source, bool vanillaInterior, AudioSource[] siblings = null, float cockpitMuffleMultiplier = 1f)
        {
            if (source == null)
            {
                return;
            }
            LoopState state = _loops.GetOrCreateValue(source);

            if (vanillaInterior && IsLocalInteriorSound(source))
            {
                state.Captured = false;
                SoundPropagation.ReleaseEngine(source);
                return;
            }

            if (!EngineAudioConfig.DelayEnabled.Value)
            {
                state.Captured = false;
                SoundPropagation.ApplyCockpitOnlyLowpass(source, siblings, cockpitMuffleMultiplier);
                return;
            }

            float audibleVolume = source.isActiveAndEnabled && source.isPlaying ? source.volume : 0f;
            state.IntendedVolume = source.volume;
            state.Captured = true;
            SoundPropagation.RecordEngineSample(
                source, source, source.pitch, audibleVolume, source.transform.position, source.dopplerLevel);
            source.volume = 0f;
        }

        // Fixed sibling set per engine instance, built once.
        internal static AudioSource[] Siblings(object key, AudioSource a, AudioSource b)
        {
            if (!_siblingSets.TryGetValue(key, out AudioSource[] set))
            {
                set = new[] { a, b };
                _siblingSets.Add(key, set);
            }
            return set;
        }

        // Every AudioSource sharing this one's GameObject, built once -- for
        // hosts like a turboprop's, where the turbine and prop share an
        // object and each must accept the other for the in-place filter to
        // apply at all.
        internal static AudioSource[] GameObjectSiblings(AudioSource source)
        {
            if (!_siblingSets.TryGetValue(source, out AudioSource[] set))
            {
                set = source.gameObject.GetComponents<AudioSource>();
                _siblingSets.Add(source, set);
            }
            return set;
        }

        private static bool IsLocalInteriorSound(AudioSource source)
        {
            if (_localCheckFrame != Time.frameCount)
            {
                _localCheckFrame = Time.frameCount;
                _localInteriorAircraft = GameManager.GetLocalAircraft(out Aircraft local)
                    && local != null && UsingCockpitSoundsRef(local)
                    ? local
                    : null;
            }
            if (_localInteriorAircraft == null)
            {
                return false;
            }
            OwnerBox owner = _owners.GetValue(source, s => new OwnerBox { Aircraft = s.GetComponentInParent<Aircraft>(true) });
            return owner.Aircraft == _localInteriorAircraft;
        }
    }
}
