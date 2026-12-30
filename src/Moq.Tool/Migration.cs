using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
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

    public static async Task<(Solution Solution, int Fixes, ImmutableArray<Diagnostic> Remaining, bool NeedsReference)> RunAsync(
        Project project, bool verbose)
    {
        var fixes = 0;
        var sources = FindMissingSources(await CompileAsync(project));
        var added = ImmutableArray.CreateBuilder<DocumentId>();
        foreach (var path in sources)
        {
            var document = project.AddDocument(Path.GetFileName(path), SourceText.From(File.ReadAllText(path)), filePath: path);
            added.Add(document.Id);
            project = document.Project;
        }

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

        return (project.Solution.RemoveDocuments(added.ToImmutable()), fixes, diagnostics, sources.Length > 0);
    }

    // Moq 5 ships Mock, Mock<T> and MockRepository as source, which NuGet only adds to
    // projects that reference the package directly. In a project without them mocks do
    // not bind, so calls are missed or lose their overloads and conversions. Returns the
    // sources of the resolved package, to migrate as with a direct reference.
    static string[] FindMissingSources(Compilation compilation)
    {
        if (compilation.Assembly.GetTypeByMetadataName("Moq.Mock`1") != null ||
            compilation.GetTypeByMetadataName("Moq.LegacyApiAttribute")?.ContainingAssembly is not { } moq ||
            compilation.GetMetadataReference(moq) is not PortableExecutableReference { FilePath: { } path })
            return [];

        // From lib/netstandard2.0/Moq.dll in the package.
        var sources = Path.GetFullPath(Path.Combine(path, "..", "..", "..", "contentFiles", "cs", "netstandard2.0"));
        return Directory.Exists(sources) ? Directory.GetFiles(sources, "*.cs") : [];
    }

    static async Task<Compilation> CompileAsync(Project project) => await project.GetCompilationAsync()
        ?? throw new InvalidOperationException($"Cannot compile {project.FilePath}.");

    static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(Project project)
    {
        var compilation = await CompileAsync(project);
        var diagnostics = await compilation.WithAnalyzers(Analyzers).GetAnalyzerDiagnosticsAsync();
        if (diagnostics.FirstOrDefault(d => d.Id == "AD0001") is { } failure)
            throw new InvalidOperationException(failure.ToString());

        return [.. diagnostics.Where(d => IsMigration(d.Id))];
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
