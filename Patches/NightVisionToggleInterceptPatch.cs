using HarmonyLib;

namespace QOL_Realisim_Fixes.Patches
{
    // NightVision.Toggle() (the method the "Night Vis" keybind calls) just
    // flips a private bool, which vanilla's own Update() picks up almost
    // immediately (within a frame). To get the exact choreography
    // requested -- the real NVG filter only switches while the screen is
    // ALREADY fully covered by the wipe animation, not the instant the
    // button is pressed -- this Prefix blocks the real toggle and hands
    // control to NightVisionTransitionOverlay instead, which calls back
    // into PerformRealToggle() once the cover animation has fully
    // obscured the screen.
    //
    // Toggle() is `public static`, operating on the NightVision.i
    // singleton -- Harmony's ___fieldName parameter injection only works
    // for instance-method patches (where `this` is implicit), so a static
    // method like this one reads the singleton's private field directly.
    // Since 0.35 there's no separate "selected" flag any more: NVG is on
    // exactly when its post-processing Volume is enabled. (A FieldRef, not
    // Traverse -- Traverse silently returns false for a missing field,
    // which is how the 0.35 rename went unnoticed; a FieldRef fails loudly
    // at load instead.)
    [HarmonyPatch(typeof(NightVision), "Toggle")]
    internal static class NightVisionToggleInterceptPatch
    {
        private static readonly AccessTools.FieldRef<NightVision, UnityEngine.Rendering.Volume> PostProcessingRef =
            AccessTools.FieldRefAccess<NightVision, UnityEngine.Rendering.Volume>("postProcessing");

        // True only while THIS class is re-invoking Toggle() itself (from
        // the animation's flip-point callback) -- lets that specific call
        // through instead of being intercepted again.
        private static bool _allowRealToggle;

        private static bool Prefix()
        {
            if (_allowRealToggle || !NightVisionConfig.TransitionAnimationEnabled.Value || NightVision.i == null)
            {
                return true;
            }
            if (NightVisionTransitionOverlay.IsBusy)
            {
                // Ignore rapid re-presses while a transition is already
                // playing rather than starting a second one mid-animation.
                return false;
            }

            UnityEngine.Rendering.Volume postProcessing = PostProcessingRef(NightVision.i);
            bool currentlyOn = postProcessing != null && postProcessing.enabled;
            bool entering = !currentlyOn;
            NightVisionTransitionOverlay.BeginTransition(entering, PerformRealToggle);
            return false;
        }

        private static void PerformRealToggle()
        {
            _allowRealToggle = true;
            NightVision.Toggle();
            _allowRealToggle = false;
        }
    }
}
