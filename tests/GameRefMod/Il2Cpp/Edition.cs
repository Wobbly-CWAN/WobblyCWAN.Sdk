using BepInEx.Unity.IL2CPP;

namespace GameRefMod
{
    internal static class Edition { internal const string Name = "GamePass"; }
    public partial class Plugin : BasePlugin { public override void Load() => Log.LogInfo(Describe()); }
}
