using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Moq.Discovery;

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
    /// and constructors, assembly-level <c>[assembly: Mock&lt;...&gt;]</c> attributes,
    /// <c>Get</c> invocations returning mocks (i.e. <c>Mock.Get(instance)</c>)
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
        /// Reported when a navigated member or alias in a typed mock setup chain cannot be resolved unambiguously.
        /// </summary>
        public static DiagnosticDescriptor AmbiguousSetupChain { get; } = new(
            "MOQ012",
            "Ambiguous mock setup chain member",
            "Cannot resolve member '{0}.{1}' in mock chain because multiple overloads match ({2}). Disambiguate argument types, for example: {3}.",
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
            /// <summary>Ambiguous setup chain diagnostics found during discovery.</summary>
            public const string AmbiguousChains = nameof(AmbiguousChains);
        }

        readonly struct FileDiscoveryResult : IEquatable<FileDiscoveryResult>
        {
            public static readonly FileDiscoveryResult Empty = new(EquatableArray<MockedType>.Empty, EquatableArray<AmbiguousPathInfo>.Empty, false);

            public FileDiscoveryResult(EquatableArray<MockedType> types, EquatableArray<AmbiguousPathInfo> ambiguousPaths, bool hasStaticMockCall = false)
            {
                Types = types;
                AmbiguousPaths = ambiguousPaths;
                HasStaticMockCall = hasStaticMockCall;
            }

            public EquatableArray<MockedType> Types { get; }

            public EquatableArray<AmbiguousPathInfo> AmbiguousPaths { get; }

            public bool HasStaticMockCall { get; }

            public bool Equals(FileDiscoveryResult other)
                => HasStaticMockCall == other.HasStaticMockCall && Types.Equals(other.Types) && AmbiguousPaths.Equals(other.AmbiguousPaths);

            public override bool Equals(object? obj) => obj is FileDiscoveryResult other && Equals(other);

            public override int GetHashCode()
                => unchecked((((Types.GetHashCode() * 397) ^ AmbiguousPaths.GetHashCode()) * 397) ^ (HasStaticMockCall ? 1 : 0));
        }

        /// <inheritdoc />
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            LegacyTimes.Register(context);
            var discovered = context.CompilationProvider.SelectMany(DiscoverFiles);

            var types = discovered
                .SelectMany(static (file, _) => file.Types.AsImmutableArray())
                .WithTrackingName(TrackingNames.MockedTypes)
                .Collect()
                .Select(static (ids, _) => DistinctSorted(ids));

            var ambiguous = discovered
                .SelectMany(static (file, _) => file.AmbiguousPaths.AsImmutableArray())
                .Collect()
                .Select(static (items, _) => DistinctSortedAmbiguous(items));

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

            var supportedAmbiguous = ambiguous
                .Combine(language)
                .SelectMany(static (pair, _) => pair.Right >= ExtensionMembersVersion ? pair.Left.AsImmutableArray() : ImmutableArray<AmbiguousPathInfo>.Empty)
                .WithTrackingName(TrackingNames.AmbiguousChains);

            context.RegisterSourceOutput(supportedAmbiguous, static (context, item) =>
            {
                var location = Location.Create(item.FilePath, item.Span, item.LineSpan);
                context.ReportDiagnostic(Diagnostic.Create(
                    AmbiguousSetupChain,
                    location,
                    item.ReceiverTypeName,
                    item.MemberName,
                    item.CandidateTypes,
                    item.DisambiguationExample));
            });

            context.RegisterSourceOutput(
                types.Combine(language).Select(static (pair, _) => pair.Left.Length > 0 && pair.Right < ExtensionMembersVersion ? pair.Right : 0),
                static (context, version) =>
                {
                    if (version > 0)
                        context.ReportDiagnostic(Diagnostic.Create(LanguageVersionNotSupported, null, ((LanguageVersion)version).ToDisplayString()));
                });

            var hasStaticMockCall = discovered
                .Select(static (file, _) => file.HasStaticMockCall)
                .Collect()
                .Select(static (flags, _) =>
                {
                    for (var i = 0; i < flags.Length; i++)
                    {
                        if (flags[i])
                            return true;
                    }

                    return false;
                });

            var emitMockTypeExtension = hasStaticMockCall
                .Combine(context.CompilationProvider.Combine(language))
                .Select(static (pair, _) =>
                    pair.Left &&
                    pair.Right.Right >= ExtensionMembersVersion &&
                    pair.Right.Left.GetTypeByMetadataName("Moq.Mock`1") != null &&
                    pair.Right.Left.GetTypeByMetadataName("Moq.MockBehavior") != null);

            context.RegisterSourceOutput(emitMockTypeExtension, static (context, emit) =>
            {
                if (emit)
                    context.AddSource(MockTypeExtensionsHintName, MockTypeExtensionsSource);
            });
        }

        const string MockTypeExtensionsHintName = "MockSetupExtensions.MockTypeExtensions.g.cs";

        const string MockTypeExtensionsSource =
            """
            // <auto-generated/>
            #nullable enable

            namespace Moq
            {
                /// <summary>
                /// Provides C# 14 static extension syntax for creating mocks directly from a contract type,
                /// such as <c>ICalculator.Mock()</c>.
                /// </summary>
                [global::Microsoft.CodeAnalysis.Embedded]
                static partial class MockTypeExtensions
                {
                    extension<T>(T) where T : class
                    {
                        /// <summary>Creates a mock for <typeparamref name="T"/>.</summary>
                        [global::Moq.MockGenerator]
                        public static global::Moq.Mock<T> Mock(params object[] constructorArgs)
                            => new global::Moq.Mock<T>(constructorArgs);

                        /// <summary>Creates a mock for <typeparamref name="T"/> with the specified <paramref name="behavior"/>.</summary>
                        [global::Moq.MockGenerator]
                        public static global::Moq.Mock<T> Mock(global::Moq.MockBehavior behavior, params object[] constructorArgs)
                            => new global::Moq.Mock<T>(behavior, constructorArgs);
                    }
                }
            }

            """;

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
                [global::Microsoft.CodeAnalysis.Embedded]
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

        static EquatableArray<AmbiguousPathInfo> DistinctSortedAmbiguous(ImmutableArray<AmbiguousPathInfo> items)
        {
            if (items.IsEmpty)
                return EquatableArray<AmbiguousPathInfo>.Empty;

            var unique = new HashSet<AmbiguousPathInfo>();
            for (var i = 0; i < items.Length; i++)
                unique.Add(items[i]);

            var sorted = unique.ToArray();
            Array.Sort(sorted, static (left, right) =>
            {
                var cmp = StringComparer.Ordinal.Compare(left.FilePath, right.FilePath);
                if (cmp != 0)
                    return cmp;
                cmp = left.Span.Start.CompareTo(right.Span.Start);
                return cmp != 0 ? cmp : left.Span.Length.CompareTo(right.Span.Length);
            });

            return new EquatableArray<AmbiguousPathInfo>(ImmutableArray.Create(sorted));
        }

        static ImmutableArray<FileDiscoveryResult> DiscoverFiles(Compilation compilation, CancellationToken cancellation)
        {
            var info = new SetupCompilationInfo(compilation);
            if (!info.HasMoq)
                return ImmutableArray<FileDiscoveryResult>.Empty;

            // Discovery needs the current compilation even for unchanged files (aliases,
            // overloads and mock roots can change elsewhere). Keep results in tree order
            // so downstream incremental steps can reuse their value-equatable inputs.
            var trees = compilation.SyntaxTrees.ToArray();
            var results = new FileDiscoveryResult[trees.Length];
            void Discover(int i)
            {
                cancellation.ThrowIfCancellationRequested();
                results[i] = GetFileDiscovery(compilation.GetSemanticModel(trees[i]), info, cancellation);
            }

            if (trees.Length >= 8 && compilation.Options.ConcurrentBuild)
                Parallel.For(0, trees.Length, new ParallelOptions { CancellationToken = cancellation }, Discover);
            else
                for (var i = 0; i < trees.Length; i++)
                    Discover(i);

            var assemblyResult = DiscoverAssemblyAttributes(compilation, info, cancellation);
            if (assemblyResult.Types.Length == 0)
                return ImmutableArray.CreateRange(results);

            var all = ImmutableArray.CreateBuilder<FileDiscoveryResult>(results.Length + 1);
            all.AddRange(results);
            all.Add(assemblyResult);
            return all.MoveToImmutable();
        }

        static FileDiscoveryResult DiscoverAssemblyAttributes(Compilation compilation, SetupCompilationInfo info, CancellationToken cancellation)
        {
            HashSet<INamedTypeSymbol>? found = null;
            var attributes = compilation.Assembly.GetAttributes();
            for (var i = 0; i < attributes.Length; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                var attrClass = attributes[i].AttributeClass;
                if (IsMockAttribute(attrClass))
                    AddTypes(attrClass!.TypeArguments, ref found);
            }

            if (found == null || found.Count == 0)
                return FileDiscoveryResult.Empty;

            var builder = ImmutableArray.CreateBuilder<MockedType>(found.Count);
            foreach (var type in found)
                builder.Add(new MockedType(DocumentationCommentId.CreateReferenceId(type), info.GetAssemblyDisplayName(type.ContainingAssembly)));

            return new FileDiscoveryResult(new EquatableArray<MockedType>(builder.MoveToImmutable()), EquatableArray<AmbiguousPathInfo>.Empty);
        }

        static FileDiscoveryResult GetFileDiscovery(SemanticModel semantic, SetupCompilationInfo info, CancellationToken cancellation)
        {
            if (semantic.SyntaxTree.GetRoot(cancellation) is not CompilationUnitSyntax unit)
                return FileDiscoveryResult.Empty;

            HashSet<string>? localAliases = null;
            foreach (var directive in unit.Usings)
            {
                if (directive.Alias?.Name.Identifier.ValueText is { } alias)
                    (localAliases ??= new HashSet<string>(StringComparer.Ordinal)).Add(alias);
            }

            HashSet<INamedTypeSymbol>? found = null;
            var hasStaticMockCall = false;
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

                    case GenericNameSyntax
                    {
                        Identifier.ValueText: "IMock" or "Mock" or "IRecursiveSetup" or "IRecursivePropertySetup" or
                            "Verification" or "VerificationProperty" or "WritableVerificationProperty"
                    } generic:
                        ProcessMockGenericName(generic, semantic, ref typeCache, ref found, cancellation);
                        break;

                    case InvocationExpressionSyntax invocation:
                        if (!MayBeMockInvocation(invocation, info))
                            break;

                        ProcessInvocation(invocation, info, semantic, ref typeCache, ref receiverCache, ref memberLocalNames, ref found, ref hasStaticMockCall, cancellation);
                        break;

                    case BaseObjectCreationExpressionSyntax creation:
                        if (!MayBeMockCreation(creation, localAliases, info))
                            break;

                        ProcessCreation(creation, info, semantic, ref typeCache, ref found, cancellation);
                        break;
                }
            }

            var chains = MockChainDiscovery.Discover(unit, semantic, info.ChainIndex, cancellation);
            for (var i = 0; i < chains.SetupTypes.Length; i++)
            {
                var chainType = chains.SetupTypes[i];
                if (CanMock(chainType))
                    (found ??= new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default)).Add(chainType);
            }

            var mockedTypes = EquatableArray<MockedType>.Empty;
            if (found != null && found.Count > 0)
            {
                var builder = ImmutableArray.CreateBuilder<MockedType>(found.Count);
                foreach (var type in found)
                    builder.Add(new MockedType(DocumentationCommentId.CreateReferenceId(type), info.GetAssemblyDisplayName(type.ContainingAssembly)));
                mockedTypes = new EquatableArray<MockedType>(builder.MoveToImmutable());
            }

            var ambiguousPaths = chains.AmbiguousPaths.IsEmpty
                ? EquatableArray<AmbiguousPathInfo>.Empty
                : new EquatableArray<AmbiguousPathInfo>(chains.AmbiguousPaths);

            if (mockedTypes.Length == 0 && ambiguousPaths.Length == 0 && !hasStaticMockCall)
                return FileDiscoveryResult.Empty;

            return new FileDiscoveryResult(mockedTypes, ambiguousPaths, hasStaticMockCall);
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

                if (semantic.GetSymbolInfo(generic, cancellation).Symbol is INamedTypeSymbol fallbackType)
                    AddWrapperMockTypes(fallbackType, ref found);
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

            if (resolved is INamedTypeSymbol mockType)
                AddWrapperMockTypes(mockType, ref found);
        }

        static void AddWrapperMockTypes(INamedTypeSymbol type, ref HashSet<INamedTypeSymbol>? found)
        {
            if (IsMockType(type))
                AddTypes(type.TypeArguments, ref found);
            else if (ChainCompilationIndex.TryUnwrapMockOrVerifyType(type, out var target, out _) && target != null && CanMock(target))
                (found ??= new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default)).Add(target);
        }

        static void ProcessInvocation(
            InvocationExpressionSyntax invocation,
            SetupCompilationInfo info,
            SemanticModel semantic,
            ref Dictionary<(int ScopePos, string Text), ITypeSymbol?>? typeCache,
            ref Dictionary<(int ScopePos, string Text), ISymbol?>? receiverCache,
            ref Dictionary<SyntaxNode, HashSet<string>?>? memberLocalNames,
            ref HashSet<INamedTypeSymbol>? found,
            ref bool hasStaticMockCall,
            CancellationToken cancellation)
        {
            if (invocation.Expression is MemberAccessExpressionSyntax { Name: IdentifierNameSyntax { Identifier.ValueText: "Mock" } } mockCall)
            {
                if (semantic.GetSymbolInfo(mockCall.Expression, cancellation).Symbol is INamedTypeSymbol staticMocked && CanMock(staticMocked))
                {
                    (found ??= new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default)).Add(staticMocked);
                    hasStaticMockCall = true;
                    return;
                }
            }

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
            GenericNameSyntax generic => info.GeneratorMethodNames.Contains(generic.Identifier.ValueText) || info.MockReturningMemberNames.Contains(generic.Identifier.ValueText),
            MemberAccessExpressionSyntax { Name: GenericNameSyntax generic } => info.GeneratorMethodNames.Contains(generic.Identifier.ValueText) || info.MockReturningMemberNames.Contains(generic.Identifier.ValueText),
            IdentifierNameSyntax { Identifier.ValueText: "Get" } => true,
            MemberAccessExpressionSyntax { Name: IdentifierNameSyntax { Identifier.ValueText: "Get" or "Mock" } } => true,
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

        static bool IsMockAttribute(INamedTypeSymbol? type) => type is
        {
            Name: "MockAttribute",
            ContainingType: null,
            ContainingNamespace: { Name: "Moq", ContainingNamespace.IsGlobalNamespace: true },
            IsGenericType: true,
            IsUnboundGenericType: false,
            TypeArguments.Length: > 0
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
            readonly ConcurrentDictionary<INamedTypeSymbol, CtorSummary> ctorSummaryCache = new(SymbolEqualityComparer.Default);
            readonly ConcurrentDictionary<(INamedTypeSymbol Type, string Name, int Arity), StaticMethodKind> staticMethodCache = new(StaticMethodKeyComparer.Instance);
            readonly ConcurrentDictionary<IAssemblySymbol, string> assemblyDisplayNames = new(SymbolEqualityComparer.Default);

            public SetupCompilationInfo(Compilation compilation)
            {
                ChainIndex = ChainCompilationIndex.Get(compilation);
                HasMoq = ChainIndex.HasMoq && compilation.GetTypeByMetadataName("Moq.Sdk.SetupFactory") != null;
            }

            public ChainCompilationIndex ChainIndex { get; }

            public bool HasMoq { get; }

            public HashSet<string> GlobalAliases => ChainIndex.GlobalAliases;

            public HashSet<string> GeneratorMethodNames => ChainIndex.GeneratorMethodNames;

            public HashSet<string> GeneratorTypeNames => ChainIndex.GeneratorTypeNames;

            public HashSet<string> MockReturningMemberNames => ChainIndex.MockReturningMemberNames;

            public string GetAssemblyDisplayName(IAssemblySymbol assembly)
                => assemblyDisplayNames.GetOrAdd(assembly, static a => a.Identity.GetDisplayName());

            public bool IsMockGeneratorMethod(IMethodSymbol method) => ChainIndex.IsMockGeneratorMethod(method);

            public bool IsMockGeneratorConstructor(IMethodSymbol ctor) => ChainIndex.IsMockGeneratorConstructor(ctor);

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
                for (var cur = type.OriginalDefinition; cur != null; cur = cur.BaseType?.OriginalDefinition)
                {
                    var attrs = cur.GetAttributes();
                    for (var i = 0; i < attrs.Length; i++)
                    {
                        if (IsMockGenerator(attrs[i]))
                            return true;
                    }
                }

                return false;
            }
        }
    }
}
