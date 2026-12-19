using BepInEx.Configuration;
using HarmonyLib;
using Rewired;
using UnityEngine;

namespace QOL_Realisim_Fixes
{
    // "Periodic Countermeasure Release" (PCR): toggle automatic dispensing at
    // a configurable interval, instead of needing to physically hold the
    // button down.
    //
    // Purely an INPUT automation -- PCR "presses" the vanilla Countermeasures
    // button for you (see PcrCountermeasureInputPatch, which ORs PCR's
    // virtual press into the one place PilotPlayerState reads that button).
    // Everything downstream is the game's own path: Aircraft.Countermeasures()
    // is networked (the server owns the trigger and fires the real,
    // missile-decoying flares), and each ejector's own ejectionInterval, ammo
    // count and rearm requests all apply exactly as for a held button. (An
    // earlier version called the ejector's Fire() directly -- in multiplayer
    // that only spawned flares on the local client, which the server never
    // knew about.)
    //
    // Each period, the button is held just long enough for the configured
    // number of releases at that ejector's own interval. Because vanilla's
    // trigger always fires whatever is *selected*, PCR is locked to the
    // countermeasure that was selected when it was turned on, and pauses
    // while something else (e.g. the jammer) is selected -- resuming when the
    // player switches back. While PCR is running on the selected item, a
    // manual press of that same item is ignored (PCR owns it), and holding
    // the PCR Modifier always suppresses the manual press, since that press
    // is half of the toggle combo.
    //
    // Toggles: two native Controls-menu actions in the "Flight" category (see
    // PcrToggleActionPatch) -- "Toggle PCR" (single key) and "PCR Modifier"
    // (held with the vanilla Countermeasures button). Both ship unbound.
    //
    // Won't turn on while the Radar Jammer is selected -- PCR is for flares.
    internal static class PeriodicCountermeasureControl
    {
        private const float MinPeriodSeconds = 0.05f;

        private static ConfigEntry<float> _periodSeconds;
        private static ConfigEntry<int> _releasesPerInterval;
        private static bool _driverEnsured;

        private static Aircraft _pcrAircraft;
        private static byte _pcrStationIndex;
        private static Countermeasure _pcrTarget;
        private static float _nextPulseTime;
        private static float _pulseEndTime;

        private static readonly AccessTools.FieldRef<FlareEjector, float> FlareEjectionIntervalRef =
            AccessTools.FieldRefAccess<FlareEjector, float>("ejectionInterval");
        private static readonly AccessTools.FieldRef<ChaffEjector, float> ChaffEjectionIntervalRef =
            AccessTools.FieldRefAccess<ChaffEjector, float>("ejectionInterval");

        // True while PCR is on for this aircraft AND its locked item is the
        // current selection -- drives the HUD "PCR" label and the manual-press
        // lockout. False while something else is selected (PCR is paused
        // then, and that item should show/behave normally).
        internal static bool ShouldOverrideActiveSelection(Aircraft aircraft)
        {
            return aircraft != null && _pcrAircraft == aircraft
                && aircraft.countermeasureManager != null
                && aircraft.countermeasureManager.activeIndex == _pcrStationIndex;
        }

        internal static bool IsModifierHeld()
        {
            Player playerInput = GameManager.playerInput;
            return playerInput != null && playerInput.GetButton(Patches.PcrToggleActionPatch.ModifierActionName);
        }

        // Called in place of PilotPlayerState's own
        // player.GetButton("Countermeasures") -- see the class header.
        internal static bool FilterCountermeasureButton(Aircraft aircraft, bool manuallyHeld)
        {
            bool ownsSelection = ShouldOverrideActiveSelection(aircraft);
            if (ownsSelection || IsModifierHeld())
            {
                manuallyHeld = false;
            }
            return manuallyHeld || (ownsSelection && Time.timeSinceLevelLoad < _pulseEndTime);
        }

        internal static void Initialize(ConfigFile config, GameObject pluginGameObject)
        {
            _periodSeconds = config.Bind(
                "Countermeasures",
                "Flare Release Period",
                1.0f,
                new ConfigDescription(
                    "Time between flare release when PCR is enabled.",
                    new AcceptableValueRange<float>(0.5f, 3.0f)));
            _releasesPerInterval = config.Bind(
                "Countermeasures",
                "Flare Releases Per Period",
                1,
                new ConfigDescription(
                    "Number of Countermeasure presses per-interval.",
                    new AcceptableValueRange<int>(1, 5)));

            EnsureDriver(pluginGameObject);
        }

        // pluginGameObject is the BepInEx plugin's own GameObject -- a
        // separately created, DontDestroyOnLoad'd one does not reliably
        // survive this game's early bootstrap.
        private static void EnsureDriver(GameObject pluginGameObject)
        {
            if (_driverEnsured)
            {
                return;
            }
            _driverEnsured = true;
            pluginGameObject.AddComponent<PeriodicCountermeasureDriver>();
        }

