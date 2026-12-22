using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace QOL_Realisim_Fixes.Patches
{
    // Vanilla LandingGear kicks up dust from its first wheel's own
    // ParticleSystem (private field `dust`) while rolling on terrain -- it
    // only ever Play()s off tarmac. Registering it as a Kopp-Etchells dust
    // source lets e.g. the Cricket's nose-wheel dust spark its propeller.
    //
    // Sparking follows the last state seen while the dust was playing, so
    // particles still hanging in the air after it stops keep counting; snow
    // is excluded the same way rotor-wash dust is.
    [HarmonyPatch(typeof(LandingGear), "Awake")]
    internal static class WheelDustRegisterPatch
    {
        internal sealed class WheelDustState
        {
            public KeDustSource Source;
            public float NextCheck;
        }

        internal static readonly ConditionalWeakTable<LandingGear, WheelDustState> States =
            new ConditionalWeakTable<LandingGear, WheelDustState>();

        private static void Postfix(LandingGear __instance, ParticleSystem ___dust)
        {
            if (GameManager.IsHeadless || ___dust == null)
            {
                return;
            }
            States.Remove(__instance);
            States.Add(__instance, new WheelDustState { Source = RotorcraftEffects.AddDustSource(___dust) });
        }
    }

    [HarmonyPatch(typeof(LandingGear), "FixedUpdate")]
    internal static class WheelDustSparkingPatch
    {
        private const float CheckIntervalSeconds = 0.5f;

        private static void Postfix(LandingGear __instance, ParticleSystem ___dust)
        {
            if (___dust == null || !WheelDustRegisterPatch.States.TryGetValue(__instance, out WheelDustRegisterPatch.WheelDustState state))
            {
                return;
            }
            if (Time.time < state.NextCheck || !___dust.isPlaying)
            {
                return;
            }
            state.NextCheck = Time.time + CheckIntervalSeconds;
            state.Source.Sparking = SnowSurface.SampleBelow(___dust.transform.position).Snow < 0.5f;
        }
    }
}
