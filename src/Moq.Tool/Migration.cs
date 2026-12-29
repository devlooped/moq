using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Moq.CodeFixes;

namespace Moq.Tool;

static class Migration
{
    const int MaxPasses = 20;

    // Use the tool's assembly even when the project still references Moq 4.
    // Register migration analyzers and fixers explicitly so unrelated Stunts-based
    // analyzers in Moq.CodeFixes are never instantiated by the CLI.
    static readonly ImmutableArray<DiagnosticAnalyzer> Analyzers = [new LegacyApiAnalyzer()];
    static readonly CodeFixProvider[] Fixers = [new LegacyApiCodeFixProvider()];

    static bool IsMigration(string id) => id is ['M', 'O', 'Q', '1', >= '0' and <= '9', >= '0' and <= '9'];

    public static async Task<(Solution Solution, int Fixes, ImmutableArray<Diagnostic> Remaining)> RunAsync(
        Project project, bool verbose)
    {
        var fixes = 0;
        var diagnostics = await AnalyzeAsync(project);
        for (int pass = 1; !diagnostics.IsEmpty && pass <= MaxPasses; pass++)
        {
            if (verbose)
                Console.WriteLine($"{project.Name}, pass {pass}: {diagnostics.Length} migration diagnostics");

            var next = await FixBatchAsync(project, diagnostics);
            if (next == null)
                break;

            project = next.GetProject(project.Id)!;
            var remaining = await AnalyzeAsync(project);
            // Nested legacy calls can disappear together in one batch rewrite.
            fixes += Math.Max(0, diagnostics.Length - remaining.Length);
            diagnostics = remaining;
        }

        return (project.Solution, fixes, diagnostics);
    }

    static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(Project project)
    {
        var compilation = await project.GetCompilationAsync()
            ?? throw new InvalidOperationException($"Cannot compile {project.FilePath}.");
        var diagnostics = await RunAnalyzersAsync(compilation);
        if (diagnostics.FirstOrDefault(d => d.Id == "AD0001") is { } failure)
        {
            if (compilation.Options is CSharpCompilationOptions { NullableContextOptions: not NullableContextOptions.Disable } csOptions &&
                failure.GetMessage().Contains("NullReferenceException", StringComparison.Ordinal))
            {
                diagnostics = await RunAnalyzersAsync(compilation.WithOptions(
                    csOptions.WithNullableContextOptions(NullableContextOptions.Disable)));
                if (diagnostics.FirstOrDefault(d => d.Id == "AD0001") is { } retryFailure)
                    throw new InvalidOperationException(retryFailure.ToString());
            }
            else
            {
                throw new InvalidOperationException(failure.ToString());
            }
        }

        return [.. diagnostics.Where(d => IsMigration(d.Id))];

        static async Task<ImmutableArray<Diagnostic>> RunAnalyzersAsync(Compilation target)
        {
            try
            {
                return await target.WithAnalyzers(Analyzers).GetAnalyzerDiagnosticsAsync();
            }
            catch (NullReferenceException) when (target.Options is CSharpCompilationOptions { NullableContextOptions: not NullableContextOptions.Disable } csOptions)
            {
                // Roslyn's NullableWalker can throw on partially bound Moq 4 calls after bumping to Moq 5.
                return await target
                    .WithOptions(csOptions.WithNullableContextOptions(NullableContextOptions.Disable))
                    .WithAnalyzers(Analyzers)
                    .GetAnalyzerDiagnosticsAsync();
            }
        }
    }

    static async Task<Solution?> FixBatchAsync(Project project, ImmutableArray<Diagnostic> diagnostics)
    {
        foreach (var fixer in Fixers)
        {
            if (fixer.GetFixAllProvider() is not { } batch)
                continue;

            // Manual items can share an ID with fixable ones. Get the equivalence
            // key from an actual registered action before asking Roslyn to fix all.
            foreach (var diagnostic in diagnostics)
            {
                if (!fixer.FixableDiagnosticIds.Contains(diagnostic.Id) ||
                    project.GetDocument(diagnostic.Location.SourceTree) is not { } document)
                    continue;

                CodeAction? action = null;
                await fixer.RegisterCodeFixesAsync(new CodeFixContext(document, diagnostic,
                    (fix, _) => action ??= fix, CancellationToken.None));
                if (action == null)
                    continue;

                var context = new FixAllContext(project, fixer, FixAllScope.Project, action.EquivalenceKey,
                    fixer.FixableDiagnosticIds, new BatchDiagnostics(diagnostics), CancellationToken.None);
                var fixAll = await batch.GetFixAsync(context);
                if (fixAll == null)
                    break;

                var operations = await fixAll.GetOperationsAsync(CancellationToken.None);
                foreach (var operation in operations.OfType<ApplyChangesOperation>())
                {
                    var solution = operation.ChangedSolution;
                    var changes = solution.GetChanges(project.Solution);
                    if (changes.GetProjectChanges().Any(c => c.GetChangedDocuments(onlyGetDocumentsWithTextChanges: true).Any()))
                        return solution;
                }
                break;
            }
        }
        return null;
    }

    sealed class BatchDiagnostics(ImmutableArray<Diagnostic> diagnostics) : FixAllContext.DiagnosticProvider
    {
        public override Task<IEnumerable<Diagnostic>> GetAllDiagnosticsAsync(Project project, CancellationToken token)
            => Task.FromResult<IEnumerable<Diagnostic>>(diagnostics);

        public override Task<IEnumerable<Diagnostic>> GetProjectDiagnosticsAsync(Project project, CancellationToken token)
            => Task.FromResult(diagnostics.Where(d => !d.Location.IsInSource));

        public override async Task<IEnumerable<Diagnostic>> GetDocumentDiagnosticsAsync(Document document, CancellationToken token)
        {
            var tree = await document.GetSyntaxTreeAsync(token);
            return diagnostics.Where(d => d.Location.SourceTree == tree);
        }
    }
}
