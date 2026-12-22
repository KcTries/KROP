using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using QOL_Realisim_Fixes.Patches;
using UnityEngine;
using Object = UnityEngine.Object;
using Random = UnityEngine.Random;

namespace QOL_Realisim_Fixes
{
    // Rotor-disc effects for helicopters and tilt-rotors:
    //
    // 1. Rotor wash on smoke (20 Hz). Nearby world/custom-space smoke and
    //    steam particle systems -- fires, wrecks, gun muzzle smoke (the
    //    helicopters' own guns included), missile smoke and missile trail
    //    RIBBONS (a ribbon is threaded through its particles, so moving the
    //    particles bends and stretches it) -- are carried along by the
    //    rotor's wake (WashField: momentum-theory / Glauert induced
    //    velocity, wake tube skewed back with airspeed, wall jet where it
    //    meets the ground). Particle POSITIONS are stepped by the local air
    //    velocity, in C# on the real particle data (GetParticles/
    //    SetParticles) -- the systems' own drag/limit-velocity modules
    //    can't cancel a position step the way they cancel a velocity nudge.
    //
    // 2. Kopp-Etchells (every frame). Where a dust cloud (vanilla rotor/
    //    prop-wash dust of any aircraft, or KROP's Air Wake dust) actually
    //    overlaps the outer part of a spinning blade -- outer 25% on the
    //    Ibis/Chicane rotors, outer 5% on Tarantula/Cricket props and the
    //    A-19's prop-fans -- white specks and short streaks flash there,
    //    patchy and flickering, in the disc's own moving frame. Over bare
    //    terrain only (no runway, water or snow); dimmer in daylight.
    //
    // Rotors register from their Awake (RotorRegistryPatch). Propellers only
    // push smoke while their axis is within ~53 degrees of vertical, so a
    // fixed-wing prop never does, and a tilt-rotor only does in (near)
    // hover configuration.
    internal sealed class RotorcraftEffects : MonoBehaviour
    {
        private const float SmokeIntervalSeconds = 0.05f;
        private const float CandidateRefreshSeconds = 1f;
        private const float MaxEffectDistanceMeters = 3000f;
        private const float MinThrustNewtons = 2000f;
        private const float MinRpmRatio = 0.3f;
        private const float MinVerticalAxisDot = 0.6f;

        // Wash model.
        private const float FloorClearanceMeters = 0.3f;
        private const float ColumnLengthRadii = 8f;
        private const float ColumnFullStrengthRadii = 4f;
        // Suction region above the disc: up to 2.5 radii above, 2.5 radii out.
        private const float InflowLengthRadii = 2.5f;
        private const float InflowRadiusRadii = 2.5f;
        private const float GroundJetHeightRadii = 1.5f;
        private const float GroundJetReachRadii = 5f;
        private const float MaxInducedVelocity = 40f;
        private const int MaxParticlesPerSystem = 6000;

        // Kopp-Etchells.
        private const float KeMinRpmRatio = 0.7f;
        private const float KeFullRpmRatio = 0.95f;
        private const float KeMinOpacity = 0.05f;
        private const float KeMaxSnow = 0.5f;
        private const float KeStateMaxAgeSeconds = 1.5f;
        private const float KeSparksPerSecond = 2500f;
        private const float KeGlowPerSecond = 300f;
        private const float KeDaylightVisibility = 0.3f;
        private static readonly Color KeSpeckEmission = new Color(40f, 37f, 32f, 1f);
        private static readonly Color KeHaloEmission = new Color(2.5f, 2.4f, 2.1f, 1f);
        private const float KeRotorBand = 0.25f;
        private const float KePropBand = 0.05f;
        private const int KeDustBins = 48;
        private const float KeDustSampleSeconds = 0.2f;
        private const float KeDustMaxPuffMeters = 15f;
        // Added to every dust puff's radius: sparks start a little before
        // the visible cloud edge reaches the blades.
        private const float KeDustPaddingMeters = 2f;
        // Rotor-wash dust is drawn faint (alpha ~0.1-0.2); a few overlapping
        // puffs make a sector fully "in the dust".
        private const float KeDustAlphaGain = 3f;
        private const float KeStreakVelocityScale = 0.05f;
        private const int KeMaxSparks = 1500;
        private const int KeMaxGlow = 400;

        internal struct RotorDisc
        {
            public Component Key;
            public Aircraft Aircraft;
            public Vector3 Center;
            public Vector3 Up; // thrust direction (upward-ish)
            public float Radius;
            public float Thrust;
            public float Rpm;
            public float RpmRatio;
            public float SpinSign;
            // Kopp-Etchells: outer fraction of the blade that sparks.
            public float KeBand;
            // Only (near-)horizontal discs with real thrust push smoke.
            public bool WashCapable;
        }

        private sealed class PropFanInfo
        {
            public Transform[] Discs;
            public float[] Spin;
            public float Radius;
        }

        private sealed class DustMap
        {
            public float NextTime;
            public readonly float[] Bins = new float[KeDustBins];
            public readonly float[] Cumulative = new float[KeDustBins];
            public float Total;
            public float Coverage;
            public int Overlapping;
        }

        private sealed class CandidateSystem
        {
            public ParticleSystem System;
            public ParticleSystemRenderer Renderer;
        }

        private sealed class KeState
        {
            public Aircraft Aircraft;
            public Component Key;
            public GameObject Root;
            public ParticleSystem Sparks;
            public ParticleSystem Glow;
            public float SparkAccumulator;
            public float GlowAccumulator;
            public bool Active;
            public float Seed;
        }

        private static RotorcraftEffects _instance;
        private static readonly List<RotorShaft> _shafts = new List<RotorShaft>();
        private static readonly List<ConstantSpeedProp> _props = new List<ConstantSpeedProp>();
        private static readonly List<PropFan> _propFans = new List<PropFan>();
        private static readonly ConditionalWeakTable<PropFan, PropFanInfo> _propFanInfo =
            new ConditionalWeakTable<PropFan, PropFanInfo>();
        private static readonly ConditionalWeakTable<Component, DustMap> _dustMaps =
            new ConditionalWeakTable<Component, DustMap>();
        private static ParticleSystem.Particle[] _dustBuffer = new ParticleSystem.Particle[1024];
        private static readonly List<RotorDisc> _discs = new List<RotorDisc>();
        private static readonly List<CandidateSystem> _candidates = new List<CandidateSystem>();
        private static readonly List<KeState> _keStates = new List<KeState>();
        private static readonly Dictionary<Component, KeState> _keByRotor = new Dictionary<Component, KeState>();
        private static readonly ConditionalWeakTable<Component, StrongBox<float>> _radiusCache =
            new ConditionalWeakTable<Component, StrongBox<float>>();
        private static readonly ConditionalWeakTable<Component, StrongBox<float>> _spinCache =
            new ConditionalWeakTable<Component, StrongBox<float>>();

