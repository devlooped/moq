using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using Xunit.Abstractions;
using static Moq.CodeAnalysis.MockSetupGenerator;

namespace Moq.CodeAnalysis.UnitTests
{
    public class DiscoveryPerformanceTests
    {
        readonly ITestOutputHelper output;

        public DiscoveryPerformanceTests(ITestOutputHelper output) => this.output = output;

        [Fact]
        public void MeasureDeepChain()
        {
            var compilation = CreateDeepChainCompilation();
            var metrics = Measure("DeepChain", compilation, "DeepChainUsage.cs");

            Assert.Equal(10, metrics.GeneratedFileCount);
            Assert.True(metrics.UnrelatedEditCached);
            Assert.True(metrics.UsageEditCached);
        }

        [Fact]
        public void MeasureBroadContract()
        {
            var compilation = CreateBroadContractCompilation();
            var metrics = Measure("BroadContract", compilation, "BroadContractUsage.cs");

            Assert.Equal(4, metrics.GeneratedFileCount);
            Assert.True(metrics.UnrelatedEditCached);
            Assert.True(metrics.UsageEditCached);
        }

        [Fact]
        public void MeasureCyclicGenericGraph()
        {
            var compilation = CreateCyclicGenericCompilation();
            var metrics = Measure("CyclicGenericGraph", compilation, "CyclicGenericUsage.cs");

            Assert.Equal(7, metrics.GeneratedFileCount);
            Assert.True(metrics.UnrelatedEditCached);
            Assert.True(metrics.UsageEditCached);
        }

        PerfMetrics Measure(string name, Compilation compilation, string usageFile)
        {
            var options = GeneratorTester.GetParseOptions(compilation);

            // Warmup JIT
            _ = GeneratorTester.CreateDriver(options, new MockSetupGenerator()).RunGenerators(compilation);

            // Cold run
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            var coldAllocBefore = GetAllocatedBytes();
            var sw = Stopwatch.StartNew();
            var driver = GeneratorTester.CreateDriver(options, new MockSetupGenerator()).RunGenerators(compilation);
            sw.Stop();
            var coldAlloc = Math.Max(0, GetAllocatedBytes() - coldAllocBefore);
            var coldMs = sw.Elapsed.TotalMilliseconds;
            var coldResult = driver.GetRunResult();

            // Incremental run 1: unrelated file edit
            var unrelatedTree = compilation.SyntaxTrees.First(t => t.FilePath.EndsWith("Unrelated0.cs", StringComparison.Ordinal));
            var editedUnrelated = compilation.ReplaceSyntaxTree(
                unrelatedTree,
                GeneratorTester.ParseText(unrelatedTree.ToString() + "\n// edit", unrelatedTree.FilePath));

            var incUnrelatedAllocBefore = GetAllocatedBytes();
            sw.Restart();
            var incDriver = driver.RunGenerators(editedUnrelated);
            sw.Stop();
            var incUnrelatedAlloc = Math.Max(0, GetAllocatedBytes() - incUnrelatedAllocBefore);
            var incUnrelatedMs = sw.Elapsed.TotalMilliseconds;
            var incUnrelatedResult = incDriver.GetRunResult();

            var unrelatedCached = IsAllCached(incUnrelatedResult, TrackingNames.DistinctTypes, TrackingNames.Setups);

            // Incremental run 2: edit inside usage file (whitespace/comment change preserving chains)
            var usageTree = editedUnrelated.SyntaxTrees.First(t => t.FilePath.EndsWith(usageFile, StringComparison.Ordinal));
            var editedUsage = editedUnrelated.ReplaceSyntaxTree(
                usageTree,
                GeneratorTester.ParseText(usageTree.ToString() + "\n// usage edit", usageTree.FilePath));

            var incUsageAllocBefore = GetAllocatedBytes();
            sw.Restart();
            var incUsageDriver = incDriver.RunGenerators(editedUsage);
            sw.Stop();
            var incUsageAlloc = Math.Max(0, GetAllocatedBytes() - incUsageAllocBefore);
            var incUsageMs = sw.Elapsed.TotalMilliseconds;
            var incUsageResult = incUsageDriver.GetRunResult();
            var usageCached = IsAllCached(incUsageResult, TrackingNames.DistinctTypes, TrackingNames.Setups);

            var generatedFiles = coldResult.GeneratedTrees
                .Select(t => Path.GetFileName(t.FilePath))
                .Where(f => f != "MockSetupExtensions.OverloadResolutionPriorityAttribute.g.cs")
                .OrderBy(x => x, StringComparer.Ordinal)
                .ToArray();
            output.WriteLine(
                $"[MockSetupGenerator:{name}] Files={generatedFiles.Length} " +
                $"Cold={coldMs:F2}ms/{coldAlloc / 1024.0:F1}KB " +
                $"IncUnrelated={incUnrelatedMs:F2}ms/{incUnrelatedAlloc / 1024.0:F1}KB(cached={unrelatedCached}) " +
                $"IncUsage={incUsageMs:F2}ms/{incUsageAlloc / 1024.0:F1}KB(cached={usageCached})");
            output.WriteLine($"  Generated: {string.Join(", ", generatedFiles)}");

            return new PerfMetrics(generatedFiles.Length, coldMs, coldAlloc, incUnrelatedMs, incUnrelatedAlloc, incUsageMs, incUsageAlloc, unrelatedCached, usageCached);
        }

