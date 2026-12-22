using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace QOL_Realisim_Fixes.Patches
{
    // Vanilla rotor wash (Downwash -- both helicopters and the quad tilt-
    // rotor) re-checks the surface under the rotors every 0.5s and then
    // calls UpdateSystems(hitWater, hitGround, opacity), which re-tints its
    // dust systems with the prefab's tan dust colour times opacity.
    //
    // This postfix runs right after that:
    //  - over snowy ground (SnowSurface, sampled at the same point the dust
    //    is centred on) it swaps the tan for snow white, keeping vanilla's
    //    alpha/opacity exactly;
    //  - it records each Downwash's latest surface state, which the
    //    Kopp-Etchells effect uses as "this rotorcraft is in its own dust
    //    cloud" (RotorcraftEffects).
    [HarmonyPatch(typeof(Downwash), "UpdateSystems")]
    internal static class DownwashSurfacePatch
    {
        internal sealed class SurfaceState
        {
            public bool HitGround;
            public bool HitWater;
            public float Opacity;
            public float Snow;
            public float UpdatedAt = -100f;
            // Dust is being kicked up from the game's terrain (not a runway,
            // road, building or deck).
            public bool OverTerrain;
            // Kopp-Etchells: this wash's dust can make rotors spark.
            public KeDustSource[] DustSources;
        }

        // Same white as Air Wake's snow, a touch less blue so it doesn't
        // glow against the vanilla dust material's lighting.
        private static readonly Color SnowDust = new Color(0.93f, 0.95f, 0.98f, 1f);

        private static readonly ConditionalWeakTable<Downwash, SurfaceState> _states =
            new ConditionalWeakTable<Downwash, SurfaceState>();

        // Downwash -> its rotorcraft. The Downwash object isn't reliably
        // under the aircraft's hierarchy, so map it through its own field.
        private static readonly ConditionalWeakTable<Unit, Downwash> _byAircraft =
            new ConditionalWeakTable<Unit, Downwash>();

        // Instance IDs of the vanilla dust / water-spray particle systems:
        // rotor-wash-on-smoke leaves these alone (they're already the wash).
        private static readonly HashSet<int> _ownSystemIds = new HashSet<int>();

        private static readonly AccessTools.FieldRef<Downwash, Unit> AircraftRef =
            AccessTools.FieldRefAccess<Downwash, Unit>("aircraft");
        private static readonly AccessTools.FieldRef<Downwash, ParticleSystem[]> DustSystemsRef =
            AccessTools.FieldRefAccess<Downwash, ParticleSystem[]>("dustSystems");
        private static readonly AccessTools.FieldRef<Downwash, ParticleSystem[]> WaterSystemsRef =
            AccessTools.FieldRefAccess<Downwash, ParticleSystem[]>("waterSystems");

        private static readonly AccessTools.FieldRef<Downwash, GlobalPosition> PositionTargetRef =
            AccessTools.FieldRefAccess<Downwash, GlobalPosition>("positionTarget");
        private static readonly AccessTools.FieldRef<Downwash, ParticleSystem.MainModule[]> DustMainsRef =
            AccessTools.FieldRefAccess<Downwash, ParticleSystem.MainModule[]>("dustMains");
        private static readonly AccessTools.FieldRef<Downwash, Color> DustColorRef =
            AccessTools.FieldRefAccess<Downwash, Color>("dustColor");

        internal static SurfaceState GetState(Downwash downwash)
        {
            return downwash != null && _states.TryGetValue(downwash, out SurfaceState state) ? state : null;
        }

        internal static Downwash FindFor(Unit aircraft)
        {
            return aircraft != null && _byAircraft.TryGetValue(aircraft, out Downwash downwash) && downwash != null ? downwash : null;
        }

        internal static bool IsVanillaWashSystem(ParticleSystem system)
        {
            return _ownSystemIds.Contains(system.GetInstanceID());
        }

        private static void Register(Downwash downwash, SurfaceState state)
        {
            Unit aircraft = AircraftRef(downwash);
            if (aircraft != null)
            {
                _byAircraft.Remove(aircraft);
                _byAircraft.Add(aircraft, downwash);
            }
            ParticleSystem[] dust = DustSystemsRef(downwash);
            AddIds(dust);
            List<KeDustSource> sources = new List<KeDustSource>();
            if (dust != null)
            {
                for (int i = 0; i < dust.Length; i++)
                {
                    if (dust[i] != null)
                    {
                        sources.Add(RotorcraftEffects.AddDustSource(dust[i]));
                    }
                }
            }
            state.DustSources = sources.ToArray();
            AddIds(WaterSystemsRef(downwash));
            if (VerboseLoggingConfig.Enabled.Value)
            {
                SoundPropagation.Log.LogInfo(
                    $"[KoppEtchellsDiag] Downwash registered for '{(aircraft != null ? aircraft.name : "null")}'.");
            }
        }

        private static void SetSparking(SurfaceState state, bool sparking)
        {
            if (state.DustSources == null)
            {
                return;
            }
            for (int i = 0; i < state.DustSources.Length; i++)
            {
                state.DustSources[i].Sparking = sparking;
            }
        }

        private static void AddIds(ParticleSystem[] systems)
        {
            if (systems == null)
            {
                return;
            }
            for (int i = 0; i < systems.Length; i++)
            {
                if (systems[i] != null)
                {
                    _ownSystemIds.Add(systems[i].GetInstanceID());
                }
            }
        }

        private static void Postfix(Downwash __instance, bool hitWater, bool hitGround, float opacity)
        {
            if (GameManager.IsHeadless || __instance == null)
            {
                return;
            }
            if (!_states.TryGetValue(__instance, out SurfaceState state))
            {
                state = new SurfaceState();
                _states.Add(__instance, state);
                Register(__instance, state);
            }
            state.HitGround = hitGround;
            state.HitWater = hitWater;
            state.Opacity = opacity;
            state.UpdatedAt = Time.time;
            state.Snow = 0f;
            state.OverTerrain = false;
            SetSparking(state, false);

            if (!hitGround)
            {
                return;
            }

            Vector3 dustCentre = PositionTargetRef(__instance).ToLocalPosition();
            SnowSurface.Sample sample = SnowSurface.SampleBelow(dustCentre);
            state.Snow = sample.Snow;
            state.OverTerrain = Physics.Raycast(dustCentre + Vector3.up * 30f, Vector3.down, out RaycastHit hit, 120f, PhysicsLayers.StaticsMask)
                && GameAssets.i != null && hit.collider.sharedMaterial == GameAssets.i.terrainMaterial;
            SetSparking(state, state.OverTerrain && sample.Snow < 0.5f);

            if (VerboseLoggingConfig.Enabled.Value && sample.OnTile)
            {
                SoundPropagation.Log.LogInfo(
                    $"[SnowDiag] Downwash '{__instance.name}' mask={sample.Mask:F3} level={sample.Level:F2} snow={sample.Snow:F2} opacity={opacity:F2}");
            }

            if (!RotorcraftEffectsConfig.SnowSpray.Value || sample.Snow <= 0.01f)
            {
                return;
            }

            Color dust = DustColorRef(__instance);
            Color rgb = Color.Lerp(dust, SnowDust, sample.Snow);
            ParticleSystem.MinMaxGradient tint =
                new ParticleSystem.MinMaxGradient(new Color(rgb.r, rgb.g, rgb.b, dust.a * opacity));
            ParticleSystem.MainModule[] mains = DustMainsRef(__instance);
            for (int i = 0; i < mains.Length; i++)
            {
                mains[i].startColor = tint;
            }
        }
    }
}
