using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace WobblyCWAN.Analyzers.Tests
{
    /// <summary>
    /// Compiles a mod snippet against stub game assemblies in either edition's shape and runs the analyzer on it.
    /// Steam shape: a "Game" assembly with plain classes, structs, interfaces and delegates (as GameLibs has them).
    /// Game Pass shape: a "Game" assembly built like Il2CppInterop's output (wrapper classes over Il2CppObjectBase, structs
    /// with reference fields as Il2CppSystem.ValueType classes, interfaces as classes, delegates as MulticastDelegate classes).
    /// </summary>
    internal static class Harness
    {
        private static readonly MetadataReference[] Platform = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))
            .Split(Path.PathSeparator).Where(p => Path.GetFileName(p).StartsWith("System.") || Path.GetFileName(p) == "netstandard.dll" || Path.GetFileName(p) == "mscorlib.dll")
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p)).ToArray();
        private static readonly MetadataReference Harmony = MetadataReference.CreateFromFile(typeof(HarmonyLib.Harmony).Assembly.Location);

        internal const string MonoGame = @"
using System;
namespace HawkNetworking
{
    public class HawkConnection { }
    public class HawkNetReader { }
    public struct HawkRPCInfo { public HawkConnection sender; }
    public class HawkNetworkManager
    {
        public delegate void MessageRecievedEvent(HawkConnection sender, int messageid, ArraySegment<byte> data);
        public delegate void Plain(int a);
        public event MessageRecievedEvent onMessageRecieved;
        public MessageRecievedEvent onRaw;
        public event Plain onPlain;
    }
}
public struct Vec { public float x, y, z; public void Normalize() { } public float Length() => 0; }
public struct WobblyAchievementToken { public PlayerController playerController; public bool bUnlock; public int achievement; }
public struct Small { public string s; }
public enum Mode { A, B }
public interface IActionEnterExitInteract { }
public class ActionEnterExitInteract : IActionEnterExitInteract { }
public class PlayerController
{
    public int money;
    public Vec pos;
    public static int count;
    public const int Max = 4;
    public Mode mode;
    public void ServerHandler(HawkNetworking.HawkNetReader r, HawkNetworking.HawkRPCInfo info) { }
    public HawkNetworking.HawkRPCInfo GetInfo() => default;
    public Small GetSmall() => default;
    public void Token(WobblyAchievementToken t) { }
    public void ByRef(ref HawkNetworking.HawkRPCInfo info) { }
    public T Get<T>() => default;
    public void Plain(int a) { }
}
public class Box<T> { public void Put(T t) { } }
";

        internal const string Il2CppInteropStub = @"
namespace Il2CppInterop.Runtime.InteropTypes { public class Il2CppObjectBase { public T TryCast<T>() where T : Il2CppObjectBase => null; } }
namespace Il2CppInterop.Runtime { public static class DelegateSupport { public static T ConvertDelegate<T>(System.Delegate d) where T : class => null; } }
";
        internal const string Il2CppMscorlibStub = @"
namespace Il2CppSystem
{
    public class Object : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase { }
    public class ValueType : Object { }
    public class Delegate : Object { }
    public class MulticastDelegate : Delegate { }
    public sealed class ArraySegment<T> : ValueType
    {
        private static System.IntPtr NativeFieldInfoPtr__array, NativeFieldInfoPtr__offset, NativeFieldInfoPtr__count;
        public Object _array { get => null; set { } }
        public int _offset { get => 0; set { } }
        public int _count { get => 0; set { } }
    }
}
";
        internal const string InteropGame = @"
