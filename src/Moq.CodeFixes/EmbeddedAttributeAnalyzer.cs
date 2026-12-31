using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Moq.CodeFixes;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class EmbeddedAttributeAnalyzer : DiagnosticAnalyzer
{
    readonly bool migrating;

    public EmbeddedAttributeAnalyzer() : this(false) { }

    // dotnet-moq can run before the project references Moq 5 and its partial declaration.
    public EmbeddedAttributeAnalyzer(bool migrating) => this.migrating = migrating;

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [MockDiagnostics.PartialEmbeddedAttribute];

    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterSyntaxNodeAction(Analyze, SyntaxKind.ClassDeclaration);
    }

    void Analyze(SyntaxNodeAnalysisContext context)
    {
        var declaration = (ClassDeclarationSyntax)context.Node;
        if (declaration.Identifier.ValueText != "EmbeddedAttribute" || declaration.Arity != 0 ||
            declaration.Modifiers.Any(SyntaxKind.PartialKeyword) || declaration.Modifiers.Any(SyntaxKind.FileKeyword))
            return;

        var token = context.CancellationToken;
        if (context.SemanticModel.GetDeclaredSymbol(declaration, token) is not { ContainingType: null } type ||
            type.ContainingNamespace.ToDisplayString() != "Microsoft.CodeAnalysis" ||
            type.BaseType?.ToDisplayString() != "System.Attribute" ||
            context.Compilation.GetTypeByMetadataName("Moq.It") == null)
            return;

        if (!migrating && !type.DeclaringSyntaxReferences.Any(r =>
            r.GetSyntax(token) is ClassDeclarationSyntax part && part.Modifiers.Any(SyntaxKind.PartialKeyword)))
            return;

        context.ReportDiagnostic(Diagnostic.Create(MockDiagnostics.PartialEmbeddedAttribute, declaration.Identifier.GetLocation()));
    }
}