        // Called on mission/scene teardown so nothing holds references into
        // the mission that just ended.
        internal static void ClearAll()
        {
            TurnOff();
        }

        internal static void Tick()
        {
            if (!GameManager.GetLocalAircraft(out Aircraft localAircraft) || localAircraft == null)
            {
                return;
            }

            Player playerInput = GameManager.playerInput;
            bool nativeActionPressed = playerInput != null && playerInput.GetButtonDown(Patches.PcrToggleActionPatch.ActionName);
            bool comboPressed = playerInput != null && IsModifierHeld() && playerInput.GetButtonDown("Countermeasures");
            if (nativeActionPressed || comboPressed)
            {
                if (VerboseLoggingConfig.Enabled.Value)
                {
                    SoundPropagation.Log.LogInfo(
                        $"[PcrDiag] Toggle triggered at t={Time.timeSinceLevelLoad:F2} (nativeAction={nativeActionPressed}, "
                        + $"modifierCombo={comboPressed})");
                }
                TogglePcr(localAircraft);
            }

            if (_pcrAircraft != null && _pcrAircraft != localAircraft)
            {
                TurnOff();
            }
            if (_pcrAircraft == null)
            {
                return;
            }
            if (_pcrTarget == null || _pcrTarget.ammo <= 0)
            {
                TurnOff();
                return;
            }

            // Paused while another item is selected; the schedule just
            // carries on so it resumes on its normal beat.
            if (Time.timeSinceLevelLoad >= _nextPulseTime)
            {
                float period = Mathf.Max(MinPeriodSeconds, _periodSeconds.Value);
                if (ShouldOverrideActiveSelection(localAircraft))
                {
                    _pulseEndTime = Time.timeSinceLevelLoad + ComputeHoldSeconds(period);
                }
                _nextPulseTime = Time.timeSinceLevelLoad + period;
            }
        }

        // Long enough for N releases at the ejector's own interval (the first
        // goes out on the first physics tick of the hold), plus a couple of
        // physics ticks of margin so a client's press/release -- which reach
        // the server as two ordered messages -- still spans the last one.
        // Capped below the period so consecutive pulses never merge.
        private static float ComputeHoldSeconds(float period)
        {
            int releases = Mathf.Clamp(_releasesPerInterval.Value, 1, 5);
            float hold = (releases - 1) * GetEjectionInterval(_pcrTarget) + 2.5f * Time.fixedDeltaTime;
            return Mathf.Min(hold, period * 0.9f);
        }

        private static float GetEjectionInterval(Countermeasure countermeasure)
        {
            if (countermeasure is FlareEjector flareEjector)
            {
                return FlareEjectionIntervalRef(flareEjector);
            }
            if (countermeasure is ChaffEjector chaffEjector)
            {
                return ChaffEjectionIntervalRef(chaffEjector);
            }
            return 0f;
        }

        private static void TogglePcr(Aircraft aircraft)
        {
            bool verbose = VerboseLoggingConfig.Enabled.Value;
            if (_pcrAircraft == aircraft)
            {
                if (verbose)
                {
                    SoundPropagation.Log.LogInfo($"[PcrDiag] PCR turned OFF for '{aircraft.name}' at t={Time.timeSinceLevelLoad:F2}");
                }
                TurnOff();
                aircraft.countermeasureManager.UpdateHUD();
                return;
            }

            CountermeasureManager manager = aircraft.countermeasureManager;
            Countermeasure target = manager != null ? manager.GetActiveCountermeasure() : null;
            if (target == null || !manager.activeIndex.HasValue || target is RadarJammer)
            {
                if (verbose)
                {
                    SoundPropagation.Log.LogInfo(
                        $"[PcrDiag] PCR toggle-on rejected for '{aircraft.name}' -- no dispensable countermeasure selected.");
                }
                return;
            }
            if (verbose)
            {
                SoundPropagation.Log.LogInfo(
                    $"[PcrDiag] PCR turned ON for '{aircraft.name}' at t={Time.timeSinceLevelLoad:F2}, "
                    + $"locked to '{target.displayName}' (station {manager.activeIndex.Value})");
            }
            _pcrAircraft = aircraft;
            _pcrStationIndex = manager.activeIndex.Value;
            _pcrTarget = target;
            _nextPulseTime = Time.timeSinceLevelLoad;
            _pulseEndTime = 0f;
            manager.UpdateHUD();
        }

        private static void TurnOff()
        {
            _pcrAircraft = null;
            _pcrTarget = null;
            _pulseEndTime = 0f;
        }
    }

    internal class PeriodicCountermeasureDriver : MonoBehaviour
    {
        private void Update()
        {
            PeriodicCountermeasureControl.Tick();
        }
    }
}
