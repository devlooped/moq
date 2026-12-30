using Microsoft.Build.Locator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;
using Microsoft.CodeAnalysis.Text;

namespace Moq.Tool;

static class Program
{
    const string Usage = """
        Usage: dotnet moq [upgrade|migrate] [solution.sln|solution.slnx|project.csproj|directory] [--dry-run] [--verbose]

        Migrate Moq syntax in restored C# projects. Defaults to all solutions in the
        current directory, or its projects when there are no solutions.
          --dry-run   Preview changes without writing source files.
          --verbose   Print MSBuild and migration progress.

        Exit codes: 0 success, 1 invalid input or failure, 2 manual migration required.
        """;

    static async Task<int> Main(string[] args)
    {
        if (args.Any(arg => arg is "-h" or "--help"))
        {
            Console.WriteLine(Usage);
            return 0;
        }

        string? path = null;
        bool dryRun = false, verbose = false, command = false;
        foreach (var arg in args)
        {
            switch (arg)
            {
                case "--dry-run":
                    dryRun = true;
                    break;
                case "--verbose":
                    verbose = true;
                    break;
                case "upgrade" or "migrate" when !command && path == null:
                    command = true;
                    break;
                default:
                    if (arg.StartsWith('-') || path != null)
                    {
                        Console.Error.WriteLine($"Unexpected argument '{arg}'.");
                        Console.Error.WriteLine(Usage);
                        return 1;
                    }
                    path = arg;
                    break;
            }
        }

        try
        {
            var inputs = Discover(Path.GetFullPath(path ?? "."));
            var instance = MSBuildLocator.RegisterDefaults();
            if (verbose)
                Console.WriteLine($"MSBuild {instance.Version} at {instance.MSBuildPath}");

            return await RunAsync(inputs, dryRun, verbose);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(verbose ? ex : ex.Message);
            return 1;
        }
    }

    static string[] Discover(string path)
    {
        static bool IsSolution(string file) => Path.GetExtension(file).ToLowerInvariant() is ".sln" or ".slnx";

        if (Directory.Exists(path))
        {
            var files = Directory.GetFiles(path).Order(StringComparer.Ordinal).ToArray();
            var solutions = files.Where(IsSolution).ToArray();
            if (solutions.Length > 0)
                return solutions;

            var projects = files.Where(IsProject).ToArray();
            if (projects.Length > 0)
                return projects;
        }
        else if (File.Exists(path) && (IsSolution(path) || IsProject(path)))
            return [path];

        throw new ArgumentException($"No .sln, .slnx or .csproj found at '{path}'.");
    }

