using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Rewired;

namespace QOL_Realisim_Fixes.Patches
{
    // PilotPlayerState.PlayerControls() is where the local player's
    // Countermeasures button becomes Aircraft.Countermeasures(true/false) --
    // the networked trigger. This swaps just that one
    // player.GetButton("Countermeasures") read (found by its string operand,
    // so "Next Countermeasure" and every other button are untouched) for
    // PeriodicCountermeasureControl's filter, which adds PCR's timed virtual
    // press and its manual-press lockouts. Everything after that read is
    // vanilla, so PCR behaves exactly like a held button, multiplayer
    // included.
    [HarmonyPatch(typeof(PilotPlayerState), "PlayerControls")]
    internal static class PcrCountermeasureInputPatch
    {
        private const string CountermeasuresAction = "Countermeasures";

        private static readonly MethodInfo GetButtonMethod =
            AccessTools.Method(typeof(Player), nameof(Player.GetButton), new[] { typeof(string) });
        private static readonly MethodInfo ReplacementMethod =
            AccessTools.Method(typeof(PcrCountermeasureInputPatch), nameof(GetCountermeasuresButton));

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            List<CodeInstruction> codes = new List<CodeInstruction>(instructions);
            int replaced = 0;
            for (int i = 1; i < codes.Count; i++)
            {
                if (codes[i].Calls(GetButtonMethod)
                    && codes[i - 1].opcode == System.Reflection.Emit.OpCodes.Ldstr
                    && (codes[i - 1].operand as string) == CountermeasuresAction)
                {
                    codes[i] = new CodeInstruction(System.Reflection.Emit.OpCodes.Call, ReplacementMethod)
                    {
                        labels = codes[i].labels,
                        blocks = codes[i].blocks,
                    };
                    replaced++;
                }
            }
            if (replaced != 1)
            {
                SoundPropagation.Log.LogWarning(
                    $"[PcrDiag] Expected exactly one GetButton(\"{CountermeasuresAction}\") in PilotPlayerState.PlayerControls, "
                    + $"found {replaced} -- PCR will not be able to dispense.");
            }
            return codes;
        }

        private static bool GetCountermeasuresButton(Player player, string actionName)
        {
            bool held = player.GetButton(actionName);
            return GameManager.GetLocalAircraft(out Aircraft aircraft) && aircraft != null
                ? PeriodicCountermeasureControl.FilterCountermeasureButton(aircraft, held)
                : held;
        }
    }
}
