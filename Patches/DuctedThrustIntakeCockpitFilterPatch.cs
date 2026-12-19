using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace QOL_Realisim_Fixes.Patches
{
    // DuctedThrustSystem (the Medusa's ducted lift/bypass system) drives
    // each intake door's intakeSound -- the bypass air rushing in while
    // the doors are open at low speed -- from its own Update(), and nothing
    // else in this mod ever filtered it. Same direct-on-real-source path as
    // tire noise/airbrake: it's outside air, so full cockpit-filter
    // strength. The nozzle swivel motors it also drives (SwivelTransform.
    // swivelAudio) get the same filter at the reduced Internal Mechanical
    // strength, like bay doors -- a moving part on the aircraft itself.
    // (They used to ride along on the old JetNozzle thrust loop's filter,
    // which no longer exists since 0.35.)
    //
    // IntakeDoor is a private nested class, so the sources are pulled out
    // by reflection once per DuctedThrustSystem and cached.
    [HarmonyPatch(typeof(DuctedThrustSystem), "Update")]
    internal static class DuctedThrustIntakeCockpitFilterPatch
    {
        private static readonly FieldInfo IntakeDoorsField = AccessTools.Field(typeof(DuctedThrustSystem), "intakeDoors");
        private static readonly FieldInfo IntakeSoundField =
            AccessTools.Field(AccessTools.Inner(typeof(DuctedThrustSystem), "IntakeDoor"), "intakeSound");
        private static readonly FieldInfo SwivelTransformsField = AccessTools.Field(typeof(DuctedThrustSystem), "swivelTransforms");
        private static readonly FieldInfo SwivelAudioField =
            AccessTools.Field(AccessTools.Inner(typeof(DuctedThrustSystem), "SwivelTransform"), "swivelAudio");
        private static readonly ConditionalWeakTable<DuctedThrustSystem, AudioSource[]> SwivelSounds =
            new ConditionalWeakTable<DuctedThrustSystem, AudioSource[]>();

        private static readonly ConditionalWeakTable<DuctedThrustSystem, AudioSource[]> IntakeSounds =
            new ConditionalWeakTable<DuctedThrustSystem, AudioSource[]>();

        private static void Postfix(DuctedThrustSystem __instance)
        {
            if (!IntakeSounds.TryGetValue(__instance, out AudioSource[] sources))
            {
                sources = CollectSources(__instance, IntakeDoorsField, IntakeSoundField);
                IntakeSounds.Add(__instance, sources);
            }
            for (int i = 0; i < sources.Length; i++)
            {
                SoundPropagation.ApplyCockpitOnlyLowpass(sources[i]);
            }

            if (!SwivelSounds.TryGetValue(__instance, out AudioSource[] swivels))
            {
                swivels = CollectSources(__instance, SwivelTransformsField, SwivelAudioField);
                SwivelSounds.Add(__instance, swivels);
            }
            for (int i = 0; i < swivels.Length; i++)
            {
                SoundPropagation.ApplyCockpitOnlyLowpass(
                    swivels[i], muffleMultiplier: CockpitLowpassConfig.InternalMechanicalMuffleMultiplier);
            }
        }

        private static AudioSource[] CollectSources(DuctedThrustSystem system, FieldInfo arrayField, FieldInfo sourceField)
        {
            List<AudioSource> sources = new List<AudioSource>();
            if (arrayField?.GetValue(system) is Array items && sourceField != null)
            {
                foreach (object item in items)
                {
                    if (item != null && sourceField.GetValue(item) is AudioSource source && source != null)
                    {
                        sources.Add(source);
                    }
                }
            }
            return sources.ToArray();
        }
    }
}