        private static ParticleSystem.Particle[] _buffer = new ParticleSystem.Particle[512];
        private static Material _sparksMaterial;
        private static Material _glowMaterial;
        private static bool _materialsSearched;

        private float _smokeTimer;
        private float _candidateTimer;
        private float _nextLogTime;

        private static readonly AccessTools.FieldRef<RotorShaft, Transform> HubRotatorRef =
            AccessTools.FieldRefAccess<RotorShaft, Transform>("hubRotator");
        private static readonly AccessTools.FieldRef<RotorShaft, float> ShaftBladeLengthRef =
            AccessTools.FieldRefAccess<RotorShaft, float>("bladeLength");
        private static readonly AccessTools.FieldRef<RotorShaft, SwashRotor[]> ShaftRotorsRef =
            AccessTools.FieldRefAccess<RotorShaft, SwashRotor[]>("rotors");
        private static readonly AccessTools.FieldRef<RotorShaft, int> ShaftDirectionRef =
            AccessTools.FieldRefAccess<RotorShaft, int>("directionMult");
        private static readonly AccessTools.FieldRef<RotorShaft, bool> ShaftDetachedRef =
            AccessTools.FieldRefAccess<RotorShaft, bool>("detached");
        private static readonly AccessTools.FieldRef<ConstantSpeedProp, float> PropBladeLengthRef =
            AccessTools.FieldRefAccess<ConstantSpeedProp, float>("bladeLength");
        private static readonly AccessTools.FieldRef<ConstantSpeedProp, Aircraft> PropAircraftRef =
            AccessTools.FieldRefAccess<ConstantSpeedProp, Aircraft>("aircraft");
        private static readonly System.Reflection.FieldInfo PropTurnDirectionField =
            AccessTools.Field(typeof(ConstantSpeedProp), "turnDirection");
        private static readonly AccessTools.FieldRef<PropFan, Aircraft> PropFanAircraftRef =
            AccessTools.FieldRefAccess<PropFan, Aircraft>("aircraft");
        private static readonly AccessTools.FieldRef<PropFan, float> PropFanAreaRef =
            AccessTools.FieldRefAccess<PropFan, float>("area");
        private static readonly System.Reflection.FieldInfo PropFanPropsField =
            AccessTools.Field(typeof(PropFan), "props");
        private static readonly Type PropRowType = AccessTools.Inner(typeof(PropFan), "Prop");
        private static readonly System.Reflection.FieldInfo PropRowTransformField =
            PropRowType != null ? AccessTools.Field(PropRowType, "transform") : null;
        private static readonly System.Reflection.FieldInfo PropRowAntiClockwiseField =
            PropRowType != null ? AccessTools.Field(PropRowType, "antiClockwise") : null;

        private static readonly List<KeDustSource> _dustSources = new List<KeDustSource>();

        // Dust clouds Kopp-Etchells checks rotor discs against. Registered by
        // their owners (DownwashSurfacePatch, AirWakeEffectPatch), which keep
        // Sparking up to date; destroyed systems are pruned here.
        internal static KeDustSource AddDustSource(ParticleSystem system)
        {
            KeDustSource source = new KeDustSource { System = system };
            _dustSources.Add(source);
            return source;
        }

        private static int CountSparkingSources()
        {
            int count = 0;
            for (int i = 0; i < _dustSources.Count; i++)
            {
                if (_dustSources[i].Sparking && _dustSources[i].System != null)
                {
                    count++;
                }
            }
            return count;
        }

        internal static void EnsureDriver(GameObject host)
        {
            if (_instance == null)
            {
                _instance = host.AddComponent<RotorcraftEffects>();
            }
        }

        internal static void Register(RotorShaft shaft)
        {
            if (shaft != null && !_shafts.Contains(shaft))
            {
                _shafts.Add(shaft);
            }
        }

        internal static void Register(PropFan fan)
        {
            if (fan != null && !_propFans.Contains(fan))
            {
                _propFans.Add(fan);
            }
        }

        internal static void Register(ConstantSpeedProp prop)
        {
            if (prop != null && !_props.Contains(prop))
            {
                _props.Add(prop);
            }
        }

        private void Update()
        {
            if (GameManager.IsHeadless)
            {
                return;
            }
            bool smoke = RotorcraftEffectsConfig.RotorWashSmoke.Value;
            bool ke = RotorcraftEffectsConfig.KoppEtchells.Value;
            if (!smoke && !ke)
            {
                StopAllKe();
                return;
            }

            CollectDiscs();
            LogStatus();

            if (ke)
            {
                UpdateKoppEtchells(Time.deltaTime);
            }
            else
            {
                StopAllKe();
            }
            CleanupKe();

            if (smoke)
            {
                _smokeTimer += Time.deltaTime;
                _candidateTimer -= Time.deltaTime;
                if (_smokeTimer >= SmokeIntervalSeconds)
                {
                    float elapsed = _smokeTimer;
                    _smokeTimer = 0f;
                    if (_discs.Count > 0)
                    {
                        if (_candidateTimer <= 0f)
                        {
                            _candidateTimer = CandidateRefreshSeconds;
                            RefreshCandidates();
                        }
                        PushSmoke(elapsed);
                    }
                }
            }
        }

        private float _nextStatusLogTime;

        // Verbose logging only, every 2s: what the rotor registry sees and,
        // for each counted rotor, why Kopp-Etchells is or isn't running.
        private void LogStatus()
        {
            if (!VerboseLoggingConfig.Enabled.Value || Time.time < _nextStatusLogTime)
            {
                return;
            }
            _nextStatusLogTime = Time.time + 2f;
            if (SceneSingleton<CameraStateManager>.i == null)
            {
                return; // not in a mission
            }
            SoundPropagation.Log.LogInfo(
                $"[RotorDiag] registered shafts={_shafts.Count} props={_props.Count} counted discs={_discs.Count} smokeCandidates={_candidates.Count}");
            for (int i = 0; i < _discs.Count; i++)
            {
                RotorDisc disc = _discs[i];
                float airspeed = disc.Aircraft.rb != null ? disc.Aircraft.rb.linearVelocity.magnitude : 0f;
                SoundPropagation.Log.LogInfo(
                    $"[RotorDiag]  '{disc.Aircraft.name}' '{disc.Key.name}' R={disc.Radius:F2}m thrust={disc.Thrust:F0}N rpmRatio={disc.RpmRatio:F2} "
                    + $"v_i={InducedVelocity(disc, airspeed):F1}m/s radarAlt={disc.Aircraft.radarAlt:F1}m KE: {DescribeKe(disc)}");
            }
        }

