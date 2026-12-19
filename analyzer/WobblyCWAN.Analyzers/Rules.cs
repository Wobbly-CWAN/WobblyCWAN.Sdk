using Microsoft.CodeAnalysis;

namespace WobblyCWAN.Analyzers
{
    /// <summary>The six Game Pass traps (toolkit-il2cpp-plan section 4). Each message says what to do instead.</summary>
    internal static class Rules
    {
        private const string Category = "GamePass";
        private const string Docs = "https://github.com/Wobbly-CWAN/WobblyCWAN.Sdk#analyzer";

        internal static readonly DiagnosticDescriptor SmallStruct = new DiagnosticDescriptor(
            "CWAN001", "Harmony patch on a method with a small struct argument",
            "Harmony patch on {0}, which {1} {2}, a {3}-byte struct with a reference field. On Game Pass BepInEx 6's detour corrupts such a value (Windows passes it in a register). {4}.",
            Category, DiagnosticSeverity.Warning, true,
            "BepInEx 6 builds the detour's trampoline from the original signature and reads a non-blittable struct of 1, 2, 4 or 8 bytes as a pointer. HawkRPCInfo is one: gate RPC handlers with ModRpc.Guard.",
            Docs + "-cwan001");

        internal static readonly DiagnosticDescriptor Transpiler = new DiagnosticDescriptor(
            "CWAN002", "Transpiler, or a patch on a generic method",
            "{0}",
            Category, DiagnosticSeverity.Warning, true,
            "Game Pass runs the game's methods as native IL2CPP code: there is no IL to transpile, and each instantiation of a generic method is its own native function that BepInEx 6 can't patch.",
            Docs + "-cwan002");

        internal static readonly DiagnosticDescriptor FieldRef = new DiagnosticDescriptor(
            "CWAN003", "Reference to a game field, or a write into a struct field",
            "{0}",
            Category, DiagnosticSeverity.Warning, true,
            "On Game Pass a game object's fields are interop properties: there's nothing to take a reference to, and a struct read through a property is a copy.",
            Docs + "-cwan003");

        internal static readonly DiagnosticDescriptor Delegate = new DiagnosticDescriptor(
            "CWAN004", "Game delegate with a struct parameter",
            "{0} the game delegate {1}, whose {2} is a struct with a reference field: on Game Pass Il2CppInterop can't convert such a delegate and throws. Patch the method that raises it instead.",
            Category, DiagnosticSeverity.Warning, true,
            "DelegateSupport.ConvertDelegate refuses delegates with non-blittable struct parameters (HawkNetworkManager.MessageRecievedEvent's ArraySegment<byte> is one).",
            Docs + "-cwan004");

        internal static readonly DiagnosticDescriptor Interface = new DiagnosticDescriptor(
            "CWAN005", "Type test or cast to a game interface",
            "{0} to the game interface {1}: on Game Pass game interfaces are wrapper classes, so this test is false or the cast throws. See the author docs, \"What can't be hidden\" (game interfaces).",
            Category, DiagnosticSeverity.Warning, true,
            "Il2CppInterop generates game interfaces as classes; an object's wrapper is its own class, never the interface's.",
            Docs + "-cwan005");

        // Also reported at compilation end, for calls through a helper (GamePassAnalyzer.Wrappers). Without the CompilationEnd
        // tag the IDE still shows the direct lookups live; the helper calls show up in builds.
#pragma warning disable RS1037
        internal static readonly DiagnosticDescriptor FieldByName = new DiagnosticDescriptor(
            "CWAN006", "Game field looked up by name",
            "{0}: on Game Pass game fields are properties, so this finds nothing and the feature switches off without an error. Write plain C# ({1}) in a [MethodImpl(MethodImplOptions.NoInlining)] method called inside the feature's try/catch; the SDK makes private game members accessible.",
            Category, DiagnosticSeverity.Warning, true,
            "AccessTools.Field, FieldRefAccess, Type.GetField, Traverse.Field and Harmony's ___field parameters look a field up by name. Il2CppInterop exposes game fields as properties, so these return null on Game Pass.",
            Docs + "-cwan006");
#pragma warning restore RS1037
    }
}
