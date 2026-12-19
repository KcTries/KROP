using HarmonyLib;
using UnityEngine;

namespace QOL_Realisim_Fixes.Patches
{
    // ParticleEffectManager.PrefabEffect.Play() is the single choke point
    // for every bullet impact effect (ground/armor/water/self-destruct --
    // see BulletSim.cs's TrajectoryTrace, which calls it for all four via
    // Gun.ImpactEffectsPrefabs) as well as any other pooled prefab effect
    // in the game that carries its own AudioSource. The visual burst (the
    // pooled GameObject's transform/particle systems) stays instant, same
    // as a muzzle flash -- only the impact's sound gets delayed.
    //
    // This PrefabEffect instance is POOLED and reused for many unrelated
    // impacts over its lifetime, so its own AudioSource can't be reused as
    // a delayed-playback target the way SoundPropagation.ScheduleDelayedOneShot
    // already handles for gunfire -- it clones a disposable temp AudioSource
    // per event instead, which sidesteps that pooling problem for free.
    [HarmonyPatch(typeof(ParticleEffectManager.PrefabEffect), "Play")]
    internal static class ImpactEffectPlayPatch
    {
        // Performance bug, found and fixed via real [PerfSummary] log data
        // (pendingOneShots climbing into the thousands, Tick() cost rising
        // from ~0.001ms to 20+ms, during heavy sustained automatic gunfire)
        // -- this is the exact same uncapped-object-creation-storm root
        // cause BulletCrackPatch's own crack triggering already hit and
        // fixed (a CIWS-style rotary cannon logging ~2700 qualifying rounds
        // in 10 seconds), just on the impact side instead of the near-miss
        // crack side, and never caught at the time since this file wasn't
        // touched by that investigation. Every bullet impact (ground/armor/
        // water/self-destruct, from every gun in the game) was
        // unconditionally creating its own brand-new GameObject+AudioSource
        // +2 filter components with zero rate limiting -- a rotary cannon
        // or CIWS firing hundreds of rounds/second into water or a target
        // could schedule hundreds of these per second, and several firing
        // at once (a missile-swarm engagement, say) compounds directly.
        // Capped the same way, at a looser rate than cracks since impact
        // sound is more central to combat feedback than the subtler crack
        // effect -- a dense stream of impacts also physically blurs into
        // one continuous sound in reality anyway, same reasoning as the
        // crack cap. The visual effect (particles) is completely unaffected
        // either way; only the delayed-sound scheduling is skipped when
        // throttled.
        private const float MinImpactIntervalSeconds = 1f / 30f;
        private static float _lastGlobalImpactTime = float.NegativeInfinity;

        // Since 0.35 an impact prefab no longer carries one AudioSource the
        // effect plays directly -- its sound comes from RandomSound
        // component(s) on the prefab root, each picking a random clip,
        // pitch and volume (plus optional one-shot layers) every Play().
        // Their fields are all private, so they're read here and the same
        // picks are made, then each picked clip is scheduled through the
        // delayed path instead of RandomSound.Play()'s instant one.
        private static readonly AccessTools.FieldRef<RandomSound, AudioSource> SourceRef =
            AccessTools.FieldRefAccess<RandomSound, AudioSource>("source");
        private static readonly AccessTools.FieldRef<RandomSound, AudioClip[]> ClipsRef =
            AccessTools.FieldRefAccess<RandomSound, AudioClip[]>("clips");
        private static readonly AccessTools.FieldRef<RandomSound, AudioClip[]> OneShotClipsRef =
            AccessTools.FieldRefAccess<RandomSound, AudioClip[]>("oneShotClips");
        private static readonly AccessTools.FieldRef<RandomSound, Vector2> PitchRangeRef =
            AccessTools.FieldRefAccess<RandomSound, Vector2>("pitchRange");
        private static readonly AccessTools.FieldRef<RandomSound, Vector2> VolumeRangeRef =
            AccessTools.FieldRefAccess<RandomSound, Vector2>("volumeRange");
        private static readonly AccessTools.FieldRef<RandomSound, float> OneShotVolumeScaleRef =
            AccessTools.FieldRefAccess<RandomSound, float>("oneShotVolumeScale");

        private static bool Prefix(ParticleEffectManager.PrefabEffect __instance, Vector3 position, Quaternion rotation)
        {
            if (__instance.gameObject == null)
            {
                return false;
            }

            __instance.gameObject.transform.position = position;
            __instance.gameObject.transform.rotation = rotation;
            __instance.gameObject.SetActive(true);

            float now = Time.timeSinceLevelLoad;
            if (__instance.sounds != null && __instance.sounds.Length > 0
                && now - _lastGlobalImpactTime >= MinImpactIntervalSeconds)
            {
                _lastGlobalImpactTime = now;
                // A shell hitting your own airframe should sound muffled by
                // however much fuselage stands between the hit and the
                // cockpit -- a canopy strike is basically right next to your
                // head, a tail strike isn't. Only resolved (and only matters)
                // for hits confirmed to be on the local player's own
                // aircraft; everything else keeps the normal distance/
                // cockpit cutoff untouched.
                float? ownHitDistance = SoundPropagation.TryGetOwnAirframeHitDistance(position, out float distanceToCockpit)
                    ? (float?)distanceToCockpit
                    : null;

                foreach (RandomSound sound in __instance.sounds)
                {
                    if (sound != null)
                    {
                        ScheduleRandomSound(sound, position, ownHitDistance);
                    }
                }
            }

            for (int i = 0; i < __instance.systems.Length; i++)
            {
                __instance.systems[i].Play(withChildren: true);
            }

            return false;
        }

        // Same picks RandomSound.Play() makes: one clip from `clips`, and one
        // extra layer from `oneShotClips` (scaled by oneShotVolumeScale) if
        // it has any. The pooled source is only the settings template --
        // ScheduleDelayedOneShot copies its pitch/volume onto a disposable
        // clone -- so the picks are written onto it just long enough to be
        // copied, then put back.
        private static void ScheduleRandomSound(RandomSound sound, Vector3 position, float? ownHitDistance)
        {
            AudioSource template = SourceRef(sound);
            if (template == null)
            {
                return;
            }

            Vector2 pitchRange = PitchRangeRef(sound);
            Vector2 volumeRange = VolumeRangeRef(sound);
            float originalPitch = template.pitch;
            float originalVolume = template.volume;

            AudioClip[] clips = ClipsRef(sound);
            if (clips != null && clips.Length > 0)
            {
                template.pitch = Random.Range(pitchRange.x, pitchRange.y);
                template.volume = Random.Range(volumeRange.x, volumeRange.y);
                SoundPropagation.ScheduleDelayedOneShot(
                    template, clips[Random.Range(0, clips.Length)], position,
                    ownHitDistanceToCockpitMeters: ownHitDistance);
            }

            AudioClip[] oneShotClips = OneShotClipsRef(sound);
            if (oneShotClips != null && oneShotClips.Length > 0)
            {
                template.pitch = originalPitch;
                template.volume = OneShotVolumeScaleRef(sound) * Random.Range(volumeRange.x, volumeRange.y);
                SoundPropagation.ScheduleDelayedOneShot(
                    template, oneShotClips[Random.Range(0, oneShotClips.Length)], position,
                    ownHitDistanceToCockpitMeters: ownHitDistance);
            }

            template.pitch = originalPitch;
            template.volume = originalVolume;
        }
    }
}