        private static string DescribeKe(RotorDisc disc)
        {
            DustMap map = GetDustMap(disc);
            return $"band={disc.KeBand:P0} wash={disc.WashCapable} sparkingDustSources={CountSparkingSources()} "
                + $"dustParticlesOnBand={map.Overlapping} coverage={map.Coverage:F2} materials={(_sparksMaterial != null && _glowMaterial != null)} intensity={KeIntensity(disc):F2}";
        }

        // ---------------------------------------------------------------
        // Rotor discs

        private static void CollectDiscs()
        {
            _discs.Clear();
            // The game's view position, same source SoundPropagation uses
            // (Camera.main isn't reliably the camera the player sees from).
            CameraStateManager cameraState = SceneSingleton<CameraStateManager>.i;
            bool haveCamera = cameraState != null;
            Vector3 cameraPos = haveCamera ? cameraState.transform.position : Vector3.zero;

            // Helicopter rotors (Ibis, Chicane): sparks over the outer quarter.
            for (int i = _shafts.Count - 1; i >= 0; i--)
            {
                RotorShaft shaft = _shafts[i];
                if (shaft == null)
                {
                    _shafts.RemoveAt(i);
                    continue;
                }
                Aircraft aircraft = shaft.aircraft;
                Transform hub = HubRotatorRef(shaft);
                if (aircraft == null || aircraft.disabled || hub == null || ShaftDetachedRef(shaft))
                {
                    continue;
                }
                RotorDisc disc = new RotorDisc
                {
                    Key = shaft,
                    Aircraft = aircraft,
                    Center = hub.position,
                    Up = hub.up,
                    Radius = GetShaftRadius(shaft),
                    Thrust = Mathf.Abs(shaft.GetThrust()),
                    Rpm = shaft.GetRPM(),
                    RpmRatio = shaft.GetRPMRatio(),
                    SpinSign = ShaftDirectionRef(shaft) >= 0 ? 1f : -1f,
                    KeBand = KeRotorBand,
                    WashCapable = true,
                };
                AddIfRelevant(disc, haveCamera, cameraPos);
            }

            // Propellers (Tarantula, Cricket): sparks on the outer 5%. Only
            // push smoke while the disc is near horizontal (tilt-rotor hover).
            for (int i = _props.Count - 1; i >= 0; i--)
            {
                ConstantSpeedProp prop = _props[i];
                if (prop == null)
                {
                    _props.RemoveAt(i);
                    continue;
                }
                Aircraft aircraft = PropAircraftRef(prop);
                if (aircraft == null || aircraft.disabled)
                {
                    continue;
                }
                Vector3 axis = prop.transform.forward;
                float vertical = Vector3.Dot(axis, Vector3.up);
                RotorDisc disc = new RotorDisc
                {
                    Key = prop,
                    Aircraft = aircraft,
                    Center = prop.transform.position,
                    Up = vertical >= 0f ? axis : -axis,
                    Radius = PropBladeLengthRef(prop),
                    Thrust = Mathf.Abs(prop.GetThrust()),
                    Rpm = prop.GetRPM(),
                    RpmRatio = prop.GetRPMRatio(),
                    SpinSign = GetPropSpin(prop),
                    KeBand = KePropBand,
                    WashCapable = Mathf.Abs(vertical) >= MinVerticalAxisDot,
                };
                AddIfRelevant(disc, haveCamera, cameraPos);
            }

            // Contra-rotating prop-fans (A-19 Brawler): each blade row is a
            // disc; sparks on the outer 5%. Never pushes smoke.
            for (int i = _propFans.Count - 1; i >= 0; i--)
            {
                PropFan fan = _propFans[i];
                if (fan == null)
                {
                    _propFans.RemoveAt(i);
                    continue;
                }
                Aircraft aircraft = PropFanAircraftRef(fan);
                PropFanInfo info = GetPropFanInfo(fan);
                if (aircraft == null || aircraft.disabled || info == null)
                {
                    continue;
                }
                for (int p = 0; p < info.Discs.Length; p++)
                {
                    Transform row = info.Discs[p];
                    if (row == null)
                    {
                        continue;
                    }
                    RotorDisc disc = new RotorDisc
                    {
                        Key = row,
                        Aircraft = aircraft,
                        Center = row.position,
                        Up = row.forward,
                        Radius = info.Radius,
                        Thrust = Mathf.Abs(fan.GetThrust()),
                        Rpm = fan.GetRPM(),
                        RpmRatio = fan.GetRPMRatio(),
                        SpinSign = info.Spin[p],
                        KeBand = KePropBand,
                        WashCapable = false,
                    };
                    AddIfRelevant(disc, haveCamera, cameraPos);
                }
            }
        }

        private static void AddIfRelevant(RotorDisc disc, bool haveCamera, Vector3 cameraPos)
        {
            if (disc.Radius < 0.5f || disc.RpmRatio < MinRpmRatio)
            {
                return;
            }
            if (haveCamera && (disc.Center - cameraPos).sqrMagnitude > MaxEffectDistanceMeters * MaxEffectDistanceMeters)
            {
                return;
            }
            disc.WashCapable &= disc.Thrust >= MinThrustNewtons;
            _discs.Add(disc);
        }

        private static PropFanInfo GetPropFanInfo(PropFan fan)
        {
            return _propFanInfo.GetValue(fan, key =>
            {
                PropFan f = (PropFan)key;
                if (PropFanPropsField == null || PropRowTransformField == null)
                {
                    return null;
                }
                Array rows = PropFanPropsField.GetValue(f) as Array;
                if (rows == null || rows.Length == 0)
                {
                    return null;
                }
                PropFanInfo info = new PropFanInfo
                {
                    Discs = new Transform[rows.Length],
                    Spin = new float[rows.Length],
                    // PropFan's own disc area (thrust model) -> radius.
                    Radius = Mathf.Sqrt(Mathf.Max(PropFanAreaRef(f), 0f) / Mathf.PI),
                };
                for (int i = 0; i < rows.Length; i++)
                {
                    object row = rows.GetValue(i);
                    if (row == null)
                    {
                        continue;
                    }
                    info.Discs[i] = PropRowTransformField.GetValue(row) as Transform;
                    bool anti = PropRowAntiClockwiseField != null && (bool)PropRowAntiClockwiseField.GetValue(row);
                    info.Spin[i] = anti ? 1f : -1f;
                }
                return info;
            });
        }

