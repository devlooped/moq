using System;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Moq.CompiledProxy.UnitTests
{
    public class ChainDiscoveryTests
    {
        const string CompanyContracts =
            """
            using System;

            namespace Domain
            {
                public interface ICompany
                {
                    IDepartment Department(int id);
                    IBilling Billing { get; }
                    IUnused Unused { get; }
                }

                public interface IDepartment
                {
                    IManager Manager { get; }
                    IAuditor Auditor { get; }
                    event EventHandler? Changed;
                }

                public interface IManager
                {
                    string Name { get; }
                    string Title { get; set; }
                    void Save();
                }

                public interface IBilling
                {
                    decimal Total { get; }
                }

                public interface IAuditor
                {
                    IReport Report();
                }

                public interface IReport
                {
                    string Summary { get; }
                }

                public interface IUnused
                {
                    int Code { get; }
                }
            }
            """;

        [Fact]
        public void RegistersOnlyNavigatedTaskResults()
        {
            var compilation = CompiledProxyTester.CreateCompilation("""
                using Moq;
                using System.Threading.Tasks;
                public interface IService
                {
                    ValueTask<IChild> Find(int id);
                    Task<IOther> Other { get; }
                }
                public interface IChild { Task<ILeaf> Next { get; } }
                public interface ILeaf { string Name { get; } }
                public interface IOther { void Save(); }
                class Usage
                {
                    IService Create() => Mock.Of<IService>(m => m.Find(1).Result.Next.Result.Name = "Jane");
                    void Check(Mock<IService> mock) => mock.Verify.Other.Result.Save().Never();
                }
                """);
            var result = CompiledProxyTester.CreateDriver().RunGenerators(compilation).GetRunResult();
            Assert.Empty(result.Diagnostics);
            Assert.Equal(new[] { "global::IChild", "global::ILeaf", "global::IService" },
                CompiledProxyTester.GetRegisteredProxyTypes(result));
        }

        [Fact]
        public void RegistersOnlyProtectedSetupNavigationOnSupportedTargets()
        {
            var compilation = CompiledProxyTester.CreateCompilation("""
                using Moq;
                public interface IChild { int Read(); }
                public interface IOther { int Read(); }
                public abstract class Parent
                {
                    protected abstract IChild Find();
                    protected abstract IOther Other { get; }
                }
                class Usage
                {
                    void Run()
                    {
                        var mock = new Mock<Parent>();
                        mock.Find().Read().Returns(42);
                        mock.Verify.Other.Read().Never();
                    }
                }
                """);
            var result = CompiledProxyTester.CreateDriver().RunGenerators(compilation).GetRunResult();
            Assert.Empty(result.Diagnostics);
            var types = CompiledProxyTester.GetRegisteredProxyTypes(result);
#if NET10_0_OR_GREATER
            Assert.Contains("global::IChild", types);
#else
            Assert.DoesNotContain("global::IChild", types);
#endif
            Assert.DoesNotContain("global::IOther", types);
        }

        [Fact]
        public void RegistersInlineFactoryRootAndRecursiveReceiver()
        {
            var compilation = CompiledProxyTester.CreateCompilation(CompanyContracts, """
                using Domain;
                using Moq;
                class Example
                {
                    ICompany Create() => Mock.Of<ICompany>(m => m.Department(1).Manager.Name.Get().Returns("Jane"));
                }
                """);
            var result = CompiledProxyTester.CreateDriver().RunGenerators(compilation).GetRunResult();
            Assert.Empty(result.Diagnostics);
            Assert.Equal(new[] { "global::Domain.ICompany", "global::Domain.IDepartment", "global::Domain.IManager" },
                CompiledProxyTester.GetRegisteredProxyTypes(result));
        }

        [Fact]
        public void RegistersOnlyNecessaryProxiesForAcceptanceExample()
        {
            var compilation = CompiledProxyTester.CreateCompilation(CompanyContracts,
                """
                using System.IO;
                using Domain;
                using Moq;

                static class Usage
                {
                    static void Run()
                    {
                        var currentName = "Bob";
                        var company = new Mock<ICompany>();
                        company.Department(1).Manager.Name = "Alice";
                        company.Department(2).Manager.Name.Get().Returns(() => currentName);
                        company.Department(Arg<int>.Equal(1)).Manager.Save().Throws<IOException>();
                        company.Verify.Department(1).Manager.Name.Get().Once();
                    }
                }
                """);

            var result = CompiledProxyTester.CreateDriver().RunGenerators(compilation).GetRunResult();

            Assert.Empty(result.Diagnostics);
            Assert.Equal(
                new[]
                {
                    "global::Domain.ICompany",
                    "global::Domain.IDepartment",
                    "global::Domain.IManager",
                },
                CompiledProxyTester.GetRegisteredProxyTypes(result));
        }

        [Fact]
        public void RegistersOnlyTheChildUsedForQualifiedSetup()
        {
            var compilation = CompiledProxyTester.CreateCompilation(
                """
                using Moq;

                public interface IChild { int Get(string key); }
                public interface IOther { int Once(); }
                public interface IParent { IChild Child { get; } IOther Other { get; } }

                static class Helper { public static void Once(object value) { } }

                static class Usage
                {
                    static void Run()
                    {
                        var m = new Mock<IParent>();
                        IChild.Get(m.Child, default).Returns(7);
                        IOther.Once(m.Verify.Other).Never();
                        Helper.Once(m.Other);
                    }
                }
                """);

            var result = CompiledProxyTester.CreateDriver().RunGenerators(compilation).GetRunResult();

            Assert.Empty(result.Diagnostics);
            Assert.Equal(new[] { "global::IChild", "global::IParent" }, CompiledProxyTester.GetRegisteredProxyTypes(result));
        }

        [Fact]
        public void EmitsNoChildProxiesForTerminalConfigurationVerifyOrTrailingDotCompletion()
        {
            var compilation = CompiledProxyTester.CreateCompilation(CompanyContracts,
                """
                using System;
                using Domain;
                using Moq;

                static class Usage
                {
                    static void Run(IDepartment dept, IBilling billing)
                    {
                        var company = new Mock<ICompany>();

                        // Terminal configurations:
                        company.Department(1).Returns(dept);
                        company.Department(2).Throws<InvalidOperationException>();
                        company.Department(3).Callback(() => { });
                        company.Department(4).Once();
                        company.Department(5).CallBase();
                        company.Department(12).Raises("Changed");
                        _ = company.Department(6).Sdk;
                        company.Department(7);
                        company.Billing.Get().Returns(billing);
                        var terminalAlias = company.Department(8);
                        terminalAlias.Returns(dept);

                        // Verification-only paths:
                        company.Verify.Department(9).Auditor.Report().Never();
                        company.Verify.Department(9).Changed.Add().Never();
                        company.Verify.Department(9).Changed.Remove(Arg.Any()).Never();
                        var verify = company.Verify;
                        verify.Department(10).Manager.Name.Get().Once();

                        // Incomplete trailing-dot completion lookahead:
                        company.Department(11).
                    }
                }
                """);

            var result = CompiledProxyTester.CreateDriver().RunGenerators(compilation).GetRunResult();

            Assert.Empty(result.Diagnostics);
            Assert.Equal(
                new[] { "global::Domain.ICompany" },
                CompiledProxyTester.GetRegisteredProxyTypes(result));
        }

        [Fact]
        public void RegistersChildProxyWhenMaterializedViaObjectRaiseOrHelperParameter()
        {
            var compilation = CompiledProxyTester.CreateCompilation(CompanyContracts,
                """
                using Domain;
                using Moq;

                static class Usage
                {
                    static void Run()
                    {
                        var company = new Mock<ICompany>();
                        _ = company.Department(1).Object;
                        company.Department(2).Changed.Raise();
                        ConfigureBilling(company.Billing);
                    }

                    static void ConfigureBilling(IMock<IBilling> billing)
                    {
                        billing.Total.Get().Returns(42m);
                    }
                }
                """);

            var result = CompiledProxyTester.CreateDriver().RunGenerators(compilation).GetRunResult();

            Assert.Empty(result.Diagnostics);
            Assert.Equal(
                new[]
                {
                    "global::Domain.IBilling",
                    "global::Domain.ICompany",
                    "global::Domain.IDepartment",
                },
                CompiledProxyTester.GetRegisteredProxyTypes(result));
        }

        [Fact]
        public void ResolvesOverloadsIndexersGenericsInheritanceAndSplitAliases()
        {
            const string contracts =
                """
                namespace Rich
                {
                    public interface IIntDept { ILeaf Leaf { get; } }
                    public interface ILongDept { IUnused Unused { get; } }
                    public interface IParamsDept { string Tag { get; set; } }
                    public interface IIdxDept { string Tag { get; set; } }
                    public interface ILeaf { string Name { get; set; } }
                    public interface IUnused { string Name { get; set; } }

                    public interface IBase<T>
                    {
                        T Get(int id);
                        ILongDept Get(long id);
                        IParamsDept Group(string key, params int[] ids);
                        IIdxDept this[string key] { get; }
                    }

                    public interface IRoot : IBase<IIntDept>
                    {
                        IBox<U> Box<U>(U seed);
                    }

                    public interface IBox<T>
                    {
                        T Value { get; }
                    }
                }
                """;

            var compilation = CompiledProxyTester.CreateCompilation(contracts,
                """
                using Moq;
                using Rich;

                static class Usage
                {
                    static void Run()
                    {
                        var root = new Mock<IRoot>();
                        var dept = root.Get((int x) => x > 0);
                        var leaf = dept.Leaf;
                        leaf.Name = "split-alias";

                        root.Group("g", 1, 2).Tag = "params";
                        root.Item("k").Tag = "item-indexer";
                        root.Box(Arg<ILeaf>.Any).Value.Name = "inferred-generic";
                    }
                }
                """);

            var result = CompiledProxyTester.CreateDriver().RunGenerators(compilation).GetRunResult();

            Assert.Empty(result.Diagnostics);
            Assert.Equal(
                new[]
                {
                    "global::Rich.IBox<global::Rich.ILeaf>",
                    "global::Rich.IIdxDept",
                    "global::Rich.IIntDept",
                    "global::Rich.ILeaf",
                    "global::Rich.IParamsDept",
                    "global::Rich.IRoot",
                },
                CompiledProxyTester.GetRegisteredProxyTypes(result));
        }

        [Fact]
        public void ExcludesUnsupportedChildTypesFromProxyRegistration()
        {
            const string contracts =
                """
                using System.Threading.Tasks;

                namespace Eligibility
                {
                    public sealed class SealedChild { public virtual string Name => ""; }
                    public class NeedsArgsChild { public NeedsArgsChild(int id) { } public virtual string Name { get; set; } = ""; }
                    public abstract class ProtectedCtorChild { protected ProtectedCtorChild() { } public virtual string Name { get; set; } = ""; }

                    public interface IRoot
                    {
                        SealedChild Sealed { get; }
                        NeedsArgsChild NeedsArgs { get; }
                        ProtectedCtorChild ProtectedCtor { get; }
                        Task<ProtectedCtorChild> AsyncChild();
                    }
                }
                """;

            var compilation = CompiledProxyTester.CreateCompilation(contracts,
                """
                using Eligibility;
                using Moq;

                static class Usage
                {
                    static void Run()
                    {
                        var root = new Mock<IRoot>();
                        root.Sealed.Name = "no";
                        root.NeedsArgs.Name = "no";
                        root.ProtectedCtor.Name = "yes";
                        root.AsyncChild().Result.Name = "yes";
                    }
                }
                """);

            var result = CompiledProxyTester.CreateDriver().RunGenerators(compilation).GetRunResult();

            Assert.Empty(result.Diagnostics);
            Assert.Equal(
                new[]
                {
                    "global::Eligibility.IRoot",
                    "global::Eligibility.ProtectedCtorChild",
                },
                CompiledProxyTester.GetRegisteredProxyTypes(result));
        }

        [Fact]
        public void RegistersChildProxiesInConsumerAssemblyForTwoAssemblyFixture()
        {
            // Assembly A constructs the parent mock and exposes a non-generic helper returning IMock<ICompany>.
            var assemblyA = CompiledProxyTester.CreateCompilation(
                "FixtureAssembly",
                Array.Empty<MetadataReference>(),
                CompanyContracts,
                """
                using Domain;
                using Moq;

                namespace TestFixtures
                {
                    public static class CompanyFixtures
                    {
                        public static IMock<ICompany> CreateCompany() => new Mock<ICompany>();
                    }
                }
                """);

            using var peStream = new MemoryStream();
            var emitResult = assemblyA.Emit(peStream);
            Assert.True(emitResult.Success, string.Join(Environment.NewLine, emitResult.Diagnostics));
            var peRef = MetadataReference.CreateFromImage(peStream.ToArray());

            // Assembly B never creates Mock<ICompany>; it only navigates children via helper & parameter roots.
            var assemblyB = CompiledProxyTester.CreateCompilation(
                "ConsumerAssembly",
                new[] { peRef },
                """
                using Domain;
                using Moq;
                using TestFixtures;

                public static class ConsumerTests
                {
                    public static void ViaHelper()
                    {
                        var company = CompanyFixtures.CreateCompany();
                        company.Department(1).Manager.Name = "Alice";
                    }

                    public static void ViaParameter(IMock<ICompany> company)
                    {
                        company.Billing.Total.Get().Returns(10m);
                    }
                }
                """);

            var result = CompiledProxyTester.CreateDriver().RunGenerators(assemblyB).GetRunResult();

            Assert.Empty(result.Diagnostics);
            // Only the navigated children (IBilling, IDepartment, IManager) are registered in ConsumerAssembly;
            // ICompany was constructed in FixtureAssembly and is NOT redundantly registered here.
            Assert.Equal(
                new[]
                {
                    "global::Domain.IBilling",
                    "global::Domain.IDepartment",
                    "global::Domain.IManager",
                },
                CompiledProxyTester.GetRegisteredProxyTypes(result));
        }

        [Fact]
        public void RegistersChildProxyForReferencedProjectIParentAndExplicitIMockFixtureRoot()
        {
            // Project A: contracts only (CompilationReference).
            var domain = CompiledProxyTester.CreateCompilation(
                "DomainProject",
                Array.Empty<MetadataReference>(),
                """
                namespace ReferencedDomain
                {
                    public interface IParent
                    {
                        IChild Child { get; }
                        ISibling Unused { get; }
                    }

                    public interface IChild
                    {
                        string Name { get; set; }
                    }

                    public interface ISibling
                    {
                        int Value { get; }
                    }
                }
                """);

            // Project B: fixture factory returning IMock<IParent>.
            var fixture = CompiledProxyTester.CreateCompilation(
                "FixtureProject",
                new[] { domain.ToMetadataReference() },
                """
                using Moq;
                using ReferencedDomain;

                namespace Fixtures
                {
                    public static class ParentFixture
                    {
                        public static IMock<IParent> Create() => new Mock<IParent>();
                    }
                }
                """);

            // Project C: references both via CompilationReference and navigates parent.Child.Name = "Alice".
            var consumer = CompiledProxyTester.CreateCompilation(
                "ConsumerProject",
                new[] { domain.ToMetadataReference(), fixture.ToMetadataReference() },
                """
                using Fixtures;
                using Moq;
                using ReferencedDomain;

                public static class Tests
                {
                    public static void Run()
                    {
                        IMock<IParent> parent = ParentFixture.Create();
                        parent.Child.Name = "Alice";
                    }
                }
                """);

            var result = CompiledProxyTester.CreateDriver().RunGenerators(consumer).GetRunResult();

            Assert.Empty(result.Diagnostics);
            Assert.Equal(
                new[] { "global::ReferencedDomain.IChild" },
                CompiledProxyTester.GetRegisteredProxyTypes(result));
        }

        [Fact]
        public void RecognizesNewRecursiveHandlesWithoutRegisteringProxiesForVerificationHandles()
        {
            const string contractTypes =
                """
                using System;

                namespace Moq
                {
                    public interface IRecursiveSetup<TDelegate, TResult> : ISetup<TDelegate, TResult>, IMock<TResult> where TResult : class { }
                    public interface IRecursivePropertySetup<TGetter, TResult> : IPropertySetup<TGetter, TResult>, IMock<TResult> where TResult : class { }
                    public interface IRecursivePropertySetup<TGetter, TSetter, TResult> : IPropertySetup<TGetter, TSetter, TResult>, IMock<TResult> where TResult : class { }

                    public class Verification
                    {
                        public void Once() { }
                        public void Never() { }
                        public void AtLeastOnce() { }
                        public void Exactly(int count) { }
                    }

                    public class Verification<T> : Verification { }
                    public class VerificationProperty<T> : Verification<T>
                    {
                        public Verification<T> Get() => this;
                    }
                    public class WritableVerificationProperty<T> : VerificationProperty<T>
                    {
                        public Verification Set(Arg<T> value) => this;
                    }
                }
                """;

            var compilation = CompiledProxyTester.CreateCompilation(contractTypes, CompanyContracts,
                """
                using System;
                using Domain;
                using Moq;

                static class Usage
                {
                    static void FromRecursiveHandle(IRecursiveSetup<Func<int, IDepartment>, IDepartment> dept)
                    {
                        dept.Manager.Name = "Alice";
                    }

                    static void FromVerificationHandles(
                        Verification<ICompany> verify,
                        WritableVerificationProperty<IDepartment> deptVerify)
                    {
                        verify.Billing.Total.Get().AtLeastOnce();
                        deptVerify.Auditor.Report().Never();
                    }
                }
                """);

            var result = CompiledProxyTester.CreateDriver().RunGenerators(compilation).GetRunResult();

            Assert.Empty(result.Diagnostics);
            // Only IManager (navigated child of recursive setup handle) gets a proxy registration;
            // Verification<T> / WritableVerificationProperty<T> never register proxies.
            Assert.Equal(
                new[] { "global::Domain.IManager" },
                CompiledProxyTester.GetRegisteredProxyTypes(result));
        }

        [Fact]
        public void KeepsOnlyNecessaryRegistrationsAcrossStuntsDiskCacheHits()
        {
            var cacheDir = Path.Combine(Path.GetTempPath(), "moq-step4-cache-" + Guid.NewGuid().ToString("N"));
            try
            {
                // Run 1 populates the disk cache with ICompany, IDepartment, IManager, AND IBilling.
                var first = CompiledProxyTester.CreateCompilation(CompanyContracts,
                    """
                    using Domain;
                    using Moq;

                    static class Usage
                    {
                        static void Run()
                        {
                            var company = new Mock<ICompany>();
                            company.Department(1).Manager.Name = "Alice";
                            company.Billing.Total.Get().Returns(5m);
                        }
                    }
                    """);

                var firstResult = CompiledProxyTester.CreateDriver(cacheDir).RunGenerators(first).GetRunResult();
                Assert.Equal(
                    new[]
                    {
                        "global::Domain.IBilling",
                        "global::Domain.ICompany",
                        "global::Domain.IDepartment",
                        "global::Domain.IManager",
                    },
                    CompiledProxyTester.GetRegisteredProxyTypes(firstResult));

                // Run 2 hits the warm disk cache for ICompany/IDepartment/IManager, drops IBilling navigation
                // (makes it terminal), and adds Verify-only IAuditor. Only the 3 necessary proxies must register.
                var second = CompiledProxyTester.CreateCompilation(CompanyContracts,
                    """
                    using Domain;
                    using Moq;

                    static class Usage
                    {
                        static void Run(IBilling billing)
                        {
                            var company = new Mock<ICompany>();
                            company.Department(1).Manager.Name = "Alice";
                            company.Billing.Get().Returns(billing);
                            company.Verify.Department(2).Auditor.Report().Never();
                        }
                    }
                    """);

                var secondResult = CompiledProxyTester.CreateDriver(cacheDir).RunGenerators(second).GetRunResult();
                Assert.Empty(secondResult.Diagnostics);
                Assert.Equal(
                    new[]
                    {
                        "global::Domain.ICompany",
                        "global::Domain.IDepartment",
                        "global::Domain.IManager",
                    },
                    CompiledProxyTester.GetRegisteredProxyTypes(secondResult));

                // Run 3: repeat on the same compilation with a hot cache -> exact same minimal set.
                var thirdResult = CompiledProxyTester.CreateDriver(cacheDir).RunGenerators(second).GetRunResult();
                Assert.Empty(thirdResult.Diagnostics);
                Assert.Equal(
                    CompiledProxyTester.GetRegisteredProxyTypes(secondResult),
                    CompiledProxyTester.GetRegisteredProxyTypes(thirdResult));
            }
            finally
            {
                if (Directory.Exists(cacheDir))
                    Directory.Delete(cacheDir, recursive: true);
            }
        }

        [Fact]
        public void DiscoversMockRepositoryOfWrapMultiInterfaceAndRecursiveChains()
        {
            var compilation = CompiledProxyTester.CreateCompilation(
                """
                using System;
                using Moq;

                namespace RepoDomain
                {
                    public interface IRepoOnlyService { int Compute(int value); }
                    public interface IRepoWrapService { int Run(); }
                    public interface IRepoInferredWrapService { int Run(); }
                    public interface IRepoParent { IRepoChild Child { get; } }
                    public interface IRepoChild { int Value { get; } int Ping(); }
                    public sealed class RealWrap : IRepoWrapService { public int Run() => 1; }
                    public sealed class RealInferredWrap : IRepoInferredWrapService { public int Run() => 2; }
                }

                class Usage
                {
                    readonly MockRepository fieldRepo = new();

                    void Run()
                    {
                        var repo = new MockRepository();
                        var service = repo.Of<RepoDomain.IRepoOnlyService>();
                        var combo = repo.Of<RepoDomain.IRepoOnlyService, IDisposable>();
                        var wrapped = repo.Wrap<RepoDomain.IRepoWrapService>(new RepoDomain.RealWrap());
                        RepoDomain.IRepoInferredWrapService inferredTarget = new RepoDomain.RealInferredWrap();
                        var inferredWrapped = fieldRepo.Wrap(inferredTarget);
                        repo.Of<RepoDomain.IRepoParent>().Child.Value.Get().Returns(42);
                        fieldRepo.Of<RepoDomain.IRepoParent>().Child.Ping().Returns(7);
                    }
                }
                """);

            var result = CompiledProxyTester.CreateDriver().RunGenerators(compilation).GetRunResult();

            Assert.Empty(result.Diagnostics);
            Assert.Equal(
                new[]
                {
                    "global::RepoDomain.IRepoChild",
                    "global::RepoDomain.IRepoInferredWrapService",
                    "global::RepoDomain.IRepoOnlyService",
                    "global::RepoDomain.IRepoParent",
                    "global::RepoDomain.IRepoWrapService",
                    "global::System.IDisposable",
                },
                CompiledProxyTester.GetRegisteredProxyTypes(result));
        }
    }
}
