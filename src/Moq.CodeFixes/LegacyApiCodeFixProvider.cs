using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Editing;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Moq.CodeFixes;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(LegacyApiCodeFixProvider)), Shared]
public sealed class LegacyApiCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds => [MockDiagnostics.LegacyApi.Id];

    public override FixAllProvider GetFixAllProvider() => LegacyFixAllProvider.Instance;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var token = context.CancellationToken;
        var root = await context.Document.GetSyntaxRootAsync(token).ConfigureAwait(false);
        var model = await context.Document.GetSemanticModelAsync(token).ConfigureAwait(false);
        if (root == null || model == null)
            return;

        var node = root.FindToken(context.Span.Start).Parent;
        if (node == null)
            return;

        var supportsProtected = await SupportsProtectedAsync(context.Document, model.Compilation, token).ConfigureAwait(false);
        var migration = new LegacyMigration(model, token, supportsProtected);
        if (migration.Change(node) is not { } change)
            return;

        context.RegisterCodeFix(CodeAction.Create("Migrate to Moq 5", _ =>
        {
            var changed = ApplyChanges(root, model, context.Document.Project.Solution.Services, [change], token);
            return Task.FromResult(context.Document.WithSyntaxRoot(changed));
        }, nameof(LegacyApiCodeFixProvider)), context.Diagnostics);
    }

    internal static SyntaxNode ApplyChanges(
        SyntaxNode root,
        SemanticModel model,
        Microsoft.CodeAnalysis.Host.SolutionServices services,
        IReadOnlyList<(SyntaxNode Before, SyntaxNode? After)> edits,
        CancellationToken token)
    {
        var removals = LegacyMigration.CollectOrphanedLocalRemovals(root, model, edits, token);
        var removeAnnotation = new SyntaxAnnotation("MoqRemoveOrphanedLocal");
        var editor = new SyntaxEditor(root, services);
        foreach (var (before, after) in edits)
        {
            if (after == null)
                editor.RemoveNode(before, SyntaxRemoveOptions.KeepExteriorTrivia);
            else
                editor.ReplaceNode(before, after.WithTriviaFrom(before));
        }

        var hasStatementRemovals = false;
        foreach (var removal in removals)
        {
            if (removal is VariableDeclaratorSyntax)
            {
                editor.RemoveNode(removal, HasNonWhitespaceTrivia(removal)
                    ? SyntaxRemoveOptions.KeepExteriorTrivia
                    : SyntaxRemoveOptions.KeepNoTrivia);
            }
            else
            {
                hasStatementRemovals = true;
                editor.ReplaceNode(removal, (current, _) => PrepareRemovedStatement(current).WithAdditionalAnnotations(removeAnnotation));
            }
        }

        var updated = editor.GetChangedRoot();
        if (hasStatementRemovals)
        {
            var annotated = updated.GetAnnotatedNodes(removeAnnotation).ToList();
            if (annotated.Count > 0)
                updated = updated.RemoveNodes(annotated, SyntaxRemoveOptions.KeepExteriorTrivia) ?? updated;
        }

        updated = RemoveUnusedProtectedUsings(updated);
        return EnsureUsingMoq(updated, model);
    }

    static bool HasNonWhitespaceTrivia(SyntaxNode node) =>
        node.GetLeadingTrivia().Any(t => t.IsDirective || LegacyMigration.IsComment(t)) ||
        node.GetTrailingTrivia().Any(t => t.IsDirective || LegacyMigration.IsComment(t));

    static SyntaxNode PrepareRemovedStatement(SyntaxNode statement)
    {
        var trailing = statement.GetTrailingTrivia();
        if (trailing.Any(t => t.IsDirective || LegacyMigration.IsComment(t)))
            return statement;

        if (!trailing.Any(t => t.IsKind(SyntaxKind.EndOfLineTrivia)))
            return statement.WithTrailingTrivia();

        var leading = statement.GetLeadingTrivia();
        var count = leading.Count;
        while (count > 0 && leading[count - 1].IsKind(SyntaxKind.WhitespaceTrivia))
            count--;

        return statement
            .WithLeadingTrivia(count == leading.Count ? leading : TriviaList(leading.Take(count)))
            .WithTrailingTrivia();
    }

    internal static async Task<bool> SupportsProtectedAsync(Document document, Compilation compilation, CancellationToken token)
    {
        if (!SupportsProtected(compilation))
            return false;

        if (document.FilePath == null)
            return true;

        // Keep Protected() manual if the same source file is also compiled by a pre-.NET 10 target.
        var solution = document.Project.Solution;
        foreach (var docId in solution.GetDocumentIdsWithFilePath(document.FilePath))
        {
            if (docId.ProjectId == document.Project.Id)
                continue;
            var sibling = solution.GetProject(docId.ProjectId);
            if (sibling == null)
                continue;
            var siblingCompilation = await sibling.GetCompilationAsync(token).ConfigureAwait(false);
            if (siblingCompilation != null && !SupportsProtected(siblingCompilation))
                return false;
        }
        return true;
    }

    internal static bool SupportsProtected(Compilation compilation)
    {
        var core = compilation.GetSpecialType(SpecialType.System_Object).ContainingAssembly.Identity;
        return compilation.GetTypeByMetadataName("System.Runtime.CompilerServices.UnsafeAccessorAttribute") != null &&
            core.Name is "System.Runtime" or "System.Private.CoreLib" &&
            core.Version.Major >= 10;
    }

    internal static SyntaxNode RemoveUnusedProtectedUsings(SyntaxNode root)
    {
        var protectedUsings = root.DescendantNodes().OfType<UsingDirectiveSyntax>()
            .Where(u => u.Name?.ToString() is "Moq.Protected" or "global::Moq.Protected")
            .ToList();
        if (protectedUsings.Count == 0)
            return root;

        var hasProtectedUsage = root.DescendantNodes().OfType<IdentifierNameSyntax>()
            .Any(id => id.Identifier.ValueText is "Protected" or "ItExpr" or "IProtectedMock" &&
                id.FirstAncestorOrSelf<UsingDirectiveSyntax>() == null);
        if (hasProtectedUsage)
            return root;

        return root.RemoveNodes(protectedUsings, SyntaxRemoveOptions.KeepExteriorTrivia) ?? root;
    }

    internal static SyntaxNode EnsureUsingMoq(SyntaxNode root, SemanticModel model)
    {
        if (root is not CompilationUnitSyntax unit)
            return root;

        if (unit.Usings.Any(u => u.StaticKeyword.IsKind(SyntaxKind.None) && u.Alias == null && u.Name?.ToString() == "Moq"))
            return root;

        foreach (var tree in model.Compilation.SyntaxTrees)
        {
            if (tree.GetRoot() is CompilationUnitSyntax other &&
                other.Usings.Any(u => !u.GlobalKeyword.IsKind(SyntaxKind.None) && u.StaticKeyword.IsKind(SyntaxKind.None) && u.Alias == null && u.Name?.ToString() == "Moq"))
                return root;
        }

        var usingMoq = UsingDirective(IdentifierName("Moq")).WithTrailingTrivia(CarriageReturnLineFeed);
        if (unit.Usings.Count > 0)
            return unit.AddUsings(usingMoq);

        return unit.WithUsings(SingletonList(usingMoq));
    }

    sealed class LegacyFixAllProvider : FixAllProvider
    {
        public static readonly LegacyFixAllProvider Instance = new();

        public override async Task<CodeAction?> GetFixAsync(FixAllContext fixAllContext)
        {
            var documentsAndDiagnostics = new List<(Document Document, ImmutableArray<Diagnostic> Diagnostics)>();
            switch (fixAllContext.Scope)
            {
                case FixAllScope.Document:
                    if (fixAllContext.Document != null)
                    {
                        var diags = await fixAllContext.GetDocumentDiagnosticsAsync(fixAllContext.Document).ConfigureAwait(false);
                        if (!diags.IsEmpty)
                            documentsAndDiagnostics.Add((fixAllContext.Document, diags));
                    }
                    break;
                case FixAllScope.Project:
                    await CollectProjectAsync(fixAllContext.Project).ConfigureAwait(false);
                    break;
                case FixAllScope.Solution:
                    foreach (var project in fixAllContext.Solution.Projects)
                        await CollectProjectAsync(project).ConfigureAwait(false);
                    break;
                default:
                    return null;
            }

            if (documentsAndDiagnostics.Count == 0)
                return null;

            return CodeAction.Create("Migrate to Moq 5", async ct =>
            {
                var solution = fixAllContext.Solution;
                var results = await Task.WhenAll(documentsAndDiagnostics.Select(async item =>
                    (item.Document.Id, Root: await FixDocumentAsync(item.Document, item.Diagnostics, ct).ConfigureAwait(false)))).ConfigureAwait(false);

                foreach (var (docId, newRoot) in results)
                {
                    if (newRoot != null)
                        solution = solution.WithDocumentSyntaxRoot(docId, newRoot);
                }
                return solution;
            }, nameof(LegacyApiCodeFixProvider));

            async Task CollectProjectAsync(Project project)
            {
                var diags = await fixAllContext.GetAllDiagnosticsAsync(project).ConfigureAwait(false);
                if (diags.IsEmpty)
                    return;

                foreach (var group in diags.Where(d => d.Location.IsInSource).GroupBy(d => d.Location.SourceTree))
                {
                    if (group.Key != null && project.GetDocument(group.Key) is { } doc)
                        documentsAndDiagnostics.Add((doc, group.ToImmutableArray()));
                }
            }
        }

        static async Task<SyntaxNode?> FixDocumentAsync(Document document, ImmutableArray<Diagnostic> diagnostics, CancellationToken ct)
        {
            var root = await document.GetSyntaxRootAsync(ct).ConfigureAwait(false);
            var model = await document.GetSemanticModelAsync(ct).ConfigureAwait(false);
            if (root == null || model == null)
                return null;

            var supportsProtected = await SupportsProtectedAsync(document, model.Compilation, ct).ConfigureAwait(false);
            var candidates = new List<(SyntaxNode Before, SyntaxNode? After)>();
            var seenTargets = new HashSet<SyntaxNode>();
            foreach (var diag in diagnostics)
            {
                ct.ThrowIfCancellationRequested();
                var node = root.FindToken(diag.Location.SourceSpan.Start).Parent;
                if (node == null)
                    continue;

                var migration = new LegacyMigration(model, ct, supportsProtected);
                if (migration.Change(node) is { } change && seenTargets.Add(change.Before))
                    candidates.Add(change);
            }

            CollectHoistedAsInterfaces(root, model, diagnostics, candidates, seenTargets, ct);

            if (candidates.Count == 0)
            {
                var pruned = RemoveUnusedProtectedUsings(root);
                return pruned.IsEquivalentTo(root) ? null : pruned;
            }

            // Keep outermost non-overlapping edits (start ascending, length descending).
            candidates.Sort((a, b) =>
            {
                var cmp = a.Before.SpanStart.CompareTo(b.Before.SpanStart);
                return cmp != 0 ? cmp : b.Before.Span.Length.CompareTo(a.Before.Span.Length);
            });

            var selected = new List<(SyntaxNode Before, SyntaxNode? After)>(candidates.Count);
            var lastEnd = -1;
            foreach (var candidate in candidates)
            {
                if (candidate.Before.SpanStart < lastEnd)
                    continue;
                selected.Add(candidate);
                lastEnd = candidate.Before.Span.End;
            }

            var updated = ApplyChanges(root, model, document.Project.Solution.Services, selected, ct);
            return updated.IsEquivalentTo(root) ? null : updated;
        }

        static void CollectHoistedAsInterfaces(
            SyntaxNode root,
            SemanticModel model,
            ImmutableArray<Diagnostic> diagnostics,
            List<(SyntaxNode Before, SyntaxNode? After)> candidates,
            HashSet<SyntaxNode> seenTargets,
            CancellationToken ct)
        {
            var hoisted = new Dictionary<ObjectCreationExpressionSyntax, (List<(INamedTypeSymbol Symbol, TypeSyntax Syntax)> Interfaces, List<ExpressionStatementSyntax> BareStatements)>();
            foreach (var diag in diagnostics)
            {
                ct.ThrowIfCancellationRequested();
                var node = root.FindToken(diag.Location.SourceSpan.Start).Parent;
                if (node is not GenericNameSyntax { Identifier.ValueText: "As", TypeArgumentList.Arguments.Count: 1 } asGeneric ||
                    asGeneric.Parent is not MemberAccessExpressionSyntax asMember ||
                    asMember.Name != asGeneric ||
                    asMember.Parent is not InvocationExpressionSyntax asCall ||
                    asCall.ArgumentList.Arguments.Count != 0)
                    continue;

                var ifaceSyntax = asGeneric.TypeArgumentList.Arguments[0];
                if (model.GetTypeInfo(ifaceSyntax, ct).Type is not INamedTypeSymbol { TypeKind: TypeKind.Interface } ifaceSymbol)
                    continue;

                var receiverSymbol = model.GetSymbolInfo(asMember.Expression, ct).Symbol;
                if (receiverSymbol is not (ILocalSymbol or IFieldSymbol))
                    continue;

                ObjectCreationExpressionSyntax? creation = null;
                foreach (var syntaxRef in receiverSymbol.DeclaringSyntaxReferences)
                {
                    if (syntaxRef.SyntaxTree == root.SyntaxTree &&
                        syntaxRef.GetSyntax(ct) is VariableDeclaratorSyntax { Initializer.Value: ObjectCreationExpressionSyntax init } &&
                        GetMockGenericName(init.Type) != null)
                    {
                        creation = init;
                        break;
                    }
                }
                if (creation == null)
                    continue;

                if (!hoisted.TryGetValue(creation, out var entry))
                    hoisted[creation] = entry = ([], []);

                if (!entry.Interfaces.Any(x => SymbolEqualityComparer.Default.Equals(x.Symbol, ifaceSymbol)))
                    entry.Interfaces.Add((ifaceSymbol, ifaceSyntax));

                if (asCall.Parent is ExpressionStatementSyntax bare && bare.Parent is BlockSyntax)
                    entry.BareStatements.Add(bare);
            }

            foreach (var kv in hoisted)
            {
                var creation = kv.Key;
                var (interfaces, bareStatements) = kv.Value;
                var mockGeneric = GetMockGenericName(creation.Type)!;
                var existing = mockGeneric.TypeArgumentList.Arguments
                    .Select(a => model.GetTypeInfo(a, ct).Type)
                    .OfType<INamedTypeSymbol>()
                    .ToList();

                var toAdd = new List<TypeSyntax>();
                foreach (var (sym, syntax) in interfaces)
                {
                    if (existing.Any(e => SymbolEqualityComparer.Default.Equals(e, sym) ||
                        e.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, sym))))
                        continue;
                    toAdd.Add(syntax.WithoutTrivia().WithLeadingTrivia(Space));
                }

                if (toAdd.Count == 0 || mockGeneric.TypeArgumentList.Arguments.Count + toAdd.Count > 9)
                    continue;

                var updatedGeneric = mockGeneric.WithTypeArgumentList(mockGeneric.TypeArgumentList.AddArguments([.. toAdd]));
                var updatedType = creation.Type == mockGeneric
                    ? (TypeSyntax)updatedGeneric
                    : creation.Type.ReplaceNode(mockGeneric, updatedGeneric);
                var updatedCreation = creation.WithType(updatedType);
                if (seenTargets.Add(creation))
                    candidates.Add((creation, updatedCreation));

                foreach (var bare in bareStatements)
                {
                    if (seenTargets.Add(bare))
                        candidates.Add((bare, null));
                }
            }
        }

        static GenericNameSyntax? GetMockGenericName(TypeSyntax type) => type switch
        {
            GenericNameSyntax { Identifier.ValueText: "Mock" } g => g,
            QualifiedNameSyntax { Right: GenericNameSyntax { Identifier.ValueText: "Mock" } g } => g,
            _ => null
        };
    }
}

