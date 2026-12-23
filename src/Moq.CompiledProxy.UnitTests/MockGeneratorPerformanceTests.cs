using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Xunit;
using Xunit.Abstractions;

namespace Moq.CompiledProxy.UnitTests
{
    public class MockGeneratorPerformanceTests
    {
        readonly ITestOutputHelper output;

        public MockGeneratorPerformanceTests(ITestOutputHelper output) => this.output = output;

        [Fact]
        public void MeasureDeepChain()
        {
            var compilation = CreateDeepChainCompilation();
            Measure("DeepChain", compilation, "DeepChainUsage.cs", expectedContracts: 10);
        }

        [Fact]
        public void MeasureBroadContract()
        {
            var compilation = CreateBroadContractCompilation();
            Measure("BroadContract", compilation, "BroadContractUsage.cs", expectedContracts: 3);
        }

        [Fact]
        public void MeasureCyclicGenericGraph()
        {
            var compilation = CreateCyclicGenericCompilation();
            Measure("CyclicGenericGraph", compilation, "CyclicGenericUsage.cs", expectedContracts: 7);
        }

        void Measure(string name, Compilation compilation, string usageFile, int expectedContracts)
        {
            var cacheDir = Path.Combine(Path.GetTempPath(), "moq-perf-cache-" + Guid.NewGuid().ToString("N"));
            try
            {
                // Warmup JIT
                _ = CompiledProxyTester.CreateDriver().RunGenerators(compilation);

                // Cold run (empty Stunts disk cache)
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();

                var coldAllocBefore = GetAllocatedBytes();
                var sw = Stopwatch.StartNew();
                var driver = CompiledProxyTester.CreateDriver(cacheDir).RunGenerators(compilation);
                sw.Stop();
                var coldAlloc = Math.Max(0, GetAllocatedBytes() - coldAllocBefore);
                var coldMs = sw.Elapsed.TotalMilliseconds;
                var coldResult = driver.GetRunResult();

                // Warm disk cache run (new driver, same StuntsCacheDir)
                var warmAllocBefore = GetAllocatedBytes();
                sw.Restart();
                var warmDriver = CompiledProxyTester.CreateDriver(cacheDir).RunGenerators(compilation);
                sw.Stop();
                var warmAlloc = Math.Max(0, GetAllocatedBytes() - warmAllocBefore);
                var warmMs = sw.Elapsed.TotalMilliseconds;
                var warmResult = warmDriver.GetRunResult();

                // Incremental run 1: unrelated file edit on same driver
                var unrelatedTree = compilation.SyntaxTrees.First(t => t.FilePath.EndsWith("Unrelated0.cs", StringComparison.Ordinal));
                var editedUnrelated = compilation.ReplaceSyntaxTree(
                    unrelatedTree,
                    CompiledProxyTester.ParseText(unrelatedTree.ToString() + "\n// edit", unrelatedTree.FilePath));

                var incUnrelatedAllocBefore = GetAllocatedBytes();
                sw.Restart();
                var incDriver = driver.RunGenerators(editedUnrelated);
                sw.Stop();
                var incUnrelatedAlloc = Math.Max(0, GetAllocatedBytes() - incUnrelatedAllocBefore);
                var incUnrelatedMs = sw.Elapsed.TotalMilliseconds;

                // Incremental run 2: edit inside usage file
                var usageTree = editedUnrelated.SyntaxTrees.First(t => t.FilePath.EndsWith(usageFile, StringComparison.Ordinal));
                var editedUsage = editedUnrelated.ReplaceSyntaxTree(
                    usageTree,
                    CompiledProxyTester.ParseText(usageTree.ToString() + "\n// usage edit", usageTree.FilePath));

                var incUsageAllocBefore = GetAllocatedBytes();
                sw.Restart();
                _ = incDriver.RunGenerators(editedUsage);
                sw.Stop();
                var incUsageAlloc = Math.Max(0, GetAllocatedBytes() - incUsageAllocBefore);
                var incUsageMs = sw.Elapsed.TotalMilliseconds;

                var coldFiles = CompiledProxyTester.GetGeneratedHintNames(coldResult);
                var warmFiles = CompiledProxyTester.GetGeneratedHintNames(warmResult);
                var coldRegs = CompiledProxyTester.GetRegisteredProxyTypes(coldResult);
                var warmRegs = CompiledProxyTester.GetRegisteredProxyTypes(warmResult);

                Assert.Equal(coldFiles, warmFiles);
                Assert.Equal(coldRegs, warmRegs);

                output.WriteLine(
                    $"[MockGenerator:{name}] Files={coldFiles.Length} Regs={coldRegs.Length} " +
                    $"Cold={coldMs:F2}ms/{coldAlloc / 1024.0:F1}KB " +
                    $"WarmCache={warmMs:F2}ms/{warmAlloc / 1024.0:F1}KB " +
                    $"IncUnrelated={incUnrelatedMs:F2}ms/{incUnrelatedAlloc / 1024.0:F1}KB " +
                    $"IncUsage={incUsageMs:F2}ms/{incUsageAlloc / 1024.0:F1}KB");
                output.WriteLine($"  Registered: {string.Join(", ", coldRegs)}");
                Assert.Equal(expectedContracts, coldRegs.Length);
                var shared = compilation.GetTypeByMetadataName("Stunts.StuntDispatch") != null;
                Assert.Equal(shared ? 1 : 0, coldFiles.Count(f => f == "CompiledInterfaceMock.g.cs"));
                Assert.Equal(1, coldFiles.Count(f => f == "MockFactoryInitializer.g.cs"));
                // One source per proxy, the registrations, the factory initializer and, when supported, one shared base.
                Assert.Equal(expectedContracts + 2 + (shared ? 1 : 0), coldFiles.Length);
            }
            finally
            {
                if (Directory.Exists(cacheDir))
                    Directory.Delete(cacheDir, recursive: true);
            }
        }

        static Compilation CreateDeepChainCompilation()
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
                CompiledProxyTester.CreateCompilation(contracts.ToString())
                    .AddSyntaxTrees(CompiledProxyTester.ParseText(usage, "DeepChainUsage.cs")));
        }

        static Compilation CreateBroadContractCompilation()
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
                CompiledProxyTester.CreateCompilation(contracts.ToString())
                    .AddSyntaxTrees(CompiledProxyTester.ParseText(usage, "BroadContractUsage.cs")));
        }

        static Compilation CreateCyclicGenericCompilation()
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
                CompiledProxyTester.CreateCompilation(contracts)
                    .AddSyntaxTrees(CompiledProxyTester.ParseText(usage, "CyclicGenericUsage.cs")));
        }

        static long GetAllocatedBytes()
        {
#if NET
            return GC.GetTotalAllocatedBytes(precise: true);
#else
            return GC.GetTotalMemory(forceFullCollection: false);
#endif
        }

        static Compilation AddUnrelatedTrees(Compilation compilation)
        {
            var trees = new SyntaxTree[20];
            for (var i = 0; i < trees.Length; i++)
            {
                trees[i] = CompiledProxyTester.ParseText(
                    $"namespace Unrelated {{ public class Helper{i} {{ public int Compute(int x) => x + {i}; }} }}",
                    $"Unrelated{i}.cs");
            }

            return compilation.AddSyntaxTrees(trees);
        }
    }
}
