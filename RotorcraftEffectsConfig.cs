using BepInEx.Configuration;

namespace QOL_Realisim_Fixes
{
    // Toggles for the snow spray, rotor-wash-on-smoke and Kopp-Etchells
    // effects. Same Particles section as Air Wake / Contrails, ordered right
    // under Air Wake (30).
    internal static class RotorcraftEffectsConfig
    {
        internal static ConfigEntry<bool> SnowSpray;
        internal static ConfigEntry<bool> RotorWashSmoke;
        internal static ConfigEntry<bool> KoppEtchells;
        internal static ConfigEntry<bool> GroundRunDust;

        internal static void Initialize(ConfigFile config)
        {
            SnowSpray = config.Bind(
                ParticlesConfig.Section,
                "Snow Spray",
                true,
                new ConfigDescription(
                    "Dust kicked up over snowy ground (Air Wake and helicopter rotor wash) turns white.",
                    null,
                    new ConfigurationManagerAttributes { Order = 29 }));

            RotorWashSmoke = config.Bind(
                ParticlesConfig.Section,
                "Rotor Wash on Smoke",
                true,
                new ConfigDescription(
                    "Helicopter and tilt-rotor downwash pushes nearby smoke (fires, wrecks, missile trails) down and out along the ground. Low-medium performance impact while a rotorcraft is near smoke.",
                    null,
                    new ConfigurationManagerAttributes { Order = 28 }));

            KoppEtchells = config.Bind(
                ParticlesConfig.Section,
                "Kopp-Etchells Effect",
                true,
                new ConfigDescription(
                    "White sparks where blowing dust hits the tips of spinning rotors and propellers. Brightest at night.",
                    null,
                    new ConfigurationManagerAttributes { Order = 27 }));

            GroundRunDust = config.Bind(
                ParticlesConfig.Section,
                "Rotor Dust on the Ground",
                true,
                new ConfigDescription(
                    "Helicopters, tilt-rotors and propeller planes kick up dust from rotor RPM, not just thrust -- so a rotor spinning up on the ground raises dust too.",
                    null,
                    new ConfigurationManagerAttributes { Order = 26 }));
        }
    }
}
