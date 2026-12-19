using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace WobblyCWAN.Analyzers
{
    /// <summary>
    /// Finds which methods a Harmony patch targets, where the source says so plainly:
    /// - [HarmonyPatch] attributes on the patch class and its patch methods (type, name, argument types, getter/setter);
    /// - harmony.Patch(original, ...) where original is AccessTools.Method/DeclaredMethod/PropertyGetter/PropertySetter,
    ///   typeof(T).GetMethod(...), or a local set from one of them (a "?? throw" is looked through).
    /// A target that can't be read (a name in a variable, TargetMethod()) is left out: the rules only report what they see.
    /// </summary>
    internal static class HarmonyTargets
    {
        internal const string HarmonyNs = "HarmonyLib";

        internal sealed class Target
        {
            internal ITypeSymbol Type;
            internal string Name;              // null: a constructor
            internal ImmutableArray<ITypeSymbol>? Args;
            internal bool Getter, Setter, Constructor;
            internal bool MadeGeneric;         // .MakeGenericMethod(...) on the looked-up method
            internal Location Location;

            internal IEnumerable<IMethodSymbol> Methods()
            {
                if (Type == null || (Name == null && !Constructor)) yield break;
                if (Getter || Setter)
                {
                    foreach (var p in AllMembers(Type, Name).OfType<IPropertySymbol>())
                    {
                        var m = Getter ? p.GetMethod : p.SetMethod;
                        if (m != null) yield return m;
                    }
                    yield break;
                }
                IEnumerable<IMethodSymbol> cands = Constructor
                    ? (Type as INamedTypeSymbol)?.InstanceConstructors ?? ImmutableArray<IMethodSymbol>.Empty
                    : AllMembers(Type, Name).OfType<IMethodSymbol>();
                foreach (var m in cands)
                {
                    if (Args.HasValue && !SameArgs(m, Args.Value)) continue;
                    yield return m;
                }
            }

            private static IEnumerable<ISymbol> AllMembers(ITypeSymbol t, string name)
            {
                // AccessTools.Method searches base types when the type itself has no such member
                for (var x = t; x != null; x = x.BaseType)
                {
                    var found = x.GetMembers(name);
                    if (found.Length > 0) return found;
                }
                return ImmutableArray<ISymbol>.Empty;
            }

            private static bool SameArgs(IMethodSymbol m, ImmutableArray<ITypeSymbol> args)
            {
                if (m.Parameters.Length != args.Length) return false;
                for (int i = 0; i < args.Length; i++)
                {
                    var p = m.Parameters[i].Type;
                    if (args[i] == null) continue;
                    if (!SymbolEqualityComparer.Default.Equals(p.OriginalDefinition, args[i].OriginalDefinition)) return false;
                }
                return true;
            }
        }

        // ---- attributes ----

        internal static bool IsHarmonyType(ITypeSymbol t, string name)
            => t != null && t.Name == name && t.ContainingNamespace?.ToDisplayString() == HarmonyNs;

        /// <summary>The target of one patch method, merged from its class's and its own [HarmonyPatch] attributes.</summary>
        internal static Target FromAttributes(IMethodSymbol patchMethod)
        {
            var t = new Target();
            bool any = false;
            var chain = new List<INamedTypeSymbol>();
            for (var c = patchMethod.ContainingType; c != null; c = c.ContainingType) chain.Insert(0, c);
            foreach (var holder in chain.Cast<ISymbol>().Concat(new[] { patchMethod }))
                foreach (var a in holder.GetAttributes())
                    if (IsHarmonyType(a.AttributeClass, "HarmonyPatch")) { any = true; Merge(t, a); }
            if (!any) return null;
            t.Location = patchMethod.Locations.FirstOrDefault();
            return t;
        }

        private static void Merge(Target t, AttributeData a)
        {
            foreach (var arg in a.ConstructorArguments)
            {
                switch (arg.Kind)
                {
                    case TypedConstantKind.Type: t.Type = arg.Value as ITypeSymbol; break;
                    case TypedConstantKind.Primitive when arg.Value is string s:
                        // (string typeName, string methodName) gives the type by name: not resolved here
                        t.Name = s; break;
                    case TypedConstantKind.Enum when arg.Type?.Name == "MethodType":
                        var v = arg.Value is int i ? i : -1;
                        t.Getter = v == 1; t.Setter = v == 2; t.Constructor = v == 3;
                        break;
                    case TypedConstantKind.Array when arg.Type is IArrayTypeSymbol at && at.ElementType.Name == "Type":
                        t.Args = arg.Values.Select(x => x.Value as ITypeSymbol).ToImmutableArray();
                        break;
                }
            }
            foreach (var kv in a.NamedArguments)
            {
                if (kv.Key == "declaringType") t.Type = kv.Value.Value as ITypeSymbol;
                else if (kv.Key == "methodName") t.Name = kv.Value.Value as string;
            }
        }

        /// <summary>Is this method a Harmony patch method (by attribute or by Harmony's naming)?</summary>
        internal static string PatchKind(IMethodSymbol m)
        {
            foreach (var a in m.GetAttributes())
            {
                var n = a.AttributeClass?.Name;
                if (a.AttributeClass?.ContainingNamespace?.ToDisplayString() != HarmonyNs) continue;
                switch (n)
                {
                    case "HarmonyPrefix": return "Prefix";
                    case "HarmonyPostfix": return "Postfix";
                    case "HarmonyTranspiler": return "Transpiler";
                    case "HarmonyFinalizer": return "Finalizer";
                    case "HarmonyILManipulator": return "ILManipulator";
                }
            }
            if (!m.IsStatic) return null;
            switch (m.Name)
            {
                case "Prefix": case "Postfix": case "Transpiler": case "Finalizer": case "ILManipulator": return m.Name;
            }
            return null;
        }

        // ---- harmony.Patch(original, ...) ----

        /// <summary>The method an expression of type MethodBase/MethodInfo looks up, when it's plain enough.</summary>
        internal static Target FromExpression(IOperation op, int depth = 0)
        {
            if (op == null || depth > 4) return null;
            op = Strip(op);
            switch (op)
            {
                case ICoalesceOperation c: return FromExpression(c.Value, depth + 1);
                case ILocalReferenceOperation l: return FromExpression(SingleInitializer(l), depth + 1);
                case IInvocationOperation inv: return FromInvocation(inv, depth);
            }
            return null;
        }

        private static IOperation Strip(IOperation op)
        {
            while (op is IConversionOperation conv) op = conv.Operand;
            while (op is IParenthesizedOperation p) op = p.Operand;
            return op;
        }

        /// <summary>The initializer of a local that is assigned only where it's declared.</summary>
        private static IOperation SingleInitializer(ILocalReferenceOperation l)
        {
            var root = l.SemanticModel == null ? null : Root(l);
            if (root == null) return null;
            IOperation init = null; int writes = 0;
            foreach (var d in root.Descendants())
            {
                if (d is IVariableDeclaratorOperation v && SymbolEqualityComparer.Default.Equals(v.Symbol, l.Local))
                {
                    var i = v.GetVariableInitializer()?.Value;
                    if (i != null) { init = i; writes++; }
                }
                else if (d is ISimpleAssignmentOperation a && a.Target is ILocalReferenceOperation t && SymbolEqualityComparer.Default.Equals(t.Local, l.Local))
                { init = a.Value; writes++; }
            }
            return writes == 1 ? init : null;
        }

        private static IOperation Root(IOperation op)
        {
            while (op.Parent != null) op = op.Parent;
            return op;
        }

        private static Target FromInvocation(IInvocationOperation inv, int depth)
        {
            var m = inv.TargetMethod;
            if (m.Name == "MakeGenericMethod" && inv.Instance != null)
            {
                var inner = FromExpression(inv.Instance, depth + 1);
                if (inner != null) inner.MadeGeneric = true;
                return inner;
            }
            bool accessTools = m.ContainingType?.Name == "AccessTools" && m.ContainingType.ContainingNamespace?.ToDisplayString() == HarmonyNs;
            bool typeGetMethod = m.ContainingType?.ToDisplayString() == "System.Type" && (m.Name == "GetMethod" || m.Name == "GetConstructor" || m.Name == "GetProperty");
            if (!accessTools && !typeGetMethod) return null;
            var t = new Target { Location = inv.Syntax.GetLocation() };
            switch (m.Name)
            {
                case "Method": case "DeclaredMethod": case "GetMethod": break;
                case "PropertyGetter": case "DeclaredPropertyGetter": t.Getter = true; break;
                case "PropertySetter": case "DeclaredPropertySetter": t.Setter = true; break;
                case "Constructor": case "DeclaredConstructor": case "GetConstructor": t.Constructor = true; break;
                default: return null;
            }
            if (typeGetMethod)
            {
                t.Type = TypeOf(inv.Instance);
                if (!t.Constructor && inv.Arguments.Length > 0) t.Name = ConstString(inv.Arguments[0].Value);
                var types = inv.Arguments.FirstOrDefault(a => a.Parameter?.Type is IArrayTypeSymbol at && at.ElementType.Name == "Type");
                if (types != null) t.Args = TypeArray(types.Value);
            }
            else
            {
                if (m.IsGenericMethod) return null;   // AccessTools.Method<T>(...) etc.: rare, not read
                var args = inv.Arguments;
                if (args.Length == 0) return null;
                var first = args[0].Value;
                if (first.Type?.SpecialType == SpecialType.System_String && !t.Constructor)
                {
                    // AccessTools.Method("Type:Method"): the type is by name, not resolved
                    return null;
                }
                t.Type = TypeOf(first);
                if (!t.Constructor && args.Length > 1) t.Name = ConstString(args[1].Value);
                foreach (var a in args.Skip(1))
                    if (a.Parameter?.Name == "parameters" && a.ArgumentKind != ArgumentKind.DefaultValue) t.Args = TypeArray(a.Value);
            }
            if (t.Type == null || (!t.Constructor && t.Name == null && !t.Args.HasValue)) return null;
            return t;
        }

        private static IOperation FindInitializer(SemanticModel model, SyntaxNode declarator)
        {
            foreach (var n in declarator.ChildNodes())
            {
                var o = model.GetOperation(n);
                if (o is IFieldInitializerOperation fi) return fi.Value;
                if (o != null && o.Kind != OperationKind.None) return o;
            }
            return null;
        }

        /// <summary>The patch methods a HarmonyMethod expression names: new HarmonyMethod(typeof(X), "M"[, types]) or new HarmonyMethod(methodInfo).</summary>
        internal static IEnumerable<IMethodSymbol> PatchMethods(IOperation op)
        {
            op = op == null ? null : Strip(op);
            if (!(op is IObjectCreationOperation oc) || !IsHarmonyType(oc.Type, "HarmonyMethod") || oc.Arguments.Length == 0) return Enumerable.Empty<IMethodSymbol>();
            var first = oc.Arguments[0].Value;
            if (first.Type?.ToDisplayString() == "System.Type" && oc.Arguments.Length > 1)
            {
                var t = TypeOf(first); var n = ConstString(oc.Arguments[1].Value);
                if (t == null || n == null) return Enumerable.Empty<IMethodSymbol>();
                return t.GetMembers(n).OfType<IMethodSymbol>();
            }
            return FromExpression(first)?.Methods() ?? Enumerable.Empty<IMethodSymbol>();
        }

        internal static ITypeSymbol TypeOf(IOperation op)
        {
            op = op == null ? null : Strip(op);
            if (op is ITypeOfOperation to) return to.TypeOperand;
            if (op is IInvocationOperation gi && gi.TargetMethod.Name == "GetType" && gi.Arguments.Length == 0 && gi.Instance != null)
                return Strip(gi.Instance).Type;
            if (op is ILocalReferenceOperation l) { var i = SingleInitializer(l); return i == null ? null : TypeOf(i); }
            if (op is ICoalesceOperation co) return TypeOf(co.Value);
            // AccessTools.TypeByName("X"), Type.GetType("X"), someAssembly.GetType("X") with a constant name
            if (op is IInvocationOperation ti && ti.Arguments.Length >= 1 && op.SemanticModel != null
                && ((ti.TargetMethod.Name == "TypeByName" && IsHarmonyType(ti.TargetMethod.ContainingType, "AccessTools"))
                    || (ti.TargetMethod.Name == "GetType" && (ti.TargetMethod.ContainingType.ToDisplayString() == "System.Type" || ti.TargetMethod.ContainingType.ToDisplayString() == "System.Reflection.Assembly"))))
            {
                var n = ConstString(ti.Arguments[0].Value);
                return n == null ? null : TypeByName(op.SemanticModel.Compilation, n);
            }
            return null;
        }

        /// <summary>HarmonyX's TypeByName: the full name first, then the first type with that simple name.</summary>
        private static ITypeSymbol TypeByName(Compilation c, string name)
        {
            var t = c.GetTypeByMetadataName(name);
            if (t != null || name.Contains(".")) return t;
            var stack = new Stack<INamespaceSymbol>(); stack.Push(c.GlobalNamespace);
            while (stack.Count > 0)
            {
                var ns = stack.Pop();
                foreach (var m in ns.GetTypeMembers(name)) if (m.Arity == 0) return m;
                foreach (var sub in ns.GetNamespaceMembers()) stack.Push(sub);
            }
            return null;
        }

        internal static string ConstString(IOperation op)
        {
            op = op == null ? null : Strip(op);
            return op?.ConstantValue.HasValue == true ? op.ConstantValue.Value as string : null;
        }

        private static ImmutableArray<ITypeSymbol>? TypeArray(IOperation op)
        {
            op = Strip(op);
            if (op is IArrayCreationOperation ac && ac.Initializer != null)
            {
                var list = ac.Initializer.ElementValues.Select(TypeOf).ToImmutableArray();
                return list.Any(x => x == null) ? (ImmutableArray<ITypeSymbol>?)null : list;
            }
            if (op is IFieldReferenceOperation f && f.Field.Name == "EmptyTypes") return ImmutableArray<ITypeSymbol>.Empty;
            // a static readonly Type[] of this file: static readonly Type[] RpcArgs = { typeof(HawkNetReader), typeof(HawkRPCInfo) };
            if (op is IFieldReferenceOperation sf && sf.Field.IsStatic && sf.Field.IsReadOnly && op.SemanticModel != null)
                foreach (var r in sf.Field.DeclaringSyntaxReferences)
                {
                    if (r.SyntaxTree != op.SemanticModel.SyntaxTree) continue;
                    var init = op.SemanticModel.GetOperation(r.GetSyntax()) ?? null;
                    var v = (init as IFieldInitializerOperation)?.Value ?? FindInitializer(op.SemanticModel, r.GetSyntax());
                    if (v != null) return TypeArray(v);
                }
            if (op is ILocalReferenceOperation l) { var i = SingleInitializer(l); return i == null ? null : TypeArray(i); }
            if (op is IInvocationOperation e && e.TargetMethod.Name == "Empty" && e.TargetMethod.ContainingType?.Name == "Array") return ImmutableArray<ITypeSymbol>.Empty;
            return null;
        }
    }
}