        static bool IsAllCached(GeneratorDriverRunResult runResult, params string[] trackingNames)
        {
            foreach (var result in runResult.Results)
            {
                if (result.Exception != null)
                    return false;

                var steps = result.TrackedOutputSteps
                    .Concat(result.TrackedSteps.Where(step => trackingNames.Contains(step.Key)));

                foreach (var step in steps)
                {
                    foreach (var (_, reason) in step.Value.SelectMany(run => run.Outputs))
                    {
                        if (reason is not (IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged))
                            return false;
                    }
                }
            }

            return true;
        }

        internal static Compilation CreateDeepChainCompilation()
        {
            var contracts = new StringBuilder();
            contracts.AppendLine("namespace Perf.Deep {");
            for (var i = 0; i < 9; i++)
            {
                contracts.AppendLine($"    public interface IUnused{i} {{ string Tag {{ get; }} }}");
                contracts.AppendLine($"    public interface ILevel{i} {{ ILevel{i + 1} Next(int id); ILevel{i + 1} Child {{ get; }} IUnused{i} Unused {{ get; }} }}");
            }

            contracts.AppendLine("    public interface ILevel9 { string Name { get; set; } void Save(); }");
            contracts.AppendLine("}");

            const string usage =
                """
                using Moq;
                using Perf.Deep;

                namespace Perf.Deep
                {
                    public static class DeepUsage
                    {
                        public static void Run()
                        {
                            var root = new Mock<ILevel0>();
                            root.Next(1).Child.Next(2).Child.Next(3).Child.Next(4).Child.Next(5).Name = "deep";
                            root.Child.Next(10).Child.Next(20).Child.Next(30).Child.Next(40).Child.Save();
                        }
                    }
                }
                """;

            return AddUnrelatedTrees(
                GeneratorTester.CreateCompilation(contracts.ToString())
                    .AddSyntaxTrees(GeneratorTester.ParseText(usage, "DeepChainUsage.cs")));
        }

        internal static Compilation CreateBroadContractCompilation()
        {
            var contracts = new StringBuilder();
            contracts.AppendLine("using System;");
            contracts.AppendLine("namespace Perf.Broad {");
            for (var i = 0; i < 30; i++)
                contracts.AppendLine($"    public interface ISub{i:D2} {{ string Label {{ get; set; }} int Count {{ get; }} }}");
            for (var i = 0; i < 20; i++)
                contracts.AppendLine($"    public interface IProp{i:D2} {{ string Label {{ get; set; }} }}");

            contracts.AppendLine("    public interface IBroadService {");
            for (var i = 0; i < 30; i++)
            {
                contracts.AppendLine($"        ISub{i:D2} GetSub{i:D2}(int id);");
                contracts.AppendLine($"        ISub{i:D2} GetSub{i:D2}(string code, int retry = 0);");
            }
            for (var i = 0; i < 20; i++)
                contracts.AppendLine($"        IProp{i:D2} Prop{i:D2} {{ get; }}");
            for (var i = 0; i < 10; i++)
                contracts.AppendLine($"        int Metric{i:D2}(int x, int y);");
            contracts.AppendLine("        event EventHandler? Changed;");
            contracts.AppendLine("    }");
            contracts.AppendLine("}");

            const string usage =
                """
                using Moq;
                using Perf.Broad;

                namespace Perf.Broad
                {
                    public static class BroadUsage
                    {
                        public static void Run(ISub02 other)
                        {
                            var svc = new Mock<IBroadService>();
                            svc.GetSub01(1).Label = "a";
                            svc.Prop05.Label.Get().Returns("b");
                            svc.GetSub02(2).Returns(other);
                            svc.Verify.GetSub03(3).Label.Get().Never();
                        }
                    }
                }
                """;

            return AddUnrelatedTrees(
                GeneratorTester.CreateCompilation(contracts.ToString())
                    .AddSyntaxTrees(GeneratorTester.ParseText(usage, "BroadContractUsage.cs")));
        }

