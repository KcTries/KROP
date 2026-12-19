using HarmonyLib;
using UnityEngine;

namespace QOL_Realisim_Fixes.Patches
{
    // PropFan sets source.volume/.pitch inline at the end of FixedUpdate(),
    // mixed in with thrust/power physics, on every tick with no early exit
    // before them -- so a plain Prefix/Postfix around FixedUpdate() captures
    // it cleanly (this used to need a transpiler intercepting the two
    // setters; no longer necessary with EngineLoopCapture's restore/capture
    // pair). source swaps to an interior clip in cockpit view, so it's left
    // to vanilla for the local aircraft then.
    [HarmonyPatch(typeof(PropFan), "FixedUpdate")]
    internal static class PropFanFixedUpdatePatch
    {
        private static void Prefix(AudioSource ___source)
        {
            EngineLoopCapture.Restore(___source);
        }

        private static void Postfix(AudioSource ___source)
        {
            EngineLoopCapture.Capture(___source, vanillaInterior: true);
        }
    }
}
