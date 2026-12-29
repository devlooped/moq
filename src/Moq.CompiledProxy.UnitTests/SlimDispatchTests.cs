using System.Linq;
using Xunit;

namespace Moq.CompiledProxy.UnitTests
{
    public class SlimDispatchTests
    {
        [Theory]
        [InlineData("")]
        [InlineData(": IParent")]
        public void OrdinaryUnaryMethodsTrySlimDispatchBeforeThePipeline(string inheritance)
        {
            var compilation = CompiledProxyTester.CreateCompilation($$"""
                using Moq;
                public interface IParent { }
                public interface ILookup {{inheritance}} { int Read(int key); }
                public class Test { void Run() { var mock = new Mock<ILookup>(); } }
                """);
            var result = CompiledProxyTester.CreateDriver().RunGeneratorsAndUpdateCompilation(compilation, out var output, out _).GetRunResult();
            Assert.Empty(result.Diagnostics);
            Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error));
            var source = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("ILookupMock.cs")).ToString();
            if (compilation.GetTypeByMetadataName("Stunts.StuntDispatch") == null)
            {
                Assert.Contains("TryInvoke<int, int>(\"Read\", key", source);
                Assert.Contains("MockRuntime.GetOrCreate(this, ref this.mock)", source);
                return;
            }
            Assert.Contains("global::Moq.Sdk.CompiledInterfaceMock", source);
            Assert.Contains("base.__MoqInvoke<int, int>(\"Read\", 0, key)", source);
            var shared = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("CompiledInterfaceMock.g.cs")).ToString();
            Assert.Contains("TryInvoke<TArg, TResult>", shared);
            Assert.Contains("MockRuntime.GetOrCreate(this, ref runtime)", shared);
        }

        [Fact]
        public void ProtectedGenericOverrideUsesClosedMethodMetadataUnderNativeAot()
        {
            var compilation = CompiledProxyTester.CreateCompilation("""
                using Moq;
                public abstract class Catalog
                {
                    protected abstract T Read<T>(T value) where T : class;
                }
                public class Test { void Run() { var mock = new Mock<Catalog>(); } }
                """);
            var result = CompiledProxyTester.CreateDriver(publishAot: true)
                .RunGeneratorsAndUpdateCompilation(compilation, out var output, out _).GetRunResult();
            Assert.Empty(result.Diagnostics);
            Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error));
            var source = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("CatalogMock.cs")).ToString();
            Assert.DoesNotContain("MakeGenericMethod", source);
        }

        [Fact]
        public void ParameterlessClassProxyKeepsItsBaseConstructorAndOverrides()
        {
            var compilation = CompiledProxyTester.CreateCompilation("""
                using Moq;
                public class Lookup
                {
                    public Lookup() => Read(1);
                    public virtual int Read(int key) => key;
                }
                public class Test { void Run() { var mock = new Mock<Lookup>(); } }
                """);
            var result = CompiledProxyTester.CreateDriver().RunGeneratorsAndUpdateCompilation(compilation, out var output, out _).GetRunResult();
            Assert.Empty(result.Diagnostics);
            Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error));
            var proxy = output.GetTypeByMetadataName("Mocks.LookupMock");
            Assert.NotNull(proxy);
            Assert.Equal("Lookup", proxy.BaseType!.Name);
            Assert.True(proxy.GetMembers("Read").Single().IsOverride);
        }
    }
}