// One edit owns a fluent chain, including its matchers, counts and nested
// factories. This keeps BatchFixer from merging incompatible partial rewrites.
sealed partial class LegacyMigration(SemanticModel model, CancellationToken token, bool supportsProtected = false) : CSharpSyntaxRewriter
{
    readonly List<string> locals = [];
    bool manual;

    bool Legacy(SimpleNameSyntax name) => LegacyApiAnalyzer.IsLegacy(name, model, token);

    public (SyntaxNode Before, SyntaxNode? After)? Change(SyntaxNode node)
    {
        if (node.FirstAncestorOrSelf<UsingDirectiveSyntax>() is { Name: { } usingName } usingDirective &&
            usingName.ToString() is "Moq.Protected" or "global::Moq.Protected")
        {
            var hasUsage = usingDirective.SyntaxTree.GetRoot(token).DescendantNodes().OfType<IdentifierNameSyntax>()
                .Any(id => id.Identifier.ValueText is "Protected" or "ItExpr" or "IProtectedMock" &&
                    id.FirstAncestorOrSelf<UsingDirectiveSyntax>() == null);
            return hasUsage ? null : (usingDirective, null);
        }

        ExpressionSyntax? target = node as BaseObjectCreationExpressionSyntax;
        if (node is SimpleNameSyntax simpleName)
        {
            if (simpleName.Parent is MemberAccessExpressionSyntax member)
                target = member;
            else if (simpleName.Parent is QualifiedNameSyntax qualified && qualified.Right == simpleName && Legacy(simpleName))
                target = qualified;
            else if (Legacy(simpleName))
                target = simpleName;
        }

        foreach (var call in node.AncestorsAndSelf().OfType<InvocationExpressionSyntax>())
        {
            if (call.Expression is MemberAccessExpressionSyntax access && Legacy(access.Name) ||
                call.Expression is SimpleNameSyntax name && Legacy(name))
                target = call;
        }
        if (target == null)
            return null;

        while (target.Parent is MemberAccessExpressionSyntax next && next.Expression == target &&
            next.Parent is InvocationExpressionSyntax parent && IsStep(next.Name.Identifier.ValueText))
            target = parent;

        if (target is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax operation } invocation &&
            target.Parent is ExpressionStatementSyntax statement && Legacy(operation.Name) &&
            (operation.Name.Identifier.ValueText == "SetupAllProperties" ||
             operation.Name.Identifier.ValueText == "SetupProperty" && invocation.ArgumentList.Arguments.Count == 1 ||
             operation.Name.Identifier.ValueText is "SetupAdd" or "SetupRemove" && invocation.ArgumentList.Arguments.Count == 1))
        {
            if (operation.Expression is IdentifierNameSyntax or MemberAccessExpressionSyntax)
                return statement.Parent is BlockSyntax ? (statement, null) : (statement, EmptyStatement());
            return null;
        }