        // Tip radius = blade length + the blade hinge's offset from the
        // shaft axis (the same sum RotorShaft uses for its own inertia).
        private static float GetShaftRadius(RotorShaft shaft)
        {
            return _radiusCache.GetValue(shaft, key =>
            {
                RotorShaft s = (RotorShaft)key;
                SwashRotor[] rotors = ShaftRotorsRef(s);
                float hub = rotors != null && rotors.Length > 0 && rotors[0] != null ? rotors[0].GetDistanceFromAxis() : 0f;
                return new StrongBox<float>(ShaftBladeLengthRef(s) + hub);
            }).Value;
        }

        private static float GetPropSpin(ConstantSpeedProp prop)
        {
            return _spinCache.GetValue(prop, key =>
            {
                float sign = 1f;
                if (PropTurnDirectionField != null)
                {
                    sign = Convert.ToInt32(PropTurnDirectionField.GetValue(key)) >= 0 ? 1f : -1f;
                }
                return new StrongBox<float>(sign);
            }).Value;
        }

        // ---------------------------------------------------------------
        // Rotor wash on smoke

        private static void RefreshCandidates()
        {
            _candidates.Clear();
            ParticleSystem[] systems = Object.FindObjectsByType<ParticleSystem>(FindObjectsSortMode.None);
            for (int i = 0; i < systems.Length; i++)
            {
                ParticleSystem system = systems[i];
                if (system.main.simulationSpace == ParticleSystemSimulationSpace.Local)
                {
                    continue;
                }
                ParticleSystemRenderer renderer = system.GetComponent<ParticleSystemRenderer>();
                if (renderer == null || !renderer.enabled)
                {
                    continue;
                }
                Material material = renderer.sharedMaterial;
                if (material == null)
                {
                    continue;
                }
                string name = material.name;
                if (name.IndexOf("smoke", StringComparison.OrdinalIgnoreCase) < 0
                    && name.IndexOf("steam", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }
                // The rotor wash's own dust cloud is already shaped for this.
                if (DownwashSurfacePatch.IsVanillaWashSystem(system))
                {
                    continue;
                }
                if (system.main.simulationSpace == ParticleSystemSimulationSpace.Custom && system.main.customSimulationSpace == null && !AdoptWorldSpace(system))
                {
                    continue;
                }
                _candidates.Add(new CandidateSystem { System = system, Renderer = renderer });
            }
        }

        // "Custom" space with no transform simulates as LOCAL -- the Ibis's
        // gun turrets' muzzle smoke is set up like that (the Chicane's nose
        // gun has the game's SetGlobalParticles, which gives it Datum.origin).
        // For smoke on a rotorcraft in the wash, give it the same world
        // (Datum.origin) space the Chicane's gun smoke has: smoke then stays
        // in the air instead of riding along with the gun, and the wash can
        // act on it. Only switched while no particles are alive, so nothing
        // jumps; until then the system is skipped.
        private static bool AdoptWorldSpace(ParticleSystem system)
        {
            Aircraft owner = system.GetComponentInParent<Aircraft>();
            if (owner == null || system.particleCount > 0)
            {
                return false;
            }
            bool rotorcraft = false;
            for (int d = 0; d < _discs.Count; d++)
            {
                if (_discs[d].WashCapable && _discs[d].Aircraft == owner)
                {
                    rotorcraft = true;
                    break;
                }
            }
            if (!rotorcraft)
            {
                return false;
            }
            ParticleSystem.MainModule main = system.main;
            main.customSimulationSpace = Datum.origin;
            if (VerboseLoggingConfig.Enabled.Value)
            {
                SoundPropagation.Log.LogInfo(
                    $"[RotorWashDiag] '{owner.name}' smoke system '{system.transform.parent?.name}/{system.name}' had no custom space (simulating local) -- set to world (Datum.origin).");
            }
            return true;
        }

        private void PushSmoke(float elapsed)
        {
            int pushedSystems = 0;
            int pushedParticles = 0;

            for (int d = 0; d < _discs.Count; d++)
            {
                if (!_discs[d].WashCapable)
                {
                    continue;
                }
                WashField field = new WashField(_discs[d]);

                for (int c = 0; c < _candidates.Count; c++)
                {
                    CandidateSystem candidate = _candidates[c];
                    ParticleSystem system = candidate.System;
                    if (system == null || candidate.Renderer == null)
                    {
                        continue;
                    }
                    int count = system.particleCount;
                    if (count == 0 || count > MaxParticlesPerSystem || !candidate.Renderer.bounds.Intersects(field.Bounds))
                    {
                        continue;
                    }
                    if (_buffer.Length < count)
                    {
                        _buffer = new ParticleSystem.Particle[Mathf.NextPowerOfTwo(count)];
                    }
                    count = system.GetParticles(_buffer, count);

                    // Custom space with no transform set behaves as world.
                    Transform space = system.main.simulationSpace == ParticleSystemSimulationSpace.Custom
                        ? system.main.customSimulationSpace
                        : null;
                    int changed = 0;
                    for (int i = 0; i < count; i++)
                    {
                        Vector3 position = space != null ? space.TransformPoint(_buffer[i].position) : _buffer[i].position;
                        if (!field.Evaluate(position, out Vector3 flow, out float weight))
                        {
                            continue;
                        }
                        // Carried along by the moving air: a direct position
                        // step, so the system's own drag/limit-velocity
                        // modules can't cancel it between updates.
                        Vector3 moved = position + flow * (weight * elapsed);
                        float floor = field.GroundY + FloorClearanceMeters;
                        if (moved.y < floor && position.y >= floor)
                        {
                            moved.y = floor;
                        }
                        _buffer[i].position = space != null ? space.InverseTransformPoint(moved) : moved;
                        changed++;
                    }
                    if (changed > 0)
                    {
                        system.SetParticles(_buffer, count);
                        pushedSystems++;
                        pushedParticles += changed;
                    }
                }
            }

            if (VerboseLoggingConfig.Enabled.Value && pushedSystems > 0 && Time.time >= _nextLogTime)
            {
                _nextLogTime = Time.time + 1f;
                SoundPropagation.Log.LogInfo(
                    $"[RotorWashDiag] discs={_discs.Count} candidates={_candidates.Count} pushedSystems={pushedSystems} pushedParticles={pushedParticles}");
            }
        }

        // Induced velocity through the disc. Hover (momentum theory):
        // v_h = sqrt(T / (2 rho A)). In forward flight Glauert's form
        // v_i = v_h^2 / sqrt(V^2 + v_i^2) -- the wash gets weaker as
        // airspeed rises, instead of being switched off. Solved by a few
        // damped fixed-point steps (converges quickly; v_i <= v_h always).
        internal static float InducedVelocity(RotorDisc disc, float airspeed)
        {
            float area = Mathf.PI * disc.Radius * disc.Radius;
            float rho = Mathf.Clamp(disc.Aircraft.airDensity, 0.3f, 1.4f);
            float vh = Mathf.Min(MaxInducedVelocity, Mathf.Sqrt(disc.Thrust / (2f * rho * area)));
            float v = vh;
            for (int i = 0; i < 8; i++)
            {
                v = 0.5f * (v + vh * vh / Mathf.Sqrt(airspeed * airspeed + v * v));
            }
            return v;
        }

        // The rotor's wake as seen by the (roughly still) air around it:
        //  * a tube leaving the disc along the wash direction, skewed back
        //    opposite the aircraft's motion by its speed relative to the
        //    wash speed (a hovering rotor's wake goes straight down; a fast
        //    one trails almost flat behind it). Air in the tube moves along
        //    the wash direction at v = v_i (1 + s / sqrt(s^2 + R^2)) -- v_i
        //    at the disc, 2 v_i well below it (s = distance along the tube);
        //  * where the tube meets the ground, an outward wall jet along the
        //    surface, decaying ~R / r with distance from the impact point.
        //  * above the disc, inflow (suction): air drawn down toward the disc,
        //    0 far above and v_i at the disc (same actuator-disc formula,
        //    upstream side), plus the radial inflow continuity needs as the
        //    captured streamtube narrows -- so smoke above a rotor gets pulled
        //    in and through it, then carried on by the wake.
        private readonly struct WashField
        {
            public readonly Bounds Bounds;
            public readonly float GroundY;
            private readonly Vector3 _center;
            private readonly Vector3 _wash;
            private readonly Vector3 _tube;
            private readonly float _radius;
            private readonly float _inducedVelocity;
            private readonly float _columnLength;
            private readonly bool _reachesGround;
            private readonly Vector3 _impact;
            private readonly float _groundSpeed;

            public WashField(RotorDisc disc)
            {
                _center = disc.Center;
                _wash = -disc.Up.normalized;
                _radius = disc.Radius;
                Vector3 velocity = disc.Aircraft.rb != null ? disc.Aircraft.rb.linearVelocity : Vector3.zero;
                _inducedVelocity = InducedVelocity(disc, velocity.magnitude);
                _columnLength = ColumnLengthRadii * disc.Radius;

                Vector3 tube = _wash * (1.5f * _inducedVelocity) - velocity;
                _tube = tube.sqrMagnitude > 0.01f ? tube.normalized : _wash;

                GroundY = disc.Aircraft.transform.position.y - disc.Aircraft.radarAlt;
                float discHeight = _center.y - GroundY;
                float toGround = _tube.y < -0.05f ? discHeight / -_tube.y : float.MaxValue;
                _reachesGround = toGround < _columnLength;
                _impact = _reachesGround ? _center + _tube * toGround : _center;
                float sGround = Mathf.Min(toGround, _columnLength);
                _groundSpeed = _inducedVelocity * (1f + sGround / Mathf.Sqrt(sGround * sGround + _radius * _radius));

                Bounds bounds = new Bounds(_center, Vector3.zero);
                bounds.Encapsulate(_center + _tube * _columnLength);
                bounds.Encapsulate(_center - _wash * (InflowLengthRadii * _radius));
                bounds.Expand(2f * InflowRadiusRadii * _radius);
                if (_reachesGround)
                {
                    float reach = GroundJetReachRadii * _radius;
                    bounds.Encapsulate(new Vector3(_impact.x - reach, GroundY - 2f, _impact.z - reach));
                    bounds.Encapsulate(new Vector3(_impact.x + reach, GroundY + GroundJetHeightRadii * _radius, _impact.z + reach));
                }
                Bounds = bounds;
            }

            public bool Evaluate(Vector3 position, out Vector3 flow, out float weight)
            {
                flow = Vector3.zero;
                weight = 0f;
                float R = _radius;
                float height = position.y - GroundY;

                // Wake tube.
                Vector3 offset = position - _center;
                float s = Vector3.Dot(offset, _tube);
                float columnWeight = 0f;
                Vector3 columnFlow = Vector3.zero;
                if (s >= 0f && s < _columnLength)
                {
                    float r = (offset - s * _tube).magnitude;
                    float columnRadius = R * (1f + 0.05f * Mathf.Max(s, 0f) / R);
                    float edge = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.8f * columnRadius, 1.2f * columnRadius, r));
                    float along = 1f - Mathf.InverseLerp(ColumnFullStrengthRadii * R, _columnLength, s);
                    // Hands over to the wall jet just above the surface.
                    float aboveGround = Mathf.InverseLerp(0f, 0.5f * R, height);
                    columnWeight = edge * along * aboveGround;
                    float speed = _inducedVelocity * (1f + s / Mathf.Sqrt(s * s + R * R));
                    columnFlow = _wash * speed;
                }

                // Inflow above the disc (suction).
                float inflowWeight = 0f;
                Vector3 inflowFlow = Vector3.zero;
                float z = -Vector3.Dot(offset, _wash); // height above the disc plane
                if (z > 0f && z < InflowLengthRadii * R)
                {
                    Vector3 lateral = offset + z * _wash;
                    float r = lateral.magnitude;
                    if (r < InflowRadiusRadii * R)
                    {
                        float root = z * z + R * R;
                        // Axial speed toward the disc: 0 far above, v_i at the disc.
                        float axial = _inducedVelocity * (1f - z / Mathf.Sqrt(root));
                        // Capture streamtube radius from continuity (wider higher up).
                        float tubeRadius = Mathf.Min(R * Mathf.Sqrt(_inducedVelocity / Mathf.Max(axial, 0.01f)), InflowRadiusRadii * R);
                        // Radial inflow from continuity: u_r = (r/2) d(u_z)/dz.
                        float gradient = _inducedVelocity * R * R / (root * Mathf.Sqrt(root));
                        float radial;
                        if (r <= tubeRadius)
                        {
                            radial = 0.5f * r * gradient;
                        }
                        else
                        {
                            radial = 0.5f * tubeRadius * gradient * tubeRadius / r;
                            axial *= (tubeRadius / r) * (tubeRadius / r);
                        }
                        Vector3 inward = r > 0.01f ? -lateral / r : Vector3.zero;
                        inflowFlow = _wash * axial + inward * radial;
                        float high = 1f - Mathf.InverseLerp(R, InflowLengthRadii * R, z);
                        float wide = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(1.5f * R, InflowRadiusRadii * R, r));
                        inflowWeight = high * wide;
                    }
                }

