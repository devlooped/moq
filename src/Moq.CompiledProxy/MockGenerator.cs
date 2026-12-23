using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Moq.Discovery;
using Moq.Processors;
using Moq.Sdk;
using Stunts;
using Stunts.CodeAnalysis;

namespace Moq
{
    /// <summary>
    /// Generates mocks by inspecting the current compilation for
    /// invocations to methods and object creations with constructors
    /// annotated with [MockGenerator].
    /// </summary>
    [Generator(LanguageNames.CSharp)]
    public class MockGenerator : IIncrementalGenerator
    {
        readonly StuntGenerator generator;

        public MockGenerator()
        {
            generator = new StuntGenerator()
                .WithNamingConvention(new MockNamingConvention())
                .WithGeneratorAttribute(typeof(MockGeneratorAttribute))
                .WithRegistrationAttribute(typeof(GenerateMockAttribute<>))
                .WithProcessor(new CSharpMocked())
                .WithCandidateProvider(new MockCandidatesProvider(typeof(MockGeneratorAttribute)));
        }

        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            context.RegisterSourceOutput(
                context.AnalyzerConfigOptionsProvider,
                static (_, options) => options.CheckDebugger(nameof(MockGenerator)));

            // Older Stunts packages emit the pipeline inline and don't expose StuntDispatch.
            context.RegisterSourceOutput(context.CompilationProvider.Select(static (compilation, _) =>
                compilation.GetTypeByMetadataName("Stunts.StuntDispatch") != null &&
                compilation.GetTypeByMetadataName("Moq.ICompactMock") != null),
                static (output, supported) =>
                {
                    if (supported)
                        output.AddSource("CompiledInterfaceMock.g.cs", InterfaceProxySource.Text);
                });

            generator.Initialize(context);
        }

        enum GeneratorCallKind : byte
        {
            None = 0,
            Direct = 1,
            Wrapper = 2,
        }

        sealed class ScopeMocks
        {
            public HashSet<string>? DirectNames;
            public HashSet<string>? WrapperNames;
            public Dictionary<string, INamedTypeSymbol?>? LocalTypes;
            public Dictionary<string, int>? ScopeNameCounts;

            public void Add(string name, GeneratorCallKind kind, INamedTypeSymbol? staticType)
            {
                if (kind == GeneratorCallKind.Wrapper)
                    (WrapperNames ??= new HashSet<string>(StringComparer.Ordinal)).Add(name);
                else
                    (DirectNames ??= new HashSet<string>(StringComparer.Ordinal)).Add(name);

                LocalTypes ??= new Dictionary<string, INamedTypeSymbol?>(StringComparer.Ordinal);
                // If two mock declarators in the same scope share a name, clear the cached type so lookup falls back.
                LocalTypes[name] = LocalTypes.ContainsKey(name) ? null : staticType;
            }
        }

        readonly struct FieldMockInfo
        {
            public FieldMockInfo(INamedTypeSymbol? staticType, TypeDeclarationSyntax? declaringType, bool isUnique)
                => (StaticType, DeclaringType, IsUnique) = (staticType, declaringType, isUnique);

            public INamedTypeSymbol? StaticType { get; }
            public TypeDeclarationSyntax? DeclaringType { get; }
            public bool IsUnique { get; }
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

                if (!MatchesAny(genRanges, argCount))
                    return CtorMatch.NeverGenerator;

                return MatchesAny(nonGenRanges, argCount) ? CtorMatch.Ambiguous : CtorMatch.AlwaysGenerator;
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

        enum StaticMethodKind : byte
        {
            Unknown = 0,
            NonGenerator = 1,
            AllGeneratorDirect = 2,
            AllGeneratorDirectReturnsFirstTypeArg = 3,
            AllGeneratorWrapper = 4,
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

        readonly struct ChainStep
        {
            public ChainStep(string name, bool isInvocation, int argumentCount)
                => (Name, IsInvocation, ArgumentCount) = (name, isInvocation, argumentCount);

            public string Name { get; }
            public bool IsInvocation { get; }
            public int ArgumentCount { get; }
        }

        sealed class TreeScan
        {
            public TreeScan(SyntaxTree tree, CompilationUnitSyntax root)
            {
                Tree = tree;
                Root = root;
            }

            public SyntaxTree Tree { get; }
            public CompilationUnitSyntax Root { get; }
            public List<string>? GlobalAliases;
            public HashSet<string>? LocalAliases;
            public List<(string Name, SyntaxList<AttributeListSyntax> Attributes)>? AttributedMethods;
            public List<(string Name, SyntaxList<AttributeListSyntax> Attributes)>? AttributedTypes;
            public List<BaseObjectCreationExpressionSyntax>? Creations;
            public List<InvocationExpressionSyntax>? StaticMockCalls;
            public List<VariableDeclaratorSyntax>? FieldDeclarators;
            public List<VariableDeclaratorSyntax>? LocalDeclarators;
        }

        /// <summary>
        /// Per-compilation state shared across syntax trees: one <see cref="SemanticModel"/> per tree,
        /// resolved metadata symbols, known generator names, and parallelized per-file candidates.
        /// </summary>
        sealed class CompilationState
        {
            readonly object computeLock = new();
            readonly Compilation compilation;
            readonly string attrShortName;
            readonly string attrFullName;
            readonly ConcurrentDictionary<SyntaxTree, SemanticModel> models = new();
            readonly ConcurrentDictionary<IMethodSymbol, bool> generatorMethodCache = new(SymbolEqualityComparer.Default);
            readonly ConcurrentDictionary<INamedTypeSymbol, CtorSummary> ctorSummaryCache = new(SymbolEqualityComparer.Default);
            readonly ConcurrentDictionary<(INamedTypeSymbol Type, string Name, int Arity), StaticMethodKind> staticMethodCache = new(StaticMethodKeyComparer.Instance);
            readonly ConcurrentDictionary<INamedTypeSymbol, bool> pointerParameterCache = new(SymbolEqualityComparer.Default);

            volatile Dictionary<SyntaxTree, ImmutableArray<(SyntaxNode Source, ImmutableArray<INamedTypeSymbol> Types)>>? candidatesByTree;

            public CompilationState(Compilation compilation, Type generatorAttribute)
            {
                this.compilation = compilation;
                attrFullName = generatorAttribute.Name;
                attrShortName = attrFullName.EndsWith("Attribute", StringComparison.Ordinal)
                    ? attrFullName.Substring(0, attrFullName.Length - "Attribute".Length)
                    : attrFullName;
                GeneratorAttribute = compilation.GetTypeByMetadataName(generatorAttribute.FullName!);
                MoqModule = compilation.GetTypeByMetadataName("Moq.IMock")?.ContainingModule;
                SdkModule = compilation.GetTypeByMetadataName(typeof(IMockRuntime).FullName!)?.ContainingModule;
            }

            public INamedTypeSymbol? GeneratorAttribute { get; }

            public IModuleSymbol? MoqModule { get; }

            public IModuleSymbol? SdkModule { get; }

            public SemanticModel GetModel(SyntaxTree tree)
                => models.GetOrAdd(tree, t => compilation.GetSemanticModel(t));

            public ImmutableArray<(SyntaxNode Source, ImmutableArray<INamedTypeSymbol> Types)> GetCandidates(
                CompilationUnitSyntax unit,
                CancellationToken cancellation)
            {
                if (GeneratorAttribute == null)
                    return ImmutableArray<(SyntaxNode, ImmutableArray<INamedTypeSymbol>)>.Empty;

                var map = EnsureComputed(cancellation);
                return map.TryGetValue(unit.SyntaxTree, out var items)
                    ? items
                    : ImmutableArray<(SyntaxNode, ImmutableArray<INamedTypeSymbol>)>.Empty;
            }

            Dictionary<SyntaxTree, ImmutableArray<(SyntaxNode Source, ImmutableArray<INamedTypeSymbol> Types)>> EnsureComputed(CancellationToken cancellation)
            {
                var existing = candidatesByTree;
                if (existing != null)
                    return existing;

                lock (computeLock)
                {
                    if (candidatesByTree != null)
                        return candidatesByTree;

                    var trees = compilation.SyntaxTrees.ToImmutableArray();
                    var scans = new TreeScan?[trees.Length];
                    var parallel = new ParallelOptions { CancellationToken = cancellation };

                    // Pass 1: fast syntax-only scan of every tree in parallel.
                    if (trees.Length >= 4)
                    {
                        Parallel.For(0, trees.Length, parallel, i =>
                            scans[i] = ScanTree(trees[i], cancellation));
                    }
                    else
                    {
                        for (var i = 0; i < trees.Length; i++)
                            scans[i] = ScanTree(trees[i], cancellation);
                    }

                    // Merge global aliases and collect known [MockGenerator] method/type names
                    // from PE metadata (MVID-cached) and source declarations.
                    var globalAliases = new HashSet<string>(StringComparer.Ordinal);
                    for (var i = 0; i < scans.Length; i++)
                    {
                        var globals = scans[i]?.GlobalAliases;
                        if (globals == null)
                            continue;
                        for (var j = 0; j < globals.Count; j++)
                            globalAliases.Add(globals[j]);
                    }

                    var generatorMethodNames = new HashSet<string>(StringComparer.Ordinal);
                    var generatorTypeNames = new HashSet<string>(StringComparer.Ordinal);
                    GeneratorMetadataScanner.AddReferencedNames(compilation, GeneratorAttribute!, generatorMethodNames, generatorTypeNames);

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
                                if (HasMatchingAttribute(attrs, scan.LocalAliases, globalAliases))
                                    generatorMethodNames.Add(name);
                            }
                        }

                        if (scan.AttributedTypes != null)
                        {
                            for (var j = 0; j < scan.AttributedTypes.Count; j++)
                            {
                                var (name, attrs) = scan.AttributedTypes[j];
                                if (HasMatchingAttribute(attrs, scan.LocalAliases, globalAliases))
                                    generatorTypeNames.Add(name);
                            }
                        }
                    }

                    // Pass 2: resolve field-level mocks across files (only binding declarators
                    // whose initializer syntactically matches a known generator method or type).
                    var fieldMocks = new HashSet<VariableDeclaratorSyntax>();
                    var fieldDirectNames = new HashSet<string>(StringComparer.Ordinal);
                    var fieldWrapperNames = new HashSet<string>(StringComparer.Ordinal);
                    var fieldMockInfos = new Dictionary<string, FieldMockInfo>(StringComparer.Ordinal);

                    for (var i = 0; i < scans.Length; i++)
                    {
                        var scan = scans[i];
                        var fields = scan?.FieldDeclarators;
                        if (fields == null)
                            continue;

                        SemanticModel? model = null;
                        Dictionary<(int ScopePos, string Text), ITypeSymbol?>? typeCache = null;
                        Dictionary<(int ScopePos, string Text), ISymbol?>? receiverCache = null;
                        Dictionary<SyntaxNode, HashSet<string>?>? memberLocalNames = null;

                        for (var j = 0; j < fields.Count; j++)
                        {
                            cancellation.ThrowIfCancellationRequested();
                            var declarator = fields[j];
                            var init = declarator.Initializer!.Value;
                            if (!MayBeGeneratorCall(init, scan!.LocalAliases, globalAliases, generatorMethodNames, generatorTypeNames))
                                continue;

                            model ??= GetModel(scan.Tree);
                            var (kind, staticType) = ClassifyDeclarator(
                                declarator,
                                init,
                                model,
                                ref typeCache,
                                ref receiverCache,
                                ref memberLocalNames,
                                cancellation);
                            if (kind == GeneratorCallKind.None)
                                continue;

                            fieldMocks.Add(declarator);
                            var fieldName = declarator.Identifier.ValueText;
                            if (kind == GeneratorCallKind.Wrapper)
                                fieldWrapperNames.Add(fieldName);
                            else
                                fieldDirectNames.Add(fieldName);

                            if (fieldMockInfos.ContainsKey(fieldName))
                            {
                                fieldMockInfos[fieldName] = new FieldMockInfo(null, null, isUnique: false);
                            }
                            else
                            {
                                var declaringType = declarator.FirstAncestorOrSelf<TypeDeclarationSyntax>();
                                fieldMockInfos.Add(fieldName, new FieldMockInfo(staticType, declaringType, isUnique: true));
                            }
                        }
                    }

                    // Pass 3: discover created and recursive mocks per tree in parallel.
                    var perTree = new ImmutableArray<(SyntaxNode Source, ImmutableArray<INamedTypeSymbol> Types)>[scans.Length];
                    if (scans.Length >= 4)
                    {
                        Parallel.For(0, scans.Length, parallel, i =>
                        {
                            perTree[i] = scans[i] is { } scan
                                ? ComputeFileCandidates(scan, globalAliases, generatorMethodNames, generatorTypeNames, fieldMocks, fieldDirectNames, fieldWrapperNames, fieldMockInfos, cancellation)
                                : ImmutableArray<(SyntaxNode, ImmutableArray<INamedTypeSymbol>)>.Empty;
                        });
                    }
                    else
                    {
                        for (var i = 0; i < scans.Length; i++)
                        {
                            perTree[i] = scans[i] is { } scan
                                ? ComputeFileCandidates(scan, globalAliases, generatorMethodNames, generatorTypeNames, fieldMocks, fieldDirectNames, fieldWrapperNames, fieldMockInfos, cancellation)
                                : ImmutableArray<(SyntaxNode, ImmutableArray<INamedTypeSymbol>)>.Empty;
                        }
                    }

                    var result = new Dictionary<SyntaxTree, ImmutableArray<(SyntaxNode Source, ImmutableArray<INamedTypeSymbol> Types)>>(trees.Length);
                    for (var i = 0; i < trees.Length; i++)
                        result[trees[i]] = perTree[i];

                    candidatesByTree = result;
                    return result;
                }
            }