    static bool IsProject(string file) => file.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase);

    static bool UsesMoq(Project project)
    {
        foreach (var reference in project.MetadataReferences)
        {
            var path = (reference as PortableExecutableReference)?.FilePath ?? reference.Display;
            if (path != null && path.IndexOf("Moq", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
        }
        foreach (var reference in project.ProjectReferences)
        {
            var target = project.Solution.GetProject(reference.ProjectId);
            if (target != null && target.Name.IndexOf("Moq", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
        }
        return false;
    }

    static async Task<int> RunAsync(string[] inputs, bool dryRun, bool verbose)
    {
        var files = new Dictionary<string, SourceText>(OperatingSystem.IsWindows() ?
            StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var manual = new SortedSet<string>(StringComparer.Ordinal);
        var needsReference = new SortedSet<string>(StringComparer.Ordinal);
        var fixes = 0;
        var failed = false;
        foreach (var input in inputs)
        {
            Console.WriteLine($"Loading {input}");
            try
            {
                await MigrateAsync(input);
            }
            catch (Exception ex)
            {
                failed = true;
                Console.Error.WriteLine($"{input}: {(verbose ? ex.ToString() : ex.Message)}");
            }
        }

        foreach (var path in files.Keys.Order())
            Console.WriteLine($"{(dryRun ? "Would migrate" : "Migrated")} {path}");
        foreach (var item in manual)
            Console.WriteLine($"Manual migration required: {item}");
        foreach (var path in needsReference)
            Console.WriteLine($"Add a Moq package reference to {path}. Moq 5 does not provide Mock<T> through project references.");

        var fileCount = files.Count == 1 ? "1 file" : $"{files.Count} files";
        var fixCount = fixes == 1 ? "1 fix" : $"{fixes} fixes";
        var summary = $"{fileCount}, {fixCount} {(dryRun ? "proposed" : "applied")}";
        if (failed)
        {
            Console.Error.WriteLine($"Migration incomplete. {summary}. The total number of remaining diagnostics is unknown.");
            return 1;
        }

        Console.WriteLine($"{summary}, {manual.Count} remaining.");
        return manual.Count == 0 ? 0 : 2;

        async Task MigrateAsync(string input)
        {
            using var workspace = MSBuildWorkspace.Create();
            if (IsProject(input))
                await workspace.OpenProjectAsync(input);
            else
                await workspace.OpenSolutionAsync(input);

            var loadFailures = workspace.Diagnostics.Count(d => d.Kind == WorkspaceDiagnosticKind.Failure);
            if (verbose)
            {
                foreach (var diagnostic in workspace.Diagnostics)
                    Console.Error.WriteLine(diagnostic);
            }
            if (loadFailures > 0)
            {
                Console.Error.WriteLine($"Warning: {loadFailures} MSBuild workspace load failure(s). " +
                    "Migration may be incomplete. Counts cover loaded C# projects only." +
                    (verbose ? "" : " Use --verbose for details."));
            }

            var solution = workspace.CurrentSolution;
            if (!solution.Projects.Any(p => p.Language == LanguageNames.CSharp))
                throw new InvalidOperationException("No C# projects could be loaded from workspace. Run dotnet restore and retry.");
            // Carry preview edits across solutions that share source files.
            if (dryRun)
            {
                foreach (var (path, text) in files)
                    solution = solution.WithDocumentText(solution.GetDocumentIdsWithFilePath(path), text);
            }

            var changedFiles = new Dictionary<string, SourceText>(files.Comparer);
            var remaining = new List<string>();
            var resolved = 0;
            foreach (var id in solution.GetProjectDependencyGraph().GetTopologicallySortedProjects())
            {
                var project = solution.GetProject(id)!;
                if (project.Language != LanguageNames.CSharp)
                    continue;
                if (!UsesMoq(project))
                {
                    if (verbose)
                        Console.WriteLine($"Skipping {project.Name} (no Moq reference; {project.MetadataReferences.Count} metadata refs)");
                    continue;
                }

                if (verbose)
                    Console.WriteLine($"Analyzing {project.Name}");

                var result = await Migration.RunAsync(project, verbose);
                resolved += result.Fixes;
                remaining.AddRange(result.Remaining.Select(d => d.ToString()));
                if (result.NeedsReference && (result.Fixes > 0 || !result.Remaining.IsEmpty))
                    needsReference.Add(project.FilePath!);

                var changes = result.Solution.GetChanges(solution);
                solution = result.Solution;
                foreach (var changed in changes.GetProjectChanges().SelectMany(c => c.GetChangedDocuments()))
                {
                    var document = solution.GetDocument(changed)!;
                    var path = document.FilePath!;
                    var text = await document.GetTextAsync();
                    changedFiles[path] = text;
                    // Keep linked files and target frameworks in sync between passes.
                    solution = solution.WithDocumentText(solution.GetDocumentIdsWithFilePath(path), text);
                }
            }

            if (!dryRun && changedFiles.Count > 0 && !workspace.TryApplyChanges(solution))
                throw new IOException("Could not save workspace changes.");

            foreach (var (path, text) in changedFiles)
                files[path] = text;
            manual.UnionWith(remaining);
            fixes += resolved;
        }
    }
}
