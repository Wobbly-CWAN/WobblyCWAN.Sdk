// One Game Pass trap for the analyzer test: a game field looked up by name (CWAN006).
internal static class Trap
{
    internal static object Find() => HarmonyLib.AccessTools.Field(typeof(PlayerController), "playerControllerInteractor");
}
