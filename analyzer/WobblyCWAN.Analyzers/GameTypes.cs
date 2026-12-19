using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace WobblyCWAN.Analyzers
{
    /// <summary>
    /// What counts as a game type, in both shapes the analyzer sees:
    /// - Steam (net472): the game's own assemblies (GameLibs, Unity, Rewired...), told apart from the framework, the loader,
    ///   Harmony and other plugins (any assembly that references BepInEx is a plugin, not the game);
    /// - Game Pass (net6.0): Il2CppInterop's wrappers, which all derive from Il2CppObjectBase.
    /// "Fields become properties" is the property that matters for most rules: a game class, or a game struct with a
    /// reference field. Il2CppInterop turns those fields into properties; blittable structs (Vector3) keep real fields.
    /// </summary>
    internal sealed class GameTypes
    {
        private const string ObjectBase = "Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase";
        private const string Il2CppValueType = "Il2CppSystem.ValueType";
        private const string Il2CppObject = "Il2CppSystem.Object";
        private const string Il2CppDelegate = "Il2CppSystem.Delegate";

        private static readonly string[] NotGamePrefixes =
        {
            "System.", "Microsoft.", "Mono.", "BepInEx", "MonoMod", "Il2CppInterop", "ModdingToolkit", "HarmonyX", "Iced",
            "WobblyCWAN.", "AssetRipper", "Cpp2IL", "SemanticVersioning",
        };
        private static readonly HashSet<string> NotGameNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "mscorlib", "netstandard", "System", "0Harmony", "Newtonsoft.Json", "WindowsBase", "Accessibility",
        };

        private readonly Compilation compilation;
        private readonly ConcurrentDictionary<IAssemblySymbol, bool> gameAssembly = new ConcurrentDictionary<IAssemblySymbol, bool>(SymbolEqualityComparer.Default);
        private readonly ConcurrentDictionary<ITypeSymbol, int> sizes = new ConcurrentDictionary<ITypeSymbol, int>(SymbolEqualityComparer.Default);

        internal GameTypes(Compilation compilation) { this.compilation = compilation; }

        internal bool IsGameAssembly(IAssemblySymbol a)
        {
            if (a == null || SymbolEqualityComparer.Default.Equals(a, compilation.Assembly)) return false;
            return gameAssembly.GetOrAdd(a, x =>
            {
                var n = x.Name;
                if (NotGameNames.Contains(n) || NotGamePrefixes.Any(p => n.StartsWith(p, StringComparison.OrdinalIgnoreCase))) return false;
                // a plugin (another mod, the toolkit under another name) references the loader; the game never does
                foreach (var m in x.Modules)
                    foreach (var r in m.ReferencedAssemblies)
                        if (r.Name.StartsWith("BepInEx", StringComparison.OrdinalIgnoreCase) || r.Name == "0Harmony") return false;
                return true;
            });
        }

        /// <summary>A type from the game, Unity or another game library (either edition's shape).</summary>
        internal bool IsGame(ITypeSymbol t)
        {
            if (t == null) return false;
            if (t is IArrayTypeSymbol) return false;
            if (t is ITypeParameterSymbol) return false;
            if (IsInterop(t)) return true;
            return IsGameAssembly(t.ContainingAssembly);
        }

        /// <summary>An Il2CppInterop wrapper type (Game Pass shape).</summary>
        internal static bool IsInterop(ITypeSymbol t)
        {
            for (var b = t?.BaseType; b != null; b = b.BaseType)
                if (b.ToDisplayString() == ObjectBase) return true;
            return false;
        }

        /// <summary>Game Pass shape of a game interface: a wrapper class deriving straight from Il2CppObjectBase.</summary>
        private static bool IsInteropInterface(ITypeSymbol t)
            => t.TypeKind == TypeKind.Class && t.BaseType != null && t.BaseType.ToDisplayString() == ObjectBase
               && t.ToDisplayString() != Il2CppObject;

        internal bool IsGameInterface(ITypeSymbol t)
        {
            if (t == null) return false;
            if (t.TypeKind == TypeKind.Interface) return IsGameAssembly(t.ContainingAssembly);
            return IsInteropInterface(t);
        }

        /// <summary>Game Pass shape of a struct with a reference field: a wrapper class deriving from Il2CppSystem.ValueType.</summary>
        internal static bool IsInteropValueType(ITypeSymbol t)
        {
            if (t == null || t.TypeKind != TypeKind.Class) return false;
            for (var b = t.BaseType; b != null; b = b.BaseType)
                if (b.OriginalDefinition.ToDisplayString() == Il2CppValueType) return true;
            return false;
        }

        internal static bool IsInteropDelegate(ITypeSymbol t)
        {
            if (t == null || t.TypeKind != TypeKind.Class) return false;
            for (var b = t.BaseType; b != null; b = b.BaseType)
                if (b.ToDisplayString() == Il2CppDelegate) return true;
            return false;
        }

        /// <summary>
        /// The game type's fields are properties on Game Pass: a game class or interface, or a game struct with a reference
        /// field (both shapes). False for blittable structs and enums, whose fields stay fields.
        /// </summary>
        internal bool FieldsBecomeProperties(ITypeSymbol t)
        {
            if (!IsGame(t)) return false;
            if (IsInterop(t)) return t.TypeKind == TypeKind.Class && t.ToDisplayString() != ObjectBase;
            if (t.TypeKind == TypeKind.Class || t.TypeKind == TypeKind.Interface) return true;
            if (t.TypeKind == TypeKind.Struct) return !IsBlittable(t);
            return false;
        }

        /// <summary>A struct whose fields are all blittable value types (Il2CppInterop's rule: it stays a struct).</summary>
        internal bool IsBlittable(ITypeSymbol t) => IsBlittable(t, 0);

        private bool IsBlittable(ITypeSymbol t, int depth)
        {
            if (depth > 16) return true;
            if (t.TypeKind == TypeKind.Enum || t.TypeKind == TypeKind.Pointer || t.TypeKind == TypeKind.FunctionPointer) return true;
            if (IsInteropValueType(t)) return false;
            if (!t.IsValueType) return false;
            if (IsPrimitive(t.SpecialType)) return true;
            if (t is INamedTypeSymbol n && n.IsGenericType && n.TypeArguments.Any(a => a is ITypeParameterSymbol)) return false;
            foreach (var f in t.GetMembers().OfType<IFieldSymbol>())
            {
                if (f.IsStatic || f.IsConst) continue;
                if (!IsBlittable(f.Type, depth + 1)) return false;
            }
            return true;
        }

        /// <summary>A value passed as a struct with a reference field: either shape. Nullable and primitives aren't.</summary>
        internal bool IsNonBlittableStruct(ITypeSymbol t)
        {
            if (t == null) return false;
            if (IsInteropValueType(t)) return true;
            return t.TypeKind == TypeKind.Struct && !IsPrimitive(t.SpecialType) && !IsBlittable(t);
        }

        private static bool IsPrimitive(SpecialType s)
        {
            switch (s)
            {
                case SpecialType.System_Boolean: case SpecialType.System_Char:
                case SpecialType.System_SByte: case SpecialType.System_Byte:
                case SpecialType.System_Int16: case SpecialType.System_UInt16:
                case SpecialType.System_Int32: case SpecialType.System_UInt32:
                case SpecialType.System_Int64: case SpecialType.System_UInt64:
                case SpecialType.System_Single: case SpecialType.System_Double:
                case SpecialType.System_IntPtr: case SpecialType.System_UIntPtr:
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// The native x64 size of a value of this type as IL2CPP lays it out (fields in order, each aligned to its size, the
        /// whole rounded to the largest alignment). References are 8 bytes. On Game Pass a non-blittable struct's fields
        /// are the wrapper's field properties. -1 when it can't be worked out.
        /// </summary>
        internal int NativeSize(ITypeSymbol t) => Layout(t, 0).size;

        private (int size, int align) Layout(ITypeSymbol t, int depth)
        {
            if (depth > 16) return (-1, 1);
            if (t.TypeKind == TypeKind.Enum && t is INamedTypeSymbol e && e.EnumUnderlyingType != null) return Layout(e.EnumUnderlyingType, depth + 1);
            switch (t.SpecialType)
            {
                case SpecialType.System_Boolean: case SpecialType.System_SByte: case SpecialType.System_Byte: return (1, 1);
                case SpecialType.System_Char: case SpecialType.System_Int16: case SpecialType.System_UInt16: return (2, 2);
                case SpecialType.System_Int32: case SpecialType.System_UInt32: case SpecialType.System_Single: return (4, 4);
                case SpecialType.System_Int64: case SpecialType.System_UInt64: case SpecialType.System_Double:
                case SpecialType.System_IntPtr: case SpecialType.System_UIntPtr: return (8, 8);
            }
            if (t.TypeKind == TypeKind.Pointer) return (8, 8);
            IEnumerable<ITypeSymbol> fields;
            if (IsInteropValueType(t))
            {
                var native = new HashSet<string>(t.GetMembers().OfType<IFieldSymbol>().Where(f => f.IsStatic && f.Name.StartsWith("NativeFieldInfoPtr_"))
                                                  .Select(f => f.Name.Substring("NativeFieldInfoPtr_".Length)));
                // NativeFieldInfoPtr_ fields are private, so a metadata reference usually hides them: then the fields are
                // the instance properties with a setter (the wrapper's field accessors; the struct's own C# properties
                // rarely have one)
                var props = t.GetMembers().OfType<IPropertySymbol>().Where(p => !p.IsStatic && !p.IsIndexer).ToList();
                fields = (native.Count > 0 ? props.Where(p => native.Contains(p.Name)) : props.Where(p => p.SetMethod != null)).Select(p => p.Type).ToList();
            }
            else if (t.IsValueType)
                fields = t.GetMembers().OfType<IFieldSymbol>().Where(f => !f.IsStatic && !f.IsConst).Select(f => f.Type).ToList();
            else
                return (8, 8);   // a reference
            if (t.IsValueType || IsInteropValueType(t))
            {
                if (sizes.TryGetValue(t, out var known)) return (known, Math.Min(8, Math.Max(1, known)));
                int size = 0, align = 1;
                foreach (var ft in fields)
                {
                    var (s, a) = ft.IsValueType || IsInteropValueType(ft) ? Layout(ft, depth + 1) : (8, 8);
                    if (s < 0) return (-1, 1);
                    size = (size + a - 1) / a * a + s;
                    align = Math.Max(align, a);
                }
                size = size == 0 ? 1 : (size + align - 1) / align * align;
                sizes[t] = size;
                return (size, align);
            }
            return (8, 8);
        }

        /// <summary>The Invoke method of a delegate type, in either shape.</summary>
        internal static IMethodSymbol Invoke(ITypeSymbol t)
        {
            if (t is INamedTypeSymbol n && n.TypeKind == TypeKind.Delegate) return n.DelegateInvokeMethod;
            if (IsInteropDelegate(t)) return t.GetMembers("Invoke").OfType<IMethodSymbol>().FirstOrDefault();
            return null;
        }
    }
}
