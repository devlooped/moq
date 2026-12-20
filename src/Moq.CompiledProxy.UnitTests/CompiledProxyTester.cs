using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Moq.CompiledProxy.UnitTests
{
    static class CompiledProxyTester
    {
        static readonly CSharpParseOptions parseOptions = new(LanguageVersion.Latest);

        static readonly MetadataReference[] references = GetFrameworkReferences()
            .Concat(new[] { typeof(Sdk.IMockRuntime).Assembly, typeof(IMock).Assembly, typeof(Stunts.IStunt).Assembly }.Select(x => x.Location))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToArray();

        static readonly string[] moqSources =
        [
            File.ReadAllText(Path.Combine("Moq", "Mock.cs")),
            File.ReadAllText(Path.Combine("Moq", "Mock.Overloads.cs")),
            File.ReadAllText(Path.Combine("Moq", "Mock`1.cs")),
            File.ReadAllText(Path.Combine("Moq", "Mock`1.Overloads.cs")),
            File.ReadAllText(Path.Combine("Moq", "Mock.StaticFactory.cs")),
        ];

        public static CSharpCompilation CreateCompilation(params string[] sources)
            => CreateCompilation("TestProject", references, sources);

        public static CSharpCompilation CreateCompilation(string assemblyName, IEnumerable<MetadataReference> extraReferences, params string[] sources)
            => CSharpCompilation.Create(
                assemblyName,
                sources.Concat(moqSources).Select((source, index) => CSharpSyntaxTree.ParseText(source, parseOptions, path: $"Test{index}.cs")),
                references.Concat(extraReferences),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        public static SyntaxTree ParseText(string source, string path)
            => CSharpSyntaxTree.ParseText(source, parseOptions, path: path);

        public static GeneratorDriver CreateDriver(string? cacheDir = null)
        {
            AnalyzerConfigOptionsProvider? options = cacheDir != null
                ? new DictionaryConfigOptionsProvider(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["build_property.StuntsCacheDir"] = cacheDir,
                })
                : null;

            return CSharpGeneratorDriver.Create(
                new[] { new MockGenerator().AsSourceGenerator() },
                parseOptions: parseOptions,
                optionsProvider: options,
                driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
        }

        public static string[] GetGeneratedHintNames(GeneratorDriverRunResult result)
            => result.GeneratedTrees
                .Select(t => Path.GetFileName(t.FilePath))
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToArray();

        public static string GetRegistrationsSource(GeneratorDriverRunResult result)
            => result.GeneratedTrees
                .FirstOrDefault(t => Path.GetFileName(t.FilePath).IndexOf("Registrations", StringComparison.OrdinalIgnoreCase) >= 0)
                ?.ToString() ?? string.Empty;

        public static string[] GetRegisteredProxyTypes(GeneratorDriverRunResult result)
        {
            var source = GetRegistrationsSource(result);
            if (string.IsNullOrEmpty(source))
                return Array.Empty<string>();

            // Stunts registrations contain typeof(global::Mocks.*Mock) and typeof(global::<Contract>).
            var matches = Regex.Matches(source, @"typeof\((?<type>[^)]+)\)");
            var list = new List<string>();
            foreach (Match m in matches)
            {
                var type = m.Groups["type"].Value.Trim();
                if (type.Contains("MockGeneratorAttribute") ||
                    type.StartsWith("global::Mocks.", StringComparison.Ordinal) ||
                    type.StartsWith("Mocks.", StringComparison.Ordinal))
                {
                    continue;
                }

                list.Add(type);
            }

            return list.Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        }

        static IEnumerable<string> GetFrameworkReferences()
        {
            if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string assemblies)
                return assemblies.Split([Path.PathSeparator], StringSplitOptions.RemoveEmptyEntries);

            var runtime = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
            return new[] { "mscorlib.dll", "System.dll", "System.Core.dll", "System.Runtime.dll", "netstandard.dll" }
                .Select(file => Path.Combine(runtime, file))
                .Where(File.Exists)
                .Concat(new[] { typeof(System.Threading.Tasks.ValueTask<>).Assembly.Location, typeof(Span<>).Assembly.Location });
        }

        sealed class DictionaryConfigOptionsProvider : AnalyzerConfigOptionsProvider
        {
            readonly DictionaryConfigOptions globalOptions;

            public DictionaryConfigOptionsProvider(Dictionary<string, string> global)
                => globalOptions = new DictionaryConfigOptions(global);

            public override AnalyzerConfigOptions GlobalOptions => globalOptions;

            public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => DictionaryConfigOptions.Empty;

            public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => DictionaryConfigOptions.Empty;

            sealed class DictionaryConfigOptions : AnalyzerConfigOptions
            {
                public static readonly DictionaryConfigOptions Empty = new(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));

                readonly Dictionary<string, string> values;

                public DictionaryConfigOptions(Dictionary<string, string> values) => this.values = values;

                public override bool TryGetValue(string key, out string value)
                    => values.TryGetValue(key, out value!);
            }
        }
    }
}
