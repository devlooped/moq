using System.Collections.Immutable;
using System.Composition;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Moq.CodeFixes;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(EmbeddedAttributeCodeFixProvider)), Shared]
public sealed class EmbeddedAttributeCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds => [MockDiagnostics.PartialEmbeddedAttribute.Id];

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root?.FindToken(context.Span.Start).Parent is not ClassDeclarationSyntax declaration ||
            declaration.Modifiers.Any(SyntaxKind.PartialKeyword))
            return;

        context.RegisterCodeFix(CodeAction.Create("Add partial keyword", _ =>
        {
            // Keep comments and indentation before the new modifier, even for a bare class.
            var keyword = declaration.Keyword;
            var modifier = SyntaxFactory.Token(keyword.LeadingTrivia, SyntaxKind.PartialKeyword, SyntaxFactory.TriviaList(SyntaxFactory.Space));
            var changed = declaration.WithKeyword(keyword.WithLeadingTrivia(default(SyntaxTriviaList))).AddModifiers(modifier);
            return Task.FromResult(context.Document.WithSyntaxRoot(root.ReplaceNode(declaration, changed)));
        }, nameof(EmbeddedAttributeCodeFixProvider)), context.Diagnostics);
    }
}
