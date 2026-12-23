using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Moq.CompiledProxy.UnitTests
{
    public class GenerateMockAttributeTests
    {
        [Fact]
        public void GeneratesProxyForSingleInterfaceAssemblyAttribute()
        {
            var compilation = CompiledProxyTester.CreateCompilation(
                """
                using Moq;

                [assembly: GenerateMock<Domain.IRegistered>]

                namespace Domain
                {
                    public interface IRegistered
                    {
                        int Compute(int value);
                    }
                }
                """);

            var driver = CompiledProxyTester.CreateDriver().RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
            var result = driver.GetRunResult();

            Assert.Empty(diagnostics);
            Assert.Empty(result.Diagnostics);
            Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
            Assert.Equal(new[] { "global::Domain.IRegistered" }, CompiledProxyTester.GetRegisteredProxyTypes(result));
        }

        [Fact]
        public void GeneratesProxyForMultiInterfaceAssemblyAttributeUpToArity17()
        {
            var interfaces = string.Join("\n", Enumerable.Range(0, 17).Select(i =>
                $"    public interface I{i} {{ int Read{i}(); }}"));
            var arity10Args = string.Join(", ", Enumerable.Range(0, 10).Select(i => $"Domain.I{i}"));
            var arity17Args = string.Join(", ", Enumerable.Range(0, 17).Select(i => $"Domain.I{i}"));
            var baseWith16Args = "Domain.BaseService, " + string.Join(", ", Enumerable.Range(1, 16).Select(i => $"Domain.I{i}"));

            var compilation = CompiledProxyTester.CreateCompilation(
                $$"""
                using Moq;

                [assembly: GenerateMock<{{arity10Args}}>]
                [assembly: GenerateMock<{{arity17Args}}>]
                [assembly: GenerateMock<{{baseWith16Args}}>]

                namespace Domain
                {
                    public abstract class BaseService
                    {
                        public abstract string Name { get; }
                    }
                {{interfaces}}
                }
                """);

            var driver = CompiledProxyTester.CreateDriver().RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
            var result = driver.GetRunResult();

            Assert.Empty(diagnostics);
            Assert.Empty(result.Diagnostics);
            Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));

            var registered = CompiledProxyTester.GetRegisteredProxyTypes(result);
            Assert.Contains("global::Domain.BaseService", registered);
            for (var i = 0; i < 17; i++)
                Assert.Contains($"global::Domain.I{i}", registered);

            var registrationsSource = CompiledProxyTester.GetRegistrationsSource(result);
            Assert.Contains("global::Domain.I16", registrationsSource);
        }

        [Fact]
        public void IgnoresStuntAssemblyAttribute()
        {
            var compilation = CompiledProxyTester.CreateCompilation(
                """
                using Stunts;

                [assembly: Stunt<Domain.IStuntOnly>]

                namespace Domain
                {
                    public interface IStuntOnly
                    {
                        void Run();
                    }
                }
                """);

            var driver = CompiledProxyTester.CreateDriver().RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
            var result = driver.GetRunResult();

            Assert.Empty(diagnostics);
            Assert.Empty(result.Diagnostics);
            Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
            Assert.Empty(CompiledProxyTester.GetRegisteredProxyTypes(result));
        }
    }
}
