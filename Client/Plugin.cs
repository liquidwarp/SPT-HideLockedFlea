using BepInEx;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using SPTushonka.Reflection.Patching;

namespace Liquidwarp.HideLockedFlea.Client;

[BepInPlugin(MyModInfo.MOD_GUID, MyModInfo.MOD_NAME, MyModInfo.MOD_VERSION)]
[BepInDependency("com.sptushonka.custom", MyModInfo.CLIENT_SPT_VERSION)]
public class Plugin : BasePlugin
{
    internal static ConfigEntry<bool> HideUnlockBanner { get; private set; } = null!;

    public override void Load()
    {
        HideUnlockBanner = Config.Bind("Flea market", "Hide unlock level banner", true,
            "Hide the orange banner showing the level required to unlock the flea market.");
        new PatchManager(this, autoPatch: true).EnablePatches();
    }
}
