using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Moq.Processors;
using Moq.Sdk;
using Stunts;
using Stunts.CodeAnalysis;
using Stunts.Processors;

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
                .WithProcessor(new DefaultImports(typeof(IMocked).Namespace, typeof(LazyInitializer).Namespace))
                .WithProcessor(new CSharpMocked())
                .WithCandidateProvider(new MockCandidatesProvider(typeof(MockGeneratorAttribute)));
        }

        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            context.RegisterSourceOutput(
                context.AnalyzerConfigOptionsProvider,
                static (_, options) => options.CheckDebugger(nameof(MockGenerator)));

            generator.Initialize(context);
        }

        /// <summary>
        /// Per-compilation state shared across syntax trees: one <see cref="SemanticModel"/> per tree,
        /// resolved metadata symbols, global using aliases, and field-level mock declarators.
        /// </summary>
        sealed class CompilationState
        {
            readonly object sync = new();
            readonly Compilation compilation;
            readonly Dictionary<SyntaxTree, SemanticModel> models = new();
            bool scanned;
            HashSet<string>? globalAliases;
            HashSet<VariableDeclaratorSyntax>? fieldMocks;
            HashSet<string>? fieldNames;

            public CompilationState(Compilation compilation, Type generatorAttribute)
            {
                this.compilation = compilation;
                GeneratorAttribute = compilation.GetTypeByMetadataName(generatorAttribute.FullName!);
                MoqModule = compilation.GetTypeByMetadataName("Moq.IMock")?.ContainingModule;
                SdkModule = compilation.GetTypeByMetadataName(typeof(IMockRuntime).FullName!)?.ContainingModule;
            }

            public INamedTypeSymbol? GeneratorAttribute { get; }

            public IModuleSymbol? MoqModule { get; }

            public IModuleSymbol? SdkModule { get; }

            public SemanticModel GetModel(SyntaxTree tree)
            {
                lock (sync)
                {
                    if (!models.TryGetValue(tree, out var model))
                        models.Add(tree, model = compilation.GetSemanticModel(tree));

                    return model;
                }
            }

            public (HashSet<string> GlobalAliases, HashSet<VariableDeclaratorSyntax> FieldMocks, HashSet<string> FieldNames) GetCrossFileInfo(CancellationToken cancellation)
            {
                lock (sync)
                {
                    if (scanned)
                        return (globalAliases!, fieldMocks!, fieldNames!);

                    var aliases = new HashSet<string>(StringComparer.Ordinal);
                    var mocks = new HashSet<VariableDeclaratorSyntax>();
                    var names = new HashSet<string>(StringComparer.Ordinal);

                    foreach (var tree in compilation.SyntaxTrees)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (tree.GetRoot(cancellation) is not CompilationUnitSyntax root)
                            continue;

                        foreach (var directive in root.Usings)
                        {
                            if (directive.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword) &&
                                directive.Alias?.Name.Identifier.ValueText is { } alias)
                            {
                                aliases.Add(alias);
                            }
                        }

                        ScanFieldMocks(root.Members, mocks, names, cancellation);
                    }

                    globalAliases = aliases;
                    fieldMocks = mocks;
                    fieldNames = names;
                    scanned = true;
                    return (aliases, mocks, names);
                }
            }

            public bool IsGeneratorCall(ExpressionSyntax expression, CancellationToken cancellation) =>
                GeneratorAttribute != null &&
                expression is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax &&
                GetModel(expression.SyntaxTree).GetSymbolInfo(expression, cancellation).Symbol is IMethodSymbol method &&
                (method.GetAttributes().Concat(method.MethodKind == MethodKind.Constructor ? method.ContainingType.OriginalDefinition.GetAttributes() : ImmutableArray<AttributeData>.Empty)
                    .Any(attr => SymbolEqualityComparer.Default.Equals(attr.AttributeClass, GeneratorAttribute)) ||
                 expression is InvocationExpressionSyntax { ArgumentList.Arguments.Count: 1 } invocation && IsGeneratorCall(invocation.ArgumentList.Arguments[0].Expression, cancellation));

            void ScanFieldMocks(SyntaxList<MemberDeclarationSyntax> members, HashSet<VariableDeclaratorSyntax> mocks, HashSet<string> names, CancellationToken cancellation)
            {
                foreach (var member in members)
                {
                    switch (member)
                    {
                        case BaseNamespaceDeclarationSyntax ns:
                            ScanFieldMocks(ns.Members, mocks, names, cancellation);
                            break;
                        case TypeDeclarationSyntax type:
                            ScanFieldMocks(type.Members, mocks, names, cancellation);
                            break;
                        case BaseFieldDeclarationSyntax field:
                            foreach (var declarator in field.Declaration.Variables)
                            {
                                if (declarator.Initializer?.Value is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax &&
                                    IsGeneratorCall(declarator.Initializer.Value, cancellation))
                                {
                                    mocks.Add(declarator);
                                    names.Add(declarator.Identifier.ValueText);
                                }
                            }

                            break;
                    }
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
                    return Enumerable.Empty<(SyntaxNode, ImmutableArray<INamedTypeSymbol>)>();

                var state = states.GetValue(context.Compilation, compilation => new CompilationState(compilation, generatorAttribute));
                if (state.GeneratorAttribute is not INamedTypeSymbol generatorAttr)
                    return Enumerable.Empty<(SyntaxNode, ImmutableArray<INamedTypeSymbol>)>();

                return GetFileCandidates(unit, state, generatorAttr, context.CancellationToken);
            }

            static IEnumerable<(SyntaxNode Source, ImmutableArray<INamedTypeSymbol> Types)> GetFileCandidates(
                CompilationUnitSyntax unit,
                CompilationState state,
                INamedTypeSymbol generatorAttr,
                CancellationToken cancellation)
            {
                var creations = new List<BaseObjectCreationExpressionSyntax>();
                var localAliases = new HashSet<string>(StringComparer.Ordinal);
                var localDeclarators = new List<VariableDeclaratorSyntax>();
                var accesses = new List<SyntaxNode>();

                foreach (var descendant in unit.DescendantNodes())
                {
                    switch (descendant)
                    {
                        case BaseObjectCreationExpressionSyntax creation:
                            creations.Add(creation);
                            break;
                        case InvocationExpressionSyntax:
                        case MemberAccessExpressionSyntax when descendant.IsKind(SyntaxKind.SimpleMemberAccessExpression):
                            accesses.Add(descendant);
                            break;
                        case VariableDeclaratorSyntax { Initializer.Value: InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax } declarator
                            when declarator.Parent?.Parent is not BaseFieldDeclarationSyntax:
                            localDeclarators.Add(declarator);
                            break;
                        case UsingDirectiveSyntax { Alias.Name.Identifier.ValueText: var alias }:
                            localAliases.Add(alias);
                            break;
                    }
                }

                var (globalAliases, fieldMocks, fieldNames) = state.GetCrossFileInfo(cancellation);

                foreach (var candidate in GetCreatedMocks(unit, creations, localAliases, globalAliases, state, generatorAttr, cancellation))
                    yield return candidate;

                foreach (var candidate in GetRecursiveMocks(unit, localDeclarators, accesses, fieldMocks, fieldNames, state, cancellation))
                    yield return candidate;
            }

            /// <summary>
            /// Object creations, like <c>new Mock&lt;T, T1&gt;()</c>, whose constructor or created type
            /// is annotated with [MockGenerator], mock the type arguments of the created type.
            /// </summary>
            static IEnumerable<(SyntaxNode Source, ImmutableArray<INamedTypeSymbol> Types)> GetCreatedMocks(
                CompilationUnitSyntax unit,
                List<BaseObjectCreationExpressionSyntax> creations,
                HashSet<string> localAliases,
                HashSet<string> globalAliases,
                CompilationState state,
                INamedTypeSymbol generatorAttr,
                CancellationToken cancellation)
            {
                if (creations.Count == 0)
                    yield break;

                SemanticModel? model = null;
                foreach (var creation in creations)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (!MayCreateGeneric(creation, localAliases, globalAliases))
                        continue;

                    model ??= state.GetModel(unit.SyntaxTree);
                    if (model.GetSymbolInfo(creation, cancellation).Symbol is not IMethodSymbol { MethodKind: MethodKind.Constructor } ctor ||
                        ctor.ContainingType.TypeArguments.IsEmpty ||
                        !ctor.OriginalDefinition.GetAttributes().Concat(ctor.ContainingType.OriginalDefinition.GetAttributes())
                            .Any(attr => SymbolEqualityComparer.Default.Equals(attr.AttributeClass, generatorAttr)))
                        continue;

                    var types = ctor.ContainingType.TypeArguments.OfType<INamedTypeSymbol>().ToImmutableArray();
                    // Open generic or unmockable types are flagged by the corresponding analyzer.
                    if (types.Length != ctor.ContainingType.TypeArguments.Length ||
                        types.Any(type => type.TypeKind == TypeKind.Error || type.GetMembers().OfType<IMethodSymbol>()
                            .SelectMany(method => method.Parameters).Any(parameter => parameter.Type.Kind == SymbolKind.PointerType)))
                        continue;

                    yield return (creation, types);
                }
            }

            // A mock is a constructed generic type. A plain name can only create one through a using alias,
            // so the other creations are never bound.
            static bool MayCreateGeneric(BaseObjectCreationExpressionSyntax creation, HashSet<string> localAliases, HashSet<string> globalAliases)
                => creation is not ObjectCreationExpressionSyntax { Type: var type } || type switch
                {
                    IdentifierNameSyntax name => localAliases.Contains(name.Identifier.ValueText) || globalAliases.Contains(name.Identifier.ValueText),
                    QualifiedNameSyntax { Right: IdentifierNameSyntax } => false,
                    AliasQualifiedNameSyntax { Name: IdentifierNameSyntax } => false,
                    PredefinedTypeSyntax => false,
                    _ => true,
                };

            /// <summary>
            /// The members accessed through a mock, such as <c>mock.Bar.Baz</c>, return a mock too.
            /// </summary>
            static IEnumerable<(SyntaxNode Source, ImmutableArray<INamedTypeSymbol> Types)> GetRecursiveMocks(
                CompilationUnitSyntax unit,
                List<VariableDeclaratorSyntax> localDeclarators,
                List<SyntaxNode> accesses,
                HashSet<VariableDeclaratorSyntax> fieldMocks,
                HashSet<string> fieldNames,
                CompilationState state,
                CancellationToken cancellation)
            {
                if (accesses.Count == 0)
                    yield break;

                // The variables initialized from a generator call are the mocks. Only the members that
                // declare one as a local, and the accesses that start at a field holding one, can
                // reach a mock, so everything else is skipped before it is bound.
                var localMocks = new HashSet<VariableDeclaratorSyntax>();
                var scopes = new HashSet<SyntaxNode>();
                foreach (var declarator in localDeclarators)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (!state.IsGeneratorCall(declarator.Initializer!.Value, cancellation))
                        continue;

                    localMocks.Add(declarator);
                    scopes.Add(Scope(declarator, unit));
                }

                if (localMocks.Count == 0 && fieldMocks.Count == 0)
                    yield break;

                bool IsMock(ISymbol symbol) =>
                    symbol.DeclaringSyntaxReferences.Length == 1 &&
                    symbol.DeclaringSyntaxReferences[0].GetSyntax(cancellation) is VariableDeclaratorSyntax variable &&
                    (localMocks.Contains(variable) || fieldMocks.Contains(variable));

                bool IsMockFlow(SemanticModel semantic, SyntaxNode region)
                {
                    var flow = semantic.AnalyzeDataFlow(region);
                    return flow.DataFlowsIn.Length == 1 && IsMock(flow.DataFlowsIn[0]) ||
                        flow.ReadOutside.Length == 1 && IsMock(flow.ReadOutside[0]);
                }

                var lambdas = new Dictionary<AnonymousFunctionExpressionSyntax, bool>();

                // There are two possible flows:
                // mock.Prop.Method().Returns(...): this is recursive "normal" flow In
                // mock.Setup(x => x.Prop.Method()).Returns(...):
                //      this is a recursive "read outside" flow: the flow into the recursive expression
                //      is actually the lambda parameter, not useful. But the "read outside" is the actual
                //      mock variable where the Setup is being performed, which is what we need.
                // Roslyn 4.x does not report a data flow for a method-group receiver
                // (mock.GetBar()), so also walk to the root identifier and to an enclosing lambda.
                bool IsMockAccess(SemanticModel semantic, SyntaxNode node)
                {
                    if (semantic.GetSymbolInfo(Root(node), cancellation).Symbol is ISymbol root && IsMock(root))
                        return true;

                    if (IsMockFlow(semantic, node))
                        return true;

                    foreach (var lambda in node.Ancestors().OfType<AnonymousFunctionExpressionSyntax>())
                    {
                        if (!lambdas.TryGetValue(lambda, out var flows))
                            lambdas.Add(lambda, flows = IsMockFlow(semantic, lambda));

                        if (flows)
                            return true;
                    }

                    return false;
                }

                var moqmodule = state.MoqModule;
                var sdkmodule = state.SdkModule;
                SemanticModel? semantic = null;

                foreach (var node in accesses)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (!scopes.Contains(Scope(node, unit)) &&
                        !(fieldNames.Count > 0 && Root(node).DescendantTokens().Any(token => token.IsKind(SyntaxKind.IdentifierToken) && fieldNames.Contains(token.ValueText))))
                        continue;

                    semantic ??= state.GetModel(unit.SyntaxTree);
                    var symbol = semantic.GetSymbolInfo(node, cancellation).Symbol;
                    // TODO: see if we need to consider symbol.CandidateSymbols too
                    if (symbol == null ||
                        SymbolEqualityComparer.Default.Equals(symbol.ContainingModule, moqmodule) ||
                        SymbolEqualityComparer.Default.Equals(symbol.ContainingModule, sdkmodule))
                        continue;

                    // We only process recursive property and method accesses
                    if (symbol.Kind != SymbolKind.Property &&
                        symbol.Kind != SymbolKind.Method)
                        continue;

                    // Only intercepted members can return recursive mocks
                    if (symbol.IsStatic || symbol.IsSealed ||
                        !(symbol.IsAbstract || symbol.IsVirtual || symbol.IsOverride))
                        continue;

                    var methodSymbol = symbol as IMethodSymbol;
                    var propertySymbol = symbol as IPropertySymbol;

                    // Extension methods are not considered for mocking
                    if (methodSymbol?.IsExtensionMethod == true ||
                        // void methods can't result in a recursive mock either
                        methodSymbol?.ReturnsVoid == true)
                        continue;

                    // Arrays and type parameters are not named types, and cannot be mocked either.
                    if ((methodSymbol?.ReturnType ?? propertySymbol?.Type) is not INamedTypeSymbol type ||
                        !type.CanBeIntercepted())
                        continue;

                    // The data flow analysis is by far the most expensive check, so it runs last.
                    if (!IsMockAccess(semantic, node))
                        continue;

                    yield return (node, ImmutableArray.Create(type));
                }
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
    }
}