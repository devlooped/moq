using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Moq.CodeFixes
{
    /// <summary>
    /// Reports accesses like <c>mock.As()</c> that bind to a member of the mock itself, 
    /// rather than to the typed setup of the mocked type member with the same name.
    /// </summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public class HiddenMemberAnalyzer : DiagnosticAnalyzer
    {
        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics
            => ImmutableArray.Create(MockDiagnostics.HiddenMember, MockDiagnostics.HiddenRecursiveMember);

        public override void Initialize(AnalysisContext context)
        {
            context.EnableConcurrentExecution();
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.RegisterCompilationStartAction(start =>
            {
                if (start.Compilation.GetTypeByMetadataName("Moq.IMock`1") is null)
                    return;

                var mockedTypeCache = new ConcurrentDictionary<ITypeSymbol, ITypeSymbol?>(SymbolEqualityComparer.Default);
                start.RegisterSyntaxNodeAction(ctx => Analyze(ctx, mockedTypeCache), SyntaxKind.SimpleMemberAccessExpression);
            });
        }

        static void Analyze(SyntaxNodeAnalysisContext context, ConcurrentDictionary<ITypeSymbol, ITypeSymbol?> mockedTypeCache)
        {
            var access = (MemberAccessExpressionSyntax)context.Node;
            var name = access.Name.Identifier.ValueText;

            // Assigning mock members (i.e. mock.CallBase = true) configures the mock itself.
            if (name == "Object" ||
                access.Expression is PredefinedTypeSyntax ||
                (access.Parent is AssignmentExpressionSyntax assignment && assignment.Left == access))
                return;

            var symbol = context.SemanticModel.GetSymbolInfo(access, context.CancellationToken).Symbol;
            if (symbol == null ||
                symbol.Kind is SymbolKind.Namespace or SymbolKind.NamedType ||
                (symbol.IsStatic && symbol is not IMethodSymbol { IsExtensionMethod: true }) ||
                MockSyntax.IsGeneratedSetup(symbol))
                return;

            var receiverType = context.SemanticModel.GetTypeInfo(access.Expression, context.CancellationToken).Type;
            if (receiverType == null ||
                mockedTypeCache.GetOrAdd(receiverType, static t => t is INamedTypeSymbol { Arity: 1 } named && MockSyntax.IsVerification(named)
                    ? named.TypeArguments[0] : MockSyntax.GetMockedType(t)) is not { } mocked ||
                MockSyntax.FindMember(mocked, name) is not { } member)
                return;

            var isRecursive = MockSyntax.IsVerification(receiverType) || receiverType.Name is "IRecursiveSetup" or "IRecursivePropertySetup";
            var memberDisplay = member.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat);
            context.ReportDiagnostic(isRecursive
                ? Diagnostic.Create(
                    MockDiagnostics.HiddenRecursiveMember,
                    access.Name.GetLocation(),
                    name,
                    memberDisplay,
                    member.ContainingType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat))
                : Diagnostic.Create(
                    MockDiagnostics.HiddenMember,
                    access.Name.GetLocation(),
                    name,
                    memberDisplay));
        }
    }
}
