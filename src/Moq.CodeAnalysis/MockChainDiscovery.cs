using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Moq.CodeAnalysis;

namespace Moq.Discovery
{
    /// <summary>
    /// Value-equatable diagnostic payload for an unresolved ambiguous member or alias in a mock setup chain.
    /// Holds no compilation, symbol, or syntax references so it is safe for incremental generator caching.
    /// </summary>
    readonly struct AmbiguousPathInfo : IEquatable<AmbiguousPathInfo>
    {
        public AmbiguousPathInfo(
            string filePath,
            TextSpan span,
            LinePositionSpan lineSpan,
            string receiverTypeName,
            string memberName,
            string candidateTypes,
            string disambiguationExample)
        {
            FilePath = filePath;
            Span = span;
            LineSpan = lineSpan;
            ReceiverTypeName = receiverTypeName;
            MemberName = memberName;
            CandidateTypes = candidateTypes;
            DisambiguationExample = disambiguationExample;
        }

        public string FilePath { get; }

        public TextSpan Span { get; }

        public LinePositionSpan LineSpan { get; }

        public string ReceiverTypeName { get; }

        public string MemberName { get; }

        public string CandidateTypes { get; }

        public string DisambiguationExample { get; }

        public bool Equals(AmbiguousPathInfo other)
            => Span.Equals(other.Span) &&
               LineSpan.Equals(other.LineSpan) &&
               StringComparer.Ordinal.Equals(FilePath, other.FilePath) &&
               StringComparer.Ordinal.Equals(ReceiverTypeName, other.ReceiverTypeName) &&
               StringComparer.Ordinal.Equals(MemberName, other.MemberName) &&
               StringComparer.Ordinal.Equals(CandidateTypes, other.CandidateTypes) &&
               StringComparer.Ordinal.Equals(DisambiguationExample, other.DisambiguationExample);

        public override bool Equals(object? obj) => obj is AmbiguousPathInfo other && Equals(other);

        public override int GetHashCode()
        {
            var hash = StringComparer.Ordinal.GetHashCode(FilePath);
            hash = unchecked((hash * 397) ^ Span.GetHashCode());
            hash = unchecked((hash * 397) ^ LineSpan.GetHashCode());
            hash = unchecked((hash * 397) ^ StringComparer.Ordinal.GetHashCode(ReceiverTypeName));
            hash = unchecked((hash * 397) ^ StringComparer.Ordinal.GetHashCode(MemberName));
            hash = unchecked((hash * 397) ^ StringComparer.Ordinal.GetHashCode(CandidateTypes));
            return unchecked((hash * 397) ^ StringComparer.Ordinal.GetHashCode(DisambiguationExample));
        }
    }

    /// <summary>
    /// Results of shared chain discovery for a single syntax tree.
    /// </summary>
    readonly struct FileChainDiscovery
    {
        public static readonly FileChainDiscovery Empty = new(
            ImmutableArray<INamedTypeSymbol>.Empty,
            ImmutableArray<(SyntaxNode Source, INamedTypeSymbol Type)>.Empty,
            ImmutableArray<AmbiguousPathInfo>.Empty);

        public FileChainDiscovery(
            ImmutableArray<INamedTypeSymbol> setupTypes,
            ImmutableArray<(SyntaxNode Source, INamedTypeSymbol Type)> proxyCandidates,
            ImmutableArray<AmbiguousPathInfo> ambiguousPaths)
        {
            SetupTypes = setupTypes;
            ProxyCandidates = proxyCandidates;
            AmbiguousPaths = ambiguousPaths;
        }

        /// <summary>
        /// Distinct contract types that require setup/verification extensions in <c>MockSetupGenerator</c>.
        /// </summary>
        public ImmutableArray<INamedTypeSymbol> SetupTypes { get; }

        /// <summary>
        /// Intermediate child mock types navigated in setup chains that require compiled proxy registrations
        /// in <c>MockGenerator</c>. Excludes verification-only chains, terminal configurations, and completion lookahead.
        /// </summary>
        public ImmutableArray<(SyntaxNode Source, INamedTypeSymbol Type)> ProxyCandidates { get; }

        /// <summary>
        /// Unresolved ambiguous chain segments that should be reported as diagnostics.
        /// </summary>
        public ImmutableArray<AmbiguousPathInfo> AmbiguousPaths { get; }
    }

    /// <summary>
    /// Shared per-compilation metadata index and contract member cache for chain discovery.
    /// </summary>
    sealed class ChainCompilationIndex
    {
        static readonly ConditionalWeakTable<Compilation, Lazy<ChainCompilationIndex>> cache = new();
        static readonly ConcurrentDictionary<(Guid Mvid, bool IncludeInternals), PeIndexResult> peCache = new();

        // Both generators see the same input trees. Cache only completed walks on
        // this compilation's index so cancellation and semantic edits can retry.
        internal readonly ConcurrentDictionary<SyntaxTree, FileChainDiscovery> Files = new();

        readonly ConcurrentDictionary<INamedTypeSymbol, bool> implicitChildCache = new(SymbolEqualityComparer.Default);
        readonly ConcurrentDictionary<INamedTypeSymbol, ContractMemberTable> memberTables = new(SymbolEqualityComparer.Default);
        readonly ConcurrentDictionary<IMethodSymbol, bool> generatorMethodCache = new(SymbolEqualityComparer.Default);
        readonly ConcurrentDictionary<INamedTypeSymbol, bool> generatorTypeCache = new(SymbolEqualityComparer.Default);

        ChainCompilationIndex(Compilation compilation)
        {
            Compilation = compilation;
            IMockType = compilation.GetTypeByMetadataName("Moq.IMock`1");
            ArgType = compilation.GetTypeByMetadataName("Moq.Arg`1");
            PredicateType = compilation.GetTypeByMetadataName("System.Predicate`1");
            TaskType = compilation.GetTypeByMetadataName("System.Threading.Tasks.Task");
            TaskOfTType = compilation.GetTypeByMetadataName("System.Threading.Tasks.Task`1");
            ValueTaskType = compilation.GetTypeByMetadataName("System.Threading.Tasks.ValueTask");
            ValueTaskOfTType = compilation.GetTypeByMetadataName("System.Threading.Tasks.ValueTask`1");
            GeneratorAttribute = compilation.GetTypeByMetadataName("Moq.MockGeneratorAttribute");

            HasMoq = IMockType != null;
            GlobalAliases = new HashSet<string>(StringComparer.Ordinal);
            GeneratorMethodNames = new HashSet<string>(StringComparer.Ordinal) { "Get", "Called", "NotCalled", "Calls" };
            GeneratorTypeNames = new HashSet<string>(StringComparer.Ordinal) { "Mock" };
            MockReturningMemberNames = new HashSet<string>(StringComparer.Ordinal) { "Get", "Called", "NotCalled", "Calls", "As" };
            MockAcceptingMethodNames = new HashSet<string>(StringComparer.Ordinal);
            ReservedMockMembers = new HashSet<string>(StringComparer.Ordinal) { "Sdk", "Verify" };

            if (!HasMoq)
                return;

            PopulateReservedMockMembers(compilation, IMockType!);

            var attrAssembly = GeneratorAttribute?.ContainingAssembly.Name;
            var moqAssembly = IMockType!.ContainingAssembly.Name;
            var derivedEdges = new List<(string Derived, string Base)>();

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

            // Fast syntax-only scan across source trees for global aliases, mock-returning helpers,
            // mock-accepting helpers, and custom [MockGenerator] declarations.
            var trees = compilation.SyntaxTrees.ToImmutableArray();
            var scans = new SourceScan?[trees.Length];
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

                if (scan.AttributedTypes != null)
                {
                    for (var j = 0; j < scan.AttributedTypes.Count; j++)
                    {
                        var (name, attrs) = scan.AttributedTypes[j];
                        if (HasMatchingGeneratorAttribute(attrs, scan.LocalAliases, GlobalAliases))
                            GeneratorTypeNames.Add(name);
                    }
                }

                if (scan.MockReturnCandidates != null)
                {
                    for (var j = 0; j < scan.MockReturnCandidates.Count; j++)
                    {
                        var (name, typeSyntax) = scan.MockReturnCandidates[j];
                        if (TypeMentionsMock(typeSyntax, scan.LocalAliases, GlobalAliases))
                            MockReturningMemberNames.Add(name);
                    }
                }

                if (scan.MockAcceptCandidates != null)
                {
                    for (var j = 0; j < scan.MockAcceptCandidates.Count; j++)
                    {
                        var (name, typeSyntax) = scan.MockAcceptCandidates[j];
                        if (TypeMentionsMock(typeSyntax, scan.LocalAliases, GlobalAliases))
                            MockAcceptingMethodNames.Add(name);
                    }
                }

                if (scan.DerivedEdges != null)
                    derivedEdges.AddRange(scan.DerivedEdges);
            }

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

        public static ChainCompilationIndex Get(Compilation compilation)
            => cache.GetValue(
                compilation,
                static c => new Lazy<ChainCompilationIndex>(() => new ChainCompilationIndex(c), LazyThreadSafetyMode.ExecutionAndPublication)).Value;

        public Compilation Compilation { get; }

        public bool HasMoq { get; }

        public INamedTypeSymbol? IMockType { get; }

        public INamedTypeSymbol? ArgType { get; }

        public INamedTypeSymbol? PredicateType { get; }

        public INamedTypeSymbol? TaskType { get; }

        public INamedTypeSymbol? TaskOfTType { get; }

        public INamedTypeSymbol? ValueTaskType { get; }

        public INamedTypeSymbol? ValueTaskOfTType { get; }

        public INamedTypeSymbol? GeneratorAttribute { get; }

        public HashSet<string> GlobalAliases { get; }

        public HashSet<string> GeneratorMethodNames { get; }

        public HashSet<string> GeneratorTypeNames { get; }

        public HashSet<string> MockReturningMemberNames { get; }

        public HashSet<string> MockAcceptingMethodNames { get; }

        public HashSet<string> ReservedMockMembers { get; }

        public static bool IsTerminalSetupInvocation(string name, int argCount) => name switch
        {
            "Returns" or "ReturnsMany" or "Throws" or "Callback" or "Raises" => true,
            "Then" or "Get" or "Verifiable" or "CallBase" => argCount == 0,
            "Set" or "TransitionsTo" or "WhenState" => argCount == 1,
            "Once" or "Never" or "AtLeastOnce" or "AtMostOnce" => argCount is 0 or 1,
            "Exactly" or "AtLeast" or "AtMost" or "Occurs" => argCount is 1 or 2,
            "Between" => argCount is 2 or 3,
            _ => false,
        };

        public static bool IsMockWrapperType(ITypeSymbol? type, out INamedTypeSymbol? mockedType)
            => TryUnwrapMockOrVerifyType(type, out mockedType, out var isVerify) && !isVerify;

        public static bool TryUnwrapMockOrVerifyType(
            ITypeSymbol? type,
            out INamedTypeSymbol? contractType,
            out bool isVerify)
        {
            if (type is INamedTypeSymbol
                {
                    ContainingNamespace: { Name: "Moq", ContainingNamespace.IsGlobalNamespace: true },
                    IsUnboundGenericType: false,
                    TypeArguments.Length: > 0,
                } wrapper)
            {
                switch (wrapper.Name)
                {
                    case "IMock":
                    case "Mock":
                        if (wrapper.TypeArguments[0] is INamedTypeSymbol mockTarget)
                        {
                            contractType = mockTarget;
                            isVerify = false;
                            return true;
                        }

                        break;

                    case "IRecursiveSetup" when wrapper.TypeArguments.Length == 2:
                    case "IRecursivePropertySetup" when wrapper.TypeArguments.Length is 2 or 3:
                        if (wrapper.TypeArguments[wrapper.TypeArguments.Length - 1] is INamedTypeSymbol recursiveTarget)
                        {
                            contractType = recursiveTarget;
                            isVerify = false;
                            return true;
                        }

                        break;

                    case "Verification" when wrapper.TypeArguments.Length == 1:
                    case "VerificationProperty" when wrapper.TypeArguments.Length == 1:
                    case "WritableVerificationProperty" when wrapper.TypeArguments.Length == 1:
                        if (wrapper.TypeArguments[0] is INamedTypeSymbol verifyTarget)
                        {
                            contractType = verifyTarget;
                            isVerify = true;
                            return true;
                        }

                        break;
                }
            }

            contractType = null;
            isVerify = false;
            return false;
        }

        public static bool IsAnyMockInterface(ITypeSymbol? type)
            => type is INamedTypeSymbol
            {
                Name: "IMock" or "Mock" or "IRecursiveSetup" or "IRecursivePropertySetup",
                ContainingNamespace: { Name: "Moq", ContainingNamespace.IsGlobalNamespace: true },
            };

        public static bool IsRootVerifyTerminalInvocation(string name, int argCount) => name switch
        {
            "Get" => argCount == 0,
            "Set" => argCount == 1,
            "Once" or "Never" or "AtLeastOnce" or "AtMostOnce" => argCount is 0 or 1,
            "Exactly" or "AtLeast" or "AtMost" or "Occurs" => argCount is 1 or 2,
            "Between" => argCount is 2 or 3,
            _ => false,
        };

        public static bool IsArgWrapperType(ITypeSymbol? type, out ITypeSymbol? innerType)
        {
            if (type is INamedTypeSymbol
                {
                    Name: "Arg",
                    ContainingNamespace: { Name: "Moq", ContainingNamespace.IsGlobalNamespace: true },
                    IsUnboundGenericType: false,
                    TypeArguments.Length: 1,
                } arg)
            {
                innerType = arg.TypeArguments[0];
                return true;
            }

            innerType = null;
            return false;
        }

        public static bool IsPredicateType(ITypeSymbol? type, out ITypeSymbol? innerType)
        {
            if (type is INamedTypeSymbol
                {
                    Name: "Predicate",
                    ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true },
                    IsUnboundGenericType: false,
                    TypeArguments.Length: 1,
                } pred)
            {
                innerType = pred.TypeArguments[0];
                return true;
            }

            innerType = null;
            return false;
        }

        public bool IsMockGeneratorMethod(IMethodSymbol method)
            => generatorMethodCache.GetOrAdd(method.OriginalDefinition, def => HasMockGeneratorAttribute(def));

        public bool IsMockGeneratorConstructor(IMethodSymbol ctor)
            => IsMockGeneratorMethod(ctor) || HasMockGeneratorOnTypeHierarchy(ctor.ContainingType);

        public bool CanMockRoot(INamedTypeSymbol type)
            => !type.IsFileLocal &&
               (type.TypeKind is TypeKind.Interface or TypeKind.Delegate ||
                (type.TypeKind == TypeKind.Class && !type.IsSealed && !type.IsStatic)) &&
               IsClosed(type) &&
               Compilation.IsSymbolAccessibleWithin(type, Compilation.Assembly);

        /// <summary>
        /// Whether <paramref name="type"/> is eligible for implicit recursive child navigation and
        /// proxy materialization. Excludes value types, delegates, tasks, <see cref="object"/>,
        /// sealed/static/inaccessible/open types, and classes without an accessible parameterless constructor.
        /// </summary>
        public bool CanBeImplicitChild(INamedTypeSymbol type)
        {
            return implicitChildCache.GetOrAdd(type, t =>
            {
                if (t.IsFileLocal || !IsClosed(t))
                    return false;

                if (!Compilation.IsSymbolAccessibleWithin(t, Compilation.Assembly))
                    return false;

                if (t.SpecialType is SpecialType.System_Object or SpecialType.System_ValueType or
                    SpecialType.System_Enum or SpecialType.System_Delegate or
                    SpecialType.System_MulticastDelegate or SpecialType.System_Array or
                    SpecialType.System_String)
                {
                    return false;
                }

                if (IsTaskLike(t))
                    return false;

                if (t.TypeKind == TypeKind.Interface)
                    return true;

                if (t.TypeKind == TypeKind.Class && !t.IsSealed && !t.IsStatic)
                    return HasAccessibleParameterlessConstructor(t);

                return false;
            });
        }

        public ContractMemberTable GetMembers(INamedTypeSymbol contractType)
            => memberTables.GetOrAdd(contractType, t => ContractMemberTable.Build(t, Compilation, ReservedMockMembers));