                // Wall jet around the impact point.
                float groundWeight = 0f;
                Vector3 groundFlow = Vector3.zero;
                if (_reachesGround)
                {
                    Vector3 horizontal = new Vector3(position.x - _impact.x, 0f, position.z - _impact.z);
                    float rh = horizontal.magnitude;
                    if (height < GroundJetHeightRadii * R && rh < GroundJetReachRadii * R)
                    {
                        Vector3 outward = rh > 0.1f ? horizontal / rh : Vector3.forward;
                        float jetSpeed = _groundSpeed * Mathf.Clamp(R / Mathf.Max(rh, R), 0f, 1f);
                        float low = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(R, GroundJetHeightRadii * R, height));
                        float near = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(4f * R, GroundJetReachRadii * R, rh));
                        // Directly under the tube the air is still mostly
                        // coming down until it's close to the surface.
                        float turn = rh > R ? 1f : 1f - Mathf.InverseLerp(0f, 1.2f * R, height);
                        groundWeight = low * near * turn;
                        groundFlow = outward * jetSpeed + Vector3.up * (0.15f * jetSpeed);
                    }
                }

                float total = columnWeight + groundWeight + inflowWeight;
                if (total <= 0.001f)
                {
                    return false;
                }
                flow = (columnFlow * columnWeight + groundFlow * groundWeight + inflowFlow * inflowWeight) / total;
                weight = Mathf.Clamp01(Mathf.Max(Mathf.Max(columnWeight, groundWeight), inflowWeight));
                return weight > 0.001f;
            }
        }

        // ---------------------------------------------------------------
        // Kopp-Etchells

        private static void UpdateKoppEtchells(float dt)
        {
            if (!EnsureMaterials())
            {
                return;
            }
            for (int i = 0; i < _keStates.Count; i++)
            {
                _keStates[i].Active = false;
            }

            for (int d = 0; d < _discs.Count; d++)
            {
                RotorDisc disc = _discs[d];
                float intensity = KeIntensity(disc);
                if (intensity <= 0f)
                {
                    continue;
                }

                KeState state = GetKeState(disc);
                if (state == null)
                {
                    continue;
                }
                state.Active = true;

                float day = 1f;
                LevelInfo level = NetworkSceneSingleton<LevelInfo>.i;
                if (level != null)
                {
                    day = level.GetDaylightFactor(disc.Center);
                }
                float visibility = Mathf.Lerp(1f, KeDaylightVisibility, day);

                // Fewer per second on small discs (Cricket/A-19 props ~1 m).
                float size = Mathf.Clamp(disc.Radius / 8f, 0.15f, 1.2f);
                state.SparkAccumulator += dt * KeSparksPerSecond * intensity * visibility * size;
                state.GlowAccumulator += dt * KeGlowPerSecond * intensity * visibility * size;
                EmitKe(state, disc, visibility);
            }
        }

        // 0 = no effect. Sparks only where a dust cloud actually overlaps the
        // sparking band of the blades (DustMap), with the rotor near operating
        // speed. Which dust counts is decided at its source (KeDustSource):
        // vanilla rotor/prop-wash dust and KROP Air Wake dust being kicked up
        // from bare terrain -- not runway/buildings, water spray or snow. The
        // sparking rotor itself can be anywhere (e.g. a plane on the tarmac
        // next to a helicopter taking off from the dirt).
        private static float KeIntensity(RotorDisc disc)
        {
            if (disc.RpmRatio < KeMinRpmRatio)
            {
                return 0f;
            }
            DustMap map = GetDustMap(disc);
            if (map.Coverage <= 0f)
            {
                return 0f;
            }
            float rpm = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(KeMinRpmRatio, KeFullRpmRatio, disc.RpmRatio));
            return rpm * map.Coverage;
        }

        // Disc frame shared by emission and dust sampling: origin at the hub,
        // local Y = rotor axis, local Z = aircraft forward projected onto the
        // disc. Angle a <-> local (cos a, 0, sin a).
        private static Quaternion DiscRotation(RotorDisc disc)
        {
            Vector3 up = disc.Up.normalized;
            Vector3 forward = Vector3.ProjectOnPlane(disc.Aircraft.transform.forward, up);
            if (forward.sqrMagnitude < 1e-4f)
            {
                forward = Vector3.ProjectOnPlane(disc.Aircraft.transform.up, up);
            }
            return Quaternion.LookRotation(forward.normalized, up);
        }

        // Which sectors of the disc's sparking band dust is in, ~5x a second.
        // Each dust particle is treated as a soft ball (radius ~0.35 x its
        // billboard size); where the ball cuts the band (outer KeBand of the
        // blade, within the ball's thickness of the disc plane) the sectors
        // it spans get its opacity. Sector weight is capped at 1; coverage =
        // mean sector weight.
        private static DustMap GetDustMap(RotorDisc disc)
        {
            DustMap map = _dustMaps.GetValue(disc.Key, _ => new DustMap());
            if (Time.time < map.NextTime)
            {
                return map;
            }
            map.NextTime = Time.time + KeDustSampleSeconds;
            Array.Clear(map.Bins, 0, KeDustBins);
            map.Overlapping = 0;

            float R = disc.Radius;
            float inner = R * (1f - disc.KeBand);
            Quaternion inverse = Quaternion.Inverse(DiscRotation(disc));
            Bounds reach = new Bounds(disc.Center, Vector3.one * (2f * R + 2f * (KeDustMaxPuffMeters + KeDustPaddingMeters)));
            SampleDustSources(disc, map, inverse, inner, reach);

            float total = 0f;
            for (int b = 0; b < KeDustBins; b++)
            {
                total += Mathf.Min(map.Bins[b], 1f);
                map.Cumulative[b] = total;
            }
            map.Total = total;
            map.Coverage = total / KeDustBins;
            return map;
        }

        private static void SampleDustSources(RotorDisc disc, DustMap map, Quaternion inverse, float inner, Bounds reach)
        {
            for (int s = _dustSources.Count - 1; s >= 0; s--)
            {
                KeDustSource source = _dustSources[s];
                ParticleSystem system = source.System;
                if (system == null)
                {
                    _dustSources.RemoveAt(s);
                    continue;
                }
                if (!source.Sparking)
                {
                    continue;
                }
                int count = system.particleCount;
                if (count == 0 || count > MaxParticlesPerSystem)
                {
                    continue;
                }
                ParticleSystemRenderer renderer = system.GetComponent<ParticleSystemRenderer>();
                if (renderer == null || !renderer.bounds.Intersects(reach))
                {
                    continue;
                }
                if (_dustBuffer.Length < count)
                {
                    _dustBuffer = new ParticleSystem.Particle[Mathf.NextPowerOfTwo(count)];
                }
                count = system.GetParticles(_dustBuffer, count);
                ParticleSystem.MainModule main = system.main;
                Transform space = main.simulationSpace == ParticleSystemSimulationSpace.World
                    ? null
                    : main.simulationSpace == ParticleSystemSimulationSpace.Custom && main.customSimulationSpace != null
                        ? main.customSimulationSpace
                        : system.transform;

                for (int i = 0; i < count; i++)
                {
                    float alpha = _dustBuffer[i].GetCurrentColor(system).a / 255f;
                    if (alpha < 0.005f)
                    {
                        continue;
                    }
                    float rad = Mathf.Min(0.35f * _dustBuffer[i].GetCurrentSize(system), KeDustMaxPuffMeters) + KeDustPaddingMeters;
                    Vector3 position = space != null ? space.TransformPoint(_dustBuffer[i].position) : _dustBuffer[i].position;
                    Vector3 local = inverse * (position - disc.Center);
                    float h = Mathf.Abs(local.y);
                    if (h >= rad)
                    {
                        continue;
                    }
                    float w = Mathf.Sqrt(rad * rad - h * h);
                    float rho = Mathf.Sqrt(local.x * local.x + local.z * local.z);
                    if (rho + w < inner || rho - w > disc.Radius)
                    {
                        continue;
                    }
                    map.Overlapping++;
                    float weight = alpha * KeDustAlphaGain * (w / rad);
                    if (rho <= w)
                    {
                        for (int b = 0; b < KeDustBins; b++)
                        {
                            map.Bins[b] += weight;
                        }
                        continue;
                    }
                    float centre = Mathf.Atan2(local.z, local.x);
                    float half = Mathf.Asin(Mathf.Clamp01(w / rho));
                    int first = Mathf.FloorToInt((centre - half) / (Mathf.PI * 2f) * KeDustBins);
                    int last = Mathf.FloorToInt((centre + half) / (Mathf.PI * 2f) * KeDustBins);
                    for (int b = first; b <= last; b++)
                    {
                        map.Bins[((b % KeDustBins) + KeDustBins) % KeDustBins] += weight;
                    }
                }
            }
        }

        // Reference look (night photos of the real thing): specks and short
        // streaks of white where sand grains hit the outer blade, densest at
        // the tip, patchy around the disc and flickering over time; to the
        // eye a faint halo where they overlap. Nothing gets thrown clear.
        //
        // The particles live in the disc's own frame (KeState.Root follows
        // the rotor hub every frame, local Y = rotor axis), so they ride
        // along with the aircraft and their streaks show only motion
        // relative to the blades -- forward flight doesn't smear them.
        private static void EmitKe(KeState state, RotorDisc disc, float visibility)
        {
            state.Root.transform.SetPositionAndRotation(disc.Center, DiscRotation(disc));

            float R = disc.Radius;
            float t = Time.time;
            float seed = state.Seed;
            DustMap map = GetDustMap(disc);
            // Slow flicker of the whole disc's sparking.
            float flicker = 0.55f + 0.9f * Mathf.PerlinNoise(seed, t * 2.5f);

            int budget = Mathf.Min((int)(state.SparkAccumulator * flicker), 160);
            state.SparkAccumulator -= (int)state.SparkAccumulator;
            int guard = 0;
            while (budget > 0 && guard++ < 400)
            {
                if (!PickAngle(map, seed, t, out float angle))
                {
                    continue;
                }
                // Small clusters: grains come in clumps.
                int cluster = 1 + (int)(Random.value * Random.value * 4f);
                for (int c = 0; c < cluster && budget > 0; c++, budget--)
                {
                    float a = angle + Random.Range(-0.05f, 0.05f);
                    float r = BandRadius(R, disc.KeBand);
                    float cos = Mathf.Cos(a);
                    float sin = Mathf.Sin(a);
                    Vector3 radial = new Vector3(cos, 0f, sin);
                    Vector3 tangent = new Vector3(sin, 0f, -cos) * disc.SpinSign;

                    // Streak = velocity x KeStreakVelocityScale: aim for an
                    // arc of 5-20% of the radius (big rotor ~0.4-1.6 m).
                    float streak = R * Random.Range(0.05f, 0.2f);
                    bool flash = Random.value < 0.04f;

                    ParticleSystem.EmitParams emit = default;
                    emit.position = radial * r + Vector3.up * Random.Range(-0.03f, 0.03f);
                    emit.velocity = tangent * (streak / KeStreakVelocityScale) + radial * Random.Range(0f, 0.15f * R);
                    emit.startLifetime = Random.Range(0.025f, 0.07f);
                    emit.startSize = Mathf.Clamp(R * 0.006f, 0.015f, 0.05f) * Random.Range(0.7f, 1.4f) * (flash ? 2.5f : 1f);
                    emit.startColor = new Color(1f, 1f, 1f, flash ? 1f : Mathf.Pow(Random.value, 0.8f) * 0.9f + 0.1f);
                    state.Sparks.Emit(emit, 1);
                }
            }

            int glows = Mathf.Min((int)(state.GlowAccumulator * flicker), 32);
            state.GlowAccumulator -= (int)state.GlowAccumulator;
            for (int i = 0; i < glows; i++)
            {
                if (!PickAngle(map, seed, t, out float angle))
                {
                    continue;
                }
                ParticleSystem.EmitParams emit = default;
                emit.position = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * BandRadius(R, disc.KeBand);
                emit.velocity = Vector3.zero;
                emit.startLifetime = Random.Range(0.1f, 0.16f);
                emit.startSize = Mathf.Clamp(R * 0.06f, 0.12f, 0.5f) * Random.Range(0.8f, 1.2f);
                emit.startColor = new Color(1f, 1f, 1f, Random.Range(0.05f, 0.12f));
                emit.rotation = Random.Range(0f, 360f);
                state.Glow.Emit(emit, 1);
            }
        }

        // Picks an angle inside the dust: a sector chosen in proportion to
        // its dust weight, a random spot within it, then a drifting Perlin
        // texture on top so even a uniform cloud sparks in patches.
        private static bool PickAngle(DustMap map, float seed, float t, out float angle)
        {
            angle = 0f;
            if (map.Total <= 0f)
            {
                return false;
            }
            float pick = Random.value * map.Total;
            int bin = 0;
            while (bin < KeDustBins - 1 && map.Cumulative[bin] < pick)
            {
                bin++;
            }
            angle = (bin + Random.value) / KeDustBins * Mathf.PI * 2f;
            float n = Mathf.PerlinNoise(seed + 1.4f * Mathf.Cos(angle) + 0.6f * t, seed * 1.7f + 1.4f * Mathf.Sin(angle) + 0.45f * t);
            float texture = Mathf.Clamp01((n - 0.2f) / 0.6f);
            return Random.value < 0.25f + 0.75f * texture;
        }

        // Radius within the sparking band (outer KeBand of the blade),
        // weighted toward the tip where the blade is fastest.
        private static float BandRadius(float R, float band)
        {
            float u = Random.value;
            return R * (1f - band * u * u) * Random.Range(0.995f, 1.005f);
        }

        private static KeState GetKeState(RotorDisc disc)
        {
            if (_keByRotor.TryGetValue(disc.Key, out KeState existing) && existing.Root != null)
            {
                return existing;
            }
            GameObject root = new GameObject("KoppEtchellsEffect");
            root.transform.SetParent(Datum.origin, worldPositionStays: true);
            root.transform.SetPositionAndRotation(disc.Center, DiscRotation(disc));
            KeState state = new KeState
            {
                Aircraft = disc.Aircraft,
                Key = disc.Key,
                Root = root,
                Seed = Random.Range(0f, 1000f),
                Sparks = BuildKeSystem(root, "Sparks", _sparksMaterial, KeMaxSparks, stretched: true),
                Glow = BuildKeSystem(root, "Glow", _glowMaterial, KeMaxGlow, stretched: false),
            };
            _keByRotor[disc.Key] = state;
            _keStates.Add(state);
            if (VerboseLoggingConfig.Enabled.Value)
            {
                SoundPropagation.Log.LogInfo(
                    $"[KoppEtchellsDiag] '{disc.Aircraft.name}' rotor '{disc.Key.name}' radius={disc.Radius:F2}m rpm={disc.Rpm:F0} -- spark systems created.");
            }
            return state;
        }

        private static ParticleSystem BuildKeSystem(GameObject root, string name, Material material, int maxParticles, bool stretched)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(root.transform, worldPositionStays: false);
            ParticleSystem system = go.AddComponent<ParticleSystem>();
            system.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            ParticleSystem.MainModule main = system.main;
            main.loop = true;
            main.duration = 30f;
            main.startSpeed = 0f;
            main.simulationSpace = ParticleSystemSimulationSpace.Custom;
            // Simulated in the rotor disc's own moving frame (the root).
            main.customSimulationSpace = root.transform;
            main.maxParticles = maxParticles;
            main.playOnAwake = false;
            main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;
            main.gravityModifier = 0f;

            ParticleSystem.EmissionModule emission = system.emission;
            emission.enabled = true;
            emission.rateOverTime = 0f;
            ParticleSystem.ShapeModule shape = system.shape;
            shape.enabled = false;

            ParticleSystem.ColorOverLifetimeModule color = system.colorOverLifetime;
            color.enabled = true;
            Gradient fade = new Gradient();
            fade.colorKeys = new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) };
            fade.alphaKeys = stretched
                ? new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 0.4f), new GradientAlphaKey(0f, 1f) }
                : new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.25f), new GradientAlphaKey(0f, 1f) };
            color.color = fade;

            ParticleSystemRenderer renderer = go.GetComponent<ParticleSystemRenderer>();
            renderer.material = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            renderer.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
            if (stretched)
            {
                // Same streak setup as the game's own spark bursts
                // (airburst_20mm): stretched billboard, velocity scale 0.015 --
                // here a larger scale with blade-relative speeds, so arcs.
                renderer.renderMode = ParticleSystemRenderMode.Stretch;
                renderer.velocityScale = KeStreakVelocityScale;
                renderer.lengthScale = 1f;
                renderer.cameraVelocityScale = 0f;
                renderer.maxParticleSize = 0.5f;
            }
            else
            {
                renderer.renderMode = ParticleSystemRenderMode.Billboard;
            }

            system.Play();
            return system;
        }

        private static bool EnsureMaterials()
        {
            if (_sparksMaterial != null && _glowMaterial != null)
            {
                return true;
            }
            if (_materialsSearched && Time.frameCount % 300 != 0)
            {
                return false;
            }
            _materialsSearched = true;
            foreach (Material material in Resources.FindObjectsOfTypeAll<Material>())
            {
                if (_sparksMaterial == null && material.name == "sparks")
                {
                    _sparksMaterial = material;
                }
                else if (_glowMaterial == null && material.name == "softGlow")
                {
                    _glowMaterial = material;
                }
            }
            bool found = _sparksMaterial != null && _glowMaterial != null;
            if (found)
            {
                // The game's spark materials glow orange (HDR emission
                // 767,140,56 and 6,1.1,0.44). Same shader and settings, but
                // white-hot: own copies with only the emission colour changed.
                _sparksMaterial = WhiteCopy(_sparksMaterial, "KROP_KoppEtchellsSpecks", KeSpeckEmission);
                _glowMaterial = WhiteCopy(_glowMaterial, "KROP_KoppEtchellsHalo", KeHaloEmission);
            }
            if (found && VerboseLoggingConfig.Enabled.Value)
            {
                SoundPropagation.Log.LogInfo("[KoppEtchellsDiag] Found the game's sparks + softGlow materials.");
            }
            if (!found && VerboseLoggingConfig.Enabled.Value)
            {
                SoundPropagation.Log.LogWarning(
                    $"[KoppEtchellsDiag] Game materials not loaded yet (sparks={_sparksMaterial != null}, softGlow={_glowMaterial != null}).");
            }
            return found;
        }

        private static Material WhiteCopy(Material source, string name, Color emission)
        {
            Material copy = new Material(source) { name = name };
            copy.SetColor("_EmissionColor", emission);
            return copy;
        }

        private static void StopAllKe()
        {
            for (int i = 0; i < _keStates.Count; i++)
            {
                _keStates[i].Active = false;
                _keStates[i].SparkAccumulator = 0f;
                _keStates[i].GlowAccumulator = 0f;
            }
        }

        // Effect objects outlive nothing: destroyed once their rotor or
        // aircraft is gone/disabled (after the last sparks have faded).
        private static void CleanupKe()
        {
            for (int i = _keStates.Count - 1; i >= 0; i--)
            {
                KeState state = _keStates[i];
                bool gone = state.Root == null || state.Key == null || state.Aircraft == null || state.Aircraft.disabled;
                if (!gone)
                {
                    continue;
                }
                if (state.Root != null)
                {
                    if (state.Sparks != null && state.Sparks.particleCount > 0)
                    {
                        continue;
                    }
                    Object.Destroy(state.Root);
                }
                _keStates.RemoveAt(i);
                // Reference lookup: a destroyed rotor is still the same
                // C# key object. Only drop the mapping if it's still ours.
                if (_keByRotor.TryGetValue(state.Key, out KeState mapped) && ReferenceEquals(mapped, state))
                {
                    _keByRotor.Remove(state.Key);
                }
            }
        }

    }
}

namespace QOL_Realisim_Fixes
{
    // A dust cloud that can cause Kopp-Etchells sparks where it overlaps a
    // spinning blade. Sparking = currently being kicked up from bare terrain
    // (set by the owner: vanilla Downwash or KROP Air Wake).
    internal sealed class KeDustSource
    {
        public ParticleSystem System;
        public bool Sparking;
    }
}