            static TreeScan? ScanTree(SyntaxTree tree, CancellationToken cancellation)
            {
                cancellation.ThrowIfCancellationRequested();
                if (tree.GetRoot(cancellation) is not CompilationUnitSyntax root)
                    return null;

                var scan = new TreeScan(tree, root);

                foreach (var directive in root.Usings)
                {
                    if (directive.Alias?.Name.Identifier.ValueText is { } alias)
                    {
                        (scan.LocalAliases ??= new HashSet<string>(StringComparer.Ordinal)).Add(alias);
                        if (directive.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword))
                            (scan.GlobalAliases ??= new List<string>(2)).Add(alias);
                    }
                }

                foreach (var descendant in root.DescendantNodes())
                {
                    switch (descendant)
                    {
                        case BaseObjectCreationExpressionSyntax creation:
                            if (MayEverCreateGeneric(creation))
                                (scan.Creations ??= new List<BaseObjectCreationExpressionSyntax>()).Add(creation);
                            break;
                        case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name: IdentifierNameSyntax { Identifier.ValueText: "Mock" } } } staticMockCall:
                            (scan.StaticMockCalls ??= new List<InvocationExpressionSyntax>(2)).Add(staticMockCall);
                            break;
                        case VariableDeclaratorSyntax { Initializer.Value: InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax } declarator:
                            if (declarator.Parent?.Parent is BaseFieldDeclarationSyntax)
                                (scan.FieldDeclarators ??= new List<VariableDeclaratorSyntax>(2)).Add(declarator);
                            else
                                (scan.LocalDeclarators ??= new List<VariableDeclaratorSyntax>()).Add(declarator);
                            break;
                        case MethodDeclarationSyntax method when method.AttributeLists.Count > 0:
                            (scan.AttributedMethods ??= new List<(string, SyntaxList<AttributeListSyntax>)>(2))
                                .Add((method.Identifier.ValueText, method.AttributeLists));
                            break;
                        case LocalFunctionStatementSyntax local when local.AttributeLists.Count > 0:
                            (scan.AttributedMethods ??= new List<(string, SyntaxList<AttributeListSyntax>)>(2))
                                .Add((local.Identifier.ValueText, local.AttributeLists));
                            break;
                        case TypeDeclarationSyntax type when type.TypeParameterList != null && type.AttributeLists.Count > 0:
                            (scan.AttributedTypes ??= new List<(string, SyntaxList<AttributeListSyntax>)>(2))
                                .Add((type.Identifier.ValueText, type.AttributeLists));
                            break;
                        case ConstructorDeclarationSyntax ctor when ctor.AttributeLists.Count > 0 &&
                            ctor.Parent is TypeDeclarationSyntax { TypeParameterList: not null } parentType:
                            (scan.AttributedTypes ??= new List<(string, SyntaxList<AttributeListSyntax>)>(2))
                                .Add((parentType.Identifier.ValueText, ctor.AttributeLists));
                            break;
                        case UsingDirectiveSyntax { Alias.Name.Identifier.ValueText: var alias } when descendant.Parent is not CompilationUnitSyntax:
                            (scan.LocalAliases ??= new HashSet<string>(StringComparer.Ordinal)).Add(alias);
                            break;
                    }
                }

                return scan;
            }

            static bool MayEverCreateGeneric(BaseObjectCreationExpressionSyntax creation)
                => creation is not ObjectCreationExpressionSyntax { Type: var type } || type switch
                {
                    QualifiedNameSyntax { Right: IdentifierNameSyntax } => false,
                    AliasQualifiedNameSyntax { Name: IdentifierNameSyntax } => false,
                    PredefinedTypeSyntax => false,
                    _ => true,
                };

            bool HasMatchingAttribute(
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
                            name == attrShortName ||
                            name == attrFullName ||
                            (localAliases != null && localAliases.Contains(name)) ||
                            globalAliases.Contains(name))
                        {
                            return true;
                        }
                    }
                }

                return false;
            }

            static bool MayCreateMock(
                BaseObjectCreationExpressionSyntax creation,
                HashSet<string>? localAliases,
                HashSet<string> globalAliases,
                HashSet<string> generatorTypeNames)
            {
                if (creation is ObjectCreationExpressionSyntax obj)
                {
                    return obj.Type switch
                    {
                        GenericNameSyntax generic => generatorTypeNames.Contains(generic.Identifier.ValueText),
                        QualifiedNameSyntax { Right: GenericNameSyntax generic } => generatorTypeNames.Contains(generic.Identifier.ValueText),
                        AliasQualifiedNameSyntax { Name: GenericNameSyntax generic } => generatorTypeNames.Contains(generic.Identifier.ValueText),
                        IdentifierNameSyntax id => (localAliases != null && localAliases.Contains(id.Identifier.ValueText)) ||
                            globalAliases.Contains(id.Identifier.ValueText),
                        QualifiedNameSyntax { Right: IdentifierNameSyntax } => false,
                        AliasQualifiedNameSyntax { Name: IdentifierNameSyntax } => false,
                        PredefinedTypeSyntax => false,
                        _ => true,
                    };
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
                        return DeclaredTypeMayBeGenerator(declaredType, localAliases, globalAliases, generatorTypeNames);
                }

                return true;
            }

            static bool DeclaredTypeMayBeGenerator(
                TypeSyntax type,
                HashSet<string>? localAliases,
                HashSet<string> globalAliases,
                HashSet<string> generatorTypeNames)
            {
                if (type is NullableTypeSyntax nullable)
                    type = nullable.ElementType;

                return type switch
                {
                    GenericNameSyntax generic => generatorTypeNames.Contains(generic.Identifier.ValueText),
                    QualifiedNameSyntax { Right: GenericNameSyntax generic } => generatorTypeNames.Contains(generic.Identifier.ValueText),
                    AliasQualifiedNameSyntax { Name: GenericNameSyntax generic } => generatorTypeNames.Contains(generic.Identifier.ValueText),
                    IdentifierNameSyntax id => (localAliases != null && localAliases.Contains(id.Identifier.ValueText)) ||
                        globalAliases.Contains(id.Identifier.ValueText),
                    QualifiedNameSyntax { Right: IdentifierNameSyntax } => false,
                    AliasQualifiedNameSyntax { Name: IdentifierNameSyntax } => false,
                    PredefinedTypeSyntax => false,
                    ArrayTypeSyntax => false,
                    TupleTypeSyntax => false,
                    _ => true,
                };
            }

            static bool MayBeGeneratorCall(
                ExpressionSyntax expression,
                HashSet<string>? localAliases,
                HashSet<string> globalAliases,
                HashSet<string> generatorMethodNames,
                HashSet<string> generatorTypeNames)
            {
                while (true)
                {
                    if (expression is BaseObjectCreationExpressionSyntax creation)
                        return MayCreateMock(creation, localAliases, globalAliases, generatorTypeNames);

                    if (expression is not InvocationExpressionSyntax invocation)
                        return false;

                    var name = ExtractInvocationName(invocation.Expression);
                    if (name == null || generatorMethodNames.Contains(name))
                        return true;

                    if (invocation.ArgumentList.Arguments.Count == 1)
                    {
                        expression = invocation.ArgumentList.Arguments[0].Expression;
                        continue;
                    }

                    return false;
                }
            }

            static string? ExtractInvocationName(ExpressionSyntax expression) => expression switch
            {
                IdentifierNameSyntax id => id.Identifier.ValueText,
                GenericNameSyntax generic => generic.Identifier.ValueText,
                MemberAccessExpressionSyntax { Name: SimpleNameSyntax name } => name.Identifier.ValueText,
                MemberBindingExpressionSyntax { Name: SimpleNameSyntax name } => name.Identifier.ValueText,
                _ => null,
            };

            static string? ExtractSimpleName(NameSyntax name) => name switch
            {
                SimpleNameSyntax simple => simple.Identifier.ValueText,
                QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
                AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
                _ => null,
            };

            bool IsGeneratorMethodOrCtor(IMethodSymbol method)
            {
                return generatorMethodCache.GetOrAdd(method.OriginalDefinition, definition =>
                {
                    if (HasGeneratorAttribute(definition))
                        return true;

                    return definition.MethodKind == MethodKind.Constructor &&
                        HasGeneratorAttribute(definition.ContainingType.OriginalDefinition);
                });
            }

            bool HasGeneratorAttribute(ISymbol symbol)
            {
                var attrs = symbol.GetAttributes();
                for (var i = 0; i < attrs.Length; i++)
                {
                    if (SymbolEqualityComparer.Default.Equals(attrs[i].AttributeClass, GeneratorAttribute))
                        return true;
                }

                return false;
            }

            bool HasPointerParameter(INamedTypeSymbol type)
            {
                return pointerParameterCache.GetOrAdd(type, t =>
                {
                    var members = t.GetMembers();
                    for (var i = 0; i < members.Length; i++)
                    {
                        if (members[i] is not IMethodSymbol method)
                            continue;
                        var parameters = method.Parameters;
                        for (var p = 0; p < parameters.Length; p++)
                        {
                            if (parameters[p].Type.Kind == SymbolKind.PointerType)
                                return true;
                        }
                    }

                    return false;
                });
            }

            CtorMatch ClassifyConstructor(INamedTypeSymbol originalType, int argCount)
            {
                var summary = ctorSummaryCache.GetOrAdd(originalType, type =>
                {
                    if (HasGeneratorAttribute(type))
                        return CtorSummary.AllGenerator;

                    var ctors = type.InstanceConstructors;
                    List<ArityRange>? gen = null;
                    List<ArityRange>? nonGen = null;
                    for (var i = 0; i < ctors.Length; i++)
                    {
                        var ctor = ctors[i];
                        var range = GetArityRange(ctor.Parameters);
                        if (HasGeneratorAttribute(ctor))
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

            StaticMethodKind ClassifyStaticMethod(INamedTypeSymbol receiverType, string name, int arity)
            {
                return staticMethodCache.GetOrAdd((receiverType.OriginalDefinition, name, arity), key =>
                {
                    var count = 0;
                    var allGen = true;
                    var anyGen = false;
                    var allWrapper = true;
                    var noneWrapper = true;
                    var allReturnFirstTypeParam = true;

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
                            var isGen = IsGeneratorMethodOrCtor(method);
                            if (isGen)
                                anyGen = true;
                            else
                                allGen = false;

                            var isWrapper = IsMockWrapperType(method.ReturnType);
                            if (isWrapper)
                                noneWrapper = false;
                            else
                                allWrapper = false;

                            if (method.TypeParameters.Length == 0 ||
                                !SymbolEqualityComparer.Default.Equals(method.ReturnType, method.TypeParameters[0]))
                            {
                                allReturnFirstTypeParam = false;
                            }
                        }
                    }

                    if (count == 0)
                        return StaticMethodKind.Unknown;
                    if (!anyGen)
                        return StaticMethodKind.NonGenerator;
                    if (!allGen)
                        return StaticMethodKind.Unknown;
                    if (allWrapper)
                        return StaticMethodKind.AllGeneratorWrapper;
                    if (noneWrapper)
                        return allReturnFirstTypeParam
                            ? StaticMethodKind.AllGeneratorDirectReturnsFirstTypeArg
                            : StaticMethodKind.AllGeneratorDirect;

                    return StaticMethodKind.Unknown;
                });
            }

            static ArityRange GetArityRange(ImmutableArray<IParameterSymbol> parameters)
            {
                var min = 0;
                var max = parameters.Length;
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (parameters[i].IsParams)
                        max = int.MaxValue;
                    else if (!parameters[i].IsOptional)
                        min++;
                }

                return new ArityRange(min, max);
            }

            bool TryResolveCreatedMockType(
                BaseObjectCreationExpressionSyntax creation,
                SemanticModel semantic,
                ref Dictionary<(int ScopePos, string Text), ITypeSymbol?>? typeCache,
                out INamedTypeSymbol? createdType,
                out bool isGenerator)
            {
                createdType = null;
                isGenerator = false;

                TypeSyntax? targetType = creation switch
                {
                    ObjectCreationExpressionSyntax obj => obj.Type,
                    ImplicitObjectCreationExpressionSyntax => TryGetDeclaredType(creation),
                    _ => null,
                };

                if (targetType == null)
                    return false;

                if (targetType is NullableTypeSyntax nullable)
                    targetType = nullable.ElementType;

                var scopePos = GetTypeScopePosition(creation, out _);
                if (scopePos < 0)
                    return false;

                if (ResolveSpeculativeType(semantic, scopePos, targetType, ref typeCache) is not INamedTypeSymbol named)
                    return false;

                if (creation is ImplicitObjectCreationExpressionSyntax &&
                    (named.TypeKind is not (TypeKind.Class or TypeKind.Struct) || named.IsAbstract))
                {
                    return false;
                }

                if (named.TypeArguments.IsEmpty || named.IsUnboundGenericType)
                {
                    isGenerator = false;
                    return true;
                }

                var argCount = creation.ArgumentList?.Arguments.Count ?? 0;
                var match = ClassifyConstructor(named.OriginalDefinition, argCount);
                if (match == CtorMatch.AlwaysGenerator)
                {
                    createdType = named;
                    isGenerator = true;
                    return true;
                }

                if (match == CtorMatch.NeverGenerator)
                {
                    isGenerator = false;
                    return true;
                }

                return false;
            }

            (GeneratorCallKind Kind, INamedTypeSymbol? StaticType) ClassifyDeclarator(
                VariableDeclaratorSyntax declarator,
                ExpressionSyntax init,
                SemanticModel model,
                ref Dictionary<(int ScopePos, string Text), ITypeSymbol?>? typeCache,
                ref Dictionary<(int ScopePos, string Text), ISymbol?>? receiverCache,
                ref Dictionary<SyntaxNode, HashSet<string>?>? memberLocalNames,
                CancellationToken cancellation)
            {
                if (init is BaseObjectCreationExpressionSyntax creation &&
                    TryResolveCreatedMockType(creation, model, ref typeCache, out var createdType, out var isGenerator))
                {
                    if (!isGenerator || createdType == null)
                        return (GeneratorCallKind.None, null);

                    var kind = IsMockWrapperType(createdType) ? GeneratorCallKind.Wrapper : GeneratorCallKind.Direct;
                    var varType = ResolveDeclaratorStaticType(declarator, createdType, model, ref typeCache);
                    return (kind, varType);
                }

                if (init is InvocationExpressionSyntax inv &&
                    inv.Expression is MemberAccessExpressionSyntax { Name: GenericNameSyntax generic } ma &&
                    generic.TypeArgumentList.Arguments.Count > 0 &&
                    TryGetStaticReceiverChain(ma.Expression, out var leftmostName))
                {
                    var scopePos = GetTypeScopePosition(inv, out var enclosingMember);
                    if (scopePos >= 0 && !IsNameShadowed(leftmostName, enclosingMember, ref memberLocalNames))
                    {
                        var receiver = ResolveSpeculativeReceiver(model, scopePos, ma.Expression, ref receiverCache);
                        if (receiver is INamedTypeSymbol receiverType)
                        {
                            var methodKind = ClassifyStaticMethod(receiverType, generic.Identifier.ValueText, generic.TypeArgumentList.Arguments.Count);
                            if (methodKind == StaticMethodKind.AllGeneratorDirectReturnsFirstTypeArg)
                            {
                                var initType = generic.TypeArgumentList.Arguments[0] is not OmittedTypeArgumentSyntax
                                    ? ResolveSpeculativeType(model, scopePos, generic.TypeArgumentList.Arguments[0], ref typeCache) as INamedTypeSymbol
                                    : null;
                                var varType = ResolveDeclaratorStaticType(declarator, initType, model, ref typeCache);
                                return (GeneratorCallKind.Direct, varType);
                            }

                            if (methodKind == StaticMethodKind.AllGeneratorDirect)
                            {
                                var varType = ResolveDeclaratorStaticType(declarator, initializerType: null, model, ref typeCache);
                                return (GeneratorCallKind.Direct, varType);
                            }

                            if (methodKind == StaticMethodKind.AllGeneratorWrapper)
                            {
                                var varType = ResolveDeclaratorStaticType(declarator, initializerType: null, model, ref typeCache);
                                return (GeneratorCallKind.Wrapper, varType);
                            }

                            if (methodKind == StaticMethodKind.NonGenerator && inv.ArgumentList.Arguments.Count != 1)
                                return (GeneratorCallKind.None, null);
                        }
                    }
                }

                return (GetGeneratorCallKind(init, model, cancellation), null);
            }

            static INamedTypeSymbol? ResolveDeclaratorStaticType(
                VariableDeclaratorSyntax declarator,
                INamedTypeSymbol? initializerType,
                SemanticModel model,
                ref Dictionary<(int ScopePos, string Text), ITypeSymbol?>? typeCache)
            {
                if (declarator.Parent is not VariableDeclarationSyntax decl)
                    return initializerType;

                if (decl.Type.IsVar)
                    return initializerType;

                var declared = decl.Type is NullableTypeSyntax nullable ? nullable.ElementType : decl.Type;
                var scopePos = GetTypeScopePosition(declarator, out _);
                if (scopePos < 0)
                    return null;

                return ResolveSpeculativeType(model, scopePos, declared, ref typeCache) as INamedTypeSymbol;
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

            static Dictionary<string, int> CollectScopeNameCounts(SyntaxNode scopeNode)
            {
                var counts = new Dictionary<string, int>(StringComparer.Ordinal);
                static void Increment(Dictionary<string, int> map, string name)
                    => map[name] = map.TryGetValue(name, out var c) ? c + 1 : 1;

                foreach (var node in scopeNode.DescendantNodes())
                {
                    switch (node)
                    {
                        case ParameterSyntax p:
                            Increment(counts, p.Identifier.ValueText);
                            break;
                        case VariableDeclaratorSyntax v:
                            Increment(counts, v.Identifier.ValueText);
                            break;
                        case SingleVariableDesignationSyntax d:
                            Increment(counts, d.Identifier.ValueText);
                            break;
                        case ForEachStatementSyntax fe:
                            Increment(counts, fe.Identifier.ValueText);
                            break;
                        case CatchDeclarationSyntax c when !c.Identifier.IsKind(SyntaxKind.None):
                            Increment(counts, c.Identifier.ValueText);
                            break;
                        case LocalFunctionStatementSyntax lf:
                            Increment(counts, lf.Identifier.ValueText);
                            break;
                    }
                }

                for (var parent = scopeNode.Parent; parent != null; parent = parent.Parent)
                {
                    if (parent is TypeDeclarationSyntax { ParameterList: { } pl })
                    {
                        foreach (var p in pl.Parameters)
                            Increment(counts, p.Identifier.ValueText);
                    }
                }

                return counts;
            }

            GeneratorCallKind GetGeneratorCallKind(ExpressionSyntax expression, SemanticModel model, CancellationToken cancellation)
            {
                if (expression is not (InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax))
                    return GeneratorCallKind.None;

                if (model.GetSymbolInfo(expression, cancellation).Symbol is not IMethodSymbol method)
                    return GeneratorCallKind.None;

                if (!IsGeneratorMethodOrCtor(method))
                {
                    if (expression is not InvocationExpressionSyntax { ArgumentList.Arguments.Count: 1 } invocation ||
                        GetGeneratorCallKind(invocation.ArgumentList.Arguments[0].Expression, model, cancellation) == GeneratorCallKind.None)
                    {
                        return GeneratorCallKind.None;
                    }
                }

                var resultType = method.MethodKind == MethodKind.Constructor
                    ? method.ContainingType
                    : method.ReturnType;

                return IsMockWrapperType(resultType) ? GeneratorCallKind.Wrapper : GeneratorCallKind.Direct;
            }

            static bool IsMockWrapperType(ITypeSymbol type) => type is INamedTypeSymbol
            {
                Name: "Mock" or "IMock",
                ContainingNamespace: { Name: "Moq", ContainingNamespace.IsGlobalNamespace: true },
                TypeArguments.Length: > 0,
            };

            ImmutableArray<(SyntaxNode Source, ImmutableArray<INamedTypeSymbol> Types)> ComputeFileCandidates(
                TreeScan scan,
                HashSet<string> globalAliases,
                HashSet<string> generatorMethodNames,
                HashSet<string> generatorTypeNames,
                HashSet<VariableDeclaratorSyntax> fieldMocks,
                HashSet<string> fieldDirectNames,
                HashSet<string> fieldWrapperNames,
                Dictionary<string, FieldMockInfo> fieldMockInfos,
                CancellationToken cancellation)
            {
                List<(SyntaxNode Source, ImmutableArray<INamedTypeSymbol> Types)>? results = null;
                SemanticModel? semantic = null;
                Dictionary<(int ScopePos, string Text), ITypeSymbol?>? typeCache = null;
                Dictionary<(int ScopePos, string Text), ISymbol?>? receiverCache = null;
                Dictionary<SyntaxNode, HashSet<string>?>? memberLocalNames = null;

                // 1. Created mocks: new Mock<T>() and custom [MockGenerator] object creations.
                if (scan.Creations is { Count: > 0 } creations)
                {
                    for (var i = 0; i < creations.Count; i++)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        var creation = creations[i];
                        if (!MayCreateMock(creation, scan.LocalAliases, globalAliases, generatorTypeNames))
                            continue;

                        semantic ??= GetModel(scan.Tree);
                        ImmutableArray<ITypeSymbol> typeArgs;
                        if (TryResolveCreatedMockType(creation, semantic, ref typeCache, out var createdType, out var isGenerator))
                        {
                            if (!isGenerator || createdType == null)
                                continue;

                            typeArgs = createdType.TypeArguments;
                        }
                        else
                        {
                            if (semantic.GetSymbolInfo(creation, cancellation).Symbol is not IMethodSymbol { MethodKind: MethodKind.Constructor } ctor ||
                                ctor.ContainingType.TypeArguments.IsEmpty ||
                                !IsGeneratorMethodOrCtor(ctor))
                                continue;

                            typeArgs = ctor.ContainingType.TypeArguments;
                        }

                        var builder = ImmutableArray.CreateBuilder<INamedTypeSymbol>(typeArgs.Length);
                        var valid = true;
                        for (var t = 0; t < typeArgs.Length; t++)
                        {
                            if (typeArgs[t] is not INamedTypeSymbol named ||
                                named.TypeKind == TypeKind.Error ||
                                HasPointerParameter(named))
                            {
                                valid = false;
                                break;
                            }

                            builder.Add(named);
                        }

                        if (!valid)
                            continue;

                        (results ??= new List<(SyntaxNode, ImmutableArray<INamedTypeSymbol>)>()).Add((creation, builder.MoveToImmutable()));
                    }
                }

                // 1b. Static C# 14 extension calls: T.Mock(...)
                if (scan.StaticMockCalls is { Count: > 0 } staticMockCalls)
                {
                    for (var i = 0; i < staticMockCalls.Count; i++)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        var call = staticMockCalls[i];
                        var receiverExpr = ((MemberAccessExpressionSyntax)call.Expression).Expression;
                        semantic ??= GetModel(scan.Tree);
                        var receiverSymbol = semantic.GetSymbolInfo(receiverExpr, cancellation).Symbol;
                        if (receiverSymbol is INamedTypeSymbol named &&
                            (named.TypeKind is TypeKind.Interface or TypeKind.Delegate || (named.TypeKind == TypeKind.Class && !named.IsSealed && !named.IsStatic)) &&
                            named.TypeKind != TypeKind.Error &&
                            ChainCompilationIndex.IsClosed(named) &&
                            !HasPointerParameter(named))
                        {
                            (results ??= new List<(SyntaxNode, ImmutableArray<INamedTypeSymbol>)>()).Add((call, ImmutableArray.Create(named)));
                        }
                    }
                }

                // 2. Shared typed setup chain discovery (runs even when a file has only parameter/property/helper mock roots).
                var chainIndex = ChainCompilationIndex.Get(compilation);
                var chainDiscovery = MockChainDiscovery.Discover(
                    scan.Root,
                    () => semantic ??= GetModel(scan.Tree),
                    chainIndex,
                    cancellation);
                for (var i = 0; i < chainDiscovery.ProxyCandidates.Length; i++)
                {
                    var (source, proxyType) = chainDiscovery.ProxyCandidates[i];
                    if (proxyType.TypeKind != TypeKind.Error && !HasPointerParameter(proxyType))
                        (results ??= new List<(SyntaxNode, ImmutableArray<INamedTypeSymbol>)>()).Add((source, ImmutableArray.Create(proxyType)));
                }

                // 3. Legacy recursive mocks: members accessed through a local or field mock variable (direct Mock.Of<T> and .Object chains).
                HashSet<VariableDeclaratorSyntax>? localMocks = null;
                Dictionary<SyntaxNode, ScopeMocks>? scopes = null;

                if (scan.LocalDeclarators is { Count: > 0 } localDeclarators)
                {
                    for (var i = 0; i < localDeclarators.Count; i++)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        var declarator = localDeclarators[i];
                        var init = declarator.Initializer!.Value;
                        if (!MayBeGeneratorCall(init, scan.LocalAliases, globalAliases, generatorMethodNames, generatorTypeNames))
                            continue;

                        semantic ??= GetModel(scan.Tree);
                        var (kind, staticType) = ClassifyDeclarator(
                            declarator,
                            init,
                            semantic,
                            ref typeCache,
                            ref receiverCache,
                            ref memberLocalNames,
                            cancellation);
                        if (kind == GeneratorCallKind.None)
                            continue;

                        (localMocks ??= new HashSet<VariableDeclaratorSyntax>()).Add(declarator);
                        var scope = Scope(declarator, scan.Root);
                        scopes ??= new Dictionary<SyntaxNode, ScopeMocks>();
                        if (!scopes.TryGetValue(scope, out var scopeMocks))
                            scopes.Add(scope, scopeMocks = new ScopeMocks());
                        scopeMocks.Add(declarator.Identifier.ValueText, kind, staticType);
                    }
                }

                if ((localMocks == null || localMocks.Count == 0) && fieldMocks.Count == 0)
                    return results == null ? ImmutableArray<(SyntaxNode, ImmutableArray<INamedTypeSymbol>)>.Empty : results.ToImmutableArray();

                semantic ??= GetModel(scan.Tree);
                var lambdas = new Dictionary<AnonymousFunctionExpressionSyntax, bool>();

                if (fieldMocks.Count == 0)
                {
                    // Only walk the specific member scopes that declare a local mock.
                    foreach (var pair in scopes!)
                    {
                        WalkScope(
                            pair.Key,
                            pair.Value,
                            fieldDirectNames,
                            fieldWrapperNames,
                            fieldMockInfos,
                            localMocks,
                            fieldMocks,
                            semantic,
                            lambdas,
                            ref memberLocalNames,
                            ref results,
                            cancellation);
                    }
                }
                else
                {
                    // Field mocks may be accessed from any scope in the compilation unit.
                    WalkCompilationUnit(
                        scan.Root,
                        scopes,
                        fieldDirectNames,
                        fieldWrapperNames,
                        fieldMockInfos,
                        localMocks,
                        fieldMocks,
                        semantic,
                        lambdas,
                        ref memberLocalNames,
                        ref results,
                        cancellation);
                }

                return results == null ? ImmutableArray<(SyntaxNode, ImmutableArray<INamedTypeSymbol>)>.Empty : results.ToImmutableArray();
            }

            void WalkCompilationUnit(
                CompilationUnitSyntax root,
                Dictionary<SyntaxNode, ScopeMocks>? scopes,
                HashSet<string> fieldDirectNames,
                HashSet<string> fieldWrapperNames,
                Dictionary<string, FieldMockInfo> fieldMockInfos,
                HashSet<VariableDeclaratorSyntax>? localMocks,
                HashSet<VariableDeclaratorSyntax> fieldMocks,
                SemanticModel semantic,
                Dictionary<AnonymousFunctionExpressionSyntax, bool> lambdas,
                ref Dictionary<SyntaxNode, HashSet<string>?>? memberLocalNames,
                ref List<(SyntaxNode Source, ImmutableArray<INamedTypeSymbol> Types)>? results,
                CancellationToken cancellation)
            {
                ScopeMocks? rootScope = null;
                scopes?.TryGetValue(root, out rootScope);
                WalkNode(root, root, rootScope, scopes, fieldDirectNames, fieldWrapperNames, fieldMockInfos, localMocks, fieldMocks, semantic, lambdas, activeLambdaParams: null, ref memberLocalNames, ref results, cancellation);
            }

            void WalkScope(
                SyntaxNode scopeNode,
                ScopeMocks scopeMocks,
                HashSet<string> fieldDirectNames,
                HashSet<string> fieldWrapperNames,
                Dictionary<string, FieldMockInfo> fieldMockInfos,
                HashSet<VariableDeclaratorSyntax>? localMocks,
                HashSet<VariableDeclaratorSyntax> fieldMocks,
                SemanticModel semantic,
                Dictionary<AnonymousFunctionExpressionSyntax, bool> lambdas,
                ref Dictionary<SyntaxNode, HashSet<string>?>? memberLocalNames,
                ref List<(SyntaxNode Source, ImmutableArray<INamedTypeSymbol> Types)>? results,
                CancellationToken cancellation)
            {
                WalkNode(scopeNode, scopeNode, scopeMocks, scopes: null, fieldDirectNames, fieldWrapperNames, fieldMockInfos, localMocks, fieldMocks, semantic, lambdas, activeLambdaParams: null, ref memberLocalNames, ref results, cancellation);
            }

            void WalkNode(
                SyntaxNode current,
                SyntaxNode currentScopeNode,
                ScopeMocks? currentScope,
                Dictionary<SyntaxNode, ScopeMocks>? scopes,
                HashSet<string> fieldDirectNames,
                HashSet<string> fieldWrapperNames,
                Dictionary<string, FieldMockInfo> fieldMockInfos,
                HashSet<VariableDeclaratorSyntax>? localMocks,
                HashSet<VariableDeclaratorSyntax> fieldMocks,
                SemanticModel semantic,
                Dictionary<AnonymousFunctionExpressionSyntax, bool> lambdas,
                List<string>? activeLambdaParams,
                ref Dictionary<SyntaxNode, HashSet<string>?>? memberLocalNames,
                ref List<(SyntaxNode Source, ImmutableArray<INamedTypeSymbol> Types)>? results,
                CancellationToken cancellation)
            {
                cancellation.ThrowIfCancellationRequested();

                if (scopes != null && current is MemberDeclarationSyntax and not GlobalStatementSyntax)
                {
                    currentScopeNode = current;
                    scopes.TryGetValue(current, out currentScope);
                }

                if (current is InvocationExpressionSyntax invocation)
                {
                    if (ReceiverMayBeMock(invocation, currentScope, fieldDirectNames, fieldWrapperNames, activeLambdaParams) &&
                        !TryProcessAccessFast(invocation, currentScopeNode, currentScope, fieldMockInfos, activeLambdaParams, ref memberLocalNames, ref results))
                    {
                        ProcessAccess(invocation, localMocks, fieldMocks, semantic, lambdas, ref results, cancellation);
                    }
                }
                else if (current is MemberAccessExpressionSyntax access &&
                    access.IsKind(SyntaxKind.SimpleMemberAccessExpression) &&
                    !(access.Parent is InvocationExpressionSyntax parentInv && ReferenceEquals(parentInv.Expression, access)))
                {
                    if (ReceiverMayBeMock(access, currentScope, fieldDirectNames, fieldWrapperNames, activeLambdaParams) &&
                        !TryProcessAccessFast(access, currentScopeNode, currentScope, fieldMockInfos, activeLambdaParams, ref memberLocalNames, ref results))
                    {
                        ProcessAccess(access, localMocks, fieldMocks, semantic, lambdas, ref results, cancellation);
                    }
                }

                if (current is AnonymousFunctionExpressionSyntax anonymous)
                {
                    var addedCount = PushLambdaParams(anonymous, ref activeLambdaParams);
                    foreach (var child in current.ChildNodes())
                        WalkNode(child, currentScopeNode, currentScope, scopes, fieldDirectNames, fieldWrapperNames, fieldMockInfos, localMocks, fieldMocks, semantic, lambdas, activeLambdaParams, ref memberLocalNames, ref results, cancellation);
                    if (addedCount > 0)
                        activeLambdaParams!.RemoveRange(activeLambdaParams.Count - addedCount, addedCount);
                    return;
                }

                foreach (var child in current.ChildNodes())
                    WalkNode(child, currentScopeNode, currentScope, scopes, fieldDirectNames, fieldWrapperNames, fieldMockInfos, localMocks, fieldMocks, semantic, lambdas, activeLambdaParams, ref memberLocalNames, ref results, cancellation);
            }

            bool TryProcessAccessFast(
                SyntaxNode node,
                SyntaxNode scopeNode,
                ScopeMocks? scope,
                Dictionary<string, FieldMockInfo> fieldMockInfos,
                List<string>? activeLambdaParams,
                ref Dictionary<SyntaxNode, HashSet<string>?>? memberLocalNames,
                ref List<(SyntaxNode Source, ImmutableArray<INamedTypeSymbol> Types)>? results)
            {
                // Decompose node into a pure root -> .Member / .Method(args) chain.
                var steps = new List<ChainStep>(4);
                var cursor = (ExpressionSyntax)node;
                string? rootName = null;
                var isThisField = false;

                while (true)
                {
                    switch (cursor)
                    {
                        case InvocationExpressionSyntax inv when inv.Expression is MemberAccessExpressionSyntax invMa &&
                            invMa.IsKind(SyntaxKind.SimpleMemberAccessExpression) &&
                            invMa.Name is IdentifierNameSyntax invName:
                            steps.Add(new ChainStep(invName.Identifier.ValueText, isInvocation: true, inv.ArgumentList.Arguments.Count));
                            cursor = invMa.Expression;
                            break;

                        case MemberAccessExpressionSyntax ma when ma.IsKind(SyntaxKind.SimpleMemberAccessExpression) &&
                            ma.Name is IdentifierNameSyntax maName:
                            if (ma.Expression is ThisExpressionSyntax)
                            {
                                rootName = maName.Identifier.ValueText;
                                isThisField = true;
                                goto RootFound;
                            }

                            steps.Add(new ChainStep(maName.Identifier.ValueText, isInvocation: false, argumentCount: 0));
                            cursor = ma.Expression;
                            break;

                        case ParenthesizedExpressionSyntax paren:
                            cursor = paren.Expression;
                            break;

                        case PostfixUnaryExpressionSyntax postfix when postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression):
                            cursor = postfix.Operand;
                            break;

                        case IdentifierNameSyntax id:
                            rootName = id.Identifier.ValueText;
                            goto RootFound;

                        default:
                            return false;
                    }
                }

            RootFound:
                if (rootName == null || steps.Count == 0)
                    return false;

                if (!isThisField && activeLambdaParams != null)
                {
                    for (var i = 0; i < activeLambdaParams.Count; i++)
                    {
                        if (activeLambdaParams[i] == rootName)
                            return false;
                    }
                }

                INamedTypeSymbol? currentType = null;
                if (!isThisField && scope?.LocalTypes != null && scope.LocalTypes.TryGetValue(rootName, out var localType))
                {
                    if (localType == null)
                        return false;

                    scope.ScopeNameCounts ??= CollectScopeNameCounts(scopeNode);
                    if (!scope.ScopeNameCounts.TryGetValue(rootName, out var count) || count != 1)
                        return false;

                    currentType = localType;
                }
                else if (fieldMockInfos.TryGetValue(rootName, out var fieldInfo) &&
                    fieldInfo.IsUnique &&
                    fieldInfo.StaticType != null &&
                    fieldInfo.DeclaringType != null &&
                    IsInsideNode(node, fieldInfo.DeclaringType))
                {
                    if (!isThisField && IsNameShadowed(rootName, scopeNode, ref memberLocalNames))
                        return false;

                    currentType = fieldInfo.StaticType;
                }

                if (currentType == null)
                    return false;

                // Walk from the root outward (steps were pushed outer-to-inner).
                for (var i = steps.Count - 1; i >= 0; i--)
                {
                    var step = steps[i];
                    var isLast = i == 0;

                    if (IsMockWrapperType(currentType))
                    {
                        if (!step.IsInvocation && step.Name == "Object")
                        {
                            if (isLast)
                                return true;

                            currentType = currentType.TypeArguments[0] as INamedTypeSymbol;
                            if (currentType == null)
                                return false;
                            continue;
                        }

                        return false;
                    }

                    if (!step.IsInvocation)
                    {
                        if (!TryFindSingleProperty(currentType, step.Name, out var prop))
                            return false;

                        if (isLast)
                        {
                            if (!SymbolEqualityComparer.Default.Equals(prop.ContainingModule, MoqModule) &&
                                !SymbolEqualityComparer.Default.Equals(prop.ContainingModule, SdkModule) &&
                                !prop.IsStatic && !prop.IsSealed &&
                                (prop.IsAbstract || prop.IsVirtual || prop.IsOverride) &&
                                prop.Type is INamedTypeSymbol ret && ret.CanBeIntercepted())
                            {
                                (results ??= new List<(SyntaxNode, ImmutableArray<INamedTypeSymbol>)>()).Add((node, ImmutableArray.Create(ret)));
                            }

                            return true;
                        }

                        if (prop.Type is INamedTypeSymbol nextType)
                        {
                            currentType = nextType;
                            continue;
                        }

                        return prop.Type is IArrayTypeSymbol;
                    }
                    else
                    {
                        if (!TryFindMatchingMethods(currentType, step.Name, step.ArgumentCount, out var single, out var anyInterceptable))
                            return false;

                        if (single != null)
                        {
                            if (isLast)
                            {
                                if (!SymbolEqualityComparer.Default.Equals(single.ContainingModule, MoqModule) &&
                                    !SymbolEqualityComparer.Default.Equals(single.ContainingModule, SdkModule) &&
                                    !single.IsStatic && !single.IsSealed &&
                                    (single.IsAbstract || single.IsVirtual || single.IsOverride) &&
                                    !single.IsExtensionMethod && !single.ReturnsVoid &&
                                    single.ReturnType is INamedTypeSymbol ret && ret.CanBeIntercepted())
                                {
                                    (results ??= new List<(SyntaxNode, ImmutableArray<INamedTypeSymbol>)>()).Add((node, ImmutableArray.Create(ret)));
                                }

                                return true;
                            }

                            if (single.ReturnType is INamedTypeSymbol nextType)
                            {
                                currentType = nextType;
                                continue;
                            }

                            return false;
                        }

                        // Multiple matching overloads: if this is the final step and none returns an interceptable type, we are done.
                        if (isLast && !anyInterceptable)
                            return true;

                        return false;
                    }
                }

                return false;
            }

            static bool IsInsideNode(SyntaxNode node, SyntaxNode container)
            {
                for (var cur = node.Parent; cur != null; cur = cur.Parent)
                {
                    if (ReferenceEquals(cur, container))
                        return true;
                }

                return false;
            }

            static bool TryFindSingleProperty(INamedTypeSymbol type, string name, out IPropertySymbol property)
            {
                property = null!;
                if (type.TypeKind == TypeKind.Interface)
                {
                    var ownMembers = type.GetMembers(name);
                    if (ownMembers.Length > 0)
                        return TryGetDeclaredProperty(ownMembers, out property);

                    IPropertySymbol? found = null;
                    var interfaces = type.AllInterfaces;
                    for (var i = 0; i < interfaces.Length; i++)
                    {
                        var members = interfaces[i].GetMembers(name);
                        for (var m = 0; m < members.Length; m++)
                        {
                            var member = members[m];
                            if (member.IsStatic || member.DeclaredAccessibility == Accessibility.Private)
                                continue;
                            if (member is not IPropertySymbol p)
                                return false;
                            if (found != null && !SymbolEqualityComparer.Default.Equals(found, p))
                                return false;
                            found = p;
                        }
                    }

                    if (found != null)
                    {
                        property = found;
                        return true;
                    }

                    return false;
                }

                for (var cur = type; cur != null; cur = cur.BaseType)
                {
                    var members = cur.GetMembers(name);
                    var sawNonStatic = false;
                    IPropertySymbol? found = null;
                    for (var m = 0; m < members.Length; m++)
                    {
                        var member = members[m];
                        if (member.IsStatic || member.DeclaredAccessibility == Accessibility.Private)
                            continue;
                        sawNonStatic = true;
                        if (member is not IPropertySymbol p || found != null)
                            return false;
                        found = p;
                    }

                    if (sawNonStatic)
                    {
                        if (found != null)
                        {
                            property = found;
                            return true;
                        }

                        return false;
                    }
                }

                return false;
            }

            static bool TryGetDeclaredProperty(ImmutableArray<ISymbol> members, out IPropertySymbol property)
            {
                property = null!;
                IPropertySymbol? found = null;
                for (var m = 0; m < members.Length; m++)
                {
                    var member = members[m];
                    if (member.IsStatic || member.DeclaredAccessibility == Accessibility.Private)
                        continue;
                    if (member is not IPropertySymbol p || found != null)
                        return false;
                    found = p;
                }

                if (found != null)
                {
                    property = found;
                    return true;
                }

                return false;
            }

            static bool TryFindMatchingMethods(
                INamedTypeSymbol type,
                string name,
                int argCount,
                out IMethodSymbol? single,
                out bool anyInterceptable)
            {
                single = null;
                anyInterceptable = false;
                var matchCount = 0;

                void InspectType(INamedTypeSymbol target, ref int count, ref IMethodSymbol? first, ref bool interceptable, ref bool bail)
                {
                    var members = target.GetMembers(name);
                    for (var m = 0; m < members.Length; m++)
                    {
                        var member = members[m];
                        if (member.IsStatic || member.DeclaredAccessibility == Accessibility.Private)
                            continue;

                        if (member is not IMethodSymbol method)
                        {
                            // A property/field of the same name (e.g. delegate-valued property) requires fallback.
                            bail = true;
                            return;
                        }

                        if (method.MethodKind != MethodKind.Ordinary)
                        {
                            bail = true;
                            return;
                        }

                        if (method.TypeParameters.Length > 0)
                        {
                            bail = true;
                            return;
                        }

                        var range = GetArityRange(method.Parameters);
                        if (!range.Accepts(argCount))
                            continue;

                        count++;
                        if (count == 1)
                            first = method;

                        if (!method.ReturnsVoid &&
                            method.ReturnType is INamedTypeSymbol ret &&
                            ret.CanBeIntercepted())
                        {
                            interceptable = true;
                        }
                    }
                }

                var bail = false;
                if (type.TypeKind == TypeKind.Interface)
                {
                    InspectType(type, ref matchCount, ref single, ref anyInterceptable, ref bail);
                    if (bail)
                        return false;

                    var interfaces = type.AllInterfaces;
                    for (var i = 0; i < interfaces.Length; i++)
                    {
                        InspectType(interfaces[i], ref matchCount, ref single, ref anyInterceptable, ref bail);
                        if (bail)
                            return false;
                    }
                }
                else
                {
                    for (var cur = type; cur != null; cur = cur.BaseType)
                    {
                        InspectType(cur, ref matchCount, ref single, ref anyInterceptable, ref bail);
                        if (bail)
                            return false;
                    }
                }

                if (matchCount == 0)
                    return false;

                if (matchCount > 1)
                    single = null;

                return true;
            }

            static int PushLambdaParams(AnonymousFunctionExpressionSyntax anonymous, ref List<string>? activeLambdaParams)
            {
                switch (anonymous)
                {
                    case SimpleLambdaExpressionSyntax simple:
                        (activeLambdaParams ??= new List<string>(2)).Add(simple.Parameter.Identifier.ValueText);
                        return 1;
                    case ParenthesizedLambdaExpressionSyntax parenthesized when parenthesized.ParameterList.Parameters.Count > 0:
                        activeLambdaParams ??= new List<string>(parenthesized.ParameterList.Parameters.Count);
                        foreach (var p in parenthesized.ParameterList.Parameters)
                            activeLambdaParams.Add(p.Identifier.ValueText);
                        return parenthesized.ParameterList.Parameters.Count;
                    case AnonymousMethodExpressionSyntax { ParameterList.Parameters.Count: > 0 } method:
                        activeLambdaParams ??= new List<string>(method.ParameterList.Parameters.Count);
                        foreach (var p in method.ParameterList.Parameters)
                            activeLambdaParams.Add(p.Identifier.ValueText);
                        return method.ParameterList.Parameters.Count;
                    default:
                        return 0;
                }
            }

            static bool ReceiverMayBeMock(
                SyntaxNode node,
                ScopeMocks? scope,
                HashSet<string> fieldDirectNames,
                HashSet<string> fieldWrapperNames,
                List<string>? activeLambdaParams)
            {
                ExpressionSyntax receiver;
                if (node is MemberAccessExpressionSyntax ma)
                    receiver = ma.Expression;
                else if (node is InvocationExpressionSyntax inv)
                    receiver = inv.Expression is MemberAccessExpressionSyntax invMa ? invMa.Expression : inv.Expression;
                else
                    return false;

                if (receiver is PredefinedTypeSyntax)
                    return false;

                // Fast path: direct identifier receiver (e.g. list.Add(...), p.Child, m.Handle(...), Assert.Equal(...)).
                if (receiver is IdentifierNameSyntax id)
                {
                    var name = id.Identifier.ValueText;
                    return IsDirectOrLambdaName(name, scope, fieldDirectNames, activeLambdaParams);
                }

                // If the chain starts directly at a Mock<T>/IMock<T> wrapper variable (e.g. m.Process(...).Returns(...)),
                // it can only reach intercepted members of T after traversing `.Object`.
                var root = UnwrapReceiverRoot(receiver);
                if (root is IdentifierNameSyntax rootId)
                {
                    var rootName = rootId.Identifier.ValueText;
                    if (!IsDirectOrLambdaName(rootName, scope, fieldDirectNames, activeLambdaParams) &&
                        IsWrapperName(rootName, scope, fieldWrapperNames))
                    {
                        return ContainsObjectAccess(receiver);
                    }
                }
                else if (root is MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name: IdentifierNameSyntax thisId })
                {
                    var rootName = thisId.Identifier.ValueText;
                    if (!fieldDirectNames.Contains(rootName) && fieldWrapperNames.Contains(rootName))
                        return ContainsObjectAccess(receiver);
                }

                return ExpressionMentionsMock(receiver, scope, fieldDirectNames, fieldWrapperNames, activeLambdaParams);
            }

            static bool IsDirectOrLambdaName(
                string name,
                ScopeMocks? scope,
                HashSet<string> fieldDirectNames,
                List<string>? activeLambdaParams)
            {
                if (scope?.DirectNames != null && scope.DirectNames.Contains(name))
                    return true;
                if (fieldDirectNames.Count > 0 && fieldDirectNames.Contains(name))
                    return true;
                if (activeLambdaParams != null)
                {
                    for (var i = 0; i < activeLambdaParams.Count; i++)
                    {
                        if (activeLambdaParams[i] == name)
                            return true;
                    }
                }

                return false;
            }

            static bool IsWrapperName(string name, ScopeMocks? scope, HashSet<string> fieldWrapperNames)
                => (scope?.WrapperNames != null && scope.WrapperNames.Contains(name)) ||
                   (fieldWrapperNames.Count > 0 && fieldWrapperNames.Contains(name));

            static ExpressionSyntax UnwrapReceiverRoot(ExpressionSyntax expr)
            {
                while (true)
                {
                    switch (expr)
                    {
                        case MemberAccessExpressionSyntax ma when ma.Expression is not ThisExpressionSyntax:
                            expr = ma.Expression;
                            break;
                        case InvocationExpressionSyntax inv:
                            expr = inv.Expression;
                            break;
                        case ParenthesizedExpressionSyntax paren:
                            expr = paren.Expression;
                            break;
                        case PostfixUnaryExpressionSyntax postfix when postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression):
                            expr = postfix.Operand;
                            break;
                        default:
                            return expr;
                    }
                }
            }

            static bool ContainsObjectAccess(SyntaxNode node)
            {
                if (node is AnonymousFunctionExpressionSyntax)
                    return false;
                if (node is MemberAccessExpressionSyntax ma && ma.Name.Identifier.ValueText == "Object")
                    return true;

                foreach (var child in node.ChildNodes())
                {
                    if (ContainsObjectAccess(child))
                        return true;
                }

                return false;
            }

            static bool ExpressionMentionsMock(
                SyntaxNode node,
                ScopeMocks? scope,
                HashSet<string> fieldDirectNames,
                HashSet<string> fieldWrapperNames,
                List<string>? activeLambdaParams)
            {
                // Do not descend into lambdas nested inside receiver arguments (e.g. Setup(() => mock.Bar).Returns(...)):
                // those lambdas are evaluated as arguments to Setup, not receivers of Returns.
                if (node is AnonymousFunctionExpressionSyntax)
                    return false;

                if (node is IdentifierNameSyntax id)
                {
                    var name = id.Identifier.ValueText;
                    return IsDirectOrLambdaName(name, scope, fieldDirectNames, activeLambdaParams) ||
                        IsWrapperName(name, scope, fieldWrapperNames);
                }

                foreach (var child in node.ChildNodes())
                {
                    if (ExpressionMentionsMock(child, scope, fieldDirectNames, fieldWrapperNames, activeLambdaParams))
                        return true;
                }

                return false;
            }

            void ProcessAccess(
                SyntaxNode node,
                HashSet<VariableDeclaratorSyntax>? localMocks,
                HashSet<VariableDeclaratorSyntax> fieldMocks,
                SemanticModel semantic,
                Dictionary<AnonymousFunctionExpressionSyntax, bool> lambdas,
                ref List<(SyntaxNode Source, ImmutableArray<INamedTypeSymbol> Types)>? results,
                CancellationToken cancellation)
            {
                var symbol = semantic.GetSymbolInfo(node, cancellation).Symbol;
                if (symbol == null)
                    return;

                // When invoking a property that returns a delegate (e.g. mock.CallbackProp()),
                // also inspect the property access expression itself so the delegate type is mocked.
                if (symbol is IMethodSymbol { MethodKind: MethodKind.DelegateInvoke } &&
                    node is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax delegateProp } &&
                    delegateProp.IsKind(SyntaxKind.SimpleMemberAccessExpression))
                {
                    ProcessAccess(delegateProp, localMocks, fieldMocks, semantic, lambdas, ref results, cancellation);
                }

                if (SymbolEqualityComparer.Default.Equals(symbol.ContainingModule, MoqModule) ||
                    SymbolEqualityComparer.Default.Equals(symbol.ContainingModule, SdkModule))
                    return;

                // We only process recursive property and method accesses.
                if (symbol.Kind != SymbolKind.Property &&
                    symbol.Kind != SymbolKind.Method)
                    return;

                // Only intercepted members can return recursive mocks.
                if (symbol.IsStatic || symbol.IsSealed ||
                    !(symbol.IsAbstract || symbol.IsVirtual || symbol.IsOverride))
                    return;

                var methodSymbol = symbol as IMethodSymbol;
                var propertySymbol = symbol as IPropertySymbol;

                // Extension methods and void methods can't result in a recursive mock.
                if (methodSymbol?.IsExtensionMethod == true ||
                    methodSymbol?.ReturnsVoid == true)
                    return;

                // Arrays and type parameters are not named types, and cannot be mocked either.
                if ((methodSymbol?.ReturnType ?? propertySymbol?.Type) is not INamedTypeSymbol type ||
                    !type.CanBeIntercepted())
                    return;

                // The data flow analysis is by far the most expensive check, so it runs last.
                if (!IsMockAccess(semantic, node, localMocks, fieldMocks, lambdas, cancellation))
                    return;

                (results ??= new List<(SyntaxNode, ImmutableArray<INamedTypeSymbol>)>()).Add((node, ImmutableArray.Create(type)));
            }

            static bool IsMock(
                ISymbol symbol,
                HashSet<VariableDeclaratorSyntax>? localMocks,
                HashSet<VariableDeclaratorSyntax> fieldMocks,
                CancellationToken cancellation)
                => symbol.DeclaringSyntaxReferences.Length == 1 &&
                   symbol.DeclaringSyntaxReferences[0].GetSyntax(cancellation) is VariableDeclaratorSyntax variable &&
                   ((localMocks != null && localMocks.Contains(variable)) || fieldMocks.Contains(variable));

            static bool IsMockFlow(
                SemanticModel semantic,
                SyntaxNode region,
                HashSet<VariableDeclaratorSyntax>? localMocks,
                HashSet<VariableDeclaratorSyntax> fieldMocks,
                CancellationToken cancellation)
            {
                var flow = semantic.AnalyzeDataFlow(region);
                return flow.DataFlowsIn.Length == 1 && IsMock(flow.DataFlowsIn[0], localMocks, fieldMocks, cancellation) ||
                    flow.ReadOutside.Length == 1 && IsMock(flow.ReadOutside[0], localMocks, fieldMocks, cancellation);
            }

            // There are two possible flows:
            // mock.Prop.Method().Returns(...): this is recursive "normal" flow In
            // mock.Setup(x => x.Prop.Method()).Returns(...):
            //      this is a recursive "read outside" flow: the flow into the recursive expression
            //      is actually the lambda parameter, not useful. But the "read outside" is the actual
            //      mock variable where the Setup is being performed, which is what we need.
            // Roslyn 4.x does not report a data flow for a method-group receiver
            // (mock.GetBar()), so also walk to the root identifier and to an enclosing lambda.
            static bool IsMockAccess(
                SemanticModel semantic,
                SyntaxNode node,
                HashSet<VariableDeclaratorSyntax>? localMocks,
                HashSet<VariableDeclaratorSyntax> fieldMocks,
                Dictionary<AnonymousFunctionExpressionSyntax, bool> lambdas,
                CancellationToken cancellation)
            {
                if (semantic.GetSymbolInfo(Root(node), cancellation).Symbol is ISymbol root &&
                    IsMock(root, localMocks, fieldMocks, cancellation))
                    return true;

                if (IsMockFlow(semantic, node, localMocks, fieldMocks, cancellation))
                    return true;

                for (var ancestor = node.Parent; ancestor != null; ancestor = ancestor.Parent)
                {
                    if (ancestor is not AnonymousFunctionExpressionSyntax lambda)
                        continue;

                    if (!lambdas.TryGetValue(lambda, out var flows))
                        lambdas.Add(lambda, flows = IsMockFlow(semantic, lambda, localMocks, fieldMocks, cancellation));

                    if (flows)
                        return true;
                }

                return false;
            }

            /// <summary>
            /// The member whose locals the node can access. Top-level statements share theirs,
            /// so their scope is the whole compilation unit.
            /// </summary>
            static SyntaxNode Scope(SyntaxNode node, CompilationUnitSyntax unit)
                => node.FirstAncestorOrSelf<MemberDeclarationSyntax>() is { } member and not GlobalStatementSyntax
                    ? member
                    : unit;

            /// <summary>
            /// The expression where a chain of member accesses and invocations starts,
            /// such as <c>mock</c> in <c>mock.Bar.GetBaz()</c>.
            /// </summary>
            static SyntaxNode Root(SyntaxNode node)
            {
                while (true)
                {
                    var next = node switch
                    {
                        InvocationExpressionSyntax invocation => invocation.Expression,
                        MemberAccessExpressionSyntax access => access.Expression,
                        ParenthesizedExpressionSyntax parenthesized => parenthesized.Expression,
                        _ => null
                    };
                    if (next == null)
                        return node;

                    node = next;
                }
            }
        }

        /// <summary>
        /// Collects the types to mock that generator method invocations do not name: those created
        /// with <c>new Mock&lt;T&gt;()</c>, and those returned by the members accessed through a mock.
        /// </summary>
        sealed class MockCandidatesProvider : IStuntCandidatesProvider
        {
            readonly Type generatorAttribute;
            readonly ConditionalWeakTable<Compilation, CompilationState> states = new();

            public MockCandidatesProvider(Type generatorAttribute) => this.generatorAttribute = generatorAttribute;

            public bool IsCandidate(SyntaxNode node) => node is CompilationUnitSyntax;

            public IEnumerable<(SyntaxNode Source, ImmutableArray<INamedTypeSymbol> Types)> GetCandidates(SyntaxNode node, ProcessorContext context)
            {
                if (node is not CompilationUnitSyntax unit)
                    return ImmutableArray<(SyntaxNode, ImmutableArray<INamedTypeSymbol>)>.Empty;

                var state = states.GetValue(context.Compilation, compilation => new CompilationState(compilation, generatorAttribute));
                return state.GetCandidates(unit, context.CancellationToken);
            }
        }
    }
}
