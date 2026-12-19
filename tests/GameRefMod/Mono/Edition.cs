using BepInEx;

namespace GameRefMod
{
    internal static class Edition { internal const string Name = "Steam"; }
    public partial class Plugin : BaseUnityPlugin { private void Awake() => Logger.LogInfo(Describe()); }
}