        public static bool IsClosed(ITypeSymbol type) => type switch
        {
            ITypeParameterSymbol or IErrorTypeSymbol or IPointerTypeSymbol or IFunctionPointerTypeSymbol => false,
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

        bool IsTaskLike(INamedTypeSymbol type)
        {
            var def = type.OriginalDefinition;
            return (TaskType != null && SymbolEqualityComparer.Default.Equals(def, TaskType)) ||
                   (TaskOfTType != null && SymbolEqualityComparer.Default.Equals(def, TaskOfTType)) ||
                   (ValueTaskType != null && SymbolEqualityComparer.Default.Equals(def, ValueTaskType)) ||
                   (ValueTaskOfTType != null && SymbolEqualityComparer.Default.Equals(def, ValueTaskOfTType));
        }

        bool HasAccessibleParameterlessConstructor(INamedTypeSymbol type)
        {
            var sameOrFriendAssembly =
                SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, Compilation.Assembly) ||
                type.ContainingAssembly.GivesAccessTo(Compilation.Assembly);

            var ctors = type.InstanceConstructors;
            for (var i = 0; i < ctors.Length; i++)
            {
                var ctor = ctors[i];
                if (ctor.Parameters.Length != 0)
                    continue;

                var accessible = ctor.DeclaredAccessibility switch
                {
                    Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal => true,
                    Accessibility.Internal or Accessibility.ProtectedAndInternal => sameOrFriendAssembly,
                    _ => false,
                };

                if (accessible)
                    return true;
            }

            return false;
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

        bool HasMockGeneratorAttribute(ISymbol symbol)
        {
            if (GeneratorAttribute == null)
                return false;

            var attrs = symbol.GetAttributes();
            for (var i = 0; i < attrs.Length; i++)
            {
                if (SymbolEqualityComparer.Default.Equals(attrs[i].AttributeClass, GeneratorAttribute))
                    return true;
            }

            return false;
        }

        void PopulateReservedMockMembers(Compilation compilation, INamedTypeSymbol mockType)
        {
            foreach (var name in mockType.MemberNames)
                ReservedMockMembers.Add(name);
            foreach (var iface in mockType.AllInterfaces)
            {
                foreach (var name in iface.MemberNames)
                    ReservedMockMembers.Add(name);
            }

            foreach (var name in compilation.GetSpecialType(SpecialType.System_Object).MemberNames)
                ReservedMockMembers.Add(name);

            for (var arity = 1; arity <= 9; arity++)
            {
                if (compilation.GetTypeByMetadataName("Moq.Mock`" + arity) is { } mock)
                {
                    var members = mock.GetMembers();
                    for (var i = 0; i < members.Length; i++)
                    {
                        if (members[i].CanBeReferencedByName)
                            ReservedMockMembers.Add(members[i].Name);
                    }
                }
            }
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

            foreach (var module in metadata.GetModules())
            {
                var reader = module.GetMetadataReader();
                var mvid = reader.GetGuid(reader.GetModuleDefinition().Mvid);
                var cached = peCache.GetOrAdd(
                    (mvid, includeInternals),
                    _ => ScanPeModuleAndMembers(reader, attrAssembly, moqAssembly, includeInternals, assemblySymbol));

                for (var i = 0; i < cached.MethodNames.Length; i++)
                    GeneratorMethodNames.Add(cached.MethodNames[i]);
                for (var i = 0; i < cached.TypeNames.Length; i++)
                    GeneratorTypeNames.Add(cached.TypeNames[i]);
                for (var i = 0; i < cached.DerivedEdges.Length; i++)
                    derivedEdges.Add(cached.DerivedEdges[i]);
                for (var i = 0; i < cached.MockReturningMembers.Length; i++)
                    MockReturningMemberNames.Add(cached.MockReturningMembers[i]);
                for (var i = 0; i < cached.MockAcceptingMethods.Length; i++)
                    MockAcceptingMethodNames.Add(cached.MockAcceptingMethods[i]);
            }

            return true;
        }

        static PeIndexResult ScanPeModuleAndMembers(
            MetadataReader reader,
            string? attrAssembly,
            string moqAssembly,
            bool includeInternals,
            IAssemblySymbol assemblySymbol)
        {
            var result = ScanPeModule(reader, attrAssembly, moqAssembly, includeInternals);
            if (!result.ReferencesMockTypes)
                return result;

            var returning = new HashSet<string>(StringComparer.Ordinal);
            var accepting = new HashSet<string>(StringComparer.Ordinal);
            CollectMockMembers(assemblySymbol, includeInternals, returning, accepting);

            return new PeIndexResult(
                result.MethodNames,
                result.TypeNames,
                result.DerivedEdges,
                referencesMockTypes: true,
                returning.Count == 0 ? ImmutableArray<string>.Empty : returning.ToImmutableArray(),
                accepting.Count == 0 ? ImmutableArray<string>.Empty : accepting.ToImmutableArray());
        }

        static void CollectMockMembers(
            IAssemblySymbol assembly,
            bool includeInternals,
            HashSet<string> returningNames,
            HashSet<string> acceptingNames)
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
                            var typeMembers = type.GetMembers();
                            for (var i = 0; i < typeMembers.Length; i++)
                            {
                                var tm = typeMembers[i];
                                if (!IsAccessibleSymbol(tm, includeInternals))
                                    continue;

                                switch (tm)
                                {
                                    case IMethodSymbol method when method.MethodKind == MethodKind.Ordinary:
                                        if (TryUnwrapMockOrVerifyType(method.ReturnType, out _, out _))
                                            returningNames.Add(method.Name);
                                        for (var p = 0; p < method.Parameters.Length; p++)
                                        {
                                            if (IsAnyMockInterface(method.Parameters[p].Type))
                                            {
                                                acceptingNames.Add(method.Name);
                                                break;
                                            }
                                        }

                                        break;
                                    case IPropertySymbol prop when !prop.IsIndexer:
                                        if (TryUnwrapMockOrVerifyType(prop.Type, out _, out _))
                                            returningNames.Add(prop.Name);
                                        break;
                                    case IFieldSymbol field:
                                        if (TryUnwrapMockOrVerifyType(field.Type, out _, out _))
                                            returningNames.Add(field.Name);
                                        break;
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

                            var typeMembers = type.GetMembers();
                            for (var i = 0; i < typeMembers.Length; i++)
                            {
                                var tm = typeMembers[i];
                                if (!IsAccessibleSymbol(tm, includeInternals))
                                    continue;

                                switch (tm)
                                {
                                    case IMethodSymbol method when method.MethodKind == MethodKind.Constructor:
                                        if (type.IsGenericType && HasMockGeneratorAttribute(method))
                                            GeneratorTypeNames.Add(type.Name);
                                        break;
                                    case IMethodSymbol method when method.MethodKind == MethodKind.Ordinary:
                                        if (HasMockGeneratorAttribute(method))
                                            GeneratorMethodNames.Add(method.Name);
                                        if (TryUnwrapMockOrVerifyType(method.ReturnType, out _, out _))
                                            MockReturningMemberNames.Add(method.Name);
                                        for (var p = 0; p < method.Parameters.Length; p++)
                                        {
                                            if (IsAnyMockInterface(method.Parameters[p].Type))
                                            {
                                                MockAcceptingMethodNames.Add(method.Name);
                                                break;
                                            }
                                        }

                                        break;
                                    case IPropertySymbol prop when !prop.IsIndexer:
                                        if (TryUnwrapMockOrVerifyType(prop.Type, out _, out _))
                                            MockReturningMemberNames.Add(prop.Name);
                                        break;
                                    case IFieldSymbol field:
                                        if (TryUnwrapMockOrVerifyType(field.Type, out _, out _))
                                            MockReturningMemberNames.Add(field.Name);
                                        break;
                                }
                            }

                            break;
                    }
                }
            }
        }

        static PeIndexResult ScanPeModule(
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
                return PeIndexResult.Empty;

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
                    else if (IsMoqWrapperMetadataName(reader.GetString(typeRef.Name)))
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
                    else if (IsMoqWrapperMetadataName(reader.GetString(typeDef.Name)))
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
                            else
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

            return new PeIndexResult(
                methods == null ? ImmutableArray<string>.Empty : methods.ToImmutableArray(),
                types == null ? ImmutableArray<string>.Empty : types.ToImmutableArray(),
                edges == null ? ImmutableArray<(string, string)>.Empty : edges.ToImmutableArray(),
                referencesMockTypes,
                ImmutableArray<string>.Empty,
                ImmutableArray<string>.Empty);
        }

        static SourceScan? ScanSourceTree(SyntaxTree tree)
        {
            if (tree.GetRoot() is not CompilationUnitSyntax root)
                return null;

            var scan = new SourceScan();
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
                    case MethodDeclarationSyntax method:
                        if (method.AttributeLists.Count > 0)
                            (scan.AttributedMethods ??= new List<(string, SyntaxList<AttributeListSyntax>)>(2)).Add((method.Identifier.ValueText, method.AttributeLists));
                        if (method.ReturnType is not PredefinedTypeSyntax)
                            (scan.MockReturnCandidates ??= new List<(string, TypeSyntax)>(4)).Add((method.Identifier.ValueText, method.ReturnType));
                        for (var p = 0; p < method.ParameterList.Parameters.Count; p++)
                        {
                            if (method.ParameterList.Parameters[p].Type is { } pt and not PredefinedTypeSyntax)
                                (scan.MockAcceptCandidates ??= new List<(string, TypeSyntax)>(2)).Add((method.Identifier.ValueText, pt));
                        }

                        break;
                    case LocalFunctionStatementSyntax local:
                        if (local.AttributeLists.Count > 0)
                            (scan.AttributedMethods ??= new List<(string, SyntaxList<AttributeListSyntax>)>(2)).Add((local.Identifier.ValueText, local.AttributeLists));
                        if (local.ReturnType is not PredefinedTypeSyntax)
                            (scan.MockReturnCandidates ??= new List<(string, TypeSyntax)>(2)).Add((local.Identifier.ValueText, local.ReturnType));
                        for (var p = 0; p < local.ParameterList.Parameters.Count; p++)
                        {
                            if (local.ParameterList.Parameters[p].Type is { } pt and not PredefinedTypeSyntax)
                                (scan.MockAcceptCandidates ??= new List<(string, TypeSyntax)>(2)).Add((local.Identifier.ValueText, pt));
                        }

                        break;
                    case PropertyDeclarationSyntax prop:
                        if (prop.Type is not PredefinedTypeSyntax)
                            (scan.MockReturnCandidates ??= new List<(string, TypeSyntax)>(2)).Add((prop.Identifier.ValueText, prop.Type));
                        break;
                    case FieldDeclarationSyntax field:
                        if (field.Declaration.Type is not PredefinedTypeSyntax)
                        {
                            foreach (var v in field.Declaration.Variables)
                                (scan.MockReturnCandidates ??= new List<(string, TypeSyntax)>(2)).Add((v.Identifier.ValueText, field.Declaration.Type));
                        }

                        break;
                    case TypeDeclarationSyntax type when type.TypeParameterList != null:
                        if (type.AttributeLists.Count > 0)
                            (scan.AttributedTypes ??= new List<(string, SyntaxList<AttributeListSyntax>)>(2)).Add((type.Identifier.ValueText, type.AttributeLists));
                        if (type.BaseList != null)
                        {
                            foreach (var baseType in type.BaseList.Types)
                            {
                                if (ExtractSimpleName(baseType.Type) is { } baseName)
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

        static bool IsMoqWrapperMetadataName(string name)
            => name is "IMock`1" or "IMock" or "IRecursiveSetup`2" or "IRecursivePropertySetup`2" or "IRecursivePropertySetup`3" or
                   "Verification`1" or "VerificationProperty`1" or "WritableVerificationProperty`1" ||
               name.StartsWith("Mock`", StringComparison.Ordinal);

        static bool IsMoqWrapperSimpleName(string name)
            => name is "IMock" or "Mock" or "IRecursiveSetup" or "IRecursivePropertySetup" or
                   "Verification" or "VerificationProperty" or "WritableVerificationProperty";

        static bool TypeMentionsMock(TypeSyntax type, HashSet<string>? localAliases, HashSet<string> globalAliases) => type switch
        {
            GenericNameSyntax generic => IsMoqWrapperSimpleName(generic.Identifier.ValueText),
            QualifiedNameSyntax { Right: GenericNameSyntax generic } => IsMoqWrapperSimpleName(generic.Identifier.ValueText),
            AliasQualifiedNameSyntax { Name: GenericNameSyntax generic } => IsMoqWrapperSimpleName(generic.Identifier.ValueText),
            IdentifierNameSyntax id => id.Identifier.ValueText == "IMock" ||
                (localAliases != null && localAliases.Contains(id.Identifier.ValueText)) ||
                globalAliases.Contains(id.Identifier.ValueText),
            QualifiedNameSyntax { Right: IdentifierNameSyntax id } => id.Identifier.ValueText == "IMock",
            AliasQualifiedNameSyntax { Name: IdentifierNameSyntax id } => id.Identifier.ValueText == "IMock",
            NullableTypeSyntax nullable => TypeMentionsMock(nullable.ElementType, localAliases, globalAliases),
            _ => false,
        };

        static string? ExtractSimpleName(TypeSyntax type) => type switch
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
                    var name = ExtractSimpleName(attrs[j].Name);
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

        static string? GetBaseTypeSimpleName(MetadataReader reader, EntityHandle baseHandle)
        {
            switch (baseHandle.Kind)
            {
                case HandleKind.TypeReference:
                    return StripArity(reader.GetString(reader.GetTypeReference((TypeReferenceHandle)baseHandle).Name));
                case HandleKind.TypeDefinition:
                    return StripArity(reader.GetString(reader.GetTypeDefinition((TypeDefinitionHandle)baseHandle).Name));
                case HandleKind.TypeSpecification:
                    var spec = reader.GetTypeSpecification((TypeSpecificationHandle)baseHandle);
                    var blob = reader.GetBlobReader(spec.Signature);
                    if (blob.RemainingBytes > 2 && blob.ReadByte() == (byte)SignatureTypeCode.GenericTypeInstance)
                    {
                        blob.ReadByte();
                        var typeHandle = blob.ReadTypeHandle();
                        if (!typeHandle.IsNil && typeHandle.Kind is HandleKind.TypeReference or HandleKind.TypeDefinition)
                            return GetBaseTypeSimpleName(reader, typeHandle);
                    }

                    return null;
                default:
                    return null;
            }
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

        sealed class SourceScan
        {
            public List<string>? GlobalAliases;
            public HashSet<string>? LocalAliases;
            public List<(string Name, SyntaxList<AttributeListSyntax> Attrs)>? AttributedMethods;
            public List<(string Name, SyntaxList<AttributeListSyntax> Attrs)>? AttributedTypes;
            public List<(string Name, TypeSyntax Type)>? MockReturnCandidates;
            public List<(string Name, TypeSyntax Type)>? MockAcceptCandidates;
            public List<(string Derived, string Base)>? DerivedEdges;
        }

        readonly struct PeIndexResult
        {
            public static readonly PeIndexResult Empty = new(
                ImmutableArray<string>.Empty,
                ImmutableArray<string>.Empty,
                ImmutableArray<(string, string)>.Empty,
                referencesMockTypes: false,
                ImmutableArray<string>.Empty,
                ImmutableArray<string>.Empty);

            public PeIndexResult(
                ImmutableArray<string> methodNames,
                ImmutableArray<string> typeNames,
                ImmutableArray<(string Derived, string Base)> derivedEdges,
                bool referencesMockTypes,
                ImmutableArray<string> mockReturningMembers,
                ImmutableArray<string> mockAcceptingMethods)
            {
                MethodNames = methodNames;
                TypeNames = typeNames;
                DerivedEdges = derivedEdges;
                ReferencesMockTypes = referencesMockTypes;
                MockReturningMembers = mockReturningMembers;
                MockAcceptingMethods = mockAcceptingMethods;
            }

            public ImmutableArray<string> MethodNames { get; }
            public ImmutableArray<string> TypeNames { get; }
            public ImmutableArray<(string Derived, string Base)> DerivedEdges { get; }
            public bool ReferencesMockTypes { get; }
            public ImmutableArray<string> MockReturningMembers { get; }
            public ImmutableArray<string> MockAcceptingMethods { get; }
        }
    }

    /// <summary>
    /// Pre-indexed, overridable, accessible contract members of a single <see cref="INamedTypeSymbol"/>,
    /// mirroring <c>MockSetupRenderer</c>'s member visibility, inheritance, hiding, and eligibility rules.
    /// </summary>
    sealed class ContractMemberTable
    {
        static readonly SymbolDisplayFormat keyFormat = SymbolDisplayFormat.FullyQualifiedFormat;

        ContractMemberTable(
            Dictionary<string, IPropertySymbol> properties,
            Dictionary<string, ImmutableArray<IMethodSymbol>> methods,
            ImmutableArray<IPropertySymbol> indexers,
            HashSet<string> events,
            ImmutableArray<ISymbol> qualifiedMembers)
        {
            Properties = properties;
            Methods = methods;
            Indexers = indexers;
            Events = events;
            QualifiedMembers = qualifiedMembers;
        }

        public Dictionary<string, IPropertySymbol> Properties { get; }

        public Dictionary<string, ImmutableArray<IMethodSymbol>> Methods { get; }

        public ImmutableArray<IPropertySymbol> Indexers { get; }

        public HashSet<string> Events { get; }

        public ImmutableArray<ISymbol> QualifiedMembers { get; }

        public static ContractMemberTable Build(INamedTypeSymbol type, Compilation compilation, HashSet<string> reserved)
        {
            var raw = CollectOverridableMembers(type);
            var properties = new Dictionary<string, IPropertySymbol>(StringComparer.Ordinal);
            var methodLists = new Dictionary<string, List<IMethodSymbol>>(StringComparer.Ordinal);
            var indexers = new List<IPropertySymbol>();
            var events = new HashSet<string>(StringComparer.Ordinal);
            var kinds = new Dictionary<string, byte>(StringComparer.Ordinal); // 1 = Method, 2 = Property
            var signatures = new HashSet<string>(StringComparer.Ordinal);
            var indexerSigs = new HashSet<string>(StringComparer.Ordinal);
            List<ISymbol>? qualified = null;

            for (var i = 0; i < raw.Count; i++)
            {
                var member = raw[i];
                if (member.IsStatic)
                    continue;
                if (member.IsImplicitlyDeclared && member is not IMethodSymbol { MethodKind: MethodKind.DelegateInvoke })
                    continue;
                if (IsObsoleteError(member) || !compilation.IsSymbolAccessibleWithin(member, compilation.Assembly))
                    continue;

                switch (member)
                {
                    case IMethodSymbol { MethodKind: MethodKind.Ordinary or MethodKind.DelegateInvoke } method:
                        if (method.ReturnsByRef || method.ReturnsByRefReadonly || !AreTypesSupported(method))
                            continue;

                        var hidden = reserved.Contains(method.Name) ||
                            (kinds.TryGetValue(method.Name, out var mk) && mk != 1) ||
                            !signatures.Add(BuildSignatureKey(method.Name, method.TypeParameters.Length, method.Parameters));
                        if (hidden || MockSetupRenderer.IsFluentName(method.Name))
                            (qualified ??= new()).Add(method);
                        if (hidden)
                            continue;

                        kinds[method.Name] = 1;
                        if (!methodLists.TryGetValue(method.Name, out var list))
                            methodLists.Add(method.Name, list = new List<IMethodSymbol>(2));
                        list.Add(method);
                        break;

                    case IPropertySymbol { IsIndexer: false } prop:
                        if (prop.ReturnsByRef || prop.ReturnsByRefReadonly ||
                            !CanGet(prop, compilation) ||
                            !IsSupportedType(prop.Type))
                            continue;

                        var propertyHidden = reserved.Contains(prop.Name) || kinds.ContainsKey(prop.Name);
                        if (propertyHidden || MockSetupRenderer.IsFluentName(prop.Name))
                            (qualified ??= new()).Add(prop);
                        if (propertyHidden)
                            continue;

                        kinds[prop.Name] = 2;
                        properties.Add(prop.Name, prop);
                        break;

                    case IPropertySymbol { IsIndexer: true } indexer:
                        if (indexer.ReturnsByRef || indexer.ReturnsByRefReadonly ||
                            !CanGet(indexer, compilation) ||
                            !IsSupportedType(indexer.Type) ||
                            !AreParametersSupported(indexer.Parameters))
                        {
                            continue;
                        }

                        var idxSig = BuildSignatureKey("this[]", 0, indexer.Parameters);
                        if (!indexerSigs.Add(idxSig))
                        {
                            (qualified ??= new()).Add(indexer);
                            continue;
                        }

                        indexers.Add(indexer);
                        break;

                    case IEventSymbol ev:
                        if (reserved.Contains(ev.Name) || kinds.ContainsKey(ev.Name) || MockSetupRenderer.IsFluentName(ev.Name))
                            (qualified ??= new()).Add(ev);
                        events.Add(ev.Name);
                        break;
                }
            }

            var methods = new Dictionary<string, ImmutableArray<IMethodSymbol>>(methodLists.Count, StringComparer.Ordinal);
            foreach (var kv in methodLists)
                methods.Add(kv.Key, kv.Value.ToImmutableArray());

            return new ContractMemberTable(properties, methods, indexers.ToImmutableArray(), events,
                qualified?.ToImmutableArray() ?? ImmutableArray<ISymbol>.Empty);
        }

        static List<ISymbol> CollectOverridableMembers(INamedTypeSymbol type)
        {
            if (type.TypeKind == TypeKind.Delegate)
                return type.DelegateInvokeMethod is { } invoke ? new List<ISymbol>(1) { invoke } : new List<ISymbol>(0);

            if (type.TypeKind == TypeKind.Interface)
            {
                // BFS through Interfaces ensures derived interfaces are always visited before base interfaces.
                var result = new List<ISymbol>();
                var visited = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
                var queue = new Queue<INamedTypeSymbol>();
                visited.Add(type);
                queue.Enqueue(type);

                while (queue.Count > 0)
                {
                    var current = queue.Dequeue();
                    var members = current.GetMembers();
                    for (var i = 0; i < members.Length; i++)
                    {
                        var m = members[i];
                        if (m.IsAbstract || m.IsVirtual)
                            result.Add(m);
                    }

                    var bases = current.Interfaces;
                    for (var i = 0; i < bases.Length; i++)
                    {
                        if (visited.Add(bases[i]))
                            queue.Enqueue(bases[i]);
                    }
                }

                return result;
            }

            var list = new List<ISymbol>();
            var overridden = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
            for (var current = type; current is { SpecialType: not SpecialType.System_Object }; current = current.BaseType)
            {
                var members = current.GetMembers();
                for (var i = 0; i < members.Length; i++)
                {
                    var m = members[i];
                    var ov = m switch
                    {
                        IMethodSymbol method => (ISymbol?)method.OverriddenMethod,
                        IPropertySymbol prop => prop.OverriddenProperty,
                        IEventSymbol ev => ev.OverriddenEvent,
                        _ => null,
                    };
                    if (ov != null)
                        overridden.Add(ov);

                    if (!overridden.Contains(m) && (m.IsAbstract || m.IsVirtual || m.IsOverride) && !m.IsSealed)
                        list.Add(m);
                }
            }

            return list;
        }

        static bool CanGet(IPropertySymbol prop, Compilation compilation)
            => prop.GetMethod is { } getter &&
               !IsObsoleteError(getter) &&
               compilation.IsSymbolAccessibleWithin(getter, compilation.Assembly);

        static bool IsObsoleteError(ISymbol member)
        {
            var attrs = member.GetAttributes();
            for (var i = 0; i < attrs.Length; i++)
            {
                var a = attrs[i];
                if (a.AttributeClass is { Name: "ObsoleteAttribute", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } &&
                    a.ConstructorArguments.Length == 2 &&
                    a.ConstructorArguments[1].Value is true)
                {
                    return true;
                }
            }

            return false;
        }

        static bool AreTypesSupported(IMethodSymbol method)
        {
            for (var i = 0; i < method.TypeParameters.Length; i++)
            {
                if (method.TypeParameters[i].AllowsRefLikeType)
                    return false;
            }

            return IsSupportedType(method.ReturnType) && AreParametersSupported(method.Parameters);
        }

        static bool AreParametersSupported(ImmutableArray<IParameterSymbol> parameters)
        {
            for (var i = 0; i < parameters.Length; i++)
            {
                if (!IsSupportedType(parameters[i].Type))
                    return false;
            }

            return true;
        }

        static bool IsSupportedType(ITypeSymbol type) => type switch
        {
            IPointerTypeSymbol or IFunctionPointerTypeSymbol or IErrorTypeSymbol => false,
            { IsRefLikeType: true } => false,
            ITypeParameterSymbol { AllowsRefLikeType: true } => false,
            IArrayTypeSymbol array => IsSupportedType(array.ElementType),
            INamedTypeSymbol named => AllSupportedTypes(named.TypeArguments),
            _ => true,
        };

        static bool AllSupportedTypes(ImmutableArray<ITypeSymbol> types)
        {
            for (var i = 0; i < types.Length; i++)
            {
                if (!IsSupportedType(types[i]))
                    return false;
            }

            return true;
        }

        static string BuildSignatureKey(string name, int typeParamCount, ImmutableArray<IParameterSymbol> parameters)
        {
            var sb = new StringBuilder(64);
            sb.Append(name).Append('`').Append(typeParamCount).Append('(');
            for (var i = 0; i < parameters.Length; i++)
            {
                if (i > 0)
                    sb.Append(',');
                var p = parameters[i];
                if (p.RefKind != RefKind.None)
                    sb.Append("byref ");
                sb.Append(p.Type.TypeKind == TypeKind.Dynamic ? "object" : p.Type.ToDisplayString(keyFormat));
            }

            sb.Append(')');
            return sb.ToString();
        }
    }

    /// <summary>
    /// Shared syntax-driven chain resolver over original contract symbols, used by both
    /// <c>MockSetupGenerator</c> and <c>MockGenerator</c> (<c>MockCandidatesProvider</c>).
    /// Never binds another generator's output; bounds traversal strictly by consumed input syntax.
    /// </summary>
    static class MockChainDiscovery
    {
        static readonly SymbolDisplayFormat shortFormat = SymbolDisplayFormat.CSharpShortErrorMessageFormat;

        public static FileChainDiscovery Discover(
            CompilationUnitSyntax unit,
            SemanticModel semantic,
            ChainCompilationIndex index,
            CancellationToken cancellation)
            => Discover(unit, () => semantic, index, cancellation);

        public static FileChainDiscovery Discover(
            CompilationUnitSyntax unit,
            Func<SemanticModel> getSemanticModel,
            ChainCompilationIndex index,
            CancellationToken cancellation)
        {
            if (!index.HasMoq)
                return FileChainDiscovery.Empty;

            if (index.Files.TryGetValue(unit.SyntaxTree, out var result))
                return result;

            result = FileMayContainMockChains(unit, index, out var localAliases)
                ? new FileWalker(unit, getSemanticModel(), index, localAliases, cancellation).Run()
                : FileChainDiscovery.Empty;
            return index.Files.GetOrAdd(unit.SyntaxTree, result);
        }

        static bool FileMayContainMockChains(
            CompilationUnitSyntax unit,
            ChainCompilationIndex index,
            out HashSet<string>? localAliases)
        {
            localAliases = null;
            foreach (var directive in unit.Usings)
            {
                if (directive.Alias?.Name.Identifier.ValueText is { } alias)
                    (localAliases ??= new HashSet<string>(StringComparer.Ordinal)).Add(alias);
            }

            var hasMockSignal = false;
            foreach (var node in unit.DescendantNodes())
            {
                switch (node)
                {
                    case UsingDirectiveSyntax { Alias.Name.Identifier.ValueText: var alias } when node.Parent is not CompilationUnitSyntax:
                        (localAliases ??= new HashSet<string>(StringComparer.Ordinal)).Add(alias);
                        break;
                    case GenericNameSyntax generic:
                        var gname = generic.Identifier.ValueText;
                        if (gname is "IMock" or "Mock" or "IRecursiveSetup" or "IRecursivePropertySetup" or
                                "Verification" or "VerificationProperty" or "WritableVerificationProperty" ||
                            index.GeneratorTypeNames.Contains(gname) ||
                            index.GeneratorMethodNames.Contains(gname) ||
                            index.MockReturningMemberNames.Contains(gname))
                        {
                            hasMockSignal = true;
                        }

                        break;
                    case IdentifierNameSyntax id:
                        var name = id.Identifier.ValueText;
                        if (name is "IMock" or "Mock" or "Verify" ||
                            index.GeneratorMethodNames.Contains(name) ||
                            index.MockReturningMemberNames.Contains(name) ||
                            index.GlobalAliases.Contains(name) ||
                            (localAliases != null && localAliases.Contains(name)))
                        {
                            hasMockSignal = true;
                        }

                        break;
                }

                if (hasMockSignal)
                    return true;
            }

            return false;
        }

        enum ChainMode : byte
        {
            None = 0,
            RootSetup = 1,
            ChildSetup = 2,
            RootVerify = 3,
            ChildVerify = 4,
            Ambiguous = 5,
            DirectMock = 6,
            AmbientSetup = 7,
            AmbientChildSetup = 8,
            AmbientVerify = 9,
            AmbientChildVerify = 10,
        }

        enum AmbientContext : byte
        {
            None = 0,
            Setup = 1,
            Verify = 2,
        }

        sealed class AmbiguityRecord
        {
            public AmbiguityRecord(
                SyntaxNode locationNode,
                string receiverTypeName,
                string memberName,
                string candidateTypes,
                string disambiguationExample)
            {
                LocationNode = locationNode;
                ReceiverTypeName = receiverTypeName;
                MemberName = memberName;
                CandidateTypes = candidateTypes;
                DisambiguationExample = disambiguationExample;
            }

            public SyntaxNode LocationNode { get; }
            public string ReceiverTypeName { get; }
            public string MemberName { get; }
            public string CandidateTypes { get; }
            public string DisambiguationExample { get; }
        }

        readonly struct ChainValue
        {
            public ChainValue(
                INamedTypeSymbol? contractType,
                ChainMode mode,
                SyntaxNode? sourceNode,
                INamedTypeSymbol? proxyType = null,
                AmbiguityRecord? ambiguity = null)
            {
                ContractType = contractType;
                Mode = mode;
                SourceNode = sourceNode;
                ProxyType = proxyType ?? contractType;
                Ambiguity = ambiguity;
            }

            public INamedTypeSymbol? ContractType { get; }
            public INamedTypeSymbol? ProxyType { get; }
            public ChainMode Mode { get; }
            public SyntaxNode? SourceNode { get; }
            public AmbiguityRecord? Ambiguity { get; }

            public bool IsValid => ContractType != null && Mode is not (ChainMode.None or ChainMode.Ambiguous);
            public bool IsAmbiguous => Mode == ChainMode.Ambiguous && Ambiguity != null;
            public bool IsVerify => Mode is ChainMode.RootVerify or ChainMode.ChildVerify or ChainMode.AmbientVerify or ChainMode.AmbientChildVerify;
            public bool IsChild => Mode is ChainMode.ChildSetup or ChainMode.ChildVerify or ChainMode.AmbientChildSetup or ChainMode.AmbientChildVerify;
            public bool IsSetupChild => Mode is ChainMode.ChildSetup or ChainMode.AmbientChildSetup;
            public bool IsAmbient => Mode is ChainMode.AmbientSetup or ChainMode.AmbientChildSetup or ChainMode.AmbientVerify or ChainMode.AmbientChildVerify;
            public bool IsDirectMock => Mode == ChainMode.DirectMock;

            public static ChainValue Ambiguous(AmbiguityRecord record)
                => new(null, ChainMode.Ambiguous, record.LocationNode, null, record);
        }

        sealed class LocalSlot
        {
            public LocalSlot(string name, VariableDeclaratorSyntax? declarator, ParameterSyntax? parameter)
            {
                Name = name;
                Declarator = declarator;
                Parameter = parameter;
            }

            public string Name { get; }
            public VariableDeclaratorSyntax? Declarator { get; }
            public ParameterSyntax? Parameter { get; }
            public List<ExpressionSyntax>? Assignments;
            public bool HasUnresolvedWrite;
            public bool IsShadowed;
        }

        sealed class MemberScopeInfo
        {
            public readonly Dictionary<string, LocalSlot> Locals = new(StringComparer.Ordinal);
            public readonly Dictionary<string, TypeSyntax?> FieldsAndProps = new(StringComparer.Ordinal);
            public readonly Dictionary<string, ExpressionSyntax?> FieldInitializers = new(StringComparer.Ordinal);
        }

        enum ArgShape : byte
        {
            Unknown = 0,
            ExplicitArg = 1,
            ExplicitPredicate = 2,
            Lambda = 3,
            NullLiteral = 4,
            DefaultLiteral = 5,
            RawValue = 6,
            OutArg = 7,
        }

        readonly struct ArgDescriptor
        {
            public ArgDescriptor(
                ArgShape shape,
                ITypeSymbol? type,
                RefKind refKind,
                AnonymousFunctionExpressionSyntax? lambda,
                int lambdaParamCount,
                ITypeSymbol?[]? explicitLambdaParamTypes,
                ExpressionSyntax expression,
                bool isConstantZeroOrIntLiteral)
            {
                Shape = shape;
                Type = type;
                RefKind = refKind;
                Lambda = lambda;
                LambdaParamCount = lambdaParamCount;
                ExplicitLambdaParamTypes = explicitLambdaParamTypes;
                Expression = expression;
                IsConstantZeroOrIntLiteral = isConstantZeroOrIntLiteral;
            }

            public ArgShape Shape { get; }
            public ITypeSymbol? Type { get; }
            public RefKind RefKind { get; }
            public AnonymousFunctionExpressionSyntax? Lambda { get; }
            public int LambdaParamCount { get; }
            public ITypeSymbol?[]? ExplicitLambdaParamTypes { get; }
            public ExpressionSyntax Expression { get; }
            public bool IsConstantZeroOrIntLiteral { get; }
        }

        readonly struct OverloadMatch
        {
            public OverloadMatch(
                ISymbol symbol,
                ITypeSymbol returnType,
                ImmutableArray<IParameterSymbol> parameters,
                bool expandedParams,
                int usedDefaults,
                bool isGeneric,
                int[] argToParam,
                bool[] usedPredicateForwarder,
                int declaringDepth)
            {
                Symbol = symbol;
                ReturnType = returnType;
                Parameters = parameters;
                ExpandedParams = expandedParams;
                UsedDefaults = usedDefaults;
                IsGeneric = isGeneric;
                ArgToParam = argToParam;
                UsedPredicateForwarder = usedPredicateForwarder;
                DeclaringDepth = declaringDepth;
            }

            public ISymbol Symbol { get; }
            public ITypeSymbol ReturnType { get; }
            public ImmutableArray<IParameterSymbol> Parameters { get; }
            public bool ExpandedParams { get; }
            public int UsedDefaults { get; }
            public bool IsGeneric { get; }
            public int[] ArgToParam { get; }
            public bool[] UsedPredicateForwarder { get; }
            public int DeclaringDepth { get; }
        }

        sealed class FileWalker
        {
            readonly CompilationUnitSyntax unit;
            readonly SemanticModel semantic;
            readonly ChainCompilationIndex index;
            readonly HashSet<string>? localAliases;
            readonly CancellationToken cancellation;

            // Memoization tables bounded by consumed syntax and (symbol, syntaxPosition).
            readonly Dictionary<ExpressionSyntax, ChainValue> exprCache = new();
            readonly Dictionary<(SyntaxNode Scope, string Name), ChainValue> aliasCache = new();
            readonly Dictionary<(ISymbol Symbol, int SyntaxPosition), ChainValue> symbolPosCache = new(SymbolPosComparer.Instance);
            readonly HashSet<SyntaxNode> activeAliasNodes = new();
            readonly Dictionary<(int ScopePos, string Text), ITypeSymbol?> speculativeTypeCache = new();
            readonly Dictionary<SyntaxNode, MemberScopeInfo> scopeInfos = new();
            readonly Dictionary<TypeDeclarationSyntax, (Dictionary<string, TypeSyntax?> Types, Dictionary<string, ExpressionSyntax?> Initializers)> typeMembersCache = new();

            HashSet<INamedTypeSymbol>? setupTypes;
            List<(SyntaxNode Source, INamedTypeSymbol Type)>? proxyCandidates;
            HashSet<(SyntaxNode Source, INamedTypeSymbol Type)>? proxyCandidateSet;
            List<AmbiguousPathInfo>? ambiguousPaths;
            HashSet<TextSpan>? reportedAmbiguousSpans;

            public FileWalker(
                CompilationUnitSyntax unit,
                SemanticModel semantic,
                ChainCompilationIndex index,
                HashSet<string>? localAliases,
                CancellationToken cancellation)
            {
                this.unit = unit;
                this.semantic = semantic;
                this.index = index;
                this.localAliases = localAliases;
                this.cancellation = cancellation;
            }

            public FileChainDiscovery Run()
            {
                foreach (var node in unit.DescendantNodes())
                {
                    cancellation.ThrowIfCancellationRequested();

                    switch (node)
                    {
                        case MemberAccessExpressionSyntax ma when ma.IsKind(SyntaxKind.SimpleMemberAccessExpression):
                            // Skip member accesses that are the callee of an InvocationExpressionSyntax (handled at the invocation).
                            if (ma.Parent is InvocationExpressionSyntax parentInv && ReferenceEquals(parentInv.Expression, ma))
                                break;
                            EvaluateExpression(ma);
                            break;

                        case InvocationExpressionSyntax inv:
                            EvaluateExpression(inv);
                            CheckMockAcceptingArguments(inv);
                            break;

                        case ElementAccessExpressionSyntax elem:
                            EvaluateExpression(elem);
                            break;

                        case ConditionalAccessExpressionSyntax ca:
                            EvaluateExpression(ca);
                            break;

                        case ReturnStatementSyntax { Expression: { } retExpr }:
                            CheckMockReturningContext(retExpr, node);
                            break;

                        case ArrowExpressionClauseSyntax arrow when arrow.Parent is MethodDeclarationSyntax or PropertyDeclarationSyntax or LocalFunctionStatementSyntax:
                            CheckMockReturningContext(arrow.Expression, arrow.Parent);
                            break;
                    }
                }

                return new FileChainDiscovery(
                    setupTypes == null ? ImmutableArray<INamedTypeSymbol>.Empty : setupTypes.ToImmutableArray(),
                    proxyCandidates == null ? ImmutableArray<(SyntaxNode, INamedTypeSymbol)>.Empty : proxyCandidates.ToImmutableArray(),
                    ambiguousPaths == null ? ImmutableArray<AmbiguousPathInfo>.Empty : ambiguousPaths.ToImmutableArray());
            }

            void RecordSetupType(INamedTypeSymbol type, bool isChild)
            {
                if (isChild ? !index.CanBeImplicitChild(type) : !index.CanMockRoot(type))
                    return;

                (setupTypes ??= new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default)).Add(type);
            }

            void RecordProxyCandidate(SyntaxNode source, INamedTypeSymbol type, bool isChild = true)
            {
                if (isChild ? !index.CanBeImplicitChild(type) : !index.CanMockRoot(type))
                    return;

                proxyCandidateSet ??= new HashSet<(SyntaxNode, INamedTypeSymbol)>(ProxyCandidateComparer.Instance);
                if (proxyCandidateSet.Add((source, type)))
                    (proxyCandidates ??= new List<(SyntaxNode, INamedTypeSymbol)>()).Add((source, type));
            }

            void RecordNavigation(ChainValue receiver, SyntaxNode access)
            {
                RecordSetupType(receiver.ContractType!, isChild: receiver.IsChild);
                if (receiver.IsSetupChild && receiver.ProxyType != null)
                    RecordProxyCandidate(receiver.SourceNode ?? access, receiver.ProxyType);
            }

            void RecordAmbiguity(AmbiguityRecord record)
            {
                var location = record.LocationNode.GetLocation();
                var span = location.SourceSpan;
                reportedAmbiguousSpans ??= new HashSet<TextSpan>();
                if (!reportedAmbiguousSpans.Add(span))
                    return;

                var lineSpan = location.GetLineSpan();
                (ambiguousPaths ??= new List<AmbiguousPathInfo>(2)).Add(new AmbiguousPathInfo(
                    unit.SyntaxTree.FilePath,
                    span,
                    lineSpan.Span,
                    record.ReceiverTypeName,
                    record.MemberName,
                    record.CandidateTypes,
                    record.DisambiguationExample));
            }

            void CheckMockAcceptingArguments(InvocationExpressionSyntax inv)
            {
                var args = inv.ArgumentList.Arguments;
                if (args.Count == 0)
                    return;

                var calleeName = ExtractInvocationName(inv.Expression);
                if (calleeName == null || !index.MockAcceptingMethodNames.Contains(calleeName))
                    return;

                // Evaluate arguments that might be setup child handles first; only resolve callee symbol if one is a ChildSetup.
                List<(int Index, ChainValue Value)>? childArgs = null;
                for (var i = 0; i < args.Count; i++)
                {
                    var val = EvaluateExpression(args[i].Expression);
                    if (val.IsSetupChild && val.ProxyType != null)
                        (childArgs ??= new List<(int, ChainValue)>(1)).Add((i, val));
                }

                if (childArgs == null)
                    return;

                var symInfo = semantic.GetSymbolInfo(inv, cancellation);
                var method = symInfo.Symbol as IMethodSymbol;
                if (method == null && symInfo.CandidateSymbols.Length > 0)
                {
                    for (var c = 0; c < symInfo.CandidateSymbols.Length; c++)
                    {
                        if (symInfo.CandidateSymbols[c] is IMethodSymbol candidate &&
                            candidate.Parameters.Length >= args.Count)
                        {
                            method = candidate;
                            break;
                        }
                    }
                }

                if (method == null)
                    return;

                for (var i = 0; i < childArgs.Count; i++)
                {
                    var (argIdx, val) = childArgs[i];
                    var argSyntax = args[argIdx];
                    IParameterSymbol? param = null;
                    if (argSyntax.NameColon != null)
                    {
                        var pname = argSyntax.NameColon.Name.Identifier.ValueText;
                        for (var p = 0; p < method.Parameters.Length; p++)
                        {
                            if (method.Parameters[p].Name == pname)
                            {
                                param = method.Parameters[p];
                                break;
                            }
                        }
                    }
                    else if (argIdx < method.Parameters.Length)
                    {
                        param = method.Parameters[argIdx];
                    }

                    if (param != null && ChainCompilationIndex.IsAnyMockInterface(param.Type))
                    {
                        RecordProxyCandidate(val.SourceNode ?? argSyntax.Expression, val.ProxyType!);
                    }
                }
            }

            void CheckMockReturningContext(ExpressionSyntax expr, SyntaxNode contextNode)
            {
                var enclosing = contextNode.FirstAncestorOrSelf<SyntaxNode>(static n =>
                    n is MethodDeclarationSyntax or PropertyDeclarationSyntax or LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax);
                if (enclosing is AnonymousFunctionExpressionSyntax)
                    return;

                TypeSyntax? returnTypeSyntax = enclosing switch
                {
                    MethodDeclarationSyntax m => m.ReturnType,
                    PropertyDeclarationSyntax p => p.Type,
                    LocalFunctionStatementSyntax lf => lf.ReturnType,
                    _ => null,
                };

                if (returnTypeSyntax == null || !TypeSyntaxMayBeMock(returnTypeSyntax))
                    return;

                var val = EvaluateExpression(expr);
                if (val.IsSetupChild && val.ProxyType != null)
                    RecordProxyCandidate(val.SourceNode ?? expr, val.ProxyType);
            }

            ChainValue EvaluateExpression(ExpressionSyntax expr)
            {
                if (exprCache.TryGetValue(expr, out var cached))
                    return cached;

                // Pre-populate sentinel to prevent re-entrancy / cycles on malformed syntax.
                exprCache[expr] = default;

                var result = EvaluateExpressionCore(expr);
                exprCache[expr] = result;
                return result;
            }

            ChainValue EvaluateExpressionCore(ExpressionSyntax expr)
            {
                switch (expr)
                {
                    case ParenthesizedExpressionSyntax paren:
                        return EvaluateExpression(paren.Expression);

                    case PostfixUnaryExpressionSyntax postfix when postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression):
                        return EvaluateExpression(postfix.Operand);

                    case CastExpressionSyntax cast:
                        return EvaluateCast(cast.Type, cast.Expression, cast);

                    case BinaryExpressionSyntax asExpr when asExpr.IsKind(SyntaxKind.AsExpression) && asExpr.Right is TypeSyntax targetType:
                        return EvaluateCast(targetType, asExpr.Left, asExpr);

                    case ConditionalAccessExpressionSyntax ca:
                        return EvaluateExpression(ca.WhenNotNull);

                    case BaseObjectCreationExpressionSyntax creation:
                        return EvaluateObjectCreation(creation);

                    case IdentifierNameSyntax id:
                        return EvaluateIdentifier(id);

                    case MemberAccessExpressionSyntax ma when ma.IsKind(SyntaxKind.SimpleMemberAccessExpression):
                        return EvaluateMemberAccess(ma);

                    case MemberBindingExpressionSyntax mb:
                        return EvaluateMemberBinding(mb);

                    case InvocationExpressionSyntax inv:
                        return EvaluateInvocation(inv);

                    case ElementAccessExpressionSyntax elem:
                        return EvaluateElementAccess(elem);

                    case ElementBindingExpressionSyntax eb:
                        return EvaluateElementBinding(eb);

                    case ConditionalExpressionSyntax ternary:
                        return EvaluateConditional(ternary);

                    default:
                        return default;
                }
            }

            ChainValue EvaluateConditional(ConditionalExpressionSyntax ternary)
            {
                var whenTrue = EvaluateExpression(ternary.WhenTrue);
                var whenFalse = EvaluateExpression(ternary.WhenFalse);
                if (!whenTrue.IsValid && !whenFalse.IsValid)
                    return whenTrue.IsAmbiguous ? whenTrue : whenFalse;

                if (whenTrue.IsValid && !whenFalse.IsValid)
                    return whenTrue;
                if (!whenTrue.IsValid && whenFalse.IsValid)
                    return whenFalse;

                if (SymbolEqualityComparer.Default.Equals(whenTrue.ContractType, whenFalse.ContractType))
                {
                    var mode = (whenTrue.IsSetupChild || whenFalse.IsSetupChild)
                        ? ChainMode.ChildSetup
                        : whenTrue.Mode;
                    return new ChainValue(whenTrue.ContractType, mode, ternary);
                }

                var t1 = whenTrue.ContractType!.ToDisplayString(shortFormat);
                var t2 = whenFalse.ContractType!.ToDisplayString(shortFormat);
                return ChainValue.Ambiguous(new AmbiguityRecord(
                    ternary,
                    "conditional",
                    "?:",
                    $"{t1}, {t2}",
                    $"((IMock<{t1}>)...)"));
            }

            ChainValue EvaluateCast(TypeSyntax targetTypeSyntax, ExpressionSyntax operand, ExpressionSyntax castNode)
            {
                var inner = EvaluateExpression(operand);
                if (!TypeSyntaxMayBeMock(targetTypeSyntax))
                    return default;

                var targetType = ResolveTypeSyntax(targetTypeSyntax, castNode);
                if (!ChainCompilationIndex.TryUnwrapMockOrVerifyType(targetType, out var mockedType, out var isVerify) || mockedType == null)
                    return default;

                if (!index.CanMockRoot(mockedType))
                    return default;

                if (inner.IsValid)
                {
                    if (!isVerify && inner.IsSetupChild && inner.ProxyType != null)
                        return new ChainValue(mockedType, ChainMode.ChildSetup, inner.SourceNode ?? castNode, proxyType: inner.ProxyType);

                    return new ChainValue(mockedType, (isVerify || inner.IsVerify) ? ChainMode.RootVerify : ChainMode.RootSetup, castNode);
                }

                return new ChainValue(mockedType, isVerify ? ChainMode.RootVerify : ChainMode.RootSetup, castNode);
            }

            ChainValue EvaluateObjectCreation(BaseObjectCreationExpressionSyntax creation)
            {
                TypeSyntax? typeSyntax = creation switch
                {
                    ObjectCreationExpressionSyntax obj => obj.Type,
                    ImplicitObjectCreationExpressionSyntax => TryGetDeclaredType(creation),
                    _ => null,
                };

                if (typeSyntax == null)
                    return default;

                if (typeSyntax is NullableTypeSyntax nullable)
                    typeSyntax = nullable.ElementType;

                if (!TypeSyntaxMayBeMockOrGenerator(typeSyntax))
                    return default;

                if (ResolveTypeSyntax(typeSyntax, creation) is INamedTypeSymbol createdType && ChainCompilationIndex.IsMockWrapperType(createdType, out var mockedType) && mockedType != null)
                {
                    return index.CanMockRoot(mockedType)
                        ? new ChainValue(mockedType, ChainMode.RootSetup, creation)
                        : default;
                }

                if (semantic.GetSymbolInfo(creation, cancellation).Symbol is IMethodSymbol { MethodKind: MethodKind.Constructor } ctor &&
                    index.IsMockGeneratorConstructor(ctor) &&
                    ChainCompilationIndex.IsMockWrapperType(ctor.ContainingType, out var fallbackMocked) &&
                    fallbackMocked != null &&
                    index.CanMockRoot(fallbackMocked))
                {
                    return new ChainValue(fallbackMocked, ChainMode.RootSetup, creation);
                }

                return default;
            }

            ChainValue EvaluateIdentifier(IdentifierNameSyntax id)
            {
                var name = id.Identifier.ValueText;
                if (string.IsNullOrEmpty(name))
                    return default;

                // 1. Check enclosing lambda parameters first (innermost shadowing wins).
                for (var cur = id.Parent; cur != null; cur = cur.Parent)
                {
                    if (cur is AnonymousFunctionExpressionSyntax lambda)
                    {
                        if (TryFindLambdaParameter(lambda, name, out var paramSyntax))
                        {
                            if (paramSyntax != null && paramSyntax.Type != null)
                            {
                                if (!TypeSyntaxMayBeMock(paramSyntax.Type))
                                    return default;

                                var resolved = ResolveTypeSyntax(paramSyntax.Type, lambda);
                                return ChainCompilationIndex.TryUnwrapMockOrVerifyType(resolved, out var m, out var isVerify) && m != null && index.CanMockRoot(m)
                                    ? new ChainValue(m, isVerify ? ChainMode.RootVerify : ChainMode.RootSetup, id)
                                    : default;
                            }

                            // Untyped lambda parameter: check inferred parameter type via semantic model.
                            var paramSym = semantic.GetDeclaredSymbol(paramSyntax ?? (SyntaxNode)lambda, cancellation) as IParameterSymbol;
                            if (paramSym == null && semantic.GetSymbolInfo(id, cancellation).Symbol is IParameterSymbol sym)
                                paramSym = sym;

                            if (paramSym != null)
                            {
                                var key = ((ISymbol)paramSym, cur.SpanStart);
                                if (symbolPosCache.TryGetValue(key, out var cachedSym))
                                    return cachedSym;

                                var val = ChainCompilationIndex.TryUnwrapMockOrVerifyType(paramSym.Type, out var m, out var isVerify) && m != null && index.CanMockRoot(m)
                                    ? new ChainValue(m, isVerify ? ChainMode.RootVerify : ChainMode.RootSetup, id)
                                    : default;
                                symbolPosCache[key] = val;
                                return val;
                            }

                            return default;
                        }
                    }
                    else if (cur is LocalFunctionStatementSyntax lf)
                    {
                        if (TryFindParameter(lf.ParameterList, name, out var lfParam) && lfParam != null)
                            return ResolveParameterRoot(lfParam, lf);
                    }
                    else if (cur is MemberDeclarationSyntax and not GlobalStatementSyntax)
                    {
                        break;
                    }
                }

                // 2. Check enclosing member scope (locals, parameters, and enclosing type fields/properties).
                var scopeNode = GetEnclosingScope(id);
                var scopeKey = (scopeNode, name);
                if (aliasCache.TryGetValue(scopeKey, out var cachedAlias))
                    return cachedAlias;

                var info = GetMemberScopeInfo(scopeNode);
                if (info.Locals.TryGetValue(name, out var slot))
                {
                    var val = ResolveLocalSlot(slot, scopeNode);
                    aliasCache[scopeKey] = val;
                    return val;
                }

                // 3. Check enclosing type fields and properties (including primary constructor params).
                if (info.FieldsAndProps.TryGetValue(name, out var memberTypeSyntax))
                {
                    var val = ResolveFieldOrPropertyRoot(name, memberTypeSyntax, info.FieldInitializers.TryGetValue(name, out var initExpr) ? initExpr : null, scopeNode, id);
                    aliasCache[scopeKey] = val;
                    return val;
                }

                // 4. Fallback for inherited fields/properties or static mock-returning fields/properties.
                if (index.MockReturningMemberNames.Contains(name))
                {
                    var sym = semantic.GetSymbolInfo(id, cancellation).Symbol;
                    if (sym != null)
                    {
                        var key = (sym, scopeNode.SpanStart);
                        if (symbolPosCache.TryGetValue(key, out var cachedSym))
                            return cachedSym;

                        ITypeSymbol? symType = sym switch
                        {
                            IFieldSymbol f => f.Type,
                            IPropertySymbol p => p.Type,
                            IParameterSymbol p => p.Type,
                            ILocalSymbol l => l.Type,
                            _ => null,
                        };

                        var val = ChainCompilationIndex.TryUnwrapMockOrVerifyType(symType, out var m, out var isVerify) && m != null && index.CanMockRoot(m)
                            ? new ChainValue(m, isVerify ? ChainMode.RootVerify : ChainMode.RootSetup, id)
                            : default;
                        symbolPosCache[key] = val;
                        return val;
                    }
                }

                return default;
            }

            ChainValue ResolveLocalSlot(LocalSlot slot, SyntaxNode scopeNode)
            {
                if (slot.IsShadowed)
                    return default;

                if (slot.Parameter != null)
                    return ResolveParameterRoot(slot.Parameter, scopeNode);

                if (slot.Declarator == null)
                    return default;

                // Cycle guard for malformed / self-referential local initializers.
                if (!activeAliasNodes.Add(slot.Declarator))
                    return default;

                try
                {
                    var declaredType = slot.Declarator.Parent is VariableDeclarationSyntax decl && !decl.Type.IsVar
                        ? decl.Type
                        : null;

                    INamedTypeSymbol? declaredMockType = null;
                    var declaredIsVerify = false;
                    if (declaredType != null && TypeSyntaxMayBeMock(declaredType))
                    {
                        var resolved = ResolveTypeSyntax(declaredType, slot.Declarator);
                        if (ChainCompilationIndex.TryUnwrapMockOrVerifyType(resolved, out var m, out var isVerify) && m != null && index.CanMockRoot(m))
                        {
                            declaredMockType = m;
                            declaredIsVerify = isVerify;
                        }
                    }

                    // Single-assignment local (only its initializer, no later writes).
                    if (slot.Assignments == null && !slot.HasUnresolvedWrite)
                    {
                        if (slot.Declarator.Initializer?.Value is { } initExpr)
                        {
                            var initVal = EvaluateExpression(initExpr);
                            if (initVal.IsValid)
                            {
                                if (declaredMockType != null &&
                                    (declaredIsVerify != initVal.IsVerify || !SymbolEqualityComparer.Default.Equals(declaredMockType, initVal.ContractType)))
                                {
                                    // Explicit covariant or verification typing (e.g. IMock<IBase> x = company.Department(1), Verification<T> v = ...):
                                    return !declaredIsVerify && initVal.IsSetupChild
                                        ? new ChainValue(declaredMockType, ChainMode.ChildSetup, initVal.SourceNode ?? slot.Declarator, proxyType: initVal.ProxyType)
                                        : new ChainValue(declaredMockType, (declaredIsVerify || initVal.IsVerify) ? ChainMode.RootVerify : ChainMode.RootSetup, slot.Declarator);
                                }

                                return initVal;
                            }

                            if (initVal.IsAmbiguous)
                                return initVal;
                        }

                        if (declaredMockType != null)
                            return new ChainValue(declaredMockType, declaredIsVerify ? ChainMode.RootVerify : ChainMode.RootSetup, slot.Declarator);

                        return default;
                    }

                    // Multi-assignment local: unambiguous if explicitly typed IMock<T>/Verification<T> or all assigned values agree on one contract type.
                    if (declaredMockType != null)
                    {
                        if (declaredIsVerify)
                            return new ChainValue(declaredMockType, ChainMode.RootVerify, slot.Declarator);
                        var anyChildSetup = false;
                        INamedTypeSymbol? childProxy = null;
                        SyntaxNode? childSource = null;

                        if (slot.Declarator.Initializer?.Value is { } initExpr)
                        {
                            var v = EvaluateExpression(initExpr);
                            if (v.IsSetupChild)
                            {
                                anyChildSetup = true;
                                childProxy = v.ProxyType;
                                childSource = v.SourceNode;
                            }
                        }

                        if (slot.Assignments != null)
                        {
                            for (var i = 0; i < slot.Assignments.Count; i++)
                            {
                                var v = EvaluateExpression(slot.Assignments[i]);
                                if (v.IsSetupChild)
                                {
                                    anyChildSetup = true;
                                    childProxy ??= v.ProxyType;
                                    childSource ??= v.SourceNode;
                                }
                            }
                        }

                        return anyChildSetup
                            ? new ChainValue(declaredMockType, ChainMode.ChildSetup, childSource ?? slot.Declarator, proxyType: childProxy ?? declaredMockType)
                            : new ChainValue(declaredMockType, ChainMode.RootSetup, slot.Declarator);
                    }

                    if (slot.HasUnresolvedWrite)
                        return default;

                    INamedTypeSymbol? agreedType = null;
                    ChainMode agreedMode = ChainMode.None;
                    SyntaxNode? agreedSource = null;
                    List<string>? distinctNames = null;

                    void MergeValue(ChainValue v)
                    {
                        if (!v.IsValid || v.ContractType == null)
                            return;

                        if (agreedType == null)
                        {
                            agreedType = v.ContractType;
                            agreedMode = v.Mode;
                            agreedSource = v.SourceNode;
                            return;
                        }

                        if (SymbolEqualityComparer.Default.Equals(agreedType, v.ContractType))
                        {
                            if (v.IsSetupChild)
                                agreedMode = ChainMode.ChildSetup;
                            return;
                        }

                        if (distinctNames == null)
                            distinctNames = new List<string>(2) { agreedType.ToDisplayString(shortFormat) };

                        var n = v.ContractType.ToDisplayString(shortFormat);
                        if (!distinctNames.Contains(n))
                            distinctNames.Add(n);
                    }

                    if (slot.Declarator.Initializer?.Value is { } firstInit)
                        MergeValue(EvaluateExpression(firstInit));

                    if (slot.Assignments != null)
                    {
                        for (var i = 0; i < slot.Assignments.Count; i++)
                            MergeValue(EvaluateExpression(slot.Assignments[i]));
                    }

                    if (distinctNames != null)
                    {
                        var first = distinctNames[0];
                        return ChainValue.Ambiguous(new AmbiguityRecord(
                            slot.Declarator,
                            "local",
                            slot.Name,
                            string.Join(", ", distinctNames),
                            $"IMock<{first}> {slot.Name} = ..."));
                    }

                    return agreedType != null ? new ChainValue(agreedType, agreedMode, agreedSource ?? slot.Declarator) : default;
                }
                finally
                {
                    activeAliasNodes.Remove(slot.Declarator);
                }
            }

            ChainValue ResolveParameterRoot(ParameterSyntax param, SyntaxNode scopeNode)
            {
                if (param.Type == null || !TypeSyntaxMayBeMock(param.Type))
                    return default;

                var resolved = ResolveTypeSyntax(param.Type, scopeNode);
                return ChainCompilationIndex.TryUnwrapMockOrVerifyType(resolved, out var m, out var isVerify) && m != null && index.CanMockRoot(m)
                    ? new ChainValue(m, isVerify ? ChainMode.RootVerify : ChainMode.RootSetup, param)
                    : default;
            }

            ChainValue ResolveFieldOrPropertyRoot(
                string name,
                TypeSyntax? memberTypeSyntax,
                ExpressionSyntax? fieldInit,
                SyntaxNode scopeNode,
                SyntaxNode useSite)
            {
                if (memberTypeSyntax != null && TypeSyntaxMayBeMock(memberTypeSyntax))
                {
                    var resolved = ResolveTypeSyntax(memberTypeSyntax, scopeNode);
                    if (ChainCompilationIndex.TryUnwrapMockOrVerifyType(resolved, out var m, out var isVerify) && m != null && index.CanMockRoot(m))
                        return new ChainValue(m, isVerify ? ChainMode.RootVerify : ChainMode.RootSetup, useSite);
                }

                if (fieldInit != null && activeAliasNodes.Add(fieldInit))
                {
                    try
                    {
                        var initVal = EvaluateExpression(fieldInit);
                        if (initVal.IsValid)
                            return initVal;
                    }
                    finally
                    {
                        activeAliasNodes.Remove(fieldInit);
                    }
                }

                return default;
            }

            ChainValue EvaluateMemberAccess(MemberAccessExpressionSyntax ma)
            {
                // Special case: this.field / this.Prop
                if (ma.Expression is ThisExpressionSyntax && ma.Name is IdentifierNameSyntax thisMember)
                {
                    var scopeNode = GetEnclosingScope(ma);
                    var info = GetMemberScopeInfo(scopeNode);
                    var name = thisMember.Identifier.ValueText;
                    if (info.FieldsAndProps.TryGetValue(name, out var memberTypeSyntax))
                    {
                        return ResolveFieldOrPropertyRoot(
                            name,
                            memberTypeSyntax,
                            info.FieldInitializers.TryGetValue(name, out var initExpr) ? initExpr : null,
                            scopeNode,
                            ma);
                    }

                    if (index.MockReturningMemberNames.Contains(name))
                        return EvaluateExternalMockMember(ma);

                    return default;
                }

                var receiver = EvaluateExpression(ma.Expression);
                if (receiver.IsValid || receiver.IsAmbiguous)
                    return StepPropertyOrTrailingDot(receiver, ma.Name, ma);

                // Otherwise, could this member access itself be a mock-returning property or field (e.g. fixture.Company)?
                var memberName = ma.Name.Identifier.ValueText;
                if (!string.IsNullOrEmpty(memberName) && index.MockReturningMemberNames.Contains(memberName))
                    return EvaluateExternalMockMember(ma);

                return default;
            }

            ChainValue EvaluateMemberBinding(MemberBindingExpressionSyntax mb)
            {
                if (FindEnclosingConditionalAccess(mb) is not { } ca)
                    return default;

                var receiver = EvaluateExpression(ca.Expression);
                if (receiver.IsValid || receiver.IsAmbiguous)
                    return StepPropertyOrTrailingDot(receiver, mb.Name, mb);

                return default;
            }

            ChainValue StepPropertyOrTrailingDot(ChainValue receiver, SimpleNameSyntax nameSyntax, ExpressionSyntax accessNode)
            {
                // DirectMock (e.g. var m = Mock.Of<IClient>()) only participates inside ambient Setup/Verify contexts.
                if (receiver.IsDirectMock)
                {
                    var ambient = GetAmbientContext(accessNode);
                    if (ambient == AmbientContext.None)
                        return default;

                    receiver = new ChainValue(
                        receiver.ContractType,
                        ambient == AmbientContext.Verify ? ChainMode.AmbientVerify : ChainMode.AmbientSetup,
                        receiver.SourceNode);
                }

                // 1. Incomplete trailing-dot syntax (IDE completion lookahead: 1 level of extensions only, NO proxy!).
                if (nameSyntax.Identifier.IsMissing || string.IsNullOrEmpty(nameSyntax.Identifier.ValueText))
                {
                    if (receiver.IsAmbiguous)
                    {
                        RecordAmbiguity(receiver.Ambiguity!);
                        return default;
                    }

                    if (receiver.IsValid && receiver.ContractType != null)
                        RecordSetupType(receiver.ContractType, isChild: receiver.IsChild);

                    return default;
                }

                var name = nameSyntax.Identifier.ValueText;

                // 2. Sdk is setup/mock metadata on typed setup handles (never navigates, never materializes child).
                if (!receiver.IsAmbient && name == "Sdk")
                    return default;

                if (receiver.IsAmbiguous)
                {
                    RecordAmbiguity(receiver.Ambiguity!);
                    return default;
                }

                if (!receiver.IsValid || receiver.ContractType == null)
                    return default;

                if (!receiver.IsAmbient)
                {
                    // 3. Root-only .Verify transitions into verification mode on the same contract type.
                    if (name == "Verify" && receiver.Mode == ChainMode.RootSetup)
                        return new ChainValue(receiver.ContractType, ChainMode.RootVerify, accessNode);

                    // 4. IMock handle property accesses (.Object, .Behavior, .DefaultValue, .CallBase).
                    if (name is "Object" or "Behavior" or "DefaultValue" or "CallBase")
                    {
                        if (receiver.IsSetupChild && receiver.ProxyType != null)
                            RecordProxyCandidate(receiver.SourceNode ?? accessNode, receiver.ProxyType);

                        // Inside ambient Setup(() => mock.Object.Parser.TryParse(...)) / Verify.Called(() => ...) / using (Setup()),
                        // continue walking through .Object so MockSetupGenerator discovers intermediate types for SimplifySetupAnalyzer.
                        if (name == "Object")
                        {
                            var ambient = GetAmbientContext(accessNode);
                            if (ambient != AmbientContext.None)
                            {
                                var mode = ambient == AmbientContext.Verify || receiver.IsVerify
                                    ? ChainMode.AmbientVerify
                                    : ChainMode.AmbientSetup;
                                return new ChainValue(receiver.ContractType, mode, accessNode);
                            }
                        }

                        return default;
                    }
                }

                // 5. Look up original contract property or event on receiver.ContractType.
                if (receiver.IsChild && !index.CanBeImplicitChild(receiver.ContractType))
                    return default;

                var table = index.GetMembers(receiver.ContractType);
                if (!table.Properties.TryGetValue(name, out var prop))
                {
                    if (!receiver.IsAmbient && !receiver.IsVerify && table.Events.Contains(name))
                        RecordNavigation(receiver, accessNode);

                    return default;
                }

                RecordNavigation(receiver, accessNode);
                return BuildNextChainValue(prop.Type, receiver, accessNode);
            }

            ChainValue EvaluateInvocation(InvocationExpressionSyntax inv)
            {
                // 1. Member invocation: receiver.Method(...) or receiver?.Method(...)
                if (inv.Expression is MemberAccessExpressionSyntax ma && ma.IsKind(SyntaxKind.SimpleMemberAccessExpression))
                {
                    var receiver = EvaluateExpression(ma.Expression);
                    if (receiver.IsValid || receiver.IsAmbiguous)
                        return StepInvocation(receiver, ma.Name, inv.ArgumentList, inv);

                    if (EvaluateQualifiedInvocation(inv, ma) is { } qualified)
                        return qualified;

                    // Not a mock chain receiver — check if this is a static/helper mock factory call
                    // (e.g. Mock.Get(x), Verify.Called(m), TestHelpers.CreateCompany()).
                    return EvaluateRootFactoryInvocation(inv, ma.Name);
                }

                if (inv.Expression is MemberBindingExpressionSyntax mb)
                {
                    if (FindEnclosingConditionalAccess(mb) is { } ca)
                    {
                        var receiver = EvaluateExpression(ca.Expression);
                        if (receiver.IsValid || receiver.IsAmbiguous)
                            return StepInvocation(receiver, mb.Name, inv.ArgumentList, inv);
                    }

                    return default;
                }

                if (inv.Expression is SimpleNameSyntax simpleName)
                    return EvaluateRootFactoryInvocation(inv, simpleName);

                return default;
            }

            // IChild.Get(m.Child, key) cannot bind until generation. Check the receiver and
            // member name before binding the qualifier. A bound static helper is unrelated.
            ChainValue? EvaluateQualifiedInvocation(InvocationExpressionSyntax inv, MemberAccessExpressionSyntax access)
            {
                var args = inv.ArgumentList.Arguments;
                if (args.Count == 0 || access.Expression is not (SimpleNameSyntax or MemberAccessExpressionSyntax or AliasQualifiedNameSyntax))
                    return null;

                var receiver = EvaluateExpression(args[0].Expression);
                if (!receiver.IsValid || receiver.IsAmbient || receiver.IsDirectMock)
                    return null;

                var name = access.Name.Identifier.ValueText;
                INamedTypeSymbol? declaringType = null;
                ImmutableArray<IMethodSymbol>.Builder? methods = null;
                ImmutableArray<IPropertySymbol>.Builder? indexers = null;
                foreach (var member in index.GetMembers(receiver.ContractType!).QualifiedMembers)
                {
                    if ((member is IPropertySymbol { IsIndexer: true } ? member.MetadataName : member.Name) != name)
                        continue;

                    if (declaringType == null)
                    {
                        declaringType = semantic.GetSymbolInfo(access.Expression, cancellation).Symbol as INamedTypeSymbol;
                        if (declaringType == null || semantic.GetSymbolInfo(inv, cancellation).Symbol != null)
                            return null;
                    }

                    if (!SymbolEqualityComparer.Default.Equals(member.ContainingType, declaringType))
                        continue;

                    if (member is IMethodSymbol method)
                        (methods ??= ImmutableArray.CreateBuilder<IMethodSymbol>()).Add(method);
                    else if (member is IPropertySymbol { IsIndexer: true } indexer)
                        (indexers ??= ImmutableArray.CreateBuilder<IPropertySymbol>()).Add(indexer);
                    else if (args.Count == 1 && access.Name is IdentifierNameSyntax && !(receiver.IsVerify && member is IEventSymbol))
                    {
                        RecordNavigation(receiver, inv);
                        return member is IPropertySymbol property ? BuildNextChainValue(property.Type, receiver, inv) : default(ChainValue);
                    }
                }

                if (methods == null && indexers == null)
                    return null;

                return ResolveOverloadAndStep(receiver, name,
                    methods?.ToImmutable() ?? ImmutableArray<IMethodSymbol>.Empty,
                    indexers?.ToImmutable() ?? ImmutableArray<IPropertySymbol>.Empty,
                    access.Name is GenericNameSyntax generic ? generic.TypeArgumentList.Arguments : default,
                    new CallArguments(args, 1), isElementAccess: false, inv);
            }

            ChainValue EvaluateRootFactoryInvocation(InvocationExpressionSyntax inv, SimpleNameSyntax nameSyntax)
            {
                var name = nameSyntax.Identifier.ValueText;
                if (string.IsNullOrEmpty(name))
                    return default;

                // Static C# 14 extension factory: T.Mock(...)
                if (name == "Mock" &&
                    nameSyntax is IdentifierNameSyntax &&
                    inv.Expression is MemberAccessExpressionSyntax mockMa &&
                    semantic.GetSymbolInfo(mockMa.Expression, cancellation).Symbol is INamedTypeSymbol staticMockedType &&
                    index.CanMockRoot(staticMockedType))
                {
                    RecordSetupType(staticMockedType, isChild: false);
                    return new ChainValue(staticMockedType, ChainMode.RootSetup, inv);
                }

                // Fast pre-filter: only bind invocations whose name is a known mock-returning or generator method.
                if (!index.MockReturningMemberNames.Contains(name) &&
                    !index.GeneratorMethodNames.Contains(name))
                {
                    return default;
                }

                // Special fast-path for Verify.Called(mock) / Verify.NotCalled(mock) / Verify.Calls(mock)
                if (name is "Called" or "NotCalled" or "Calls" &&
                    inv.ArgumentList.Arguments.Count == 1 &&
                    inv.Expression is MemberAccessExpressionSyntax vma)
                {
                    var target = EvaluateExpression(inv.ArgumentList.Arguments[0].Expression);
                    if (target.IsValid && target.ContractType != null)
                    {
                        var receiverSym = semantic.GetSymbolInfo(vma.Expression, cancellation).Symbol as INamedTypeSymbol;
                        if (receiverSym is { Name: "Verify", ContainingNamespace: { Name: "Moq", ContainingNamespace.IsGlobalNamespace: true } })
                        {
                            return new ChainValue(target.ContractType, ChainMode.RootVerify, inv);
                        }
                    }
                }

                var info = semantic.GetSymbolInfo(inv, cancellation);
                if (info.Symbol is not IMethodSymbol method)
                {
                    // Typed setups inside the configure lambda don't bind until we emit them.
                    // Stunts needs a bound method for instance calls, so supply the root here.
                    if (name != "Of" || info.CandidateReason != CandidateReason.OverloadResolutionFailure)
                        return default;

                    foreach (var candidate in info.CandidateSymbols)
                    {
                        if (candidate is not IMethodSymbol { Parameters.Length: 2, ReturnType: INamedTypeSymbol contract } factory ||
                            factory.ContainingType.Name != "MockRepository" || factory.Parameters[0].Name != "configure" ||
                            !index.IsMockGeneratorMethod(factory))
                            continue;

                        RecordSetupType(contract, isChild: false);
                        RecordProxyCandidate(inv, contract, isChild: false);
                        return new ChainValue(contract, ChainMode.DirectMock, inv);
                    }
                    return default;
                }

                if (ChainCompilationIndex.TryUnwrapMockOrVerifyType(method.ReturnType, out var mockedType, out var isVerify) &&
                    mockedType != null &&
                    index.CanMockRoot(mockedType))
                {
                    var isVerifyFactory = isVerify ||
                        (method.ContainingType is
                        {
                            Name: "Verify",
                            ContainingNamespace: { Name: "Moq", ContainingNamespace.IsGlobalNamespace: true },
                        } && method.Name is "Called" or "NotCalled" or "Calls");

                    // Ensure MockSetupGenerator emits extensions for roots obtained from non-generic helpers too.
                    RecordSetupType(mockedType, isChild: false);

                    return new ChainValue(mockedType, isVerifyFactory ? ChainMode.RootVerify : ChainMode.RootSetup, inv);
                }

                // Direct [MockGenerator] calls (e.g. Mock.Of<IClient>()) participate inside ambient Setup/Verify contexts.
                if (index.IsMockGeneratorMethod(method) &&
                    method.ReturnType is INamedTypeSymbol directType &&
                    index.CanMockRoot(directType))
                {
                    return new ChainValue(directType, ChainMode.DirectMock, inv);
                }

                return default;
            }

            ChainValue EvaluateExternalMockMember(ExpressionSyntax expr)
            {
                var type = semantic.GetTypeInfo(expr, cancellation).Type;
                if (ChainCompilationIndex.TryUnwrapMockOrVerifyType(type, out var mockedType, out var isVerify) &&
                    mockedType != null &&
                    index.CanMockRoot(mockedType))
                {
                    RecordSetupType(mockedType, isChild: false);
                    return new ChainValue(mockedType, isVerify ? ChainMode.RootVerify : ChainMode.RootSetup, expr);
                }

                return default;
            }

            ChainValue StepInvocation(
                ChainValue receiver,
                SimpleNameSyntax nameSyntax,
                ArgumentListSyntax argumentList,
                InvocationExpressionSyntax inv)
            {
                if (receiver.IsDirectMock)
                {
                    var ambient = GetAmbientContext(inv);
                    if (ambient == AmbientContext.None)
                        return default;

                    receiver = new ChainValue(
                        receiver.ContractType,
                        ambient == AmbientContext.Verify ? ChainMode.AmbientVerify : ChainMode.AmbientSetup,
                        receiver.SourceNode);
                }

                var name = nameSyntax.Identifier.ValueText;
                if (string.IsNullOrEmpty(name))
                    return default;

                // 1. Terminal setup/verification verbs apply on typed child setup handles, RootVerify, and ambiguous calls —
                // NOT on root IMock<T> receivers or ambient mock.Object expressions.
                if (!receiver.IsAmbient)
                {
                    if ((receiver.IsChild || receiver.IsAmbiguous) &&
                        ChainCompilationIndex.IsTerminalSetupInvocation(name, argumentList.Arguments.Count))
                    {
                        return default;
                    }

                    if (receiver.Mode == ChainMode.RootVerify &&
                        ChainCompilationIndex.IsRootVerifyTerminalInvocation(name, argumentList.Arguments.Count))
                    {
                        return default;
                    }
                }

                if (receiver.IsAmbiguous)
                {
                    RecordAmbiguity(receiver.Ambiguity!);
                    return default;
                }

                if (!receiver.IsValid || receiver.ContractType == null)
                    return default;

                // 2. As<TInterface>() transitions mock contract type (and materializes child if called on ChildSetup).
                if (!receiver.IsAmbient &&
                    name == "As" &&
                    nameSyntax is GenericNameSyntax { TypeArgumentList.Arguments.Count: 1 } asGeneric &&
                    argumentList.Arguments.Count == 0)
                {
                    if (receiver.IsSetupChild && receiver.ProxyType != null)
                        RecordProxyCandidate(receiver.SourceNode ?? inv, receiver.ProxyType);

                    if (ResolveTypeSyntax(asGeneric.TypeArgumentList.Arguments[0], inv) is INamedTypeSymbol asTarget && index.CanMockRoot(asTarget))
                    {
                        RecordSetupType(asTarget, isChild: false);
                        return new ChainValue(asTarget, receiver.IsVerify ? ChainMode.RootVerify : ChainMode.RootSetup, inv);
                    }

                    return default;
                }

                // 3. Check child eligibility.
                if (receiver.IsChild && !index.CanBeImplicitChild(receiver.ContractType))
                    return default;

                var table = index.GetMembers(receiver.ContractType);
                var explicitTypeArgs = nameSyntax is GenericNameSyntax gen ? gen.TypeArgumentList.Arguments : default(SeparatedSyntaxList<TypeSyntax>);

                // 4. Dynamic event handle fallback: mock.Event("name") on a child setup materializes the child.
                if (!receiver.IsAmbient &&
                    !receiver.IsVerify &&
                    explicitTypeArgs.Count == 0 &&
                    name == "Event" &&
                    argumentList.Arguments.Count == 1 &&
                    !table.Methods.ContainsKey(name))
                {
                    if (receiver.IsSetupChild && receiver.ProxyType != null)
                        RecordProxyCandidate(receiver.SourceNode ?? inv, receiver.ProxyType);
                    return default;
                }

                // 5. Gather matching contract methods (and indexers if name == "Item" with no type args on typed surface).
                table.Methods.TryGetValue(name, out var methodCandidates);
                var includeIndexers = !receiver.IsAmbient && name == "Item" && explicitTypeArgs.Count == 0 && !table.Indexers.IsEmpty;

                if (methodCandidates.IsDefaultOrEmpty && !includeIndexers)
                    return default;

                return ResolveOverloadAndStep(
                    receiver,
                    name,
                    methodCandidates.IsDefault ? ImmutableArray<IMethodSymbol>.Empty : methodCandidates,
                    includeIndexers ? table.Indexers : ImmutableArray<IPropertySymbol>.Empty,
                    explicitTypeArgs,
                    new CallArguments(argumentList.Arguments),
                    isElementAccess: false,
                    inv);
            }

            ChainValue EvaluateElementAccess(ElementAccessExpressionSyntax elem)
            {
                var receiver = EvaluateExpression(elem.Expression);
                if (!receiver.IsValid && !receiver.IsAmbiguous)
                    return default;

                return StepElementAccess(receiver, elem.ArgumentList.Arguments, elem);
            }

            ChainValue EvaluateElementBinding(ElementBindingExpressionSyntax eb)
            {
                if (FindEnclosingConditionalAccess(eb) is not { } ca)
                    return default;

                var receiver = EvaluateExpression(ca.Expression);
                if (!receiver.IsValid && !receiver.IsAmbiguous)
                    return default;

                return StepElementAccess(receiver, eb.ArgumentList.Arguments, eb);
            }

            ChainValue StepElementAccess(ChainValue receiver, SeparatedSyntaxList<ArgumentSyntax> arguments, ExpressionSyntax accessNode)
            {
                if (receiver.IsDirectMock)
                {
                    var ambient = GetAmbientContext(accessNode);
                    if (ambient == AmbientContext.None)
                        return default;

                    receiver = new ChainValue(
                        receiver.ContractType,
                        ambient == AmbientContext.Verify ? ChainMode.AmbientVerify : ChainMode.AmbientSetup,
                        receiver.SourceNode);
                }

                if (receiver.IsAmbiguous)
                {
                    RecordAmbiguity(receiver.Ambiguity!);
                    return default;
                }

                if (!receiver.IsValid || receiver.ContractType == null)
                    return default;

                if (receiver.IsChild && !index.CanBeImplicitChild(receiver.ContractType))
                    return default;

                var table = index.GetMembers(receiver.ContractType);
                if (table.Indexers.IsEmpty)
                    return default;

                return ResolveOverloadAndStep(
                    receiver,
                    "this[]",
                    ImmutableArray<IMethodSymbol>.Empty,
                    table.Indexers,
                    default,
                    new CallArguments(arguments),
                    isElementAccess: true,
                    accessNode);
            }

            // Keep the original syntax nodes for semantic queries when skipping a qualified receiver.
            readonly struct CallArguments(SeparatedSyntaxList<ArgumentSyntax> arguments, int offset = 0)
            {
                public int Count => arguments.Count - offset;
                public ArgumentSyntax this[int index] => arguments[index + offset];
            }

            ChainValue ResolveOverloadAndStep(
                ChainValue receiver,
                string memberName,
                ImmutableArray<IMethodSymbol> methodCandidates,
                ImmutableArray<IPropertySymbol> indexerCandidates,
                SeparatedSyntaxList<TypeSyntax> explicitTypeArgs,
                CallArguments arguments,
                bool isElementAccess,
                ExpressionSyntax callNode)
            {
                var contractType = receiver.ContractType!;

                // Phase 1: Syntax-only structural filter (type arity, parameter arity, named params, ref/out/in).
                var structural = new List<OverloadMatch>(methodCandidates.Length + indexerCandidates.Length);
                ITypeSymbol[]? resolvedExplicitTypeArgs = null;

                if (explicitTypeArgs.Count > 0)
                {
                    resolvedExplicitTypeArgs = new ITypeSymbol[explicitTypeArgs.Count];
                    for (var i = 0; i < explicitTypeArgs.Count; i++)
                    {
                        if (explicitTypeArgs[i] is OmittedTypeArgumentSyntax)
                            return default;

                        var resolved = ResolveTypeSyntax(explicitTypeArgs[i], callNode);
                        if (resolved == null || !ChainCompilationIndex.IsClosed(resolved))
                            return default;

                        resolvedExplicitTypeArgs[i] = resolved;
                    }
                }

                for (var i = 0; i < methodCandidates.Length; i++)
                {
                    var m = methodCandidates[i];
                    if (explicitTypeArgs.Count > 0)
                    {
                        if (m.TypeParameters.Length != explicitTypeArgs.Count)
                            continue;
                        m = m.Construct(resolvedExplicitTypeArgs!);
                    }

                    AddStructuralMatches(m, m.ReturnType, m.Parameters, m.TypeParameters.Length > 0 && explicitTypeArgs.Count == 0, contractType, arguments, structural);
                }

                if (explicitTypeArgs.Count == 0)
                {
                    for (var i = 0; i < indexerCandidates.Length; i++)
                    {
                        var idx = indexerCandidates[i];
                        AddStructuralMatches(idx, idx.Type, idx.Parameters, isGeneric: false, contractType, arguments, structural);
                    }
                }

                if (structural.Count == 0)
                    return default;

                // Receiver IS genuinely navigated because at least one contract overload structurally matches!
                RecordNavigation(receiver, callNode);

                // Fast path: single non-generic candidate (or normal+expanded forms of the same non-generic symbol) -> no argument inspection needed!
                if (AllSameNonGenericSymbol(structural, out var singleReturn))
                    return BuildNextChainValue(singleReturn, receiver, callNode);

                // Phase 2: Extract argument descriptors (uses syntax fast-paths first, SemanticModel lazily when needed).
                var argDescriptors = ExtractArgDescriptors(arguments, callNode);

                // Phase 3: Generic type inference (for generic methods called without explicit type args) + compatibility check.
                var compatible = new List<OverloadMatch>(structural.Count);
                for (var i = 0; i < structural.Count; i++)
                {
                    var match = structural[i];
                    if (match.IsGeneric && match.Symbol is IMethodSymbol genericMethod)
                    {
                        if (!TryInferGenericMethod(genericMethod, match, argDescriptors, out var constructed))
                            continue;

                        match = new OverloadMatch(
                            constructed,
                            constructed.ReturnType,
                            constructed.Parameters,
                            match.ExpandedParams,
                            match.UsedDefaults,
                            isGeneric: true,
                            match.ArgToParam,
                            match.UsedPredicateForwarder,
                            match.DeclaringDepth);
                    }

                    if (CheckCompatibility(match, argDescriptors, methodCandidates, indexerCandidates, isElementAccess))
                        compatible.Add(match);
                }

                if (compatible.Count == 0)
                    return default;

                // Deduplicate same symbol (prefer normal form over expanded params form for the same method).
                DeduplicateBySymbol(compatible);

                if (compatible.Count == 1)
                    return BuildNextChainValue(compatible[0].ReturnType, receiver, callNode);

                // Phase 4: C# better-function-member comparison.
                var winners = SelectBestOverloads(compatible, argDescriptors);

                if (winners.Count == 1)
                    return BuildNextChainValue(winners[0].ReturnType, receiver, callNode);

                // If all winning overloads return the same type, the chain path is still unambiguous!
                var commonReturn = winners[0].ReturnType;
                var allSameReturn = true;
                for (var i = 1; i < winners.Count; i++)
                {
                    if (!SymbolEqualityComparer.Default.Equals(commonReturn, winners[i].ReturnType))
                    {
                        allSameReturn = false;
                        break;
                    }
                }

                if (allSameReturn)
                    return BuildNextChainValue(commonReturn, receiver, callNode);

                // Distinct return types among winners: only report ambiguity if at least one candidate is a mockable child
                // AND this expression is actually navigated further (recorded lazily when a continuation accesses it!).
                var anyMockable = false;
                var returnNames = new List<string>(winners.Count);
                for (var i = 0; i < winners.Count; i++)
                {
                    if (winners[i].ReturnType is INamedTypeSymbol nr && index.CanBeImplicitChild(nr))
                        anyMockable = true;

                    var rname = winners[i].ReturnType.ToDisplayString(shortFormat);
                    if (!returnNames.Contains(rname))
                        returnNames.Add(rname);
                }

                if (!anyMockable || receiver.IsAmbient)
                    return default;

                var example = BuildDisambiguationExample(memberName, isElementAccess, winners[0], argDescriptors);
                return ChainValue.Ambiguous(new AmbiguityRecord(
                    callNode,
                    contractType.ToDisplayString(shortFormat),
                    memberName,
                    string.Join(", ", returnNames),
                    example));
            }

            ChainValue BuildNextChainValue(ITypeSymbol returnType, ChainValue receiver, ExpressionSyntax callNode)
            {
                if (returnType is INamedTypeSymbol named && index.CanBeImplicitChild(named))
                {
                    var nextMode = receiver.IsAmbient
                        ? (receiver.IsVerify ? ChainMode.AmbientChildVerify : ChainMode.AmbientChildSetup)
                        : (receiver.IsVerify ? ChainMode.ChildVerify : ChainMode.ChildSetup);
                    return new ChainValue(named, nextMode, callNode);
                }

                return default;
            }

            void AddStructuralMatches(
                ISymbol symbol,
                ITypeSymbol returnType,
                ImmutableArray<IParameterSymbol> parameters,
                bool isGeneric,
                INamedTypeSymbol receiverType,
                CallArguments arguments,
                List<OverloadMatch> results)
            {
                var depth = GetDeclaringDepth(symbol.ContainingType, receiverType);

                // 1. Normal form
                if (TryBindArguments(parameters, arguments, expandedParams: false, out var normalMap, out var normalDefaults))
                {
                    results.Add(new OverloadMatch(
                        symbol,
                        returnType,
                        parameters,
                        expandedParams: false,
                        normalDefaults,
                        isGeneric,
                        normalMap,
                        new bool[arguments.Count],
                        depth));
                }

                // 2. Expanded params form (when last parameter is params E[])
                if (parameters.Length > 0 && IsParamsArray(parameters[parameters.Length - 1], out _))
                {
                    if (TryBindArguments(parameters, arguments, expandedParams: true, out var expandedMap, out var expandedDefaults))
                    {
                        results.Add(new OverloadMatch(
                            symbol,
                            returnType,
                            parameters,
                            expandedParams: true,
                            expandedDefaults,
                            isGeneric,
                            expandedMap,
                            new bool[arguments.Count],
                            depth));
                    }
                }
            }

            static bool TryBindArguments(
                ImmutableArray<IParameterSymbol> parameters,
                CallArguments arguments,
                bool expandedParams,
                out int[] argToParam,
                out int usedDefaults)
            {
                argToParam = new int[arguments.Count];
                usedDefaults = 0;

                var bound = parameters.Length <= 64 ? 0UL : 0UL;
                bool[]? boundArray = parameters.Length > 64 ? new bool[parameters.Length] : null;
                var paramsIndex = expandedParams ? parameters.Length - 1 : -1;
                var sawNamed = false;

                for (var i = 0; i < arguments.Count; i++)
                {
                    var arg = arguments[i];
                    int target;
                    if (arg.NameColon != null)
                    {
                        sawNamed = true;
                        var paramName = arg.NameColon.Name.Identifier.ValueText;
                        target = -1;
                        for (var p = 0; p < parameters.Length; p++)
                        {
                            if (parameters[p].Name == paramName)
                            {
                                target = p;
                                break;
                            }
                        }

                        if (target < 0 || (expandedParams && target == paramsIndex))
                            return false;
                    }
                    else
                    {
                        if (sawNamed)
                        {
                            // C# 7.2+ non-trailing named args: positional argument at i must match parameter i.
                            if (expandedParams && i >= paramsIndex)
                                target = paramsIndex;
                            else if (i < parameters.Length)
                                target = i;
                            else
                                return false;
                        }
                        else if (expandedParams && i >= paramsIndex)
                        {
                            target = paramsIndex;
                        }
                        else if (i < parameters.Length)
                        {
                            target = i;
                        }
                        else
                        {
                            return false;
                        }
                    }

                    var allowMultiple = expandedParams && target == paramsIndex;
                    if (!allowMultiple)
                    {
                        if (boundArray != null)
                        {
                            if (boundArray[target])
                                return false;
                            boundArray[target] = true;
                        }
                        else
                        {
                            var mask = 1UL << target;
                            if ((bound & mask) != 0)
                                return false;
                            bound |= mask;
                        }
                    }

                    // Check ref/out/in modifier compatibility.
                    var pRef = parameters[target].RefKind;
                    var aRef = GetArgRefKind(arg);
                    if (!AreRefKindsCompatible(pRef, aRef))
                        return false;

                    argToParam[i] = target;
                }

                for (var p = 0; p < parameters.Length; p++)
                {
                    var isBound = boundArray != null ? boundArray[p] : (bound & (1UL << p)) != 0;
                    if (isBound)
                        continue;

                    if (expandedParams && p == paramsIndex)
                        continue;

                    if (!parameters[p].IsOptional)
                        return false;

                    usedDefaults++;
                }

                return true;
            }

            static RefKind GetArgRefKind(ArgumentSyntax arg) => arg.RefKindKeyword.Kind() switch
            {
                SyntaxKind.RefKeyword => RefKind.Ref,
                SyntaxKind.OutKeyword => RefKind.Out,
                SyntaxKind.InKeyword => RefKind.In,
                _ => RefKind.None,
            };

            static bool AreRefKindsCompatible(RefKind paramRef, RefKind argRef) => paramRef switch
            {
                RefKind.Out => argRef == RefKind.Out,
                RefKind.Ref => argRef == RefKind.Ref,
                RefKind.In or RefKind.RefReadOnlyParameter => argRef is RefKind.In or RefKind.None or RefKind.Ref,
                _ => argRef == RefKind.None,
            };

            static bool AllSameNonGenericSymbol(List<OverloadMatch> matches, out ITypeSymbol returnType)
            {
                returnType = matches[0].ReturnType;
                if (matches[0].IsGeneric)
                    return false;

                var first = matches[0].Symbol;
                for (var i = 1; i < matches.Count; i++)
                {
                    if (matches[i].IsGeneric || !SymbolEqualityComparer.Default.Equals(first, matches[i].Symbol))
                        return false;
                }

                return true;
            }

            ArgDescriptor[] ExtractArgDescriptors(CallArguments arguments, SyntaxNode callNode)
            {
                var result = new ArgDescriptor[arguments.Count];
                for (var i = 0; i < arguments.Count; i++)
                    result[i] = ExtractSingleArgDescriptor(arguments[i], callNode);
                return result;
            }

            ArgDescriptor ExtractSingleArgDescriptor(ArgumentSyntax arg, SyntaxNode callNode)
            {
                var refKind = GetArgRefKind(arg);
                var expr = UnwrapParens(arg.Expression);

                if (refKind == RefKind.Out)
                {
                    ITypeSymbol? outType = null;
                    if (expr is DeclarationExpressionSyntax decl && !decl.Type.IsVar)
                        outType = ResolveTypeSyntax(decl.Type, callNode);
                    else if (expr is not DeclarationExpressionSyntax)
                        outType = semantic.GetTypeInfo(expr, cancellation).Type;

                    return new ArgDescriptor(ArgShape.OutArg, outType, refKind, null, 0, null, expr, false);
                }

                // 1. Null literal
                if (expr.IsKind(SyntaxKind.NullLiteralExpression))
                    return new ArgDescriptor(ArgShape.NullLiteral, null, refKind, null, 0, null, expr, false);

                // 2. Default literal
                if (expr.IsKind(SyntaxKind.DefaultLiteralExpression))
                    return new ArgDescriptor(ArgShape.DefaultLiteral, null, refKind, null, 0, null, expr, false);

                // 3. Lambda / anonymous method
                if (expr is AnonymousFunctionExpressionSyntax lambda)
                {
                    ExtractLambdaParameters(lambda, callNode, out var count, out var explicitTypes);
                    return new ArgDescriptor(ArgShape.Lambda, null, refKind, lambda, count, explicitTypes, expr, false);
                }

                // 4. Fast syntax path for Arg<T>.Any / Arg<T>.Equal(...) / Arg<T>.Is(...) / Arg<T>.Not(...) / Arg<T>.From(...)
                if (TryExtractArgTypeSyntax(expr, out var argTypeSyntax))
                {
                    var innerType = ResolveTypeSyntax(argTypeSyntax, callNode);
                    if (innerType != null)
                        return new ArgDescriptor(ArgShape.ExplicitArg, innerType, refKind, null, 0, null, expr, false);
                }

                // 5. Fast syntax path for explicit cast (T)x, default(T), or x as T
                TypeSyntax? explicitCastType = expr switch
                {
                    CastExpressionSyntax cast => cast.Type,
                    DefaultExpressionSyntax defExpr => defExpr.Type,
                    BinaryExpressionSyntax asBin when asBin.IsKind(SyntaxKind.AsExpression) && asBin.Right is TypeSyntax t => t,
                    _ => null,
                };
                if (explicitCastType != null)
                {
                    var castType = ResolveTypeSyntax(explicitCastType, callNode);
                    if (castType != null)
                        return ClassifyResolvedArgType(castType, refKind, expr, isConstantInt: false);
                }

                // 6. Fast syntax path for primitive literals (zero SemanticModel body binding!)
                if (expr is LiteralExpressionSyntax literal)
                {
                    var special = literal.Kind() switch
                    {
                        SyntaxKind.StringLiteralExpression or SyntaxKind.Utf8StringLiteralExpression => SpecialType.System_String,
                        SyntaxKind.TrueLiteralExpression or SyntaxKind.FalseLiteralExpression => SpecialType.System_Boolean,
                        SyntaxKind.CharacterLiteralExpression => SpecialType.System_Char,
                        SyntaxKind.NumericLiteralExpression => literal.Token.Value switch
                        {
                            int => SpecialType.System_Int32,
                            uint => SpecialType.System_UInt32,
                            long => SpecialType.System_Int64,
                            ulong => SpecialType.System_UInt64,
                            float => SpecialType.System_Single,
                            double => SpecialType.System_Double,
                            decimal => SpecialType.System_Decimal,
                            _ => SpecialType.None,
                        },
                        _ => SpecialType.None,
                    };

                    if (special != SpecialType.None)
                    {
                        return new ArgDescriptor(
                            ArgShape.RawValue,
                            index.Compilation.GetSpecialType(special),
                            refKind,
                            null,
                            0,
                            null,
                            expr,
                            isConstantZeroOrIntLiteral: special == SpecialType.System_Int32);
                    }
                }

                if (expr is InterpolatedStringExpressionSyntax)
                {
                    return new ArgDescriptor(
                        ArgShape.RawValue,
                        index.Compilation.GetSpecialType(SpecialType.System_String),
                        refKind,
                        null,
                        0,
                        null,
                        expr,
                        false);
                }

                // 7. Semantic fallback for variables, properties, method calls, object creations, etc.
                var typeInfo = semantic.GetTypeInfo(expr, cancellation);
                var resolvedType = typeInfo.Type ?? typeInfo.ConvertedType;
                if (resolvedType != null && resolvedType.TypeKind != TypeKind.Error)
                    return ClassifyResolvedArgType(resolvedType, refKind, expr, isConstantInt: false);

                return new ArgDescriptor(ArgShape.Unknown, null, refKind, null, 0, null, expr, false);
            }

            static ArgDescriptor ClassifyResolvedArgType(ITypeSymbol type, RefKind refKind, ExpressionSyntax expr, bool isConstantInt)
            {
                if (ChainCompilationIndex.IsArgWrapperType(type, out var innerArg) && innerArg != null)
                    return new ArgDescriptor(ArgShape.ExplicitArg, innerArg, refKind, null, 0, null, expr, false);

                if (ChainCompilationIndex.IsPredicateType(type, out var innerPred) && innerPred != null)
                    return new ArgDescriptor(ArgShape.ExplicitPredicate, innerPred, refKind, null, 0, null, expr, false);

                return new ArgDescriptor(ArgShape.RawValue, type, refKind, null, 0, null, expr, isConstantInt);
            }

            static bool TryExtractArgTypeSyntax(ExpressionSyntax expr, out TypeSyntax argTypeSyntax)
            {
                // Arg<T>.Any
                if (expr is MemberAccessExpressionSyntax ma &&
                    TryGetArgGenericTypeArgument(ma.Expression, out argTypeSyntax))
                {
                    return true;
                }

                // Arg<T>.Equal(...) / Arg<T>.Not(...) / Arg<T>.Is(...) / Arg<T>.From(...)
                if (expr is InvocationExpressionSyntax inv &&
                    inv.Expression is MemberAccessExpressionSyntax ima &&
                    TryGetArgGenericTypeArgument(ima.Expression, out argTypeSyntax))
                {
                    return true;
                }

                argTypeSyntax = null!;
                return false;
            }

            static bool TryGetArgGenericTypeArgument(ExpressionSyntax expr, out TypeSyntax typeArg)
            {
                GenericNameSyntax? generic = expr switch
                {
                    GenericNameSyntax g => g,
                    MemberAccessExpressionSyntax { Name: GenericNameSyntax g } => g,
                    AliasQualifiedNameSyntax { Name: GenericNameSyntax g } => g,
                    _ => null,
                };

                if (generic is { Identifier.ValueText: "Arg", TypeArgumentList.Arguments.Count: 1 } &&
                    generic.TypeArgumentList.Arguments[0] is not OmittedTypeArgumentSyntax)
                {
                    typeArg = generic.TypeArgumentList.Arguments[0];
                    return true;
                }

                typeArg = null!;
                return false;
            }

            void ExtractLambdaParameters(
                AnonymousFunctionExpressionSyntax lambda,
                SyntaxNode callNode,
                out int paramCount,
                out ITypeSymbol?[]? explicitTypes)
            {
                switch (lambda)
                {
                    case SimpleLambdaExpressionSyntax:
                        paramCount = 1;
                        explicitTypes = null;
                        return;

                    case ParenthesizedLambdaExpressionSyntax paren:
                        paramCount = paren.ParameterList.Parameters.Count;
                        explicitTypes = ExtractParamTypes(paren.ParameterList.Parameters, callNode);
                        return;

                    case AnonymousMethodExpressionSyntax anon:
                        paramCount = anon.ParameterList?.Parameters.Count ?? -1;
                        explicitTypes = anon.ParameterList != null
                            ? ExtractParamTypes(anon.ParameterList.Parameters, callNode)
                            : null;
                        return;

                    default:
                        paramCount = -1;
                        explicitTypes = null;
                        return;
                }
            }

            ITypeSymbol?[]? ExtractParamTypes(SeparatedSyntaxList<ParameterSyntax> parameters, SyntaxNode callNode)
            {
                ITypeSymbol?[]? types = null;
                for (var i = 0; i < parameters.Count; i++)
                {
                    if (parameters[i].Type is { } pt)
                    {
                        types ??= new ITypeSymbol?[parameters.Count];
                        types[i] = ResolveTypeSyntax(pt, callNode);
                    }
                }

                return types;
            }

            bool TryInferGenericMethod(
                IMethodSymbol genericMethod,
                OverloadMatch match,
                ArgDescriptor[] args,
                out IMethodSymbol constructed)
            {
                constructed = null!;
                var typeParams = genericMethod.TypeParameters;
                var inferred = new ITypeSymbol?[typeParams.Length];

                for (var i = 0; i < args.Length; i++)
                {
                    var arg = args[i];
                    var param = genericMethod.Parameters[match.ArgToParam[i]];
                    var paramType = match.ExpandedParams && match.ArgToParam[i] == genericMethod.Parameters.Length - 1 &&
                        IsParamsArray(param, out var elemType)
                        ? elemType
                        : param.Type;

                    if (arg.Type != null)
                        UnifyTypeParameters(paramType, arg.Type, typeParams, inferred);
                    else if (arg.Shape == ArgShape.Lambda && arg.ExplicitLambdaParamTypes != null && arg.ExplicitLambdaParamTypes.Length == 1 && arg.ExplicitLambdaParamTypes[0] != null)
                        UnifyTypeParameters(paramType, arg.ExplicitLambdaParamTypes[0]!, typeParams, inferred);
                }

                for (var i = 0; i < inferred.Length; i++)
                {
                    if (inferred[i] == null || !ChainCompilationIndex.IsClosed(inferred[i]!))
                        return false;
                }

                constructed = genericMethod.Construct(inferred!);
                return true;
            }

            static void UnifyTypeParameters(
                ITypeSymbol pattern,
                ITypeSymbol concrete,
                ImmutableArray<ITypeParameterSymbol> typeParams,
                ITypeSymbol?[] inferred)
            {
                if (pattern is ITypeParameterSymbol tp)
                {
                    for (var i = 0; i < typeParams.Length; i++)
                    {
                        if (SymbolEqualityComparer.Default.Equals(typeParams[i], tp))
                        {
                            inferred[i] ??= concrete;
                            return;
                        }
                    }

                    return;
                }

                if (pattern is IArrayTypeSymbol pArr && concrete is IArrayTypeSymbol cArr)
                {
                    UnifyTypeParameters(pArr.ElementType, cArr.ElementType, typeParams, inferred);
                    return;
                }

                if (pattern is INamedTypeSymbol pNamed && concrete is INamedTypeSymbol cNamed)
                {
                    if (SymbolEqualityComparer.Default.Equals(pNamed.OriginalDefinition, cNamed.OriginalDefinition) &&
                        pNamed.TypeArguments.Length == cNamed.TypeArguments.Length)
                    {
                        for (var i = 0; i < pNamed.TypeArguments.Length; i++)
                            UnifyTypeParameters(pNamed.TypeArguments[i], cNamed.TypeArguments[i], typeParams, inferred);
                        return;
                    }

                    // Check implemented interfaces / base types of concrete against pattern.
                    if (pNamed.TypeKind == TypeKind.Interface)
                    {
                        for (var i = 0; i < cNamed.AllInterfaces.Length; i++)
                        {
                            var iface = cNamed.AllInterfaces[i];
                            if (SymbolEqualityComparer.Default.Equals(pNamed.OriginalDefinition, iface.OriginalDefinition))
                            {
                                for (var a = 0; a < pNamed.TypeArguments.Length; a++)
                                    UnifyTypeParameters(pNamed.TypeArguments[a], iface.TypeArguments[a], typeParams, inferred);
                                return;
                            }
                        }
                    }
                    else
                    {
                        for (var b = cNamed.BaseType; b != null; b = b.BaseType)
                        {
                            if (SymbolEqualityComparer.Default.Equals(pNamed.OriginalDefinition, b.OriginalDefinition))
                            {
                                for (var a = 0; a < pNamed.TypeArguments.Length; a++)
                                    UnifyTypeParameters(pNamed.TypeArguments[a], b.TypeArguments[a], typeParams, inferred);
                                return;
                            }
                        }
                    }
                }
            }

            bool CheckCompatibility(
                OverloadMatch match,
                ArgDescriptor[] args,
                ImmutableArray<IMethodSymbol> allMethods,
                ImmutableArray<IPropertySymbol> allIndexers,
                bool isElementAccess)
            {
                var predicateSlotsUsed = 0;
                var eligibleSlots = -1;

                for (var i = 0; i < args.Length; i++)
                {
                    var arg = args[i];
                    var paramIndex = match.ArgToParam[i];
                    var param = match.Parameters[paramIndex];
                    var isParamsElement = match.ExpandedParams && paramIndex == match.Parameters.Length - 1;
                    var targetType = isParamsElement && IsParamsArray(param, out var elemType) ? elemType : param.Type;

                    switch (arg.Shape)
                    {
                        case ArgShape.OutArg:
                            if (arg.Type != null && !SymbolEqualityComparer.Default.Equals(arg.Type, targetType))
                                return false;
                            break;

                        case ArgShape.DefaultLiteral:
                            break;

                        case ArgShape.NullLiteral:
                            if (!CanAcceptNull(targetType))
                                return false;
                            break;

                        case ArgShape.ExplicitArg:
                            // Arg<T> is invariant: Arg<U> matches only targetType == U.
                            if (arg.Type == null || !SymbolEqualityComparer.Default.Equals(arg.Type, targetType))
                                return false;
                            break;

                        case ArgShape.ExplicitPredicate:
                            if (arg.Type == null)
                                return false;

                            // Either parameter directly accepts Predicate<U> (e.g. Predicate<U>, Delegate, object)
                            // OR parameter is eligible for a Predicate<targetType> convenience forwarder.
                            if (IsAssignableToDelegateOrObject(index.Compilation, index.PredicateType?.Construct(arg.Type), targetType))
                                break;

                            if (!isElementAccess &&
                                match.Symbol is IMethodSymbol mForPred &&
                                !isParamsElement &&
                                SymbolEqualityComparer.Default.Equals(arg.Type, targetType) &&
                                IsSlotEligibleForPredicate(mForPred, paramIndex, allMethods, allIndexers))
                            {
                                match.UsedPredicateForwarder[i] = true;
                                predicateSlotsUsed++;
                                break;
                            }

                            return false;

                        case ArgShape.Lambda:
                            // First: check if targetType is itself a delegate type matching the lambda.
                            if (IsDelegateCompatibleWithLambda(targetType, arg))
                                break;

                            // Second: check if slot has a Predicate<targetType> convenience forwarder.
                            if (!isElementAccess &&
                                match.Symbol is IMethodSymbol mForLambda &&
                                !isParamsElement &&
                                arg.LambdaParamCount == 1 &&
                                IsSlotEligibleForPredicate(mForLambda, paramIndex, allMethods, allIndexers) &&
                                IsLambdaCompatibleWithPredicate(arg, targetType))
                            {
                                match.UsedPredicateForwarder[i] = true;
                                predicateSlotsUsed++;
                                break;
                            }

                            return false;

                        case ArgShape.RawValue:
                            if (arg.Type == null)
                                break;
                            if (!IsRawArgumentCompatible(arg, targetType))
                                return false;
                            break;

                        case ArgShape.Unknown:
                            break;
                    }
                }

                // Mirror MockSetupRenderer's predicate forwarder rules: 1 predicate on any method,
                // 2 predicates ONLY when the method has exactly 2 eligible slots.
                if (predicateSlotsUsed > 2)
                    return false;

                if (predicateSlotsUsed == 2 && match.Symbol is IMethodSymbol mPair)
                {
                    eligibleSlots = CountEligiblePredicateSlots(mPair, allMethods, allIndexers);
                    if (eligibleSlots != 2)
                        return false;
                }

                return true;
            }

            bool IsRawArgumentCompatible(ArgDescriptor arg, ITypeSymbol targetType)
            {
                if (arg.Type == null)
                    return true;

                if (SymbolEqualityComparer.Default.Equals(arg.Type, targetType))
                    return true;

                var conv = index.Compilation.ClassifyConversion(arg.Type, targetType);
                if (conv.IsImplicit)
                    return true;

                // Constant integer literals (e.g. 0, 1) convert implicitly to sbyte/byte/short/ushort/uint/ulong/nint/nuint when in range.
                if (arg.IsConstantZeroOrIntLiteral &&
                    arg.Expression is LiteralExpressionSyntax { Token.Value: int intVal })
                {
                    return targetType.SpecialType switch
                    {
                        SpecialType.System_SByte => intVal >= sbyte.MinValue && intVal <= sbyte.MaxValue,
                        SpecialType.System_Byte => intVal >= byte.MinValue && intVal <= byte.MaxValue,
                        SpecialType.System_Int16 => intVal >= short.MinValue && intVal <= short.MaxValue,
                        SpecialType.System_UInt16 => intVal >= ushort.MinValue && intVal <= ushort.MaxValue,
                        SpecialType.System_UInt32 => intVal >= 0,
                        SpecialType.System_UInt64 => intVal >= 0,
                        SpecialType.System_IntPtr => true,
                        SpecialType.System_UIntPtr => intVal >= 0,
                        _ => targetType.TypeKind == TypeKind.Enum && intVal == 0,
                    };
                }

                return false;
            }

            static bool IsAssignableToDelegateOrObject(Compilation compilation, ITypeSymbol? predType, ITypeSymbol targetType)
            {
                if (predType == null)
                    return false;
                if (SymbolEqualityComparer.Default.Equals(predType, targetType))
                    return true;
                return compilation.ClassifyConversion(predType, targetType).IsImplicit;
            }

            static bool IsDelegateCompatibleWithLambda(ITypeSymbol targetType, ArgDescriptor arg)
            {
                if (targetType is not INamedTypeSymbol { TypeKind: TypeKind.Delegate, DelegateInvokeMethod: { } invoke })
                    return false;

                if (arg.LambdaParamCount >= 0 && invoke.Parameters.Length != arg.LambdaParamCount)
                    return false;

                if (arg.ExplicitLambdaParamTypes != null)
                {
                    for (var i = 0; i < arg.ExplicitLambdaParamTypes.Length && i < invoke.Parameters.Length; i++)
                    {
                        if (arg.ExplicitLambdaParamTypes[i] is { } explicitType &&
                            !SymbolEqualityComparer.Default.Equals(explicitType, invoke.Parameters[i].Type))
                        {
                            return false;
                        }
                    }
                }

                return true;
            }

            bool IsLambdaCompatibleWithPredicate(ArgDescriptor arg, ITypeSymbol targetType)
            {
                // Explicit lambda parameter type must match targetType exactly (Predicate<T> is contravariant,
                // wait: in MockSetupGenerator, (int x) => ... binds to Predicate<int> and not Predicate<long>).
                if (arg.ExplicitLambdaParamTypes != null && arg.ExplicitLambdaParamTypes.Length == 1 && arg.ExplicitLambdaParamTypes[0] is { } explicitType)
                    return SymbolEqualityComparer.Default.Equals(explicitType, targetType);

                // Untyped lambda body probe: rule out obviously incompatible types (e.g. s => s.Length > 0 against int).
                if (arg.Lambda == null)
                    return true;

                string? paramName = arg.Lambda switch
                {
                    SimpleLambdaExpressionSyntax s => s.Parameter.Identifier.ValueText,
                    ParenthesizedLambdaExpressionSyntax { ParameterList.Parameters.Count: 1 } p => p.ParameterList.Parameters[0].Identifier.ValueText,
                    _ => null,
                };

                if (string.IsNullOrEmpty(paramName))
                    return true;

                var body = arg.Lambda.Body;
                if (body == null)
                    return true;

                foreach (var node in body.DescendantNodesAndSelf())
                {
                    // Member access on the lambda parameter: p.Length, p.StartsWith(...)
                    if (node is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax id } ma &&
                        id.Identifier.ValueText == paramName)
                    {
                        var memberName = ma.Name.Identifier.ValueText;
                        if (!string.IsNullOrEmpty(memberName) && !TypeHasAccessibleMember(targetType, memberName))
                            return false;
                    }
                    // Relational comparisons (<, <=, >, >=) on the lambda parameter
                    else if (node is BinaryExpressionSyntax bin &&
                        bin.Kind() is SyntaxKind.GreaterThanExpression or SyntaxKind.GreaterThanOrEqualExpression or
                            SyntaxKind.LessThanExpression or SyntaxKind.LessThanOrEqualExpression &&
                        (IsParamIdentifier(bin.Left, paramName!) || IsParamIdentifier(bin.Right, paramName!)))
                    {
                        if (!SupportsOrderingOperator(targetType))
                            return false;
                    }
                    // Equality/inequality with null literal on non-nullable value type (e.g. x != null against int)
                    else if (node is BinaryExpressionSyntax eq &&
                        eq.Kind() is SyntaxKind.EqualsExpression or SyntaxKind.NotEqualsExpression &&
                        ((IsParamIdentifier(eq.Left, paramName!) && eq.Right.IsKind(SyntaxKind.NullLiteralExpression)) ||
                         (IsParamIdentifier(eq.Right, paramName!) && eq.Left.IsKind(SyntaxKind.NullLiteralExpression))))
                    {
                        if (!CanAcceptNull(targetType))
                            return false;
                    }
                    // Logical negation !p
                    else if (node is PrefixUnaryExpressionSyntax unary &&
                        unary.IsKind(SyntaxKind.LogicalNotExpression) &&
                        IsParamIdentifier(unary.Operand, paramName!))
                    {
                        if (targetType.SpecialType != SpecialType.System_Boolean && !HasOperator(targetType, "op_LogicalNot"))
                            return false;
                    }
                }

                return true;
            }

            static bool IsParamIdentifier(ExpressionSyntax expr, string paramName)
                => UnwrapParens(expr) is IdentifierNameSyntax id && id.Identifier.ValueText == paramName;

            bool TypeHasAccessibleMember(ITypeSymbol type, string memberName)
            {
                if (type.TypeKind == TypeKind.Dynamic)
                    return true;

                if (type is INamedTypeSymbol named)
                {
                    if (named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T &&
                        memberName is "HasValue" or "Value" or "GetValueOrDefault")
                    {
                        return true;
                    }

                    for (var cur = named; cur != null; cur = cur.BaseType)
                    {
                        if (cur.GetMembers(memberName).Length > 0)
                            return true;
                    }

                    for (var i = 0; i < named.AllInterfaces.Length; i++)
                    {
                        if (named.AllInterfaces[i].GetMembers(memberName).Length > 0)
                            return true;
                    }
                }
                else if (type is IArrayTypeSymbol)
                {
                    if (memberName is "Length" or "LongLength" or "Rank")
                        return true;
                }

                return false;
            }

            static bool SupportsOrderingOperator(ITypeSymbol type)
            {
                var t = type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } n
                    ? n.TypeArguments[0]
                    : type;

                if (t.TypeKind is TypeKind.Enum or TypeKind.Dynamic)
                    return true;

                return t.SpecialType switch
                {
                    SpecialType.System_SByte or SpecialType.System_Byte or
                    SpecialType.System_Int16 or SpecialType.System_UInt16 or
                    SpecialType.System_Int32 or SpecialType.System_UInt32 or
                    SpecialType.System_Int64 or SpecialType.System_UInt64 or
                    SpecialType.System_Single or SpecialType.System_Double or
                    SpecialType.System_Decimal or SpecialType.System_Char or
                    SpecialType.System_IntPtr or SpecialType.System_UIntPtr or
                    SpecialType.System_DateTime => true,
                    _ => HasOperator(t, "op_GreaterThan") || HasOperator(t, "op_LessThan"),
                };
            }

            static bool HasOperator(ITypeSymbol type, string opName)
            {
                if (type is not INamedTypeSymbol named)
                    return false;

                for (var cur = named; cur != null; cur = cur.BaseType)
                {
                    if (cur.GetMembers(opName).Length > 0)
                        return true;
                }

                return false;
            }

            bool IsSlotEligibleForPredicate(
                IMethodSymbol method,
                int slotIndex,
                ImmutableArray<IMethodSymbol> allMethods,
                ImmutableArray<IPropertySymbol> allIndexers)
            {
                var param = method.Parameters[slotIndex];
                if (param.RefKind != RefKind.None || param.IsParams)
                    return false;

                var type = param.Type;
                if (type.SpecialType == SpecialType.System_Object ||
                    type.TypeKind is TypeKind.Dynamic or TypeKind.Delegate ||
                    IsDelegateBaseType(type))
                {
                    return false;
                }

                // Competing overload accepting delegate/object/dynamic at the same slot suppresses predicate shorthand.
                for (var i = 0; i < allMethods.Length; i++)
                {
                    var other = allMethods[i];
                    if (SymbolEqualityComparer.Default.Equals(other, method.OriginalDefinition) ||
                        SymbolEqualityComparer.Default.Equals(other, method))
                    {
                        continue;
                    }

                    if (slotIndex < other.Parameters.Length &&
                        OverlapsArity(method.Parameters, other.Parameters) &&
                        AcceptsDelegate(other.Parameters[slotIndex].Type))
                    {
                        return false;
                    }
                }

                if (method.Name == "Item")
                {
                    for (var i = 0; i < allIndexers.Length; i++)
                    {
                        var idx = allIndexers[i];
                        if (slotIndex < idx.Parameters.Length &&
                            OverlapsArity(method.Parameters, idx.Parameters) &&
                            AcceptsDelegate(idx.Parameters[slotIndex].Type))
                        {
                            return false;
                        }
                    }
                }

                return true;
            }

            int CountEligiblePredicateSlots(
                IMethodSymbol method,
                ImmutableArray<IMethodSymbol> allMethods,
                ImmutableArray<IPropertySymbol> allIndexers)
            {
                var count = 0;
                for (var i = 0; i < method.Parameters.Length; i++)
                {
                    if (IsSlotEligibleForPredicate(method, i, allMethods, allIndexers))
                        count++;
                }

                return count;
            }

            static bool OverlapsArity(ImmutableArray<IParameterSymbol> left, ImmutableArray<IParameterSymbol> right)
            {
                GetArityBounds(left, out var lMin, out var lMax);
                GetArityBounds(right, out var rMin, out var rMax);
                return lMin <= rMax && rMin <= lMax;
            }

            static void GetArityBounds(ImmutableArray<IParameterSymbol> parameters, out int min, out int max)
            {
                min = 0;
                max = parameters.Length;
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (parameters[i].IsParams)
                        max = int.MaxValue;
                    else if (!parameters[i].IsOptional)
                        min++;
                }
            }

            static bool AcceptsDelegate(ITypeSymbol type)
                => type.TypeKind is TypeKind.Delegate or TypeKind.Dynamic ||
                   type.SpecialType == SpecialType.System_Object ||
                   IsDelegateBaseType(type);

            static bool IsDelegateBaseType(ITypeSymbol type)
                => type.SpecialType is SpecialType.System_Delegate or SpecialType.System_MulticastDelegate;

            static bool CanAcceptNull(ITypeSymbol type)
                => type.IsReferenceType ||
                   type.TypeKind == TypeKind.Dynamic ||
                   (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T }) ||
                   (type is ITypeParameterSymbol tp && !tp.IsValueType);

            static void DeduplicateBySymbol(List<OverloadMatch> list)
            {
                for (var i = list.Count - 1; i >= 0; i--)
                {
                    for (var j = 0; j < i; j++)
                    {
                        if (SymbolEqualityComparer.Default.Equals(list[i].Symbol, list[j].Symbol))
                        {
                            // Keep normal form over expanded params form.
                            if (!list[i].ExpandedParams && list[j].ExpandedParams)
                                list[j] = list[i];
                            list.RemoveAt(i);
                            break;
                        }
                    }
                }
            }

            List<OverloadMatch> SelectBestOverloads(List<OverloadMatch> candidates, ArgDescriptor[] args)
            {
                var winners = new List<OverloadMatch>(candidates.Count);
                for (var i = 0; i < candidates.Count; i++)
                {
                    var dominated = false;
                    for (var j = 0; j < candidates.Count; j++)
                    {
                        if (i == j)
                            continue;

                        if (CompareOverloads(candidates[j], candidates[i], args) > 0)
                        {
                            dominated = true;
                            break;
                        }
                    }

                    if (!dominated)
                        winners.Add(candidates[i]);
                }

                return winners;
            }

            /// <summary>
            /// Returns &gt; 0 if <paramref name="left"/> is strictly better than <paramref name="right"/>,
            /// &lt; 0 if <paramref name="right"/> is strictly better, or 0 if neither dominates.
            /// </summary>
            int CompareOverloads(OverloadMatch left, OverloadMatch right, ArgDescriptor[] args)
            {
                var leftBetter = false;
                var rightBetter = false;

                for (var i = 0; i < args.Length; i++)
                {
                    var cmp = CompareArgumentMatch(args[i], left, right, i);
                    if (cmp > 0)
                        leftBetter = true;
                    else if (cmp < 0)
                        rightBetter = true;
                }

                if (leftBetter && !rightBetter)
                    return 1;
                if (rightBetter && !leftBetter)
                    return -1;
                if (leftBetter && rightBetter)
                    return 0;

                // Tie-breakers matching C# better function member rules:
                if (left.IsGeneric != right.IsGeneric)
                    return !left.IsGeneric ? 1 : -1;

                if (left.ExpandedParams != right.ExpandedParams)
                    return !left.ExpandedParams ? 1 : -1;

                if (left.UsedDefaults != right.UsedDefaults)
                    return left.UsedDefaults < right.UsedDefaults ? 1 : -1;

                // Predicate priority: Arg<T> (0) beats Predicate<T> (-1/-2).
                var leftPredCount = CountTrue(left.UsedPredicateForwarder);
                var rightPredCount = CountTrue(right.UsedPredicateForwarder);
                if (leftPredCount != rightPredCount)
                    return leftPredCount < rightPredCount ? 1 : -1;

                // More derived declaring type beats base declaring type.
                if (left.DeclaringDepth != right.DeclaringDepth)
                    return left.DeclaringDepth < right.DeclaringDepth ? 1 : -1;

                return 0;
            }

            int CompareArgumentMatch(ArgDescriptor arg, OverloadMatch left, OverloadMatch right, int argIndex)
            {
                var lParam = left.Parameters[left.ArgToParam[argIndex]];
                var rParam = right.Parameters[right.ArgToParam[argIndex]];
                var lType = left.ExpandedParams && left.ArgToParam[argIndex] == left.Parameters.Length - 1 && IsParamsArray(lParam, out var le) ? le : lParam.Type;
                var rType = right.ExpandedParams && right.ArgToParam[argIndex] == right.Parameters.Length - 1 && IsParamsArray(rParam, out var re) ? re : rParam.Type;

                if (SymbolEqualityComparer.Default.Equals(lType, rType))
                {
                    if (left.UsedPredicateForwarder[argIndex] != right.UsedPredicateForwarder[argIndex])
                        return !left.UsedPredicateForwarder[argIndex] ? 1 : -1;
                    return 0;
                }

                // Direct delegate parameter beats predicate forwarder for lambda arguments.
                if (arg.Shape is ArgShape.Lambda or ArgShape.ExplicitPredicate &&
                    left.UsedPredicateForwarder[argIndex] != right.UsedPredicateForwarder[argIndex])
                {
                    return !left.UsedPredicateForwarder[argIndex] ? 1 : -1;
                }

                if (arg.Type != null)
                {
                    var lExact = SymbolEqualityComparer.Default.Equals(arg.Type, lType);
                    var rExact = SymbolEqualityComparer.Default.Equals(arg.Type, rType);
                    if (lExact != rExact)
                        return lExact ? 1 : -1;
                }

                // Better conversion target applies to raw value conversions (e.g. MostDerived -> Derived beats Base,
                // int -> long beats double), NOT to untyped lambdas (Predicate<int> vs Predicate<long>),
                // default literals (Arg<int> vs Arg<long>), or null literals (Arg<string> vs Arg<object>),
                // which are genuinely ambiguous on the generated Arg<T>/Predicate<T> surface.
                if (arg.Shape == ArgShape.RawValue)
                {
                    var lToR = index.Compilation.ClassifyConversion(lType, rType).IsImplicit;
                    var rToL = index.Compilation.ClassifyConversion(rType, lType).IsImplicit;
                    if (lToR && !rToL)
                        return 1;
                    if (rToL && !lToR)
                        return -1;
                }

                return 0;
            }

            static int CountTrue(bool[] flags)
            {
                var count = 0;
                for (var i = 0; i < flags.Length; i++)
                {
                    if (flags[i])
                        count++;
                }

                return count;
            }

            static string BuildDisambiguationExample(
                string memberName,
                bool isElementAccess,
                OverloadMatch sample,
                ArgDescriptor[] args)
            {
                var sb = new StringBuilder(64);
                sb.Append(isElementAccess ? "[" : memberName + "(");
                for (var i = 0; i < args.Length; i++)
                {
                    if (i > 0)
                        sb.Append(", ");

                    var param = sample.Parameters[sample.ArgToParam[i]];
                    var targetType = sample.ExpandedParams && sample.ArgToParam[i] == sample.Parameters.Length - 1 && IsParamsArray(param, out var elem)
                        ? elem
                        : param.Type;
                    var typeName = targetType.ToDisplayString(shortFormat);

                    switch (args[i].Shape)
                    {
                        case ArgShape.Lambda:
                            var pName = args[i].Lambda switch
                            {
                                SimpleLambdaExpressionSyntax s => s.Parameter.Identifier.ValueText,
                                ParenthesizedLambdaExpressionSyntax { ParameterList.Parameters.Count: 1 } p => p.ParameterList.Parameters[0].Identifier.ValueText,
                                _ => "x",
                            };
                            sb.Append('(').Append(typeName).Append(' ').Append(pName).Append(") => ...");
                            break;
                        case ArgShape.NullLiteral:
                            sb.Append('(').Append(typeName).Append(")null");
                            break;
                        case ArgShape.DefaultLiteral:
                            sb.Append("Arg<").Append(typeName).Append(">.Any");
                            break;
                        default:
                            sb.Append("Arg<").Append(typeName).Append(">.Equal(...)");
                            break;
                    }
                }

                sb.Append(isElementAccess ? "]" : ")");
                return sb.ToString();
            }

            static int GetDeclaringDepth(INamedTypeSymbol? declaring, INamedTypeSymbol receiver)
            {
                if (declaring == null || SymbolEqualityComparer.Default.Equals(declaring, receiver))
                    return 0;

                if (receiver.TypeKind == TypeKind.Class)
                {
                    var depth = 1;
                    for (var cur = receiver.BaseType; cur != null; cur = cur.BaseType, depth++)
                    {
                        if (SymbolEqualityComparer.Default.Equals(cur, declaring))
                            return depth;
                    }
                }

                return 1;
            }

            static bool IsParamsArray(IParameterSymbol parameter, out ITypeSymbol elementType)
            {
                if (parameter.IsParams && parameter.Type is IArrayTypeSymbol array)
                {
                    elementType = array.ElementType;
                    return true;
                }

                elementType = null!;
                return false;
            }

            MemberScopeInfo GetMemberScopeInfo(SyntaxNode scopeNode)
            {
                if (scopeInfos.TryGetValue(scopeNode, out var existing))
                    return existing;

                var info = new MemberScopeInfo();
                scopeInfos.Add(scopeNode, info);

                // 1. Parameters of the scope itself.
                ParameterListSyntax? paramList = scopeNode switch
                {
                    BaseMethodDeclarationSyntax m => m.ParameterList,
                    LocalFunctionStatementSyntax lf => lf.ParameterList,
                    _ => null,
                };
                if (paramList != null)
                {
                    for (var i = 0; i < paramList.Parameters.Count; i++)
                    {
                        var p = paramList.Parameters[i];
                        var pName = p.Identifier.ValueText;
                        info.Locals[pName] = new LocalSlot(pName, declarator: null, parameter: p);
                    }
                }

                // 2. Local declarators and assignments inside this scope (do not descend into nested lambdas/local functions for declarations).
                foreach (var node in scopeNode.DescendantNodes(n => n == scopeNode || n is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or TypeDeclarationSyntax)))
                {
                    switch (node)
                    {
                        case VariableDeclaratorSyntax v:
                            var vName = v.Identifier.ValueText;
                            if (info.Locals.TryGetValue(vName, out var dup))
                                dup.IsShadowed = true;
                            else
                                info.Locals.Add(vName, new LocalSlot(vName, declarator: v, parameter: null));
                            break;

                        case SingleVariableDesignationSyntax d:
                            var dName = d.Identifier.ValueText;
                            if (info.Locals.TryGetValue(dName, out var dupDes))
                                dupDes.IsShadowed = true;
                            else
                                info.Locals.Add(dName, new LocalSlot(dName, declarator: null, parameter: null) { HasUnresolvedWrite = true });
                            break;

                        case ForEachStatementSyntax fe:
                            var feName = fe.Identifier.ValueText;
                            if (info.Locals.TryGetValue(feName, out var dupFe))
                                dupFe.IsShadowed = true;
                            else
                                info.Locals.Add(feName, new LocalSlot(feName, declarator: null, parameter: null) { HasUnresolvedWrite = true });
                            break;
                    }
                }

                // Scan assignments anywhere inside the scope (including inside lambdas that may mutate a captured local).
                foreach (var node in scopeNode.DescendantNodes(n => n == scopeNode || n is not TypeDeclarationSyntax))
                {
                    if (node is AssignmentExpressionSyntax assign &&
                        assign.Left is IdentifierNameSyntax targetId &&
                        info.Locals.TryGetValue(targetId.Identifier.ValueText, out var slot))
                    {
                        if (assign.IsKind(SyntaxKind.SimpleAssignmentExpression))
                            (slot.Assignments ??= new List<ExpressionSyntax>(2)).Add(assign.Right);
                        else
                            slot.HasUnresolvedWrite = true;
                    }
                    else if (node is ArgumentSyntax arg &&
                        arg.RefKindKeyword.Kind() is SyntaxKind.OutKeyword or SyntaxKind.RefKeyword &&
                        arg.Expression is IdentifierNameSyntax refId &&
                        info.Locals.TryGetValue(refId.Identifier.ValueText, out var refSlot))
                    {
                        refSlot.HasUnresolvedWrite = true;
                    }
                }

                // 3. Enclosing type fields, properties, and primary constructor parameters.
                for (var parent = scopeNode.Parent; parent != null; parent = parent.Parent)
                {
                    if (parent is TypeDeclarationSyntax typeDecl)
                    {
                        if (typeDecl.ParameterList != null)
                        {
                            for (var i = 0; i < typeDecl.ParameterList.Parameters.Count; i++)
                            {
                                var p = typeDecl.ParameterList.Parameters[i];
                                var pName = p.Identifier.ValueText;
                                if (!info.FieldsAndProps.ContainsKey(pName))
                                    info.FieldsAndProps[pName] = p.Type;
                            }
                        }

                        var (types, inits) = GetTypeFieldsAndProps(typeDecl);
                        foreach (var kv in types)
                        {
                            if (!info.FieldsAndProps.ContainsKey(kv.Key))
                                info.FieldsAndProps.Add(kv.Key, kv.Value);
                        }

                        foreach (var kv in inits)
                        {
                            if (!info.FieldInitializers.ContainsKey(kv.Key))
                                info.FieldInitializers.Add(kv.Key, kv.Value);
                        }
                    }
                }

                return info;
            }

            (Dictionary<string, TypeSyntax?> Types, Dictionary<string, ExpressionSyntax?> Initializers) GetTypeFieldsAndProps(TypeDeclarationSyntax typeDecl)
            {
                if (typeMembersCache.TryGetValue(typeDecl, out var cached))
                    return cached;

                var types = new Dictionary<string, TypeSyntax?>(StringComparer.Ordinal);
                var inits = new Dictionary<string, ExpressionSyntax?>(StringComparer.Ordinal);

                foreach (var member in typeDecl.Members)
                {
                    switch (member)
                    {
                        case FieldDeclarationSyntax field:
                            foreach (var v in field.Declaration.Variables)
                            {
                                var name = v.Identifier.ValueText;
                                types[name] = field.Declaration.Type;
                                if (v.Initializer != null)
                                    inits[name] = v.Initializer.Value;
                            }

                            break;
                        case PropertyDeclarationSyntax prop:
                            var pname = prop.Identifier.ValueText;
                            types[pname] = prop.Type;
                            if (prop.Initializer != null)
                                inits[pname] = prop.Initializer.Value;
                            else if (prop.ExpressionBody != null)
                                inits[pname] = prop.ExpressionBody.Expression;
                            break;
                    }
                }

                cached = (types, inits);
                typeMembersCache.Add(typeDecl, cached);
                return cached;
            }

            ITypeSymbol? ResolveTypeSyntax(TypeSyntax typeSyntax, SyntaxNode contextNode)
            {
                var scopePos = GetTypeScopePosition(contextNode);
                if (scopePos >= 0)
                {
                    var key = (scopePos, typeSyntax.ToString());
                    if (speculativeTypeCache.TryGetValue(key, out var cached))
                        return cached;

                    var resolved = semantic.GetSpeculativeTypeInfo(scopePos, typeSyntax, SpeculativeBindingOption.BindAsTypeOrNamespace).Type;
                    speculativeTypeCache.Add(key, resolved);
                    return resolved;
                }

                return semantic.GetTypeInfo(typeSyntax, cancellation).Type;
            }

            static int GetTypeScopePosition(SyntaxNode node)
            {
                SyntaxNode? enclosingMember = null;
                for (var cur = node; cur != null; cur = cur.Parent)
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

            AmbientContext GetAmbientContext(SyntaxNode node)
            {
                var sawLambda = false;
                StatementSyntax? enclosingStatement = null;

                for (var cur = node.Parent; cur != null; cur = cur.Parent)
                {
                    switch (cur)
                    {
                        case AnonymousFunctionExpressionSyntax:
                            sawLambda = true;
                            break;

                        case ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax inv } }:
                            var callee = ExtractInvocationName(inv.Expression);
                            if (callee is "Setup" or "SetupRef")
                            {
                                if (IsMoqSyntaxInvocation(inv))
                                    return AmbientContext.Setup;
                            }
                            else if (sawLambda && callee is "Called" or "NotCalled" or "Calls")
                            {
                                if (IsMoqVerifyInvocation(inv))
                                    return AmbientContext.Verify;
                            }

                            break;

                        case UsingStatementSyntax usingStmt when usingStmt.Statement != null && IsDescendantOf(node, usingStmt.Statement):
                            if (usingStmt.Expression != null && TryClassifySetupScopeExpression(usingStmt.Expression, out var usingCtx))
                                return usingCtx;
                            if (usingStmt.Declaration != null)
                            {
                                foreach (var v in usingStmt.Declaration.Variables)
                                {
                                    if (v.Initializer != null && TryClassifySetupScopeExpression(v.Initializer.Value, out var declCtx))
                                        return declCtx;
                                }
                            }

                            break;

                        case StatementSyntax stmt when enclosingStatement == null:
                            enclosingStatement = stmt;
                            break;

                        case BlockSyntax block when enclosingStatement != null:
                            for (var i = 0; i < block.Statements.Count; i++)
                            {
                                var s = block.Statements[i];
                                if (ReferenceEquals(s, enclosingStatement))
                                    break;

                                if (s is LocalDeclarationStatementSyntax { UsingKeyword.RawKind: not 0 } localUsing)
                                {
                                    foreach (var v in localUsing.Declaration.Variables)
                                    {
                                        if (v.Initializer != null && TryClassifySetupScopeExpression(v.Initializer.Value, out var localCtx))
                                            return localCtx;
                                    }
                                }
                            }

                            enclosingStatement = block;
                            break;

                        case MemberDeclarationSyntax and not GlobalStatementSyntax:
                            return AmbientContext.None;
                    }
                }

                return AmbientContext.None;
            }

            bool IsMoqSyntaxInvocation(InvocationExpressionSyntax inv)
                => IsInvocationOnMoqType(inv, "Syntax");

            bool IsMoqVerifyInvocation(InvocationExpressionSyntax inv)
                => IsInvocationOnMoqType(inv, "Verify");

            bool IsInvocationOnMoqType(InvocationExpressionSyntax inv, string typeName)
            {
                var info = semantic.GetSymbolInfo(inv, cancellation);
                if (info.Symbol is IMethodSymbol method)
                {
                    return method.ContainingType is
                    {
                        Name: var n,
                        ContainingNamespace: { Name: "Moq", ContainingNamespace.IsGlobalNamespace: true },
                    } && n == typeName;
                }

                for (var i = 0; i < info.CandidateSymbols.Length; i++)
                {
                    if (info.CandidateSymbols[i] is IMethodSymbol candidate &&
                        candidate.ContainingType is
                        {
                            Name: var n,
                            ContainingNamespace: { Name: "Moq", ContainingNamespace.IsGlobalNamespace: true },
                        } && n == typeName)
                    {
                        return true;
                    }
                }

                return false;
            }

            bool TryClassifySetupScopeExpression(ExpressionSyntax expr, out AmbientContext ctx)
            {
                if (expr is InvocationExpressionSyntax inv)
                {
                    var name = ExtractInvocationName(inv.Expression);
                    if (name == "Setup" && IsMoqSyntaxInvocation(inv))
                    {
                        ctx = AmbientContext.Setup;
                        return true;
                    }

                    if (name == "Begin" &&
                        semantic.GetSymbolInfo(inv, cancellation).Symbol is IMethodSymbol
                        {
                            ContainingType:
                            {
                                Name: "SetupFactory",
                                ContainingNamespace: { Name: "Sdk", ContainingNamespace: { Name: "Moq", ContainingNamespace.IsGlobalNamespace: true } },
                            }
                        })
                    {
                        ctx = HasVerifyingTrueArgument(inv.ArgumentList) ? AmbientContext.Verify : AmbientContext.Setup;
                        return true;
                    }
                }
                else if (expr is ObjectCreationExpressionSyntax creation &&
                    ExtractSimpleTypeName(creation.Type) == "SetupScope" &&
                    semantic.GetSymbolInfo(creation, cancellation).Symbol is IMethodSymbol
                    {
                        ContainingType:
                        {
                            Name: "SetupScope",
                            ContainingNamespace: { Name: "Sdk", ContainingNamespace: { Name: "Moq", ContainingNamespace.IsGlobalNamespace: true } },
                        }
                    })
                {
                    ctx = creation.ArgumentList != null && HasVerifyingTrueArgument(creation.ArgumentList)
                        ? AmbientContext.Verify
                        : AmbientContext.Setup;
                    return true;
                }

                ctx = AmbientContext.None;
                return false;
            }

            static bool HasVerifyingTrueArgument(ArgumentListSyntax args)
            {
                for (var i = 0; i < args.Arguments.Count; i++)
                {
                    var arg = args.Arguments[i];
                    if ((arg.NameColon == null || arg.NameColon.Name.Identifier.ValueText == "verifying") &&
                        arg.Expression.IsKind(SyntaxKind.TrueLiteralExpression))
                    {
                        return true;
                    }
                }

                return false;
            }

            static string? ExtractSimpleTypeName(TypeSyntax type) => type switch
            {
                SimpleNameSyntax s => s.Identifier.ValueText,
                QualifiedNameSyntax q => q.Right.Identifier.ValueText,
                AliasQualifiedNameSyntax a => a.Name.Identifier.ValueText,
                _ => null,
            };

            bool TypeSyntaxMayBeMock(TypeSyntax type) => type switch
            {
                GenericNameSyntax g => g.Identifier.ValueText is "IMock" or "Mock" or "IRecursiveSetup" or "IRecursivePropertySetup" or
                    "Verification" or "VerificationProperty" or "WritableVerificationProperty",
                QualifiedNameSyntax { Right: GenericNameSyntax g } => g.Identifier.ValueText is "IMock" or "Mock" or "IRecursiveSetup" or "IRecursivePropertySetup" or
                    "Verification" or "VerificationProperty" or "WritableVerificationProperty",
                AliasQualifiedNameSyntax { Name: GenericNameSyntax g } => g.Identifier.ValueText is "IMock" or "Mock" or "IRecursiveSetup" or "IRecursivePropertySetup" or
                    "Verification" or "VerificationProperty" or "WritableVerificationProperty",
                NullableTypeSyntax n => TypeSyntaxMayBeMock(n.ElementType),
                IdentifierNameSyntax id => id.Identifier.ValueText == "IMock" ||
                    (localAliases != null && localAliases.Contains(id.Identifier.ValueText)) ||
                    index.GlobalAliases.Contains(id.Identifier.ValueText),
                _ => false,
            };

            bool TypeSyntaxMayBeMockOrGenerator(TypeSyntax type) => type switch
            {
                GenericNameSyntax g => g.Identifier.ValueText is "IMock" or "Mock" || index.GeneratorTypeNames.Contains(g.Identifier.ValueText),
                QualifiedNameSyntax { Right: GenericNameSyntax g } => g.Identifier.ValueText is "IMock" or "Mock" || index.GeneratorTypeNames.Contains(g.Identifier.ValueText),
                AliasQualifiedNameSyntax { Name: GenericNameSyntax g } => g.Identifier.ValueText is "IMock" or "Mock" || index.GeneratorTypeNames.Contains(g.Identifier.ValueText),
                NullableTypeSyntax n => TypeSyntaxMayBeMockOrGenerator(n.ElementType),
                IdentifierNameSyntax id => (localAliases != null && localAliases.Contains(id.Identifier.ValueText)) ||
                    index.GlobalAliases.Contains(id.Identifier.ValueText),
                _ => false,
            };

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

            static SyntaxNode GetEnclosingScope(SyntaxNode node)
                => node.FirstAncestorOrSelf<MemberDeclarationSyntax>() is { } member and not GlobalStatementSyntax
                    ? member
                    : node.SyntaxTree.GetRoot();

            static ConditionalAccessExpressionSyntax? FindEnclosingConditionalAccess(SyntaxNode binding)
            {
                for (var cur = binding.Parent; cur != null; cur = cur.Parent)
                {
                    if (cur is ConditionalAccessExpressionSyntax ca && IsDescendantOf(binding, ca.WhenNotNull))
                        return ca;
                }

                return null;
            }

            static bool IsDescendantOf(SyntaxNode node, SyntaxNode ancestor)
            {
                for (var cur = node; cur != null; cur = cur.Parent)
                {
                    if (ReferenceEquals(cur, ancestor))
                        return true;
                }

                return false;
            }

            static bool TryFindLambdaParameter(AnonymousFunctionExpressionSyntax lambda, string name, out ParameterSyntax? param)
            {
                switch (lambda)
                {
                    case SimpleLambdaExpressionSyntax simple when simple.Parameter.Identifier.ValueText == name:
                        param = simple.Parameter;
                        return true;
                    case ParenthesizedLambdaExpressionSyntax paren:
                        return TryFindParameter(paren.ParameterList, name, out param);
                    case AnonymousMethodExpressionSyntax { ParameterList: { } pl }:
                        return TryFindParameter(pl, name, out param);
                    default:
                        param = null;
                        return false;
                }
            }

            static bool TryFindParameter(ParameterListSyntax list, string name, out ParameterSyntax? param)
            {
                for (var i = 0; i < list.Parameters.Count; i++)
                {
                    if (list.Parameters[i].Identifier.ValueText == name)
                    {
                        param = list.Parameters[i];
                        return true;
                    }
                }

                param = null;
                return false;
            }

            static ExpressionSyntax UnwrapParens(ExpressionSyntax expr)
            {
                while (true)
                {
                    switch (expr)
                    {
                        case ParenthesizedExpressionSyntax paren:
                            expr = paren.Expression;
                            break;
                        case PostfixUnaryExpressionSyntax post when post.IsKind(SyntaxKind.SuppressNullableWarningExpression):
                            expr = post.Operand;
                            break;
                        default:
                            return expr;
                    }
                }
            }

            static string? ExtractInvocationName(ExpressionSyntax expr) => expr switch
            {
                IdentifierNameSyntax id => id.Identifier.ValueText,
                GenericNameSyntax g => g.Identifier.ValueText,
                MemberAccessExpressionSyntax { Name: SimpleNameSyntax s } => s.Identifier.ValueText,
                MemberBindingExpressionSyntax { Name: SimpleNameSyntax s } => s.Identifier.ValueText,
                _ => null,
            };

            sealed class SymbolPosComparer : IEqualityComparer<(ISymbol Symbol, int SyntaxPosition)>
            {
                public static readonly SymbolPosComparer Instance = new();

                public bool Equals((ISymbol Symbol, int SyntaxPosition) x, (ISymbol Symbol, int SyntaxPosition) y)
                    => x.SyntaxPosition == y.SyntaxPosition && SymbolEqualityComparer.Default.Equals(x.Symbol, y.Symbol);

                public int GetHashCode((ISymbol Symbol, int SyntaxPosition) obj)
                    => unchecked((SymbolEqualityComparer.Default.GetHashCode(obj.Symbol) * 397) ^ obj.SyntaxPosition);
            }

            sealed class ProxyCandidateComparer : IEqualityComparer<(SyntaxNode Source, INamedTypeSymbol Type)>
            {
                public static readonly ProxyCandidateComparer Instance = new();

                public bool Equals((SyntaxNode Source, INamedTypeSymbol Type) x, (SyntaxNode Source, INamedTypeSymbol Type) y)
                    => ReferenceEquals(x.Source, y.Source) && SymbolEqualityComparer.Default.Equals(x.Type, y.Type);

                public int GetHashCode((SyntaxNode Source, INamedTypeSymbol Type) obj)
                    => unchecked((obj.Source.GetHashCode() * 397) ^ SymbolEqualityComparer.Default.GetHashCode(obj.Type));
            }
        }
    }
}
