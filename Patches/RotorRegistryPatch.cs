using HarmonyLib;

namespace QOL_Realisim_Fixes.Patches
{
    // Every rotor the game builds registers itself with RotorcraftEffects:
    // helicopter main/tandem rotors (RotorShaft) and propellers
    // (ConstantSpeedProp -- the tilt-rotor's four, but also fixed-wing
    // props, which RotorcraftEffects filters out by axis orientation).
    [HarmonyPatch(typeof(RotorShaft), "Awake")]
    internal static class RotorShaftRegistryPatch
    {
        private static void Postfix(RotorShaft __instance)
        {
            RotorcraftEffects.Register(__instance);
        }
    }

    // Contra-rotating prop-fans (A-19 Brawler) -- Kopp-Etchells only.
    [HarmonyPatch(typeof(PropFan), "Awake")]
    internal static class PropFanRegistryPatch
    {
        private static void Postfix(PropFan __instance)
        {
            RotorcraftEffects.Register(__instance);
        }
    }

    [HarmonyPatch(typeof(ConstantSpeedProp), "Awake")]
    internal static class PropRegistryPatch
    {
        private static void Postfix(ConstantSpeedProp __instance)
        {
            RotorcraftEffects.Register(__instance);
        }
    }
}