        var replacement = Visit(target);
        if (manual || replacement == null || replacement.IsEquivalentTo(target) || replacement.ContainsDiagnostics)
            return null;

        if (locals.Count == 0)
            return (target, replacement);

        var original = FindHoistableStatement(target);
        if (original == null)
            return null;

        var updatedStatement = original == target.Parent
            ? $"{replacement};"
            : original.ReplaceNode(target, replacement.WithTriviaFrom(target)).ToString();
        return (original, ParseStatement($"{{ {string.Join(" ", locals)} {updatedStatement} }}"));
    }

    static ExpressionStatementSyntax? FindHoistableStatement(SyntaxNode target)
    {
        var current = target;
        while (true)
        {
            if (current.Parent is ExpressionStatementSyntax statement)
                return statement;
            if (current.Parent is ParenthesizedExpressionSyntax)
                current = current.Parent;
            else if (current.Parent is MemberAccessExpressionSyntax member && member.Expression == current)
                current = member;
            else if (current.Parent is InvocationExpressionSyntax invocation && invocation.Expression == current)
                current = invocation;
            else
                return null;
        }
    }

    static bool IsStep(string name) => name is "Returns" or "Throws" or "Pass" or "ReturnsAsync" or "ThrowsAsync" or "Callback";

    public override SyntaxNode? VisitObjectCreationExpression(ObjectCreationExpressionSyntax node)
    {
        if (node.ArgumentList?.Arguments.FirstOrDefault()?.Expression is LambdaExpressionSyntax
            { Body: ObjectCreationExpressionSyntax { ArgumentList: { } args, Initializer: null } } &&
            model.GetSymbolInfo(node, token).Symbol is IMethodSymbol { ContainingType: { Name: "Mock", ContainingNamespace.Name: "Moq" } } &&
            args.Arguments.All(a => a.NameColon == null))
        {
            if (node.ArgumentList.Arguments.Count == 2)
                args = args.WithArguments(args.Arguments.Insert(0, node.ArgumentList.Arguments[1]));
            return node.WithArgumentList(args);
        }
        return base.VisitObjectCreationExpression(node);
    }

    public override SyntaxNode? VisitIdentifierName(IdentifierNameSyntax node)
    {
        if (node.Identifier.ValueText == "Times" &&
            !(node.Parent is MemberAccessExpressionSyntax member && member.Expression == node) &&
            node.Parent is not QualifiedNameSyntax &&
            Legacy(node))
            return ParseTypeName("global::Moq.Sdk.Times").WithTriviaFrom(node);

        return base.VisitIdentifierName(node);
    }

    public override SyntaxNode? VisitMemberAccessExpression(MemberAccessExpressionSyntax node)
    {
        if (node.Name.Identifier.ValueText == "Invocations" && Legacy(node.Name))
            return ParseExpression($"{Visit(node.Expression)}{Dot(node)}Sdk.Invocations").WithTriviaFrom(node);

        if (node.Name.Identifier.ValueText is "Once" or "Never" or "AtLeastOnce" or "AtMostOnce" &&
            node.Parent is not InvocationExpressionSyntax &&
            IsTimesMember(node) && Legacy(node.Name))
        {
            var property = $"global::Moq.Sdk.Times.{node.Name.Identifier.ValueText}";
            if (model.GetTypeInfo(node, token).ConvertedType is INamedTypeSymbol { Name: "Func", Arity: 1 })
                return ParseExpression($"() => {property}").WithTriviaFrom(node);
            return ParseExpression(property).WithTriviaFrom(node);
        }

        return base.VisitMemberAccessExpression(node);
    }

    public override SyntaxNode? VisitQualifiedName(QualifiedNameSyntax node)
    {
        if (node.Right.Identifier.ValueText == "Times" && Legacy(node.Right))
            return ParseTypeName("global::Moq.Sdk.Times").WithTriviaFrom(node);

        if (node.Right.Identifier.ValueText is "IsAnyType" or "IsSubtype" or "IsValueType" && Legacy(node.Right))
            return ParseTypeName(RewriteTypeText(node.ToString())).WithTriviaFrom(node);

        return base.VisitQualifiedName(node);
    }

    bool IsTimesMember(MemberAccessExpressionSyntax node)
        => model.GetSymbolInfo(node, token).Symbol?.ContainingType?.Name == "Times" ||
           node.Expression is IdentifierNameSyntax { Identifier.ValueText: "Times" } ||
           node.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Times" };

    public override SyntaxNode? VisitInvocationExpression(InvocationExpressionSyntax node)
        => RewriteInvocation(node, matcherSlot: false);

    SyntaxNode? RewriteInvocation(InvocationExpressionSyntax node, bool matcherSlot)
    {
        token.ThrowIfCancellationRequested();
        var access = node.Expression as MemberAccessExpressionSyntax;
        var name = access?.Name ?? node.Expression as SimpleNameSyntax;
        if (name == null)
            return base.VisitInvocationExpression(node);

        if (IsStep(name.Identifier.ValueText) && access != null)
        {
            var steps = new Stack<InvocationExpressionSyntax>();
            var head = node;
            while (head.Expression is MemberAccessExpressionSyntax step &&
                IsStep(step.Name.Identifier.ValueText) && step.Expression is InvocationExpressionSyntax inner)
            {
                steps.Push(head);
                head = inner;
            }

            if (head.Expression is MemberAccessExpressionSyntax start &&
                start.Name.Identifier.ValueText is "Setup" or "SetupGet" or "SetupSet" or "SetupSequence" or "SetupAdd" or "SetupRemove" &&
                Legacy(start.Name))
            {
                if (TryGetProtectedReceiver(start.Expression, out var protectedReceiver))
                    return Replace(ProtectedSetup(head, start, protectedReceiver, steps));
                return Replace(Setup(head, start, steps));
            }
        }

        if (!Legacy(name))
            return base.VisitInvocationExpression(node);

        var id = name.Identifier.ValueText;
        var args = node.ArgumentList.Arguments;
        var receiver = access?.Expression;
        if (receiver != null && TryGetProtectedReceiver(receiver, out var directProtectedReceiver))
        {
            if (id is "Setup" or "SetupGet" or "SetupSet" or "SetupSequence")
                return Replace(ProtectedSetup(node, access!, directProtectedReceiver, new()));
            if (id is "Verify" or "VerifyGet" or "VerifySet")
                return Replace(ProtectedVerify(node, access!, directProtectedReceiver));
            return Reject(node);
        }
        if (id == "Create" && receiver != null &&
            model.GetSymbolInfo(node, token).Symbol is IMethodSymbol { ContainingType.Name: "MockRepository" })
            return Replace($"{Visit(receiver)}.Of{(name as GenericNameSyntax)?.TypeArgumentList}{Visit(node.ArgumentList)}");

        if (id is "Once" or "Never" or "AtLeastOnce" or "AtMostOnce" or "AtLeast" or "AtMost" or "Exactly" or "Between" &&
            access != null && IsTimesMember(access))
        {
            if (id is "Once" or "Never" or "AtLeastOnce" or "AtMostOnce" && args.Count == 0)
                return Replace($"global::Moq.Sdk.Times.{id}");
            if (id is "AtLeast" or "AtMost" or "Exactly" && args.Count == 1)
                return Replace($"global::Moq.Sdk.Times.{id}({Visit(args[0].Expression)})");
            if (id == "Between" && args.Count == 3)
            {
                var from = Visit(args[0].Expression)!.ToString();
                var to = Visit(args[1].Expression)!.ToString();
                var kind = args[2].Expression.ToString();
                if (kind.EndsWith(".Inclusive", StringComparison.Ordinal))
                    return Replace($"global::Moq.Sdk.Times.Between({from}, {to})");
                if (kind.EndsWith(".Exclusive", StringComparison.Ordinal))
                    return Replace($"global::Moq.Sdk.Times.Between(({from}) + 1, ({to}) - 1)");
            }
            return Reject(node);
        }

        if (id is "IsAny" or "Is" or "IsNotNull" or "IsIn" or "IsNotIn" or "IsInRange" or "IsRegex" or "Create")
            return Replace(matcherSlot ? Matcher(node, name) : OrdinaryArgument(node, name));

        if (receiver == null)
            return Reject(node);

        if (id is "Setup" or "SetupGet" or "SetupSet" or "SetupSequence" or "SetupAdd" or "SetupRemove")
            return Replace(Setup(node, access!, new()));

        if (id is "Verify" or "VerifyGet" or "VerifySet")
        {
            if (args.Count == 0)
            {
                if (model.GetSymbolInfo(node, token).Symbol is IMethodSymbol { IsStatic: true, IsExtensionMethod: false } ||
                    model.GetTypeInfo(receiver, token).Type?.Name == "MockRepository")
                    return Reject(node);
                return Replace($"global::Moq{Dot(access!)}Verify.Called({Visit(receiver)})");
            }
            if (args[0].Expression is not LambdaExpressionSyntax)
                return args.Count == 1 && model.GetSymbolInfo(node, token).Symbol is IMethodSymbol { IsStatic: true }
                    ? Replace($"global::Moq.Verify.Called({Visit(args[0].Expression)})") : Reject(node);
            var (parameter, body) = Lambda(args);
            if (body == null)
                return Reject(node);

            var path = Path(body, parameter, $"{Visit(receiver)}{Dot(access!)}Verify", true);
            var assertion = Assertion(args);
            return Replace(path == null || assertion == null ? null : path + assertion);
        }

        if (id is "VerifyAdd" or "VerifyRemove")
        {
            if (Lambda(args) is not (var evParam, AssignmentExpressionSyntax verifySub))
                return Reject(node);
            var evPath = Path(verifySub.Left, evParam, $"{Visit(receiver)}{Dot(access!)}Verify", false);
            var assertion = Assertion(args);
            if (evPath == null || assertion == null)
                return Reject(node);
            var op = id == "VerifyAdd" ? "Add" : "Remove";
            if (verifySub.Right is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "IsAny" } anyMember } &&
                Legacy(anyMember.Name))
                return Replace($"{evPath}.{op}(){assertion}");
            return Replace($"{evPath}.{op}({VisitSlot(verifySub.Right)}){assertion}");
        }

        if (id is "Of" or "OneOf")
            return Replace(Factory(node, access!));

        if (id == "SetupAllProperties" && args.Count == 0)
            return Visit(receiver);

        if (id == "SetupProperty" && args.Count == 1)
            return Visit(receiver);

        if (id == "SetupProperty" && args.Count == 2)
        {
            var (p, property) = Lambda(args);
            var path = property == null ? null : Path(property, p, $"{Visit(receiver)}{Dot(access!)}Object", false);
            return Replace(path == null ? null : $"{path} ={ArgumentValue(args[1], " ")}");
        }

        if (id == "Raise" && Lambda(args) is (var eventParam, AssignmentExpressionSyntax subscription))
        {
            var path = Path(subscription.Left, eventParam, Visit(receiver)!.ToString(), false);
            if (path == null)
                return Reject(node);
            var values = args.Skip(1).Select((a, i) => ArgumentValue(a, i == 0 ? "" : " "));
            return Replace($"{path}{Dot(access!)}Raise({string.Join(",", values)})");
        }

        if (id == "SetReturnsDefault" && args.Count == 1)
            return Replace($"{Visit(receiver)}{Dot(access!)}DefaultValue.Register{(name as GenericNameSyntax)?.TypeArgumentList}(() =>{ArgumentValue(args[0], " ")})");

        if (id is "ReturnsAsync" && args.Count == 1)
            return Replace(Visit(receiver) + SetupStep(node, "Returns", Visit(node.ArgumentList)!.ToString()));

        if (id is "ThrowsAsync" && (args.Count == 1 || args.Count == 0 && name is GenericNameSyntax))
            return Replace(Visit(receiver) + SetupStep(node, $"Throws{(args.Count == 0 ? (name as GenericNameSyntax)?.TypeArgumentList : null)}", Visit(node.ArgumentList)!.ToString()));

        if (id == "Throws" && TryRewriteStandaloneTaskThrows(node, receiver, name, out var standaloneThrows))
            return Replace(standaloneThrows);

        if (id == "As")
        {
            if (receiver is ObjectCreationExpressionSyntax { Type: GenericNameSyntax mock } created &&
                mock.TypeArgumentList.Arguments.Count == 1 && name is GenericNameSyntax extra &&
                model.GetTypeInfo(extra.TypeArgumentList.Arguments[0], token).Type?.TypeKind == TypeKind.Interface)
            {
                // Mock<T,T1> still presents T. Keep the view if its result is consumed.
                var type = mock.WithTypeArgumentList(mock.TypeArgumentList.AddArguments(extra.TypeArgumentList.Arguments[0].WithoutTrivia().WithLeadingTrivia(Space)));
                var result = created.WithType(type);
                return Replace(node.Parent is ExpressionStatementSyntax ? result.ToString() : $"{result}.{name}()");
            }
            // If As<T>() is only the receiver of an outer Setup/Verify chain, leave As<T>()
            // untouched for manual review instead of aborting the outer Setup/Verify rewrite.
            if (node.Parent is MemberAccessExpressionSyntax { Expression: var expr } && expr == node)
                return node;
        }

        return Reject(node);

        SyntaxNode Replace(string? text) => text == null ? Reject(node) : ParseExpression(text).WithTriviaFrom(node);
    }

    SyntaxNode Reject(SyntaxNode node)
    {
        manual = true;
        return node;
    }

    static (string Parameter, ExpressionSyntax? Body) Lambda(SeparatedSyntaxList<ArgumentSyntax> args)
        => args.FirstOrDefault()?.Expression switch
        {
            SimpleLambdaExpressionSyntax simple => (simple.Parameter.Identifier.Text, simple.Body as ExpressionSyntax),
            ParenthesizedLambdaExpressionSyntax { ParameterList.Parameters.Count: 1 } full =>
                (full.ParameterList.Parameters[0].Identifier.Text, full.Body as ExpressionSyntax),
            _ => ("", null)
        };
}
