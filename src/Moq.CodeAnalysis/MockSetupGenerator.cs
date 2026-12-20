using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Moq.CodeAnalysis
{
    readonly struct EquatableArray<T> : IEquatable<EquatableArray<T>>
        where T : IEquatable<T>
    {
        public static readonly EquatableArray<T> Empty = new(ImmutableArray<T>.Empty);

        readonly ImmutableArray<T> items;

        public EquatableArray(ImmutableArray<T> items) => this.items = items;

        public int Length => items.IsDefault ? 0 : items.Length;

        public ImmutableArray<T> AsImmutableArray() => items.IsDefault ? ImmutableArray<T>.Empty : items;

        public bool Equals(EquatableArray<T> other)
        {
            var left = AsImmutableArray();
            var right = other.AsImmutableArray();
            if (left.Length != right.Length)
                return false;

            for (var i = 0; i < left.Length; i++)
            {
                if (!left[i].Equals(right[i]))
                    return false;
            }

            return true;
        }

        public override bool Equals(object? obj) => obj is EquatableArray<T> other && Equals(other);

        public override int GetHashCode()
        {
            var array = AsImmutableArray();
            var hash = array.Length;
            for (var i = 0; i < array.Length; i++)
                hash = unchecked((hash * 397) ^ array[i].GetHashCode());
            return hash;
        }
    }

    /// <summary>
    /// Generates C# 14 extension members on <c>IMock&lt;T&gt;</c> for every overridable 
    /// instance member of each distinct mocked <c>T</c>, which set up the member and 
    /// return a typed <c>ISetup</c>. Mocked types are discovered from generic invocations 
    /// of <c>[MockGenerator]</c> methods, object creations of <c>[MockGenerator]</c> types 
    /// and constructors, <c>Get</c> invocations returning mocks (i.e. <c>Mock.Get(instance)</c>) 
    /// and any reference to a closed <c>IMock&lt;T&gt;</c> or <c>Mock&lt;T&gt;</c>.
    /// </summary>
    [Generator(LanguageNames.CSharp)]
    public class MockSetupGenerator : IIncrementalGenerator
    {
        /// <summary>
        /// The minimum C# language version (as its numeric <see cref="LanguageVersion"/> value) 
        /// that supports extension members.
        /// </summary>
        internal const int ExtensionMembersVersion = 1400;

        static readonly ConditionalWeakTable<Compilation, Lazy<SetupCompilationInfo>> compilationInfos = new();

        /// <summary>
        /// Reported when the project's C# version does not support extension members.
        /// </summary>
        public static DiagnosticDescriptor LanguageVersionNotSupported { get; } = new(
            "MOQ010",
            "Typed mock setups require C# 14 or later",
            "Typed setups for mocks are not generated since the project uses C# {0}. Set <LangVersion>latest</LangVersion> in the project, or use Setup(() => ...) instead.",
            "Moq",
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true);

        /// <summary>
        /// Names of the tracked incremental steps.
        /// </summary>
        public static class TrackingNames
        {
            /// <summary>Mocked type identifiers found at each usage.</summary>
            public const string MockedTypes = nameof(MockedTypes);
            /// <summary>Distinct mocked type identifiers across the compilation.</summary>
            public const string DistinctTypes = nameof(DistinctTypes);
            /// <summary>Rendered setup extensions for each distinct mocked type.</summary>
            public const string Setups = nameof(Setups);
        }

        /// <inheritdoc />
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var types = context.SyntaxProvider
                .CreateSyntaxProvider(
                    static (node, _) => node is CompilationUnitSyntax,
                    static (context, cancellation) => GetFileMockedTypes(context, cancellation))
                .SelectMany(static (ids, _) => ids.AsImmutableArray())
                .WithTrackingName(TrackingNames.MockedTypes)
                .Collect()
                .Select(static (ids, _) => DistinctSorted(ids));

            var language = context.ParseOptionsProvider
                .Select(static (options, _) => options is CSharpParseOptions csharp ? (int)csharp.LanguageVersion : 0);

            var supported = types
                .Combine(language)
                .SelectMany(static (pair, _) => pair.Right >= ExtensionMembersVersion ? pair.Left.AsImmutableArray() : ImmutableArray<MockedType>.Empty)
                .WithTrackingName(TrackingNames.DistinctTypes);

            var batch = supported
                .Collect()
                .Combine(context.CompilationProvider.Combine(language))
                .Select(static (pair, cancellation) => MockSetupRenderer.RenderBatch(pair.Right.Left, pair.Left, pair.Right.Right, cancellation));

            var setups = batch
                .SelectMany(static (result, _) => result.Setups.AsImmutableArray())
                .WithTrackingName(TrackingNames.Setups);

            context.RegisterSourceOutput(setups, static (context, setup) => context.AddSource(setup.HintName, setup.Source));

            var emitPriorityAttribute = batch
                .Select(static (result, _) => result.NeedsOverloadResolutionPriority)
                .Combine(context.CompilationProvider)
                .Select(static (pair, _) => pair.Left && !HasAccessibleOverloadResolutionPriorityAttribute(pair.Right));

            context.RegisterSourceOutput(emitPriorityAttribute, static (context, emit) =>
            {
                if (emit)
                    context.AddSource(OverloadResolutionPriorityHintName, OverloadResolutionPrioritySource);
            });

            context.RegisterSourceOutput(
                types.Combine(language).Select(static (pair, _) => pair.Left.Length > 0 && pair.Right < ExtensionMembersVersion ? pair.Right : 0),
                static (context, version) =>
                {
                    if (version > 0)
                        context.ReportDiagnostic(Diagnostic.Create(LanguageVersionNotSupported, null, ((LanguageVersion)version).ToDisplayString()));
                });
        }

        const string OverloadResolutionPriorityHintName = "MockSetupExtensions.OverloadResolutionPriorityAttribute.g.cs";

        const string OverloadResolutionPrioritySource =
            """
            // <auto-generated/>
            #nullable enable

            namespace System.Runtime.CompilerServices
            {
                /// <summary>
                /// Specifies the priority of a member in overload resolution. When unspecified, the default priority is 0.
                /// </summary>
                [global::System.AttributeUsage(global::System.AttributeTargets.Method | global::System.AttributeTargets.Constructor | global::System.AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
                internal sealed class OverloadResolutionPriorityAttribute(int priority) : global::System.Attribute
                {
                    /// <summary>
                    /// The priority of the member.
                    /// </summary>
                    public int Priority => priority;
                }
            }

            """;

        static bool HasAccessibleOverloadResolutionPriorityAttribute(Compilation compilation)
        {
            var types = compilation.GetTypesByMetadataName("System.Runtime.CompilerServices.OverloadResolutionPriorityAttribute");
            for (var i = 0; i < types.Length; i++)
            {
                var type = types[i];
                if (!compilation.IsSymbolAccessibleWithin(type, compilation.Assembly) ||
                    IsEmbeddedInAnotherAssembly(type, compilation))
                    continue;

                var ctors = type.InstanceConstructors;
                for (var j = 0; j < ctors.Length; j++)
                {
                    var ctor = ctors[j];
                    if (ctor.Parameters.Length == 1 &&
                        ctor.Parameters[0].Type.SpecialType == SpecialType.System_Int32 &&
                        compilation.IsSymbolAccessibleWithin(ctor, compilation.Assembly))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        static bool IsEmbeddedInAnotherAssembly(INamedTypeSymbol type, Compilation compilation)
        {
            if (SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly))
                return false;

            var attrs = type.GetAttributes();
            for (var i = 0; i < attrs.Length; i++)
            {
                if (attrs[i].AttributeClass is
                    {
                        Name: "EmbeddedAttribute",
                        ContainingNamespace:
                        {
                            Name: "CodeAnalysis",
                            ContainingNamespace:
                            {
                                Name: "Microsoft",
                                ContainingNamespace.IsGlobalNamespace: true
                            }
                        }
                    })
                {
                    return true;
                }
            }

            return false;
        }

        static EquatableArray<MockedType> DistinctSorted(ImmutableArray<MockedType> ids)
        {
            if (ids.IsEmpty)
                return EquatableArray<MockedType>.Empty;

            var unique = new HashSet<MockedType>();
            for (var i = 0; i < ids.Length; i++)
                unique.Add(ids[i]);

            var sorted = unique.ToArray();
            Array.Sort(sorted, static (left, right) =>
            {
                var cmp = StringComparer.Ordinal.Compare(left.Id, right.Id);
                return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(left.Assembly, right.Assembly);
            });

            return new EquatableArray<MockedType>(ImmutableArray.Create(sorted));
        }

        static EquatableArray<MockedType> GetFileMockedTypes(GeneratorSyntaxContext context, CancellationToken cancellation)
        {
            if (context.Node is not CompilationUnitSyntax unit)
                return EquatableArray<MockedType>.Empty;

            var info = compilationInfos.GetValue(
                context.SemanticModel.Compilation,
                static c => new Lazy<SetupCompilationInfo>(() => new SetupCompilationInfo(c), LazyThreadSafetyMode.ExecutionAndPublication)).Value;
            if (!info.HasMoq)
                return EquatableArray<MockedType>.Empty;

            HashSet<string>? localAliases = null;
            foreach (var directive in unit.Usings)
            {
                if (directive.Alias?.Name.Identifier.ValueText is { } alias)
                    (localAliases ??= new HashSet<string>(StringComparer.Ordinal)).Add(alias);
            }

            var semantic = context.SemanticModel;
            HashSet<INamedTypeSymbol>? found = null;
            Dictionary<(int ScopePos, string Text), ITypeSymbol?>? typeCache = null;
            Dictionary<(int ScopePos, string Text), ISymbol?>? receiverCache = null;
            Dictionary<SyntaxNode, HashSet<string>?>? memberLocalNames = null;

            foreach (var node in unit.DescendantNodes())
            {
                cancellation.ThrowIfCancellationRequested();

                switch (node)
                {
                    case UsingDirectiveSyntax { Alias.Name.Identifier.ValueText: var alias } when node.Parent is not CompilationUnitSyntax:
                        (localAliases ??= new HashSet<string>(StringComparer.Ordinal)).Add(alias);
                        break;

                    case GenericNameSyntax { Identifier.ValueText: "IMock" or "Mock" } generic:
                        ProcessMockGenericName(generic, semantic, ref typeCache, ref found, cancellation);
                        break;

                    case InvocationExpressionSyntax invocation:
                        if (!MayBeMockInvocation(invocation, info))
                            break;

                        ProcessInvocation(invocation, info, semantic, ref typeCache, ref receiverCache, ref memberLocalNames, ref found, cancellation);
                        break;

                    case BaseObjectCreationExpressionSyntax creation:
                        if (!MayBeMockCreation(creation, localAliases, info))
                            break;

                        ProcessCreation(creation, info, semantic, ref typeCache, ref found, cancellation);
                        break;
                }
            }

            if (found == null || found.Count == 0)
                return EquatableArray<MockedType>.Empty;

            var builder = ImmutableArray.CreateBuilder<MockedType>(found.Count);
            foreach (var type in found)
                builder.Add(new MockedType(DocumentationCommentId.CreateReferenceId(type), info.GetAssemblyDisplayName(type.ContainingAssembly)));

            return new EquatableArray<MockedType>(builder.MoveToImmutable());
        }

        static void ProcessMockGenericName(
            GenericNameSyntax generic,
            SemanticModel semantic,
            ref Dictionary<(int ScopePos, string Text), ITypeSymbol?>? typeCache,
            ref HashSet<INamedTypeSymbol>? found,
            CancellationToken cancellation)
        {
            var args = generic.TypeArgumentList.Arguments;
            if (args.Count == 0)
                return;

            for (var i = 0; i < args.Count; i++)
            {
                if (args[i] is OmittedTypeArgumentSyntax)
                    return;
            }

            if (generic.Parent is InvocationExpressionSyntax inv && ReferenceEquals(inv.Expression, generic))
                return;

            NameSyntax typeSyntax;
            if (generic.Parent is QualifiedNameSyntax qn && ReferenceEquals(qn.Right, generic))
            {
                typeSyntax = qn;
            }
            else if (generic.Parent is AliasQualifiedNameSyntax aqn && ReferenceEquals(aqn.Name, generic))
            {
                typeSyntax = aqn;
            }
            else if (generic.Parent is MemberAccessExpressionSyntax ma && ReferenceEquals(ma.Name, generic))
            {
                if (ma.Parent is InvocationExpressionSyntax maInv && ReferenceEquals(maInv.Expression, ma))
                    return;

                if (semantic.GetSymbolInfo(generic, cancellation).Symbol is INamedTypeSymbol fallbackType && IsMockType(fallbackType))
                    AddTypes(fallbackType.TypeArguments, ref found);
                return;
            }
            else
            {
                typeSyntax = generic;
            }

            var scopePos = GetTypeScopePosition(typeSyntax, out _);
            var resolved = scopePos >= 0
                ? ResolveSpeculativeType(semantic, scopePos, typeSyntax, ref typeCache)
                : semantic.GetSymbolInfo(generic, cancellation).Symbol as ITypeSymbol;

            if (resolved is INamedTypeSymbol mockType && IsMockType(mockType))
                AddTypes(mockType.TypeArguments, ref found);
        }

        static void ProcessInvocation(
            InvocationExpressionSyntax invocation,
            SetupCompilationInfo info,
            SemanticModel semantic,
            ref Dictionary<(int ScopePos, string Text), ITypeSymbol?>? typeCache,
            ref Dictionary<(int ScopePos, string Text), ISymbol?>? receiverCache,
            ref Dictionary<SyntaxNode, HashSet<string>?>? memberLocalNames,
            ref HashSet<INamedTypeSymbol>? found,
            CancellationToken cancellation)
        {
            if (invocation.Expression is MemberAccessExpressionSyntax { Name: GenericNameSyntax generic } ma &&
                generic.TypeArgumentList.Arguments.Count > 0 &&
                TryGetStaticReceiverChain(ma.Expression, out var leftmostName))
            {
                var scopePos = GetTypeScopePosition(invocation, out var enclosingMember);
                if (scopePos >= 0 && !IsNameShadowed(leftmostName, enclosingMember, ref memberLocalNames))
                {
                    var receiver = ResolveSpeculativeReceiver(semantic, scopePos, ma.Expression, ref receiverCache);
                    if (receiver is INamedTypeSymbol receiverType)
                    {
                        var kind = info.ClassifyStaticMethod(receiverType, generic.Identifier.ValueText, generic.TypeArgumentList.Arguments.Count);
                        if (kind is StaticMethodKind.AllGenerator or StaticMethodKind.AllReturnMockOfTypeArgs)
                        {
                            var typeArgs = generic.TypeArgumentList.Arguments;
                            for (var i = 0; i < typeArgs.Count; i++)
                            {
                                if (typeArgs[i] is OmittedTypeArgumentSyntax)
                                    continue;

                                if (ResolveSpeculativeType(semantic, scopePos, typeArgs[i], ref typeCache) is INamedTypeSymbol named && CanMock(named))
                                    (found ??= new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default)).Add(named);
                            }

                            return;
                        }

                        if (kind == StaticMethodKind.NonGenerator)
                            return;
                    }
                }
            }

            if (semantic.GetSymbolInfo(invocation, cancellation).Symbol is IMethodSymbol method)
            {
                if (method.TypeArguments.Length > 0 && info.IsMockGeneratorMethod(method))
                    AddTypes(method.TypeArguments, ref found);
                else if (method.ReturnType is INamedTypeSymbol returned && IsMockType(returned))
                    AddTypes(returned.TypeArguments, ref found);
            }
        }

        static void ProcessCreation(
            BaseObjectCreationExpressionSyntax creation,
            SetupCompilationInfo info,
            SemanticModel semantic,
            ref Dictionary<(int ScopePos, string Text), ITypeSymbol?>? typeCache,
            ref HashSet<INamedTypeSymbol>? found,
            CancellationToken cancellation)
        {
            TypeSyntax? targetType = creation switch
            {
                ObjectCreationExpressionSyntax obj => obj.Type,
                ImplicitObjectCreationExpressionSyntax => TryGetDeclaredType(creation),
                _ => null,
            };

            if (targetType != null)
            {
                if (targetType is NullableTypeSyntax nullable)
                    targetType = nullable.ElementType;

                var scopePos = GetTypeScopePosition(creation, out _);
                if (scopePos >= 0 &&
                    ResolveSpeculativeType(semantic, scopePos, targetType, ref typeCache) is INamedTypeSymbol named)
                {
                    var validTarget = creation is ObjectCreationExpressionSyntax ||
                        (named.TypeKind is TypeKind.Class or TypeKind.Struct && !named.IsAbstract);

                    if (validTarget)
                    {
                        if (named.TypeArguments.IsEmpty || named.IsUnboundGenericType)
                            return;

                        var argCount = creation.ArgumentList?.Arguments.Count ?? 0;
                        var match = info.ClassifyConstructor(named.OriginalDefinition, argCount);
                        if (match == CtorMatch.AlwaysGenerator)
                        {
                            AddTypes(named.TypeArguments, ref found);
                            return;
                        }

                        if (match == CtorMatch.NeverGenerator)
                            return;
                    }
                }
            }

            if (semantic.GetSymbolInfo(creation, cancellation).Symbol is IMethodSymbol { MethodKind: MethodKind.Constructor, ContainingType.TypeArguments.Length: > 0 } ctor &&
                info.IsMockGeneratorConstructor(ctor))
            {
                AddTypes(ctor.ContainingType.TypeArguments, ref found);
            }
        }

        static TypeSyntax? TryGetDeclaredType(BaseObjectCreationExpressionSyntax creation)
        {
            if (creation.Parent is not EqualsValueClauseSyntax equals)
                return null;

            return equals.Parent switch
            {
                VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax decl } when !decl.Type.IsVar => decl.Type,
                PropertyDeclarationSyntax prop => prop.Type,
                _ => null,
            };
        }

        static int GetTypeScopePosition(SyntaxNode node, out SyntaxNode? enclosingMember)
        {
            enclosingMember = null;
            for (var cur = node.Parent; cur != null; cur = cur.Parent)
            {
                switch (cur)
                {
                    case LocalFunctionStatementSyntax { TypeParameterList: not null }:
                    case GlobalStatementSyntax:
                        return -1;
                    case MethodDeclarationSyntax method:
                        enclosingMember ??= method;
                        if (method.TypeParameterList != null)
                            return method.ParameterList.OpenParenToken.SpanStart;
                        break;
                    case TypeDeclarationSyntax type:
                        if (enclosingMember != null && !type.OpenBraceToken.IsMissing)
                            return type.OpenBraceToken.Span.End;
                        return -1;
                    case MemberDeclarationSyntax member:
                        enclosingMember ??= member;
                        break;
                }
            }

            return -1;
        }

        static ITypeSymbol? ResolveSpeculativeType(
            SemanticModel semantic,
            int scopePos,
            TypeSyntax typeSyntax,
            ref Dictionary<(int ScopePos, string Text), ITypeSymbol?>? cache)
        {
            var key = (scopePos, typeSyntax.ToString());
            cache ??= new Dictionary<(int, string), ITypeSymbol?>();
            if (cache.TryGetValue(key, out var cached))
                return cached;

            var resolved = semantic.GetSpeculativeTypeInfo(scopePos, typeSyntax, SpeculativeBindingOption.BindAsTypeOrNamespace).Type;
            cache.Add(key, resolved);
            return resolved;
        }

        static ISymbol? ResolveSpeculativeReceiver(
            SemanticModel semantic,
            int scopePos,
            ExpressionSyntax expression,
            ref Dictionary<(int ScopePos, string Text), ISymbol?>? cache)
        {
            var key = (scopePos, expression.ToString());
            cache ??= new Dictionary<(int, string), ISymbol?>();
            if (cache.TryGetValue(key, out var cached))
                return cached;

            var resolved = semantic.GetSpeculativeSymbolInfo(scopePos, expression, SpeculativeBindingOption.BindAsExpression).Symbol;
            cache.Add(key, resolved);
            return resolved;
        }

        static bool TryGetStaticReceiverChain(ExpressionSyntax expression, out string? leftmostName)
        {
            while (true)
            {
                switch (expression)
                {
                    case IdentifierNameSyntax id:
                        leftmostName = id.Identifier.ValueText;
                        return true;
                    case AliasQualifiedNameSyntax alias:
                        leftmostName = alias.Alias.Identifier.IsKind(SyntaxKind.GlobalKeyword)
                            ? null
                            : alias.Alias.Identifier.ValueText;
                        return true;
                    case MemberAccessExpressionSyntax ma when ma.IsKind(SyntaxKind.SimpleMemberAccessExpression) && ma.Name is IdentifierNameSyntax:
                        expression = ma.Expression;
                        break;
                    default:
                        leftmostName = null;
                        return false;
                }
            }
        }

        static bool IsNameShadowed(
            string? name,
            SyntaxNode? enclosingMember,
            ref Dictionary<SyntaxNode, HashSet<string>?>? cache)
        {
            if (name == null || enclosingMember == null)
                return false;

            cache ??= new Dictionary<SyntaxNode, HashSet<string>?>();
            if (!cache.TryGetValue(enclosingMember, out var names))
            {
                names = CollectDeclaredLocalNames(enclosingMember);
                cache.Add(enclosingMember, names);
            }

            return names != null && names.Contains(name);
        }

        static HashSet<string>? CollectDeclaredLocalNames(SyntaxNode member)
        {
            HashSet<string>? names = null;
            foreach (var node in member.DescendantNodes())
            {
                switch (node)
                {
                    case ParameterSyntax p:
                        (names ??= new HashSet<string>(StringComparer.Ordinal)).Add(p.Identifier.ValueText);
                        break;
                    case VariableDeclaratorSyntax v:
                        (names ??= new HashSet<string>(StringComparer.Ordinal)).Add(v.Identifier.ValueText);
                        break;
                    case SingleVariableDesignationSyntax d:
                        (names ??= new HashSet<string>(StringComparer.Ordinal)).Add(d.Identifier.ValueText);
                        break;
                    case ForEachStatementSyntax fe:
                        (names ??= new HashSet<string>(StringComparer.Ordinal)).Add(fe.Identifier.ValueText);
                        break;
                    case CatchDeclarationSyntax c when !c.Identifier.IsKind(SyntaxKind.None):
                        (names ??= new HashSet<string>(StringComparer.Ordinal)).Add(c.Identifier.ValueText);
                        break;
                    case LocalFunctionStatementSyntax lf:
                        (names ??= new HashSet<string>(StringComparer.Ordinal)).Add(lf.Identifier.ValueText);
                        break;
                }
            }

            // Include primary constructor parameters on any enclosing type declarations.
            for (var parent = member.Parent; parent != null; parent = parent.Parent)
            {
                if (parent is TypeDeclarationSyntax { ParameterList: { } pl })
                {
                    foreach (var p in pl.Parameters)
                        (names ??= new HashSet<string>(StringComparer.Ordinal)).Add(p.Identifier.ValueText);
                }
            }

            return names;
        }

        enum StaticMethodKind : byte
        {
            Unknown = 0,
            AllGenerator = 1,
            AllReturnMockOfTypeArgs = 2,
            NonGenerator = 3,
        }

        enum CtorMatch : byte
        {
            Ambiguous = 0,
            AlwaysGenerator = 1,
            NeverGenerator = 2,
        }

        readonly struct ArityRange
        {
            public ArityRange(int min, int max) => (Min, Max) = (min, max);
            public int Min { get; }
            public int Max { get; }
            public bool Accepts(int count) => count >= Min && count <= Max;
        }

        sealed class CtorSummary
        {
            public static readonly CtorSummary AllGenerator = new(allGen: true, hasGen: true, null, null);
            public static readonly CtorSummary NoneGenerator = new(allGen: false, hasGen: false, null, null);

            readonly bool allGen;
            readonly bool hasGen;
            readonly ArityRange[]? genRanges;
            readonly ArityRange[]? nonGenRanges;

            public CtorSummary(bool allGen, bool hasGen, ArityRange[]? genRanges, ArityRange[]? nonGenRanges)
            {
                this.allGen = allGen;
                this.hasGen = hasGen;
                this.genRanges = genRanges;
                this.nonGenRanges = nonGenRanges;
            }

            public CtorMatch Classify(int argCount)
            {
                if (allGen)
                    return CtorMatch.AlwaysGenerator;
                if (!hasGen)
                    return CtorMatch.NeverGenerator;

                var genMatches = MatchesAny(genRanges, argCount);
                if (!genMatches)
                    return CtorMatch.NeverGenerator;

                var nonGenMatches = MatchesAny(nonGenRanges, argCount);
                return nonGenMatches ? CtorMatch.Ambiguous : CtorMatch.AlwaysGenerator;
            }

            static bool MatchesAny(ArityRange[]? ranges, int argCount)
            {
                if (ranges == null)
                    return false;

                for (var i = 0; i < ranges.Length; i++)
                {
                    if (ranges[i].Accepts(argCount))
                        return true;
                }

                return false;
            }
        }

        static void AddTypes(ImmutableArray<ITypeSymbol> arguments, ref HashSet<INamedTypeSymbol>? found)
        {
            for (var i = 0; i < arguments.Length; i++)
            {
                if (arguments[i] is INamedTypeSymbol named && CanMock(named))
                    (found ??= new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default)).Add(named);
            }
        }

        static bool MayBeMockInvocation(InvocationExpressionSyntax invocation, SetupCompilationInfo info) => invocation.Expression switch
        {
            GenericNameSyntax generic => info.GeneratorMethodNames.Contains(generic.Identifier.ValueText),
            MemberAccessExpressionSyntax { Name: GenericNameSyntax generic } => info.GeneratorMethodNames.Contains(generic.Identifier.ValueText),
            IdentifierNameSyntax { Identifier.ValueText: "Get" } => true,
            MemberAccessExpressionSyntax { Name: IdentifierNameSyntax { Identifier.ValueText: "Get" } } => true,
            _ => false,
        };

        static bool MayBeMockCreation(
            BaseObjectCreationExpressionSyntax creation,
            HashSet<string>? localAliases,
            SetupCompilationInfo info)
        {
            if (creation is ObjectCreationExpressionSyntax obj)
            {
                switch (obj.Type)
                {
                    case GenericNameSyntax generic:
                        // new Mock<T>() is already handled via the GenericNameSyntax("Mock") branch.
                        return generic.Identifier.ValueText != "Mock" && info.GeneratorTypeNames.Contains(generic.Identifier.ValueText);
                    case QualifiedNameSyntax { Right: GenericNameSyntax generic }:
                        return generic.Identifier.ValueText != "Mock" && info.GeneratorTypeNames.Contains(generic.Identifier.ValueText);
                    case AliasQualifiedNameSyntax { Name: GenericNameSyntax generic }:
                        return generic.Identifier.ValueText != "Mock" && info.GeneratorTypeNames.Contains(generic.Identifier.ValueText);
                    case IdentifierNameSyntax id:
                        return (localAliases != null && localAliases.Contains(id.Identifier.ValueText)) ||
                            info.GlobalAliases.Contains(id.Identifier.ValueText);
                    case QualifiedNameSyntax { Right: IdentifierNameSyntax }:
                    case AliasQualifiedNameSyntax { Name: IdentifierNameSyntax }:
                    case PredefinedTypeSyntax:
                        return false;
                    default:
                        return true;
                }
            }

            // Target-typed new(): skip when the declared type is plainly a non-generator type.
            if (creation.Parent is EqualsValueClauseSyntax equals)
            {
                var declaredType = equals.Parent switch
                {
                    VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax decl } when !decl.Type.IsVar => decl.Type,
                    PropertyDeclarationSyntax prop => prop.Type,
                    _ => null,
                };

                if (declaredType != null)
                {
                    if (declaredType is NullableTypeSyntax nullable)
                        declaredType = nullable.ElementType;

                    return declaredType switch
                    {
                        GenericNameSyntax generic => info.GeneratorTypeNames.Contains(generic.Identifier.ValueText),
                        QualifiedNameSyntax { Right: GenericNameSyntax generic } => info.GeneratorTypeNames.Contains(generic.Identifier.ValueText),
                        AliasQualifiedNameSyntax { Name: GenericNameSyntax generic } => info.GeneratorTypeNames.Contains(generic.Identifier.ValueText),
                        IdentifierNameSyntax id => (localAliases != null && localAliases.Contains(id.Identifier.ValueText)) ||
                            info.GlobalAliases.Contains(id.Identifier.ValueText),
                        QualifiedNameSyntax { Right: IdentifierNameSyntax } => false,
                        AliasQualifiedNameSyntax { Name: IdentifierNameSyntax } => false,
                        PredefinedTypeSyntax => false,
                        ArrayTypeSyntax => false,
                        TupleTypeSyntax => false,
                        _ => true,
                    };
                }
            }

            return true;
        }

        static bool IsMockType(INamedTypeSymbol type) => type is
        {
            Name: "IMock" or "Mock",
            ContainingNamespace: { Name: "Moq", ContainingNamespace.IsGlobalNamespace: true },
            IsUnboundGenericType: false,
            TypeArguments.Length: > 0
        };

        static bool IsMockGenerator(AttributeData attribute) => attribute.AttributeClass is
        {
            Name: "MockGeneratorAttribute",
            ContainingNamespace: { Name: "Moq", ContainingNamespace.IsGlobalNamespace: true }
        };

        static bool CanMock(INamedTypeSymbol type)
            => (type.TypeKind is TypeKind.Interface or TypeKind.Delegate || (type.TypeKind == TypeKind.Class && !type.IsSealed && !type.IsStatic)) &&
               IsClosed(type);

        static bool IsClosed(ITypeSymbol type) => type switch
        {
            ITypeParameterSymbol or IErrorTypeSymbol => false,
            IArrayTypeSymbol array => IsClosed(array.ElementType),
            INamedTypeSymbol named => !named.IsUnboundGenericType &&
                AllClosed(named.TypeArguments) &&
                (named.ContainingType is null || IsClosed(named.ContainingType)),
            _ => true,
        };

        static bool AllClosed(ImmutableArray<ITypeSymbol> types)
        {
            for (var i = 0; i < types.Length; i++)
            {
                if (!IsClosed(types[i]))
                    return false;
            }

            return true;
        }

        sealed class StaticMethodKeyComparer : IEqualityComparer<(INamedTypeSymbol Type, string Name, int Arity)>
        {
            public static readonly StaticMethodKeyComparer Instance = new();

            public bool Equals((INamedTypeSymbol Type, string Name, int Arity) x, (INamedTypeSymbol Type, string Name, int Arity) y)
                => x.Arity == y.Arity &&
                   string.Equals(x.Name, y.Name, StringComparison.Ordinal) &&
                   SymbolEqualityComparer.Default.Equals(x.Type, y.Type);

            public int GetHashCode((INamedTypeSymbol Type, string Name, int Arity) obj)
            {
                var hash = SymbolEqualityComparer.Default.GetHashCode(obj.Type);
                hash = unchecked((hash * 397) ^ StringComparer.Ordinal.GetHashCode(obj.Name));
                return unchecked((hash * 397) ^ obj.Arity);
            }
        }

        sealed class SetupCompilationInfo
        {
            static readonly ConcurrentDictionary<(Guid Mvid, bool IncludeInternals), PeScanResult> peCache = new();

            readonly ConcurrentDictionary<IMethodSymbol, bool> generatorMethodCache = new(SymbolEqualityComparer.Default);
            readonly ConcurrentDictionary<INamedTypeSymbol, bool> generatorTypeCache = new(SymbolEqualityComparer.Default);
            readonly ConcurrentDictionary<INamedTypeSymbol, CtorSummary> ctorSummaryCache = new(SymbolEqualityComparer.Default);
            readonly ConcurrentDictionary<(INamedTypeSymbol Type, string Name, int Arity), StaticMethodKind> staticMethodCache = new(StaticMethodKeyComparer.Instance);
            readonly ConcurrentDictionary<IAssemblySymbol, string> assemblyDisplayNames = new(SymbolEqualityComparer.Default);

            public SetupCompilationInfo(Compilation compilation)
            {
                var mockType = compilation.GetTypeByMetadataName("Moq.IMock`1");
                var setupFactory = compilation.GetTypeByMetadataName("Moq.Sdk.SetupFactory");
                HasMoq = mockType != null && setupFactory != null;

                GlobalAliases = new HashSet<string>(StringComparer.Ordinal);
                GeneratorMethodNames = new HashSet<string>(StringComparer.Ordinal) { "Get" };
                GeneratorTypeNames = new HashSet<string>(StringComparer.Ordinal) { "Mock" };

                if (!HasMoq)
                    return;

                var attrType = compilation.GetTypeByMetadataName("Moq.MockGeneratorAttribute");
                var attrAssembly = attrType?.ContainingAssembly.Name;
                var moqAssembly = mockType!.ContainingAssembly.Name;

                var derivedEdges = new List<(string Derived, string Base)>();

                // Scan referenced assemblies via MVID-cached PE MetadataReader.
                foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
                {
                    var includeInternals = assembly.GivesAccessTo(compilation.Assembly);
                    switch (compilation.GetMetadataReference(assembly))
                    {
                        case PortableExecutableReference pe:
                            if (!TryScanPe(pe, attrAssembly, moqAssembly, includeInternals, assembly, derivedEdges))
                                ScanAssemblySymbols(assembly, includeInternals, derivedEdges);
                            break;
                        case CompilationReference source:
                            if (source.Compilation.AssemblyName == attrAssembly ||
                                source.Compilation.AssemblyName == moqAssembly ||
                                source.Compilation.ReferencedAssemblyNames.Any(id => id.Name == attrAssembly || id.Name == moqAssembly))
                            {
                                ScanAssemblySymbols(assembly, includeInternals, derivedEdges);
                            }

                            break;
                        default:
                            ScanAssemblySymbols(assembly, includeInternals, derivedEdges);
                            break;
                    }
                }

                // Fast syntax-only scan across source trees for global aliases, [MockGenerator]
                // methods/types, generic methods returning IMock/Mock, and derived generic factories.
                var trees = compilation.SyntaxTrees.ToImmutableArray();
                var scans = new SourceTreeScan?[trees.Length];
                if (trees.Length >= 8)
                {
                    Parallel.For(0, trees.Length, i => scans[i] = ScanSourceTree(trees[i]));
                }
                else
                {
                    for (var i = 0; i < trees.Length; i++)
                        scans[i] = ScanSourceTree(trees[i]);
                }

                for (var i = 0; i < scans.Length; i++)
                {
                    var globals = scans[i]?.GlobalAliases;
                    if (globals == null)
                        continue;
                    for (var j = 0; j < globals.Count; j++)
                        GlobalAliases.Add(globals[j]);
                }

                for (var i = 0; i < scans.Length; i++)
                {
                    var scan = scans[i];
                    if (scan == null)
                        continue;

                    if (scan.AttributedMethods != null)
                    {
                        for (var j = 0; j < scan.AttributedMethods.Count; j++)
                        {
                            var (name, attrs) = scan.AttributedMethods[j];
                            if (HasMatchingGeneratorAttribute(attrs, scan.LocalAliases, GlobalAliases))
                                GeneratorMethodNames.Add(name);
                        }
                    }

                    if (scan.MockReturnCandidates != null)
                    {
                        for (var j = 0; j < scan.MockReturnCandidates.Count; j++)
                        {
                            var (name, returnType) = scan.MockReturnCandidates[j];
                            if (ReturnTypeMentionsMock(returnType, scan.LocalAliases, GlobalAliases))
                                GeneratorMethodNames.Add(name);
                        }
                    }

                    if (scan.AttributedTypes != null)
                    {
                        for (var j = 0; j < scan.AttributedTypes.Count; j++)
                        {
                            var (name, attrs) = scan.AttributedTypes[j];
                            if (HasMatchingGeneratorAttribute(attrs, scan.LocalAliases, GlobalAliases))
                                GeneratorTypeNames.Add(name);
                        }
                    }

                    if (scan.DerivedEdges != null)
                        derivedEdges.AddRange(scan.DerivedEdges);
                }

                // Propagate inherited [MockGenerator] through generic type hierarchies (e.g. DerivedFactory<T> : Factory<T>).
                var changed = true;
                while (changed)
                {
                    changed = false;
                    for (var i = 0; i < derivedEdges.Count; i++)
                    {
                        var (derived, baseName) = derivedEdges[i];
                        if ((GeneratorTypeNames.Contains(baseName) || GlobalAliases.Contains(baseName)) &&
                            GeneratorTypeNames.Add(derived))
                        {
                            changed = true;
                        }
                    }
                }
            }

            public bool HasMoq { get; }

            public HashSet<string> GlobalAliases { get; }

            public HashSet<string> GeneratorMethodNames { get; }

            public HashSet<string> GeneratorTypeNames { get; }

            public string GetAssemblyDisplayName(IAssemblySymbol assembly)
                => assemblyDisplayNames.GetOrAdd(assembly, static a => a.Identity.GetDisplayName());

            public bool IsMockGeneratorMethod(IMethodSymbol method)
                => generatorMethodCache.GetOrAdd(method.OriginalDefinition, static def => HasMockGeneratorAttribute(def));

            public bool IsMockGeneratorConstructor(IMethodSymbol ctor)
                => IsMockGeneratorMethod(ctor) || HasMockGeneratorOnTypeHierarchy(ctor.ContainingType);

            public CtorMatch ClassifyConstructor(INamedTypeSymbol originalType, int argCount)
            {
                var summary = ctorSummaryCache.GetOrAdd(originalType, type =>
                {
                    if (HasMockGeneratorOnTypeHierarchy(type))
                        return CtorSummary.AllGenerator;

                    var ctors = type.InstanceConstructors;
                    List<ArityRange>? gen = null;
                    List<ArityRange>? nonGen = null;
                    for (var i = 0; i < ctors.Length; i++)
                    {
                        var ctor = ctors[i];
                        var range = GetArityRange(ctor.Parameters);
                        if (IsMockGeneratorMethod(ctor))
                            (gen ??= new List<ArityRange>(2)).Add(range);
                        else
                            (nonGen ??= new List<ArityRange>(2)).Add(range);
                    }

                    if (gen == null)
                        return CtorSummary.NoneGenerator;
                    if (nonGen == null)
                        return CtorSummary.AllGenerator;

                    return new CtorSummary(allGen: false, hasGen: true, gen.ToArray(), nonGen.ToArray());
                });

                return summary.Classify(argCount);
            }

            public StaticMethodKind ClassifyStaticMethod(INamedTypeSymbol receiverType, string name, int arity)
            {
                return staticMethodCache.GetOrAdd((receiverType.OriginalDefinition, name, arity), key =>
                {
                    var count = 0;
                    var allGen = true;
                    var allReturnMock = true;
                    var anyInteresting = false;

                    for (var cur = key.Type; cur != null && cur.SpecialType != SpecialType.System_Object; cur = cur.BaseType?.OriginalDefinition)
                    {
                        var members = cur.GetMembers(key.Name);
                        for (var i = 0; i < members.Length; i++)
                        {
                            if (members[i] is not IMethodSymbol method ||
                                method.MethodKind != MethodKind.Ordinary ||
                                !method.IsStatic ||
                                method.TypeParameters.Length != key.Arity)
                            {
                                continue;
                            }

                            count++;
                            var isGen = IsMockGeneratorMethod(method);
                            if (!isGen)
                                allGen = false;

                            var returnsMockOfTypeArgs = method.ReturnType is INamedTypeSymbol returned &&
                                IsMockType(returned) &&
                                ReturnsSameTypeParameters(returned.TypeArguments, method.TypeParameters);
                            if (!returnsMockOfTypeArgs)
                                allReturnMock = false;

                            if (isGen || (method.ReturnType is INamedTypeSymbol ret && IsMockType(ret)))
                                anyInteresting = true;
                        }
                    }

                    if (count == 0)
                        return StaticMethodKind.Unknown;
                    if (allGen)
                        return StaticMethodKind.AllGenerator;
                    if (allReturnMock)
                        return StaticMethodKind.AllReturnMockOfTypeArgs;
                    return anyInteresting ? StaticMethodKind.Unknown : StaticMethodKind.NonGenerator;
                });
            }

            static bool ReturnsSameTypeParameters(ImmutableArray<ITypeSymbol> returnArgs, ImmutableArray<ITypeParameterSymbol> methodParams)
            {
                if (returnArgs.Length != methodParams.Length)
                    return false;

                for (var i = 0; i < returnArgs.Length; i++)
                {
                    if (!SymbolEqualityComparer.Default.Equals(returnArgs[i], methodParams[i]))
                        return false;
                }

                return true;
            }

            static ArityRange GetArityRange(ImmutableArray<IParameterSymbol> parameters)
            {
                var min = 0;
                var max = parameters.Length;
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (parameters[i].IsParams)
                    {
                        max = int.MaxValue;
                    }
                    else if (!parameters[i].IsOptional)
                    {
                        min++;
                    }
                }

                return new ArityRange(min, max);
            }

            bool HasMockGeneratorOnTypeHierarchy(INamedTypeSymbol type)
            {
                return generatorTypeCache.GetOrAdd(type.OriginalDefinition, def =>
                {
                    for (var cur = def; cur != null; cur = cur.BaseType?.OriginalDefinition)
                    {
                        if (HasMockGeneratorAttribute(cur))
                            return true;
                    }

                    return false;
                });
            }

            static bool HasMockGeneratorAttribute(ISymbol symbol)
            {
                var attrs = symbol.GetAttributes();
                for (var i = 0; i < attrs.Length; i++)
                {
                    if (IsMockGenerator(attrs[i]))
                        return true;
                }

                return false;
            }

            bool TryScanPe(
                PortableExecutableReference pe,
                string? attrAssembly,
                string moqAssembly,
                bool includeInternals,
                IAssemblySymbol assemblySymbol,
                List<(string Derived, string Base)> derivedEdges)
            {
                if (pe.GetMetadata() is not AssemblyMetadata metadata)
                    return false;

                var needsSymbolScanForMockReturn = false;
                foreach (var module in metadata.GetModules())
                {
                    var reader = module.GetMetadataReader();
                    var mvid = reader.GetGuid(reader.GetModuleDefinition().Mvid);
                    var cached = peCache.GetOrAdd(
                        (mvid, includeInternals),
                        _ => ScanPeModule(reader, attrAssembly, moqAssembly, includeInternals));

                    for (var i = 0; i < cached.MethodNames.Length; i++)
                        GeneratorMethodNames.Add(cached.MethodNames[i]);
                    for (var i = 0; i < cached.TypeNames.Length; i++)
                        GeneratorTypeNames.Add(cached.TypeNames[i]);
                    for (var i = 0; i < cached.DerivedEdges.Length; i++)
                        derivedEdges.Add(cached.DerivedEdges[i]);
                    if (cached.ReferencesMockTypes)
                        needsSymbolScanForMockReturn = true;
                }

                if (needsSymbolScanForMockReturn)
                    ScanMockReturningMethods(assemblySymbol, includeInternals);

                return true;
            }

            static PeScanResult ScanPeModule(
                MetadataReader reader,
                string? attrAssembly,
                string moqAssembly,
                bool includeInternals)
            {
                var refsAttr = attrAssembly != null && reader.IsAssembly &&
                    reader.StringComparer.Equals(reader.GetAssemblyDefinition().Name, attrAssembly);
                var refsMoq = reader.IsAssembly &&
                    reader.StringComparer.Equals(reader.GetAssemblyDefinition().Name, moqAssembly);

                foreach (var handle in reader.AssemblyReferences)
                {
                    var name = reader.GetAssemblyReference(handle).Name;
                    if (!refsAttr && attrAssembly != null && reader.StringComparer.Equals(name, attrAssembly))
                        refsAttr = true;
                    if (!refsMoq && reader.StringComparer.Equals(name, moqAssembly))
                        refsMoq = true;
                }

                if (!refsAttr && !refsMoq)
                    return PeScanResult.Empty;

                var referencesMockTypes = false;
                HashSet<EntityHandle>? attributeTypes = null;
                foreach (var handle in reader.TypeReferences)
                {
                    var typeRef = reader.GetTypeReference(handle);
                    if (typeRef.ResolutionScope.Kind != HandleKind.TypeReference &&
                        reader.StringComparer.Equals(typeRef.Namespace, "Moq"))
                    {
                        if (reader.StringComparer.Equals(typeRef.Name, "MockGeneratorAttribute"))
                            (attributeTypes ??= new HashSet<EntityHandle>()).Add(handle);
                        else if (reader.StringComparer.Equals(typeRef.Name, "IMock`1") ||
                                 reader.GetString(typeRef.Name).StartsWith("Mock`", StringComparison.Ordinal))
                            referencesMockTypes = true;
                    }
                }

                HashSet<EntityHandle>? ctorHandles = null;
                List<(string Derived, string Base)>? edges = null;

                foreach (var handle in reader.TypeDefinitions)
                {
                    var typeDef = reader.GetTypeDefinition(handle);
                    if (!typeDef.IsNested &&
                        reader.StringComparer.Equals(typeDef.Namespace, "Moq"))
                    {
                        if (reader.StringComparer.Equals(typeDef.Name, "MockGeneratorAttribute"))
                        {
                            (attributeTypes ??= new HashSet<EntityHandle>()).Add(handle);
                            foreach (var methodHandle in typeDef.GetMethods())
                            {
                                var method = reader.GetMethodDefinition(methodHandle);
                                if (reader.StringComparer.Equals(method.Name, ".ctor"))
                                    (ctorHandles ??= new HashSet<EntityHandle>()).Add(methodHandle);
                            }
                        }
                        else if (reader.StringComparer.Equals(typeDef.Name, "IMock`1") ||
                                 reader.GetString(typeDef.Name).StartsWith("Mock`", StringComparison.Ordinal))
                        {
                            referencesMockTypes = true;
                        }
                    }

                    if (typeDef.GetGenericParameters().Count > 0 && !typeDef.BaseType.IsNil &&
                        IsAccessibleType(reader, handle, includeInternals))
                    {
                        var baseName = GetBaseTypeSimpleName(reader, typeDef.BaseType);
                        if (baseName != null && baseName is not ("Object" or "ValueType" or "Enum" or "MulticastDelegate" or "Delegate"))
                            (edges ??= new List<(string, string)>()).Add((StripArity(reader.GetString(typeDef.Name)), baseName));
                    }
                }

                HashSet<string>? methods = null;
                HashSet<string>? types = null;

                if (attributeTypes != null)
                {
                    foreach (var handle in reader.MemberReferences)
                    {
                        var memberRef = reader.GetMemberReference(handle);
                        if (attributeTypes.Contains(memberRef.Parent) &&
                            reader.StringComparer.Equals(memberRef.Name, ".ctor"))
                        {
                            (ctorHandles ??= new HashSet<EntityHandle>()).Add(handle);
                        }
                    }

                    if (ctorHandles != null)
                    {
                        foreach (var caHandle in reader.CustomAttributes)
                        {
                            var ca = reader.GetCustomAttribute(caHandle);
                            if (!ctorHandles.Contains(ca.Constructor))
                                continue;

                            if (ca.Parent.Kind == HandleKind.MethodDefinition)
                            {
                                var method = reader.GetMethodDefinition((MethodDefinitionHandle)ca.Parent);
                                if (!IsAccessibleMethod(reader, method, includeInternals))
                                    continue;

                                if (reader.StringComparer.Equals(method.Name, ".ctor"))
                                {
                                    var declaring = reader.GetTypeDefinition(method.GetDeclaringType());
                                    if (declaring.GetGenericParameters().Count > 0)
                                        (types ??= new HashSet<string>(StringComparer.Ordinal)).Add(StripArity(reader.GetString(declaring.Name)));
                                }
                                else if (method.GetGenericParameters().Count > 0)
                                {
                                    (methods ??= new HashSet<string>(StringComparer.Ordinal)).Add(reader.GetString(method.Name));
                                }
                            }
                            else if (ca.Parent.Kind == HandleKind.TypeDefinition)
                            {
                                var typeHandle = (TypeDefinitionHandle)ca.Parent;
                                var typeDef = reader.GetTypeDefinition(typeHandle);
                                if (typeDef.GetGenericParameters().Count > 0 && IsAccessibleType(reader, typeHandle, includeInternals))
                                    (types ??= new HashSet<string>(StringComparer.Ordinal)).Add(StripArity(reader.GetString(typeDef.Name)));
                            }
                        }
                    }
                }

                return new PeScanResult(
                    methods == null ? ImmutableArray<string>.Empty : methods.ToImmutableArray(),
                    types == null ? ImmutableArray<string>.Empty : types.ToImmutableArray(),
                    edges == null ? ImmutableArray<(string, string)>.Empty : edges.ToImmutableArray(),
                    referencesMockTypes);
            }

            static string? GetBaseTypeSimpleName(MetadataReader reader, EntityHandle baseHandle)
            {
                switch (baseHandle.Kind)
                {
                    case HandleKind.TypeReference:
                        return StripArity(reader.GetString(reader.GetTypeReference((TypeReferenceHandle)baseHandle).Name));
                    case HandleKind.TypeDefinition:
                        return StripArity(reader.GetString(reader.GetTypeDefinition((TypeDefinitionHandle)baseHandle).Name));
                    case HandleKind.TypeSpecification:
                        // Generic base class (e.g. Factory<T>) encodes its type definition/reference inside the signature blob.
                        var spec = reader.GetTypeSpecification((TypeSpecificationHandle)baseHandle);
                        var blob = reader.GetBlobReader(spec.Signature);
                        if (blob.RemainingBytes > 2 && blob.ReadByte() == (byte)SignatureTypeCode.GenericTypeInstance)
                        {
                            blob.ReadByte(); // class or valuetype
                            var typeHandle = blob.ReadTypeHandle();
                            if (!typeHandle.IsNil && typeHandle.Kind is HandleKind.TypeReference or HandleKind.TypeDefinition)
                                return GetBaseTypeSimpleName(reader, typeHandle);
                        }

                        return null;
                    default:
                        return null;
                }
            }

            void ScanMockReturningMethods(IAssemblySymbol assembly, bool includeInternals)
            {
                var stack = new Stack<INamespaceOrTypeSymbol>();
                stack.Push(assembly.GlobalNamespace);
                while (stack.Count > 0)
                {
                    foreach (var member in stack.Pop().GetMembers())
                    {
                        switch (member)
                        {
                            case INamespaceSymbol space:
                                stack.Push(space);
                                break;
                            case INamedTypeSymbol type:
                                if (!IsAccessibleSymbol(type, includeInternals))
                                    break;
                                stack.Push(type);
                                foreach (var typeMember in type.GetMembers())
                                {
                                    if (typeMember is IMethodSymbol { Arity: > 0, ReturnType: INamedTypeSymbol returned } method &&
                                        IsAccessibleSymbol(method, includeInternals) &&
                                        IsMockType(returned))
                                    {
                                        GeneratorMethodNames.Add(method.Name);
                                    }
                                }

                                break;
                        }
                    }
                }
            }

            void ScanAssemblySymbols(IAssemblySymbol assembly, bool includeInternals, List<(string Derived, string Base)> derivedEdges)
            {
                var stack = new Stack<INamespaceOrTypeSymbol>();
                stack.Push(assembly.GlobalNamespace);
                while (stack.Count > 0)
                {
                    foreach (var member in stack.Pop().GetMembers())
                    {
                        switch (member)
                        {
                            case INamespaceSymbol space:
                                stack.Push(space);
                                break;
                            case INamedTypeSymbol type:
                                if (!IsAccessibleSymbol(type, includeInternals))
                                    break;
                                stack.Push(type);
                                if (type.IsGenericType)
                                {
                                    if (HasMockGeneratorAttribute(type))
                                        GeneratorTypeNames.Add(type.Name);
                                    if (type.BaseType != null && type.BaseType.SpecialType != SpecialType.System_Object)
                                        derivedEdges.Add((type.Name, type.BaseType.Name));
                                }

                                foreach (var typeMember in type.GetMembers())
                                {
                                    if (typeMember is not IMethodSymbol method || !IsAccessibleSymbol(method, includeInternals))
                                        continue;

                                    if (method.MethodKind == MethodKind.Constructor)
                                    {
                                        if (type.IsGenericType && HasMockGeneratorAttribute(method))
                                            GeneratorTypeNames.Add(type.Name);
                                    }
                                    else if (method.Arity > 0)
                                    {
                                        if (HasMockGeneratorAttribute(method) ||
                                            (method.ReturnType is INamedTypeSymbol returned && IsMockType(returned)))
                                            GeneratorMethodNames.Add(method.Name);
                                    }
                                }

                                break;
                        }
                    }
                }
            }

            static bool ReturnTypeMentionsMock(TypeSyntax type, HashSet<string>? localAliases, HashSet<string> globalAliases) => type switch
            {
                GenericNameSyntax generic => generic.Identifier.ValueText is "IMock" or "Mock",
                QualifiedNameSyntax { Right: GenericNameSyntax generic } => generic.Identifier.ValueText is "IMock" or "Mock",
                AliasQualifiedNameSyntax { Name: GenericNameSyntax generic } => generic.Identifier.ValueText is "IMock" or "Mock",
                NullableTypeSyntax nullable => ReturnTypeMentionsMock(nullable.ElementType, localAliases, globalAliases),
                IdentifierNameSyntax id => (localAliases != null && localAliases.Contains(id.Identifier.ValueText)) ||
                    globalAliases.Contains(id.Identifier.ValueText),
                _ => false,
            };

            static string? ExtractBaseTypeName(TypeSyntax type) => type switch
            {
                SimpleNameSyntax simple => simple.Identifier.ValueText,
                QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
                AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
                _ => null,
            };

            static bool HasMatchingGeneratorAttribute(
                SyntaxList<AttributeListSyntax> lists,
                HashSet<string>? localAliases,
                HashSet<string> globalAliases)
            {
                for (var i = 0; i < lists.Count; i++)
                {
                    var attrs = lists[i].Attributes;
                    for (var j = 0; j < attrs.Count; j++)
                    {
                        var name = ExtractBaseTypeName(attrs[j].Name);
                        if (name == null ||
                            name is "MockGenerator" or "MockGeneratorAttribute" ||
                            (localAliases != null && localAliases.Contains(name)) ||
                            globalAliases.Contains(name))
                        {
                            return true;
                        }
                    }
                }

                return false;
            }

            static bool IsAccessibleMethod(MetadataReader reader, MethodDefinition method, bool includeInternals)
            {
                var access = method.Attributes & MethodAttributes.MemberAccessMask;
                if (access is not (MethodAttributes.Public or MethodAttributes.Family or MethodAttributes.FamORAssem))
                {
                    if (!includeInternals || access is not (MethodAttributes.Assembly or MethodAttributes.FamANDAssem))
                        return false;
                }

                return IsAccessibleType(reader, method.GetDeclaringType(), includeInternals);
            }

            static bool IsAccessibleType(MetadataReader reader, TypeDefinitionHandle typeHandle, bool includeInternals)
            {
                while (!typeHandle.IsNil)
                {
                    var typeDef = reader.GetTypeDefinition(typeHandle);
                    var vis = typeDef.Attributes & TypeAttributes.VisibilityMask;
                    if (typeDef.IsNested)
                    {
                        if (vis is not (TypeAttributes.NestedPublic or TypeAttributes.NestedFamily or TypeAttributes.NestedFamORAssem))
                        {
                            if (!includeInternals || vis is not (TypeAttributes.NestedAssembly or TypeAttributes.NestedFamANDAssem))
                                return false;
                        }

                        typeHandle = typeDef.GetDeclaringType();
                    }
                    else
                    {
                        if (vis != TypeAttributes.Public && (!includeInternals || vis != TypeAttributes.NotPublic))
                            return false;
                        break;
                    }
                }

                return true;
            }

            static bool IsAccessibleSymbol(ISymbol symbol, bool includeInternals) => symbol.DeclaredAccessibility switch
            {
                Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal => true,
                Accessibility.Internal or Accessibility.ProtectedAndInternal => includeInternals,
                _ => false,
            };

            static string StripArity(string metadataName)
            {
                var tick = metadataName.IndexOf('`');
                return tick < 0 ? metadataName : metadataName.Substring(0, tick);
            }

            static SourceTreeScan? ScanSourceTree(SyntaxTree tree)
            {
                if (tree.GetRoot() is not CompilationUnitSyntax root)
                    return null;

                var scan = new SourceTreeScan();
                foreach (var directive in root.Usings)
                {
                    if (directive.Alias?.Name.Identifier.ValueText is { } alias)
                    {
                        (scan.LocalAliases ??= new HashSet<string>(StringComparer.Ordinal)).Add(alias);
                        if (directive.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword))
                            (scan.GlobalAliases ??= new List<string>(2)).Add(alias);
                    }
                }

                foreach (var descendant in root.DescendantNodes(static n => n is not ExpressionSyntax or AnonymousFunctionExpressionSyntax))
                {
                    switch (descendant)
                    {
                        case UsingDirectiveSyntax { Alias.Name.Identifier.ValueText: var alias } when descendant.Parent is not CompilationUnitSyntax:
                            (scan.LocalAliases ??= new HashSet<string>(StringComparer.Ordinal)).Add(alias);
                            break;
                        case MethodDeclarationSyntax method when method.TypeParameterList != null:
                            if (method.AttributeLists.Count > 0)
                                (scan.AttributedMethods ??= new List<(string, SyntaxList<AttributeListSyntax>)>(2)).Add((method.Identifier.ValueText, method.AttributeLists));
                            (scan.MockReturnCandidates ??= new List<(string, TypeSyntax)>(2)).Add((method.Identifier.ValueText, method.ReturnType));
                            break;
                        case LocalFunctionStatementSyntax local when local.TypeParameterList != null:
                            if (local.AttributeLists.Count > 0)
                                (scan.AttributedMethods ??= new List<(string, SyntaxList<AttributeListSyntax>)>(2)).Add((local.Identifier.ValueText, local.AttributeLists));
                            (scan.MockReturnCandidates ??= new List<(string, TypeSyntax)>(2)).Add((local.Identifier.ValueText, local.ReturnType));
                            break;
                        case TypeDeclarationSyntax type when type.TypeParameterList != null:
                            if (type.AttributeLists.Count > 0)
                                (scan.AttributedTypes ??= new List<(string, SyntaxList<AttributeListSyntax>)>(2)).Add((type.Identifier.ValueText, type.AttributeLists));
                            if (type.BaseList != null)
                            {
                                foreach (var baseType in type.BaseList.Types)
                                {
                                    if (ExtractBaseTypeName(baseType.Type) is { } baseName)
                                        (scan.DerivedEdges ??= new List<(string, string)>(2)).Add((type.Identifier.ValueText, baseName));
                                }
                            }

                            break;
                        case ConstructorDeclarationSyntax ctor when ctor.AttributeLists.Count > 0 &&
                            ctor.Parent is TypeDeclarationSyntax { TypeParameterList: not null } parentType:
                            (scan.AttributedTypes ??= new List<(string, SyntaxList<AttributeListSyntax>)>(2)).Add((parentType.Identifier.ValueText, ctor.AttributeLists));
                            break;
                    }
                }

                return scan;
            }

            sealed class SourceTreeScan
            {
                public List<string>? GlobalAliases;
                public HashSet<string>? LocalAliases;
                public List<(string Name, SyntaxList<AttributeListSyntax> Attrs)>? AttributedMethods;
                public List<(string Name, TypeSyntax ReturnType)>? MockReturnCandidates;
                public List<(string Name, SyntaxList<AttributeListSyntax> Attrs)>? AttributedTypes;
                public List<(string Derived, string Base)>? DerivedEdges;
            }

            readonly struct PeScanResult
            {
                public static readonly PeScanResult Empty = new(
                    ImmutableArray<string>.Empty,
                    ImmutableArray<string>.Empty,
                    ImmutableArray<(string, string)>.Empty,
                    referencesMockTypes: false);

                public PeScanResult(
                    ImmutableArray<string> methodNames,
                    ImmutableArray<string> typeNames,
                    ImmutableArray<(string Derived, string Base)> derivedEdges,
                    bool referencesMockTypes)
                {
                    MethodNames = methodNames;
                    TypeNames = typeNames;
                    DerivedEdges = derivedEdges;
                    ReferencesMockTypes = referencesMockTypes;
                }

                public ImmutableArray<string> MethodNames { get; }
                public ImmutableArray<string> TypeNames { get; }
                public ImmutableArray<(string Derived, string Base)> DerivedEdges { get; }
                public bool ReferencesMockTypes { get; }
            }
        }
    }
}