        internal static Compilation CreateCyclicGenericCompilation()
        {
            const string contracts =
                """
                namespace Perf.Cyclic
                {
                    public interface ILeaf
                    {
                        string Title { get; set; }
                    }

                    public interface INode<T>
                    {
                        INode<T> Next { get; }
                        INode<T> Sibling(int index);
                        T Value { get; }
                    }

                    public interface IAlpha<T>
                    {
                        IBeta<T> Beta { get; }
                        T Data { get; }
                    }

                    public interface IBeta<T>
                    {
                        IAlpha<T> Alpha { get; }
                        string Tag { get; set; }
                    }

                    public interface IWrap<T>
                    {
                        IWrap<IWrap<T>> Deeper { get; }
                        T Unwrap();
                    }
                }
                """;

            const string usage =
                """
                using Moq;
                using Perf.Cyclic;

                namespace Perf.Cyclic
                {
                    public static class CyclicUsage
                    {
                        public static void Run()
                        {
                            var node = new Mock<INode<ILeaf>>();
                            node.Next.Next.Sibling(1).Next.Value.Title = "leaf";

                            var alpha = new Mock<IAlpha<string>>();
                            alpha.Beta.Alpha.Beta.Tag = "ab";

                            var wrap = new Mock<IWrap<ILeaf>>();
                            wrap.Deeper.Deeper.Unwrap().Unwrap().Title = "wrapped";
                        }
                    }
                }
                """;

            return AddUnrelatedTrees(
                GeneratorTester.CreateCompilation(contracts)
                    .AddSyntaxTrees(GeneratorTester.ParseText(usage, "CyclicGenericUsage.cs")));
        }

        static Compilation AddUnrelatedTrees(Compilation compilation)
        {
            var trees = new SyntaxTree[20];
            for (var i = 0; i < trees.Length; i++)
            {
                trees[i] = GeneratorTester.ParseText(
                    $"namespace Unrelated {{ public class Helper{i} {{ public int Compute(int x) => x + {i}; }} }}",
                    $"Unrelated{i}.cs");
            }

            return compilation.AddSyntaxTrees(trees);
        }

        static long GetAllocatedBytes()
        {
#if NET
            return GC.GetTotalAllocatedBytes(precise: true);
#else
            return GC.GetTotalMemory(forceFullCollection: false);
#endif
        }

        readonly struct PerfMetrics
        {
            public PerfMetrics(
                int generatedFileCount,
                double coldMs,
                long coldAllocBytes,
                double incUnrelatedMs,
                long incUnrelatedAllocBytes,
                double incUsageMs,
                long incUsageAllocBytes,
                bool unrelatedEditCached,
                bool usageEditCached)
            {
                GeneratedFileCount = generatedFileCount;
                ColdMs = coldMs;
                ColdAllocBytes = coldAllocBytes;
                IncUnrelatedMs = incUnrelatedMs;
                IncUnrelatedAllocBytes = incUnrelatedAllocBytes;
                IncUsageMs = incUsageMs;
                IncUsageAllocBytes = incUsageAllocBytes;
                UnrelatedEditCached = unrelatedEditCached;
                UsageEditCached = usageEditCached;
            }

            public int GeneratedFileCount { get; }
            public double ColdMs { get; }
            public long ColdAllocBytes { get; }
            public double IncUnrelatedMs { get; }
            public long IncUnrelatedAllocBytes { get; }
            public double IncUsageMs { get; }
            public long IncUsageAllocBytes { get; }
            public bool UnrelatedEditCached { get; }
            public bool UsageEditCached { get; }
        }
    }
}
