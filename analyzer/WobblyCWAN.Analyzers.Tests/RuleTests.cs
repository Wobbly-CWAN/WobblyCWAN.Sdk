using Xunit;
using static WobblyCWAN.Analyzers.Tests.Harness;

namespace WobblyCWAN.Analyzers.Tests
{
    public class Rule1SmallStruct
    {
        [Fact] public void PatchOnRpcHandler()
        {
            var d = Run(@"class M { void A(Harmony h) { h.Patch(AccessTools.Method(typeof(PlayerController), ""ServerHandler""), prefix: new HarmonyMethod(typeof(M), nameof(P))); } static bool P() => true; }");
            Assert.Equal("CWAN001", Assert.Single(d).Id);
            Assert.Contains("ModRpc.Guard", d[0].GetMessage());
            Assert.Contains("8-byte", d[0].GetMessage());
        }

        [Fact] public void PatchThroughALocalWithThrow() => Assert.Equal("CWAN001", Ids(@"
class M { void A(Harmony h) {
    var m = AccessTools.Method(typeof(PlayerController), ""ServerHandler"", new[] { typeof(HawkNetReader), typeof(HawkRPCInfo) }) ?? throw new MissingMethodException();
    h.Patch(m, postfix: new HarmonyMethod(typeof(M), nameof(P))); } static void P() { } }"));

        [Fact] public void AttributePatchOnASmallStructReturn()
        {
            var d = Run(@"[HarmonyPatch(typeof(PlayerController), nameof(PlayerController.GetSmall))] class P { static void Postfix() { } }");
            Assert.Equal("CWAN001", Assert.Single(d).Id);
            Assert.Contains("caller or callee", d[0].GetMessage());
        }

        [Fact] public void GamePassShape()
        {
            var d = Run(@"class M { void A(Harmony h) { h.Patch(typeof(PlayerController).GetMethod(""ServerHandler""), prefix: null); } }", "GamePass");
            Assert.Equal("CWAN001", Assert.Single(d).Id);
            Assert.Contains("8-byte", d[0].GetMessage());
        }

        [Fact] public void TargetByArgumentTypesInAStaticField() => Assert.Equal("CWAN001", Ids(@"
class M { static readonly Type[] RpcArgs = { typeof(HawkNetReader), typeof(HawkRPCInfo) };
  void A(Harmony h, string name) { var m = AccessTools.Method(typeof(PlayerController), name, RpcArgs); h.Patch(m, prefix: new HarmonyMethod(typeof(M), nameof(P))); }
  static void P() { } }"));

        [Fact] public void TargetUnreadableButThePrefixTakesTheStruct()
        {
            var d = Run(@"class M { static MethodInfo Find(Type t, string n) => AccessTools.Method(t, n);
  void A(Harmony h) { h.Patch(Find(typeof(PlayerController), ""ServerHandler""), prefix: new HarmonyMethod(typeof(M), nameof(Prefix))); }
  static bool Prefix(PlayerController __instance, HawkNetReader reader, HawkRPCInfo info) => true; }");
            Assert.Equal("CWAN001", Assert.Single(d).Id);
            Assert.Contains("takes info as HawkRPCInfo", d[0].GetMessage());
        }

        [Fact] public void PositionalArgumentInAPatchClass() => Assert.Equal("CWAN001", Ids(@"
[HarmonyPatch] class P { static MethodBase TargetMethod() => null; static bool Prefix(PlayerController __instance, HawkRPCInfo __1) => true; }"));

        [Fact] public void InjectedParametersAreNotArguments() => Assert.Equal("", Ids(@"
class M { static MethodInfo Find(Type t, string n) => AccessTools.Method(t, n);
  void A(Harmony h) { h.Patch(Find(typeof(PlayerController), ""Plain""), prefix: new HarmonyMethod(typeof(M), nameof(Prefix))); }
  static bool Prefix(PlayerController __instance, int a) => true; }"));

        [Fact] public void SixteenByteStructIsFine() => Assert.Equal("", Ids(
            @"[HarmonyPatch(typeof(PlayerController), ""Token"")] class P { static bool Prefix() => true; }"));

        [Fact] public void SixteenByteStructIsFineOnGamePass() => Assert.Equal("", Ids(
            @"[HarmonyPatch(typeof(PlayerController), ""Token"")] class P { static bool Prefix() => true; }", "GamePass"));

        [Fact] public void ByRefAndPlainArgumentsAreFine() => Assert.Equal("", Ids(@"
[HarmonyPatch(typeof(PlayerController), ""ByRef"")] class P { static void Prefix() { } }
[HarmonyPatch(typeof(PlayerController), ""Plain"")] class Q { static void Prefix() { } }"));
    }

    public class Rule2TranspilerAndGeneric
    {
        [Fact] public void AttributeTranspiler() => Assert.Equal("CWAN002", Ids(@"
[HarmonyPatch(typeof(PlayerController), ""Plain"")] class P { static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> i) => i; }"));

        [Fact] public void PatchCallTranspiler() => Assert.Equal("CWAN002", Ids(@"
class M { void A(Harmony h) { h.Patch(AccessTools.Method(typeof(PlayerController), ""Plain""), transpiler: new HarmonyMethod(typeof(M), nameof(T))); }
  static IEnumerable<CodeInstruction> T(IEnumerable<CodeInstruction> i) => i; }"));

        [Fact] public void GenericMethod() => Assert.Equal("CWAN002", Ids(@"
class M { void A(Harmony h) { h.Patch(AccessTools.Method(typeof(PlayerController), ""Get"").MakeGenericMethod(typeof(int)), prefix: null); } }"));

        [Fact] public void MethodOfAGenericType() => Assert.Equal("CWAN002", Ids(@"
[HarmonyPatch(typeof(Box<int>), ""Put"")] class P { static void Prefix() { } }"));

        [Fact] public void PrefixIsFine() => Assert.Equal("", Ids(@"
[HarmonyPatch(typeof(PlayerController), ""Plain"")] class P { static void Prefix() { } static void Postfix() { } }"));

        [Fact] public void TranspilerOnOwnCodeIsFine() => Assert.Equal("", Ids(@"
public class Mine { public void Work() { } }
[HarmonyPatch(typeof(Mine), ""Work"")] class P { static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> i) => i; }"));
    }

    public class Rule3FieldRef
    {
        [Fact] public void RefArgument() => Assert.Equal("CWAN003", Ids(
            @"class M { void A(PlayerController pc) { Interlocked.Increment(ref pc.money); } }"));

        [Fact] public void RefLocalAndStatic() => Assert.Equal("CWAN003,CWAN003", Ids(
            @"class M { void A(PlayerController pc) { ref int r = ref pc.money; r++; ref int c = ref PlayerController.count; c++; } }"));

        [Fact] public void WriteIntoAStructField()
        {
            var d = Run(@"class M { void A(PlayerController pc) { pc.pos.x = 1; pc.pos.y += 2; } }");
            Assert.Equal(2, d.Count);
            Assert.All(d, x => Assert.Equal("CWAN003", x.Id));
            Assert.Contains("changes a copy", d[0].GetMessage());
        }

        [Fact] public void VoidCallOnAStructField() => Assert.Equal("CWAN003", Ids(
            @"class M { void A(PlayerController pc) { pc.pos.Normalize(); } }"));

        [Fact] public void ReadModifyWriteIsFine() => Assert.Equal("", Ids(@"
class M { void A(PlayerController pc) { var p = pc.pos; p.x = 1; pc.pos = p; pc.money += 5; pc.money++; var l = pc.pos.Length(); int m = pc.money; var k = pc.mode; int max = PlayerController.Max; } }"));

        [Fact] public void LocalsAndOwnFieldsAreFine() => Assert.Equal("", Ids(@"
class Own { public int n; public Vec v; }
class M { void A(Own o) { Vec v = default; v.x = 1; v.Normalize(); Interlocked.Increment(ref o.n); o.v.x = 2; } }"));
    }

    public class Rule4Delegates
    {
        [Fact] public void SubscribeMessageEvent() => Assert.Equal("CWAN004", Ids(
            @"class M { void A(HawkNetworkManager m) { m.onMessageRecieved += (s, id, d) => { }; } }"));

        [Fact] public void MethodGroupToTheDelegateField() => Assert.Equal("CWAN004", Ids(
            @"class M { void A(HawkNetworkManager m) { m.onRaw = H; } void H(HawkConnection c, int i, ArraySegment<byte> d) { } }"));

        [Fact] public void GamePassImplicitOperator()
        {
            var d = Run(@"class M { void A(HawkNetworkManager m) { Action<HawkConnection, int, Il2CppSystem.ArraySegment<byte>> a = (s, id, x) => { }; m.onMessageRecieved = a; } }", "GamePass");
            Assert.Equal("CWAN004", Assert.Single(d).Id);
            Assert.Contains("parameter data", d[0].GetMessage());
        }

        [Fact] public void GamePassConvertDelegate() => Assert.Equal("CWAN004", Ids(
            @"class M { void A(Delegate d) { Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<HawkNetworkManager.MessageRecievedEvent>(d); } }", "GamePass"));

        [Fact] public void PlainGameDelegateIsFine() => Assert.Equal("", Ids(
            @"class M { void A(HawkNetworkManager m) { m.onPlain += a => { }; } }"));

        [Fact] public void PlainGameDelegateIsFineOnGamePass() => Assert.Equal("", Ids(
            @"class M { void A(HawkNetworkManager m) { Action<int> a = x => { }; m.onPlain = a; } }", "GamePass"));

        [Fact] public void SystemDelegateIsFine() => Assert.Equal("", Ids(
            @"class M { void A() { Action<ArraySegment<byte>> a = d => { }; a(default); } }"));
    }

    public class Rule5Interfaces
    {
        [Fact] public void TypeTestsAndCasts()
        {
            var d = Run(@"class M { void A(object o) {
                if (o is IActionEnterExitInteract) { }
                var a = o as IActionEnterExitInteract;
                var b = (IActionEnterExitInteract)o;
                if (o is IActionEnterExitInteract x) { }
                switch (o) { case IActionEnterExitInteract y: break; }
            } }");
            Assert.Equal(5, d.Count);
            Assert.All(d, x => Assert.Equal("CWAN005", x.Id));
        }

        [Fact] public void GamePassCast() => Assert.Equal("CWAN005", Ids(
            @"class M { void A(Il2CppSystem.Object o) { var b = (IActionEnterExitInteract)(Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase)o; } }", "GamePass"));

        [Fact] public void ClassesOwnAndSystemInterfacesAreFine() => Assert.Equal("", Ids(@"
class M { void A(object o) {
    IActionEnterExitInteract i = new ActionEnterExitInteract();
    if (o is PlayerController) { }
    if (o is IModIface) { }
    if (o is IDisposable) { }
    var p = o as PlayerController;
} }"));

        [Fact] public void GamePassTryCastIsFine() => Assert.Equal("", Ids(
            @"class M { void A(Il2CppSystem.Object o) { var b = o.TryCast<IActionEnterExitInteract>(); var p = o as PlayerController; } }", "GamePass"));
    }

    public class Rule6FieldByName
    {
        [Fact] public void EveryLookup()
        {
            var d = Run(@"class M { void A(PlayerController pc, Harmony h) {
                AccessTools.Field(typeof(PlayerController), ""money"");
                AccessTools.DeclaredField(typeof(PlayerController), ""money"");
                AccessTools.FieldRefAccess<PlayerController, int>(""money"");
                AccessTools.FieldRefAccess<int>(typeof(PlayerController), ""money"");
                typeof(PlayerController).GetField(""money"", BindingFlags.NonPublic | BindingFlags.Instance);
                pc.GetType().GetField(""money"");
                var t = typeof(PlayerController); t.GetFields();
                Traverse.Create(pc).Field(""money"").GetValue<int>();
            } }");
            Assert.Equal(8, d.Count);
            Assert.All(d, x => Assert.Equal("CWAN006", x.Id));
            Assert.Contains("NoInlining", d[0].GetMessage());
            Assert.Contains("PlayerController.money", d[0].GetMessage());
        }

        [Fact] public void ThroughAHelperOfTheProject()
        {
            var d = Run(@"class M {
                static FieldInfo NeedField(Type t, string name) => AccessTools.Field(t, name) ?? throw new MissingFieldException(name);
                static FieldInfo Fixed(Type t) => t.GetField(""money"");
                void A() { NeedField(typeof(PlayerController), ""money""); Fixed(typeof(PlayerController)); NeedField(typeof(Vec), ""x""); NeedField(typeof(M), ""y""); }
            }");
            Assert.Equal(2, d.Count);
            Assert.All(d, x => Assert.Equal("CWAN006", x.Id));
            Assert.Contains(d, x => x.GetMessage().Contains("PlayerController.money looked up by name (NeedField, through AccessTools.Field)"));
        }

        [Fact] public void AHelperThatHandlesGamePassSaysSo() => Assert.Equal("", Ids(@"
[System.Diagnostics.CodeAnalysis.SuppressMessage(""GamePass"", ""CWAN006"", Justification = ""tries the interop property too"")]
static class GameMembers { internal static FieldInfo Field(Type t, string name) => AccessTools.Field(t, name); }
class M { void A() { GameMembers.Field(typeof(PlayerController), ""money""); } }"));

        [Fact] public void OrSaysSoInGlobalSuppressions() => Assert.Equal("", Ids(@"
[assembly: System.Diagnostics.CodeAnalysis.SuppressMessage(""GamePass"", ""CWAN006:Field looked up by name"", Scope = ""type"", Target = ""~T:GameMembers"", Justification = ""tries the property too"")]
static class GameMembers { internal static FieldInfo Field(Type t, string name) => AccessTools.Field(t, name); }
class M { void A() { GameMembers.Field(typeof(PlayerController), ""money""); } }"));

        [Fact] public void TypeFoundByName() => Assert.Equal("CWAN006,CWAN006", Ids(@"
class M { void A() {
  var t = AccessTools.TypeByName(""PlayerController""); t.GetField(""money"");
  var u = typeof(M).Assembly.GetType(""PlayerController"") ?? throw new Exception(); AccessTools.Field(u, ""money"");
  AccessTools.Field(AccessTools.TypeByName(""NoSuchType""), ""x""); } }"));

        [Fact] public void HarmonyFieldParameter()
        {
            var d = Run(@"[HarmonyPatch(typeof(PlayerController), ""Plain"")] class P { static void Postfix(int ___money) { } }");
            Assert.Equal("CWAN006", Assert.Single(d).Id);
            Assert.Contains("__instance.money", d[0].GetMessage());
        }

        [Fact] public void GamePassShape() => Assert.Equal("CWAN006", Ids(
            @"class M { void A() { AccessTools.Field(typeof(PlayerController), ""money""); } }", "GamePass"));

        [Fact] public void BlittableStructsOwnTypesAndUnknownsAreFine() => Assert.Equal("", Ids(@"
class Own { int n; }
class M { void A(Type t, string name) {
    AccessTools.Field(typeof(Vec), ""x"");
    AccessTools.Field(typeof(ModThing), ""x"");
    typeof(Own).GetField(""n"");
    AccessTools.Field(t, name);
    AccessTools.Method(typeof(PlayerController), ""Plain"");
} }"));
    }

    public class Editions
    {
        [Fact] public void SteamOnlyProjectsAreQuiet()
        {
            var props = new Dictionary<string, string> { ["build_property.WobblyGamePassBuild"] = "false" };
            Assert.Empty(Run(@"class M { void A(PlayerController pc) { AccessTools.Field(typeof(PlayerController), ""money""); Interlocked.Increment(ref pc.money); } }", "Steam", props));
        }

        [Fact] public void GamePassBuildsReport()
        {
            var props = new Dictionary<string, string> { ["build_property.WobblyGamePassBuild"] = "true" };
            Assert.Single(Run(@"class M { void A() { AccessTools.Field(typeof(PlayerController), ""money""); } }", "Steam", props));
        }
    }
}
