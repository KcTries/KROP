using HarmonyLib;
using NuclearOption.PhysicalHUD;
using TMPro;

namespace QOL_Realisim_Fixes.Patches
{
    // The 0.35 Physical (3D) HUD has its own countermeasure readout that
    // never goes through CombatHUD.DisplayCountermeasures (see
    // CombatHudPcrLabelPatch for the classic HUD) -- it writes "FLARE" /
    // "JAMMER" into counterName once, whenever the selected item changes.
    // This swaps that label to "PCR" while PCR owns the selection, and back
    // to vanilla's "FLARE" when it stops.
    [HarmonyPatch(typeof(PhysicalCounterMeasureIndicator), nameof(PhysicalCounterMeasureIndicator.Refresh))]
    internal static class PhysicalHudPcrLabelPatch
    {
        private const string PcrLabel = "PCR";
        private const string FlareLabel = "FLARE";

        private static void Postfix(Aircraft ___aircraft, TextMeshPro ___counterName)
        {
            if (___counterName == null)
            {
                return;
            }
            bool pcr = PeriodicCountermeasureControl.ShouldOverrideActiveSelection(___aircraft);
            string current = ___counterName.text;
            if (pcr && current != PcrLabel)
            {
                ___counterName.text = PcrLabel;
            }
            else if (!pcr && current == PcrLabel)
            {
                ___counterName.text = FlareLabel;
            }
        }
    }
}
