using BepInEx.Configuration;

namespace QOL_Realisim_Fixes
{
    internal static class WarThunderSonicBoomConfig
    {
        internal static ConfigEntry<bool> Enabled;

        internal static void Initialize(ConfigFile config)
        {
            Enabled = config.Bind(
                "Audio",
                "War Thunder Sonic Booms",
                true,
                "Off = Vanilla Sonic Booms. On = War Thunder Sonic Booms.");
        }
    }
}
