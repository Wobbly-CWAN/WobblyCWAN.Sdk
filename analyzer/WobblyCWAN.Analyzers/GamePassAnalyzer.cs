using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace WobblyCWAN.Analyzers
{
    /// <summary>
    /// The SDK's analyzer: code that compiles for both editions but breaks, or quietly does nothing, on Game Pass (IL2CPP).
    /// It runs on both target frameworks, so a Steam-first author sees the warnings before any Game Pass test. A project
    /// built with Editions=Steam (no Game Pass build) gets none of them.
    /// </summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public sealed class GamePassAnalyzer : DiagnosticAnalyzer
    {
        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(
            Rules.SmallStruct, Rules.Transpiler, Rules.FieldRef, Rules.Delegate, Rules.Interface, Rules.FieldByName);

        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterCompilationStartAction(Start);
        }

        private static void Start(CompilationStartAnalysisContext start)
        {
            var opts = start.Options.AnalyzerConfigOptionsProvider.GlobalOptions;
            if (opts.TryGetValue("build_property.WobblyGamePassBuild", out var gp) && gp.Trim().ToLowerInvariant() == "false") return;
            var gt = new GameTypes(start.Compilation);
            var wrappers = new Wrappers();
            start.RegisterSymbolAction(c => PatchClass(c, gt), SymbolKind.NamedType);
            start.RegisterSymbolAction(c => FieldParameters(c, gt), SymbolKind.Method);
            start.RegisterOperationAction(c => Invocation(c, gt, wrappers), OperationKind.Invocation);
            start.RegisterCompilationEndAction(c => wrappers.Report(c, gt));
            start.RegisterOperationAction(c => FieldReference(c, gt), OperationKind.FieldReference);
            start.RegisterOperationAction(c => DelegateCreation(c, gt), OperationKind.DelegateCreation);
            start.RegisterOperationAction(c => Conversion(c, gt), OperationKind.Conversion);
            start.RegisterOperationAction(c => TypeTest(c, gt), OperationKind.IsType, OperationKind.DeclarationPattern, OperationKind.TypePattern, OperationKind.RecursivePattern);
        }

        // ================================================================ rules 1 and 2: Harmony patch targets

        /// <summary>[HarmonyPatch] classes: each distinct target once, at the class (or the patch method that names it).</summary>
        private static void PatchClass(SymbolAnalysisContext c, GameTypes gt)
        {
            var type = (INamedTypeSymbol)c.Symbol;
            var seen = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
            foreach (var m in type.GetMembers().OfType<IMethodSymbol>())
            {
                var kind = HarmonyTargets.PatchKind(m);
                if (kind == null) continue;
                var target = HarmonyTargets.FromAttributes(m);
                if (target == null) continue;
                var loc = m.Locations.FirstOrDefault();
                var methods = target.Methods().ToList();
                if (kind == "Transpiler" || kind == "ILManipulator")
                {
                    if (methods.Count == 0 || methods.Any(x => gt.IsGame(x.ContainingType)))
                        c.ReportDiagnostic(Diagnostic.Create(Rules.Transpiler, loc,
                            $"{kind} on {Describe(target, methods)}: Game Pass runs game methods as native code, with no IL to rewrite. Use a prefix or postfix (MultipleHouses' prefix wrapper is the example)."));
                }
                bool small = false;
                foreach (var t in methods)
                    if (seen.Add(t)) small |= CheckTarget(t, false, loc, gt, c.ReportDiagnostic);
                if (!small && methods.Count == 0) PatchParameters(m, Describe(target, methods), loc, gt, c.ReportDiagnostic);
            }
        }

        // Harmony hands the original's arguments to a patch method by name (or __0, __1...): a patch method's own
        // parameter of a small struct type shows the target takes one, even when the target can't be read.
        private static readonly HashSet<string> Injected = new HashSet<string>
            { "__instance", "__state", "__result", "__args", "__originalMethod", "__runOriginal", "__exception", "__resultRef" };

        private static bool PatchParameters(IMethodSymbol patch, string target, Location loc, GameTypes gt, System.Action<Diagnostic> report)
        {
            foreach (var p in patch.Parameters)
            {
                if (p.RefKind != RefKind.None || Injected.Contains(p.Name) || p.Name.StartsWith("___")) continue;
                if (SmallStruct(p.Type, $"takes {p.Name} as", target, loc, gt, report)) return true;
            }
            return false;
        }

        /// <summary>Rules 1 and 2 on one resolved target; true when rule 1 reported.</summary>
        private static bool CheckTarget(IMethodSymbol t, bool madeGeneric, Location loc, GameTypes gt, System.Action<Diagnostic> report)
        {
            if (!gt.IsGame(t.ContainingType)) return false;
            var name = t.ContainingType.Name + "." + (t.MethodKind == MethodKind.Constructor ? "ctor" : t.Name);
            if (t.IsGenericMethod || madeGeneric || IsInGenericType(t.ContainingType))
                report(Diagnostic.Create(Rules.Transpiler, loc,
                    $"Harmony patch on {name}, a {(t.IsGenericMethod || madeGeneric ? "generic method" : "method of a generic type")}: on Game Pass each instantiation is its own native function and BepInEx 6 can't patch it. Patch a non-generic caller."));
            bool small = false;
            foreach (var p in t.Parameters)
            {
                if (p.RefKind != RefKind.None) continue;
                small |= SmallStruct(p.Type, $"takes {p.Name} as", name, loc, gt, report);
            }
            if (!t.ReturnsVoid && !t.ReturnsByRef) small |= SmallStruct(t.ReturnType, "returns", name, loc, gt, report);
            return small;
        }

        private static bool IsInGenericType(INamedTypeSymbol t)
        {
            for (var x = t; x != null; x = x.ContainingType) if (x.IsGenericType) return true;
            return false;
        }

        private static bool SmallStruct(ITypeSymbol type, string how, string method, Location loc, GameTypes gt, System.Action<Diagnostic> report)
        {
            if (!gt.IsNonBlittableStruct(type)) return false;
            var size = gt.NativeSize(type);
            if (size != 1 && size != 2 && size != 4 && size != 8) return false;
            var fix = type.Name == "HawkRPCInfo"
                ? "Gate game RPC handlers with ModRpc.Guard (ModdingToolkit) instead"
                : "Patch a caller or callee that doesn't take it";
            report(Diagnostic.Create(Rules.SmallStruct, loc, method, how, type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat), size, fix));
            return true;
        }

        private static string Describe(HarmonyTargets.Target t, List<IMethodSymbol> methods)
            => methods.Count > 0 ? methods[0].ContainingType.Name + "." + methods[0].Name
             : t?.Type != null ? (t.Name != null ? t.Type.Name + "." + t.Name : "a " + t.Type.Name + " method") : "a game method";

        // ================================================================ invocations: harmony.Patch, field lookups, ConvertDelegate, struct calls

        private static void Invocation(OperationAnalysisContext c, GameTypes gt, Wrappers wrappers)
        {
            var inv = (IInvocationOperation)c.Operation;
            var m = inv.TargetMethod;
            var owner = m.ContainingType;
            if (owner == null) return;

            // harmony.Patch(original, prefix, postfix, transpiler, finalizer, ilmanipulator)
            if (m.Name == "Patch" && HarmonyTargets.IsHarmonyType(owner, "Harmony") && inv.Arguments.Length > 0)
            {
                var orig = inv.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == 0);
                var target = orig == null ? null : HarmonyTargets.FromExpression(orig.Value);
                var methods = target?.Methods().ToList() ?? new List<IMethodSymbol>();
                var loc = inv.Syntax.GetLocation();
                foreach (var a in inv.Arguments)
                {
                    var pn = a.Parameter?.Name;
                    if ((pn == "transpiler" || pn == "ilmanipulator") && a.ArgumentKind != ArgumentKind.DefaultValue && !IsNull(a.Value)
                        && (methods.Count == 0 || methods.Any(x => gt.IsGame(x.ContainingType))))
                        c.ReportDiagnostic(Diagnostic.Create(Rules.Transpiler, loc,
                            $"{(pn == "transpiler" ? "Transpiler" : "ILManipulator")} on {(target == null ? "a method" : Describe(target, methods))}: Game Pass runs game methods as native code, with no IL to rewrite. Use a prefix or postfix."));
                }
                bool small = false;
                foreach (var t in methods.Distinct<IMethodSymbol>(SymbolEqualityComparer.Default)) small |= CheckTarget(t, target.MadeGeneric, loc, gt, c.ReportDiagnostic);
                if (small || methods.Count > 0) return;
                // the target's name can't be read: its argument types, then the patch methods' parameters
                if (target?.Args != null && (target.Type == null || gt.IsGame(target.Type)))
                    foreach (var at in target.Args.Value)
                        if (at != null && SmallStruct(at, "takes", Describe(target, methods), loc, gt, c.ReportDiagnostic)) return;
                foreach (var a in inv.Arguments)
                {
                    if (a.ArgumentKind == ArgumentKind.DefaultValue || !HarmonyTargets.IsHarmonyType(a.Parameter?.Type, "HarmonyMethod")) continue;
                    foreach (var pm in HarmonyTargets.PatchMethods(a.Value))
                        if (PatchParameters(pm, Describe(target, methods), loc, gt, c.ReportDiagnostic)) return;
                }
                return;
            }

            // rule 6: field lookups by name on a game type, directly or through a helper of this project
            FieldLookup(c, inv, gt, wrappers);
            wrappers.Call(inv, gt);

            // rule 4: DelegateSupport.ConvertDelegate<T>(...)
            if (m.Name == "ConvertDelegate" && owner.Name == "DelegateSupport" && m.TypeArguments.Length == 1)
            {
                var why = BadDelegate(m.TypeArguments[0], gt);
                if (why != null) c.ReportDiagnostic(Diagnostic.Create(Rules.Delegate, inv.Syntax.GetLocation(), "DelegateSupport.ConvertDelegate makes", m.TypeArguments[0].Name, why));
            }

            // rule 3: a void method called on a game struct field changes the field on Steam, a copy on Game Pass
            if (!m.IsStatic && m.ReturnsVoid && Strip(inv.Instance) is IFieldReferenceOperation f && f.Field.Type.IsValueType
                && !f.Field.IsConst && gt.FieldsBecomeProperties(f.Field.ContainingType) && f.Field.Type.TypeKind != TypeKind.Enum)
                c.ReportDiagnostic(Diagnostic.Create(Rules.FieldRef, inv.Syntax.GetLocation(),
                    $"Calls {m.Name}() on the game field {f.Field.ContainingType.Name}.{f.Field.Name}: on Game Pass it's a property, so the call changes a copy. Copy it to a local, call {m.Name}() there and write it back."));
        }

        private static bool IsNull(IOperation op)
        {
            op = Strip(op);
            return op == null || (op.ConstantValue.HasValue && op.ConstantValue.Value == null);
        }

        private static IOperation Strip(IOperation op)
        {
            while (op is IConversionOperation conv && conv.IsImplicit) op = conv.Operand;
            while (op is IParenthesizedOperation p) op = p.Operand;
            return op;
        }

        private static void FieldLookup(OperationAnalysisContext c, IInvocationOperation inv, GameTypes gt, Wrappers wrappers)
        {
            var m = inv.TargetMethod;
            var owner = m.ContainingType;
            ITypeSymbol type = null; string name = null, how = null;
            IArgumentOperation Arg(int i) => inv.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == i);
            bool firstIsType = m.Parameters.Length > 0 && m.Parameters[0].Type.ToDisplayString() == "System.Type";

            if (HarmonyTargets.IsHarmonyType(owner, "AccessTools"))
            {
                switch (m.Name)
                {
                    case "Field": case "DeclaredField":
                    case "GetDeclaredFields": case "GetFieldNames":
                        if (!firstIsType) return;
                        type = HarmonyTargets.TypeOf(Arg(0)?.Value);
                        if (m.Parameters.Length > 1) name = HarmonyTargets.ConstString(Arg(1)?.Value);
                        how = "AccessTools." + m.Name;
                        break;
                    case "FieldRefAccess": case "StaticFieldRefAccess":
                        if (firstIsType) { type = HarmonyTargets.TypeOf(Arg(0)?.Value); name = HarmonyTargets.ConstString(Arg(1)?.Value); }
                        else if (m.TypeArguments.Length == 2 && m.Parameters.Length == 1 && m.Parameters[0].Type.SpecialType == SpecialType.System_String)
                        { type = m.TypeArguments[0]; name = HarmonyTargets.ConstString(Arg(0)?.Value); }
                        else return;
                        how = "AccessTools." + m.Name;
                        break;
                    default: return;
                }
            }
            else if (owner.ToDisplayString() == "System.Type" && (m.Name == "GetField" || m.Name == "GetFields"))
            {
                type = HarmonyTargets.TypeOf(inv.Instance);
                if (m.Name == "GetField") name = HarmonyTargets.ConstString(Arg(0)?.Value);
                how = "Type." + m.Name;
            }
            else if (owner.Name == "RuntimeReflectionExtensions" && (m.Name == "GetRuntimeField" || m.Name == "GetRuntimeFields"))
            {
                type = HarmonyTargets.TypeOf(Arg(0)?.Value);
                if (m.Name == "GetRuntimeField") name = HarmonyTargets.ConstString(Arg(1)?.Value);
                how = m.Name;
            }
            else if (HarmonyTargets.IsHarmonyType(owner.OriginalDefinition, "Traverse") && m.Name == "Field" && inv.Instance != null)
            {
                type = TraverseRoot(inv.Instance);
                name = HarmonyTargets.ConstString(Arg(0)?.Value);
                how = "Traverse.Field";
            }
            else return;

            if (type == null)
            {
                // a helper of this project that looks up a field of a Type it's given: its callers are checked instead
                var typeArg = owner.ToDisplayString() == "System.Type" ? inv.Instance : Arg(0)?.Value;
                if (Strip(typeArg) is IParameterReferenceOperation tp && tp.Parameter.ContainingSymbol is IMethodSymbol helper
                    && helper.MethodKind == MethodKind.Ordinary && tp.Parameter.Type.ToDisplayString() == "System.Type")
                {
                    var nameArg = owner.ToDisplayString() == "System.Type" ? Arg(0)?.Value : m.Parameters.Length > 1 ? Arg(1)?.Value : null;
                    var np = Strip(nameArg) as IParameterReferenceOperation;
                    wrappers.Define(helper, tp.Parameter.Ordinal, np != null && SymbolEqualityComparer.Default.Equals(np.Parameter.ContainingSymbol, helper) ? np.Parameter.Ordinal : -1, name, how);
                }
                return;
            }
            if (!gt.FieldsBecomeProperties(type)) return;
            var what = name != null ? $"{type.Name}.{name} looked up by name ({how})" : $"{type.Name}'s fields looked up by name ({how})";
            c.ReportDiagnostic(Diagnostic.Create(Rules.FieldByName, inv.Syntax.GetLocation(), what, name != null ? "x." + name : "x.field"));
        }

        private static ITypeSymbol TraverseRoot(IOperation op)
        {
            op = Strip(op);
            if (op is IInvocationOperation i && i.TargetMethod.Name == "Create" && HarmonyTargets.IsHarmonyType(i.TargetMethod.ContainingType.OriginalDefinition, "Traverse"))
            {
                if (i.TargetMethod.TypeArguments.Length == 1) return i.TargetMethod.TypeArguments[0];
                var a = i.Arguments.FirstOrDefault();
                if (a == null) return null;
                var v = Strip(a.Value);
                return v.Type?.ToDisplayString() == "System.Type" ? HarmonyTargets.TypeOf(v) : v.Type;
            }
            if (op is IObjectCreationOperation oc && HarmonyTargets.IsHarmonyType(oc.Type, "Traverse") && oc.Arguments.Length == 1)
            {
                var v = Strip(oc.Arguments[0].Value);
                return v.Type?.ToDisplayString() == "System.Type" ? HarmonyTargets.TypeOf(v) : v.Type;
            }
            return null;
        }

        // ================================================================ rule 6: Harmony ___field parameters

        private static void FieldParameters(SymbolAnalysisContext c, GameTypes gt)
        {
            var m = (IMethodSymbol)c.Symbol;
            foreach (var p in m.Parameters)
            {
                if (!p.Name.StartsWith("___") || p.Name.Length <= 3) continue;
                var field = p.Name.Substring(3);
                var target = HarmonyTargets.FromAttributes(m)?.Methods().FirstOrDefault();
                // a patch on our own code (rare) keeps real fields; anything else, resolved or not, is the game
                if (target != null && !gt.IsGame(target.ContainingType)) continue;
                var owner = target != null ? target.ContainingType.Name + "." + field : field;
                c.ReportDiagnostic(Diagnostic.Create(Rules.FieldByName, p.Locations.FirstOrDefault(),
                    $"Harmony parameter {p.Name} injects the field {owner} by name", "__instance." + field));
            }
        }

        // ================================================================ rule 3: refs to game fields, writes into struct fields

        private static void FieldReference(OperationAnalysisContext c, GameTypes gt)
        {
            var op = (IFieldReferenceOperation)c.Operation;
            var f = op.Field;
            if (f.IsConst || f.ContainingType == null || f.ContainingType.TypeKind == TypeKind.Enum) return;
            if (!gt.FieldsBecomeProperties(f.ContainingType)) return;
            var name = f.ContainingType.Name + "." + f.Name;

            if (TakesRef(op))
            {
                c.ReportDiagnostic(Diagnostic.Create(Rules.FieldRef, op.Syntax.GetLocation(),
                    $"A reference to the game field {name}: on Game Pass it's a property, so there's nothing to reference. Copy it to a local, change that and write it back."));
                return;
            }
            if (!f.Type.IsValueType) return;
            // a.structField.x = ...: climb the member chain while it stays inside the struct
            IOperation cur = op;
            while (cur.Parent is IMemberReferenceOperation mr && mr.Instance == cur && !(mr is IMethodReferenceOperation)) cur = mr;
            if (cur == op) return;
            if (IsWritten(cur))
            {
                var member = ((IMemberReferenceOperation)cur).Member.Name;
                c.ReportDiagnostic(Diagnostic.Create(Rules.FieldRef, cur.Syntax.GetLocation(),
                    $"Writes {member} inside the game field {name}: on Game Pass {f.Name} is a property, so this changes a copy. Copy {f.Name} to a local, change it and write it back."));
            }
        }

        private static bool TakesRef(IOperation op)
        {
            var p = op.Parent;
            while (p is IParenthesizedOperation) { op = p; p = p.Parent; }
            switch (p)
            {
                case IArgumentOperation a: return a.Parameter != null && a.Parameter.RefKind != RefKind.None;
                case IAddressOfOperation _: return true;
                case IVariableInitializerOperation vi:
                    return vi.Parent is IVariableDeclaratorOperation d && d.Symbol.RefKind != RefKind.None;
                case IReturnOperation r:
                    return r.SemanticModel?.GetEnclosingSymbol(r.Syntax.SpanStart) is IMethodSymbol ms && ms.ReturnsByRef;
                case ISimpleAssignmentOperation sa: return sa.IsRef && sa.Value == op;
            }
            return false;
        }

        private static bool IsWritten(IOperation op)
        {
            var p = op.Parent;
            switch (p)
            {
                case ISimpleAssignmentOperation a: return a.Target == op;
                case ICompoundAssignmentOperation ca: return ca.Target == op;
                case IIncrementOrDecrementOperation id: return id.Target == op;
                case ICoalesceAssignmentOperation co: return co.Target == op;
                case IArgumentOperation arg: return arg.Parameter != null && (arg.Parameter.RefKind == RefKind.Ref || arg.Parameter.RefKind == RefKind.Out);
                case IAddressOfOperation _: return true;
            }
            return false;
        }

        // ================================================================ rule 4: game delegates with struct parameters

        /// <summary>Why this game delegate can't be converted on Game Pass, or null.</summary>
        private static string BadDelegate(ITypeSymbol t, GameTypes gt)
        {
            if (t == null || !gt.IsGame(t)) return null;
            var invoke = GameTypes.Invoke(t);
            if (invoke == null) return null;
            foreach (var p in invoke.Parameters)
                if (p.RefKind == RefKind.None && gt.IsNonBlittableStruct(p.Type))
                    return $"parameter {p.Name} ({p.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)})";
            if (!invoke.ReturnsVoid && gt.IsNonBlittableStruct(invoke.ReturnType))
                return $"return value ({invoke.ReturnType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)})";
            return null;
        }

        private static void DelegateCreation(OperationAnalysisContext c, GameTypes gt)
        {
            var op = (IDelegateCreationOperation)c.Operation;
            var why = BadDelegate(op.Type, gt);
            if (why != null) c.ReportDiagnostic(Diagnostic.Create(Rules.Delegate, op.Syntax.GetLocation(), "Makes", op.Type.Name, why));
        }

        // ================================================================ rules 4 and 5: conversions

        private static void Conversion(OperationAnalysisContext c, GameTypes gt)
        {
            var op = (IConversionOperation)c.Operation;
            // Game Pass shape: interop delegates convert from System delegates through a generated implicit operator
            if (op.OperatorMethod != null && GameTypes.IsInteropDelegate(op.Type))
            {
                var why = BadDelegate(op.Type, gt);
                if (why != null) c.ReportDiagnostic(Diagnostic.Create(Rules.Delegate, op.Syntax.GetLocation(), "Converts a delegate to", op.Type.Name, why));
                return;
            }
            if (op.IsImplicit && !op.IsTryCast) return;
            if (!op.Conversion.IsReference && !op.IsTryCast) return;
            if (!gt.IsGameInterface(op.Type)) return;
            if (op.Operand.Type != null && SymbolEqualityComparer.Default.Equals(op.Operand.Type, op.Type)) return;
            c.ReportDiagnostic(Diagnostic.Create(Rules.Interface, op.Syntax.GetLocation(), op.IsTryCast ? "'as'" : "A cast", op.Type.Name));
        }

        /// <summary>
        /// One level of helpers: a method of this project that passes its own Type parameter to a field lookup
        /// (NeedField(Type t, string name) => AccessTools.Field(t, name)) is reported at the calls that give it a game type.
        /// Collected while the compilation is analysed, matched at its end.
        /// </summary>
        private sealed class Wrappers
        {
            private sealed class Helper { internal int TypeArg, NameArg; internal string Name, How; }
            private readonly System.Collections.Concurrent.ConcurrentDictionary<IMethodSymbol, Helper> helpers =
                new System.Collections.Concurrent.ConcurrentDictionary<IMethodSymbol, Helper>(SymbolEqualityComparer.Default);
            private readonly System.Collections.Concurrent.ConcurrentBag<(IMethodSymbol callee, ITypeSymbol[] types, string[] names, Location loc)> calls =
                new System.Collections.Concurrent.ConcurrentBag<(IMethodSymbol, ITypeSymbol[], string[], Location)>();

            internal void Define(IMethodSymbol helper, int typeArg, int nameArg, string name, string how)
            {
                // a helper that handles Game Pass itself (it also tries the property) says so with
                // [SuppressMessage("GamePass", "CWAN006", Justification = ...)] on the method or its class: its callers are fine
                // ([assembly: SuppressMessage(..., Scope = "type", Target = "~T:Ns.Helpers")] in GlobalSuppressions.cs works too)
                if (Suppressed(helper) || Suppressed(helper.ContainingType) || SuppressedInAssembly(helper)) return;
                helpers.TryAdd(helper.OriginalDefinition, new Helper { TypeArg = typeArg, NameArg = nameArg, Name = name, How = how });
            }

            private static bool SuppressedInAssembly(IMethodSymbol helper)
            {
                var ids = new[] { helper.GetDocumentationCommentId(), helper.ContainingType?.GetDocumentationCommentId() };
                foreach (var a in helper.ContainingAssembly.GetAttributes())
                {
                    if (!IsOurs(a)) continue;
                    var target = a.NamedArguments.FirstOrDefault(n => n.Key == "Target").Value.Value as string;
                    if (target != null && ids.Contains(target.StartsWith("~") ? target.Substring(1) : target)) return true;
                }
                return false;
            }

            private static bool IsOurs(AttributeData a)
                => a.AttributeClass?.Name == "SuppressMessageAttribute" && a.ConstructorArguments.Length >= 2
                   && a.ConstructorArguments[0].Value as string == "GamePass"
                   && (a.ConstructorArguments[1].Value as string ?? "").StartsWith(Rules.FieldByName.Id);

            private static bool Suppressed(ISymbol s)
                => s != null && s.GetAttributes().Any(IsOurs);

            internal void Call(IInvocationOperation inv, GameTypes gt)
            {
                var m = inv.TargetMethod;
                if (m.Locations.Length == 0 || !m.Locations[0].IsInSource) return;
                ITypeSymbol[] types = null; string[] names = null;
                foreach (var a in inv.Arguments)
                {
                    if (a.Parameter == null) continue;
                    var t = a.Parameter.Type.ToDisplayString() == "System.Type" ? HarmonyTargets.TypeOf(a.Value) : null;
                    if (t != null && gt.FieldsBecomeProperties(t)) { types = types ?? new ITypeSymbol[m.Parameters.Length]; types[a.Parameter.Ordinal] = t; }
                    var s = HarmonyTargets.ConstString(a.Value);
                    if (s != null) { names = names ?? new string[m.Parameters.Length]; names[a.Parameter.Ordinal] = s; }
                }
                if (types != null) calls.Add((m.OriginalDefinition, types, names, inv.Syntax.GetLocation()));
            }

            internal void Report(CompilationAnalysisContext c, GameTypes gt)
            {
                foreach (var (callee, types, names, loc) in calls)
                {
                    if (!helpers.TryGetValue(callee, out var h) || h.TypeArg >= types.Length || types[h.TypeArg] == null) continue;
                    var name = h.NameArg >= 0 && names != null && h.NameArg < names.Length ? names[h.NameArg] : h.Name;
                    var type = types[h.TypeArg];
                    var what = name != null ? $"{type.Name}.{name} looked up by name ({callee.Name}, through {h.How})" : $"{type.Name}'s fields looked up by name ({callee.Name}, through {h.How})";
                    c.ReportDiagnostic(Diagnostic.Create(Rules.FieldByName, loc, what, name != null ? "x." + name : "x.field"));
                }
            }
        }

        private static void TypeTest(OperationAnalysisContext c, GameTypes gt)
        {
            ITypeSymbol t, input;
            switch (c.Operation)
            {
                case IIsTypeOperation it: t = it.TypeOperand; input = it.ValueOperand.Type; break;
                case IDeclarationPatternOperation dp: t = dp.MatchedType; input = dp.InputType; break;
                case ITypePatternOperation tp: t = tp.MatchedType; input = tp.InputType; break;
                case IRecursivePatternOperation rp: t = rp.MatchedType; input = rp.InputType; break;
                default: return;
            }
            if (t == null || !gt.IsGameInterface(t)) return;
            if (input != null && SymbolEqualityComparer.Default.Equals(input, t)) return;
            c.ReportDiagnostic(Diagnostic.Create(Rules.Interface, c.Operation.Syntax.GetLocation(), "A type test", t.Name));
        }
    }
}