namespace HawkNetworking
{
    public class HawkConnection : Il2CppSystem.Object { }
    public class HawkNetReader : Il2CppSystem.Object { }
    public sealed class HawkRPCInfo : Il2CppSystem.ValueType
    {
        private static System.IntPtr NativeFieldInfoPtr_sender;
        public HawkConnection sender { get => null; set { } }
    }
    public class HawkNetworkManager : Il2CppSystem.Object
    {
        public sealed class MessageRecievedEvent : Il2CppSystem.MulticastDelegate
        {
            public void Invoke(HawkConnection sender, int messageid, Il2CppSystem.ArraySegment<byte> data) { }
            public static implicit operator MessageRecievedEvent(System.Action<HawkConnection, int, Il2CppSystem.ArraySegment<byte>> a) => null;
        }
        public sealed class Plain : Il2CppSystem.MulticastDelegate
        {
            public void Invoke(int a) { }
            public static implicit operator Plain(System.Action<int> a) => null;
        }
        public MessageRecievedEvent onMessageRecieved { get => null; set { } }
        public Plain onPlain { get => null; set { } }
    }
}
public struct Vec { public float x, y, z; }
public sealed class WobblyAchievementToken : Il2CppSystem.ValueType
{
    private static System.IntPtr NativeFieldInfoPtr_playerController, NativeFieldInfoPtr_bUnlock, NativeFieldInfoPtr_achievement;
    public PlayerController playerController { get => null; set { } }
    public bool bUnlock { get => false; set { } }
    public int achievement { get => 0; set { } }
}
public class IActionEnterExitInteract : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase { }
public class PlayerController : Il2CppSystem.Object
{
    private static System.IntPtr NativeFieldInfoPtr_money, NativeFieldInfoPtr_pos;
    public int money { get => 0; set { } }
    public Vec pos { get => default; set { } }
    public void ServerHandler(HawkNetworking.HawkNetReader r, HawkNetworking.HawkRPCInfo info) { }
    public void Token(WobblyAchievementToken t) { }
    public void Plain(int a) { }
}
";
        internal const string BepInExStub = "namespace BepInEx { public class BaseUnityPlugin { } }";
        internal const string OtherModStub = "public class ModThing : BepInEx.BaseUnityPlugin { public int x; } public interface IModIface { }";

        private static readonly Lazy<MetadataReference[]> MonoRefs = new Lazy<MetadataReference[]>(() =>
        {
            var game = Build("Game", MonoGame);
            var bep = Build("BepInEx", BepInExStub);
            var other = Build("OtherMod", OtherModStub, bep);
            return new[] { game, bep, other };
        });

        private static readonly Lazy<MetadataReference[]> InteropRefs = new Lazy<MetadataReference[]>(() =>
        {
            var rt = Build("Il2CppInterop.Runtime", Il2CppInteropStub);
            var ms = Build("Il2Cppmscorlib", Il2CppMscorlibStub, rt);
            var game = Build("Game", InteropGame, rt, ms);
            return new[] { rt, ms, game };
        });

        private static MetadataReference Build(string name, string src, params MetadataReference[] refs)
        {
            var c = CSharpCompilation.Create(name, new[] { CSharpSyntaxTree.ParseText(src) }, Platform.Concat(refs),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            using var ms = new MemoryStream();
            var r = c.Emit(ms);
            if (!r.Success) throw new InvalidOperationException($"stub {name}: " + string.Join("\n", r.Diagnostics));
            return MetadataReference.CreateFromImage(ms.ToArray());
        }

        internal const string Usings = "using System; using System.Collections.Generic; using System.Reflection; using System.Threading; using HarmonyLib; using HawkNetworking;\n";

        /// <summary>The analyzer's diagnostics for a mod snippet ("Steam" or "GamePass" shape). Compile errors fail the test.</summary>
        internal static List<Diagnostic> Run(string code, string shape = "Steam", Dictionary<string, string> props = null)
        {
            var refs = Platform.Append(Harmony).Concat(shape == "Steam" ? MonoRefs.Value : InteropRefs.Value);
            var tree = CSharpSyntaxTree.ParseText(Usings + code, new CSharpParseOptions(LanguageVersion.Latest));
            var comp = CSharpCompilation.Create("Mod", new[] { tree }, refs,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
            var errors = comp.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
            if (errors.Count > 0) throw new InvalidOperationException("snippet doesn't compile:\n" + string.Join("\n", errors));
            var options = new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty, new Props(props ?? new Dictionary<string, string>()));
            var with = comp.WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new GamePassAnalyzer()), options);
            var all = with.GetAllDiagnosticsAsync().Result;
            var ad = all.Where(d => d.Id == "AD0001").ToList();
            if (ad.Count > 0) throw new InvalidOperationException("the analyzer threw:\n" + string.Join("\n", ad));
            return all.Where(d => d.Id.StartsWith("CWAN")).ToList();
        }

        internal static string Ids(string code, string shape = "Steam") => string.Join(",", Run(code, shape).Select(d => d.Id).OrderBy(x => x));

        private sealed class Props : AnalyzerConfigOptionsProvider
        {
            private readonly Opts global;
            internal Props(Dictionary<string, string> p) { global = new Opts(p); }
            public override AnalyzerConfigOptions GlobalOptions => global;
            public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => Opts.Empty;
            public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => Opts.Empty;
        }

        private sealed class Opts : AnalyzerConfigOptions
        {
            internal static readonly Opts Empty = new Opts(new Dictionary<string, string>());
            private readonly Dictionary<string, string> values;
            internal Opts(Dictionary<string, string> v) { values = v; }
            public override bool TryGetValue(string key, out string value) => values.TryGetValue(key, out value);
        }
    }
}
