using BepInEx;

namespace GameRefMod
{
    [BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
    public partial class Plugin
    {
        // The same line on both editions: a game type, a Unity call and the GameGuid alias.
        internal static string Describe() => typeof(PlayerController).Name + " " + UnityEngine.Application.version + " " + typeof(GameGuid).FullName + " " + Edition.Name;
    }
}
