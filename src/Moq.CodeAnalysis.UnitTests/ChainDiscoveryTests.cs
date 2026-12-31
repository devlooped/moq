using System;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using static Moq.CodeAnalysis.MockSetupGenerator;

namespace Moq.CodeAnalysis.UnitTests
{
    public class ChainDiscoveryTests
    {
        const string PriorityAttributeHintName = "MockSetupExtensions.OverloadResolutionPriorityAttribute.g.cs";

        const string CompanyContracts =
            """
            using System;
            using System.Threading.Tasks;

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
        public void DiscoversRecursiveInlineConfigurationWithLegacyPredicateOverload()
        {
            var compilation = GeneratorTester.CreateCompilation(CompanyContracts, """
                using Domain;
                using Moq;
                class Example
                {
                    ICompany Create() => Mock.Of<ICompany>(m => m.Department(1).Manager.Name.Get().Returns("Jane"));
                }
                """);
            new MockSetupGenerator().Run(compilation, out _);
        }

        [Fact]
        public void DiscoversAcceptanceExampleChainWithoutUnreferencedSiblings()
        {
            var result = RunGenerator(CompanyContracts,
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

            Assert.Empty(result.Diagnostics);
            Assert.Equal(
                new[]
                {
                    "MockSetupExtensions.Domain.ICompany.g.cs",
                    "MockSetupExtensions.Domain.IDepartment.g.cs",
                    "MockSetupExtensions.Domain.IManager.g.cs",
                },
                SetupHintNames(result));
        }

        [Fact]
        public void DistinguishesNavigationFromTerminalConfiguration()
        {
            var result = RunGenerator(CompanyContracts,
                """
                using System;
                using Domain;
                using Moq;

                static class Usage
                {
                    static void Run(IDepartment dept, IBilling billing, IManager mgr)
                    {
                        var company = new Mock<ICompany>();
                        // Terminal configurations must NOT discover child types:
                        company.Department(1).Returns(dept);
                        company.Department(2).Throws<InvalidOperationException>();
                        company.Department(3).Callback(() => { });
                        company.Department(4).Once();
                        company.Department(5).Never();
                        company.Department(6).AtLeastOnce();
                        company.Department(7).Exactly(2);
                        company.Department(8).Verifiable();
                        company.Department(9).CallBase();
                        company.Department(13).AtMostOnce();
                        company.Department(14).AtLeast(2);
                        company.Department(15).AtMost(3);
                        company.Department(16).Between(1, 3);
                        company.Department(17).Occurs(Moq.Sdk.Times.Between(1, 2));
                        company.Verify.Department(18).Once("custom");
                        company.Verify.Department(19).Never("custom");
                        company.Verify.Department(20).AtLeastOnce("custom");
                        company.Verify.Department(21).AtMostOnce();
                        company.Verify.Department(22).AtMostOnce("custom");
                        company.Verify.Department(23).Exactly(2, "custom");
                        company.Verify.Department(24).AtLeast(2);
                        company.Verify.Department(25).AtLeast(2, "custom");
                        company.Verify.Department(26).AtMost(3);
                        company.Verify.Department(27).AtMost(3, "custom");
                        company.Verify.Department(28).Between(1, 3);
                        company.Verify.Department(29).Between(1, 3, "custom");
                        company.Verify.Department(30).Occurs(Moq.Sdk.Times.Once);
                        company.Verify.Department(31).Occurs(Moq.Sdk.Times.Between(1, 3), "custom");
                        company.Department(32).Then().Returns(dept);
                        company.Department(33).Returns(dept).Then().Returns(dept);
                        company.Department(34).ReturnsMany(dept, dept);
                        company.Department(35).ReturnsMany(new[] { dept });
                        company.Billing.ReturnsMany(billing, billing);
                        company.Department(36).WhenState("Connected").Returns(dept);
                        company.Department(37).Returns(dept).TransitionsTo("Connected");
                        company.Department(38).Returns(dept).Then().Returns(dept).Loop();
                        _ = company.Department(10).Sdk;
                        company.Department(11);
                        company.Billing.Get().Returns(billing);
                        company.Billing.Returns(billing);
                        var terminalAlias = company.Department(12);
                        terminalAlias.Returns(dept);
                    }
                }
                """);

            Assert.Empty(result.Diagnostics);
            Assert.Equal(
                new[] { "MockSetupExtensions.Domain.ICompany.g.cs" },
                SetupHintNames(result));
        }

        [Fact]
        public void DiscoversVerifyChainsAndVerifyAliasesForSetupExtensions()
        {
            var result = RunGenerator(CompanyContracts,
                """
                using Domain;
                using Moq;

                static class Usage
                {
                    static void Run()
                    {
                        var company = new Mock<ICompany>();
                        company.Verify.Department(1).Auditor.Report().Never();

                        var verify = company.Verify;
                        var dept = verify.Department(2);
                        dept.Manager.Name.Get().Once();
                    }
                }
                """);

            Assert.Empty(result.Diagnostics);
            Assert.Equal(
                new[]
                {
                    "MockSetupExtensions.Domain.IAuditor.g.cs",
                    "MockSetupExtensions.Domain.ICompany.g.cs",
                    "MockSetupExtensions.Domain.IDepartment.g.cs",
                    "MockSetupExtensions.Domain.IManager.g.cs",
                },
                SetupHintNames(result));
        }

        [Fact]
        public void ProvidesOneLevelLookaheadForIncompleteTrailingDotOnlyOnReferencedMembers()
        {
            var result = RunGenerator(CompanyContracts,
                """
                using Domain;
                using Moq;

                static class Usage
                {
                    static void Run()
                    {
                        var company = new Mock<ICompany>();
                        company.Department(1).
                    }
                }
                """);

            Assert.Empty(result.Diagnostics);
            Assert.Equal(
                new[]
                {
                    "MockSetupExtensions.Domain.ICompany.g.cs",
                    "MockSetupExtensions.Domain.IDepartment.g.cs",
                },
                SetupHintNames(result));
        }

        [Fact]
        public void ProvidesOneLevelLookaheadForAliasedAndVerifyTrailingDot()
        {
            var result = RunGenerator(CompanyContracts,
                """
                using Domain;
                using Moq;

                static class Usage
                {
                    static void TrailingAlias()
                    {
                        var company = new Mock<ICompany>();
                        var dept = company.Department(1);
                        dept.
                    }

                    static void TrailingVerify()
                    {
                        var company = new Mock<ICompany>();
                        company.Verify.Billing.
                    }
                }
                """);

            Assert.Empty(result.Diagnostics);
            Assert.Equal(
                new[]
                {
                    "MockSetupExtensions.Domain.IBilling.g.cs",
                    "MockSetupExtensions.Domain.ICompany.g.cs",
                    "MockSetupExtensions.Domain.IDepartment.g.cs",
                },
                SetupHintNames(result));
        }

        [Fact]
        public void ResolvesOverloadsWithArgPredicatesOptionalNamedParamsRefOutAndCasts()
        {
            const string contracts =
                """
                using System;

                namespace Overloads
                {
                    public interface IIntRes { string Tag { get; set; } }
                    public interface ILongRes { string Tag { get; set; } }
                    public interface IStringRes { string Tag { get; set; } }
                    public interface IOptRes { string Tag { get; set; } }
                    public interface IParamsRes { string Tag { get; set; } }
                    public interface IRefRes { string Tag { get; set; } }
                    public interface IFuncRes { string Tag { get; set; } }
                    public interface INullableIntRes { string Tag { get; set; } }
                    public interface IUnusedRes { string Tag { get; set; } }

                    public interface IApi
                    {
                        IIntRes Pick(int x);
                        ILongRes Pick(long x);
                        IStringRes Pick(string? name);
                        IOptRes Pick(int x, string? region = null);
                        IParamsRes Collect(string prefix, params int[] ids);
                        IRefRes TryFetch(ref int id, out string tag);
                        IFuncRes Filter(Func<int, bool> predicate);
                        IUnusedRes Filter(int id);
                        INullableIntRes Maybe(int? x);
                        IUnusedRes Maybe(string? s);
                    }
                }
                """;

            var result = RunGenerator(contracts,
                """
                using Moq;
                using Overloads;

                static class Usage
                {
                    static void Run(IMock<IApi> api)
                    {
                        Arg<int> refId = 5;
                        api.Pick(1).Tag = "int-literal";
                        api.Pick((long)1).Tag = "long-cast";
                        api.Pick(Arg<long>.Any).Tag = "arg-long";
                        api.Pick((int x) => x > 0).Tag = "typed-lambda-int";
                        api.Pick(s => s.Length > 0).Tag = "probe-lambda-string";
                        api.Pick(region: "US", x: 1).Tag = "named-optional";
                        api.Collect("eng", 1, 2, 3).Tag = "params-expanded";
                        api.Collect("eng", Arg<int[]>.Any).Tag = "params-whole-array";
                        api.TryFetch(ref refId, out _).Tag = "ref-out";
                        api.Filter(x => x > 0).Tag = "competing-delegate";
                        api.Maybe((int?)null).Tag = "nullable-int-cast";
                    }
                }
                """);

            Assert.Empty(result.Diagnostics);
            Assert.Equal(
                new[]
                {
                    "MockSetupExtensions.Overloads.IApi.g.cs",
                    "MockSetupExtensions.Overloads.IFuncRes.g.cs",
                    "MockSetupExtensions.Overloads.IIntRes.g.cs",
                    "MockSetupExtensions.Overloads.ILongRes.g.cs",
                    "MockSetupExtensions.Overloads.INullableIntRes.g.cs",
                    "MockSetupExtensions.Overloads.IOptRes.g.cs",
                    "MockSetupExtensions.Overloads.IParamsRes.g.cs",
                    "MockSetupExtensions.Overloads.IRefRes.g.cs",
                    "MockSetupExtensions.Overloads.IStringRes.g.cs",
                },
                SetupHintNames(result));
        }

        [Fact]
        public void ResolvesIndexersViaItemAndBracketSyntaxIncludingParams()
        {
            const string contracts =
                """
                namespace Indexers
                {
                    public interface IByInt { string Label { get; set; } }
                    public interface IByString { string Label { get; set; } }
                    public interface IByParams { string Label { get; set; } }
                    public interface IUnused { string Label { get; set; } }

                    public interface IStore
                    {
                        IByInt this[int index] { get; }
                        IByString this[string key] { get; }
                        IByParams this[string prefix, params int[] parts] { get; }
                        IUnused this[long unused] { get; }
                    }
                }
                """;

            var result = RunGenerator(contracts,
                """
                using Indexers;
                using Moq;

                static class Usage
                {
                    static void Run(IMock<IStore> store)
                    {
                        store.Item(1).Label = "int";
                        store.Item(Arg<string>.Any).Label = "str";
                        store.Item("p", 1, 2).Label = "params";
                        store[2].Label = "bracket-int";
                        store["k"].Label = "bracket-str";
                    }
                }
                """);

            Assert.Empty(result.Diagnostics);
            Assert.Equal(
                new[]
                {
                    "MockSetupExtensions.Indexers.IByInt.g.cs",
                    "MockSetupExtensions.Indexers.IByParams.g.cs",
                    "MockSetupExtensions.Indexers.IByString.g.cs",
                    "MockSetupExtensions.Indexers.IStore.g.cs",
                },
                SetupHintNames(result));
        }

        [Fact]
        public void ResolvesInheritedMembersHidingAndGenericSubstitution()
        {
            const string contracts =
                """
                namespace Inheritance
                {
                    public interface IBaseChild { string Name { get; set; } }
                    public interface IDerivedChild { string Name { get; set; } }
                    public interface ILeaf { string Name { get; set; } }
                    public interface IInferred { string Name { get; set; } }
                    public interface IHidden { string Name { get; set; } }

                    public interface IBaseRepo<T>
                    {
                        T Find(int id);
                        IHidden ReplaceMe();
                    }

                    public interface IDerivedRepo : IBaseRepo<IDerivedChild>
                    {
                        new IBaseChild ReplaceMe();
                        IBox<U> Wrap<U>(U item);
                        TResult Resolve<TResult>(int id);
                    }

                    public interface IBox<T>
                    {
                        T Value { get; }
                    }

                    public abstract class BaseService<T>
                    {
                        public virtual T GetItem() => default!;
                        public IHidden NonVirtual() => default!;
                    }

                    public class ConcreteService : BaseService<ILeaf>
                    {
                    }
                }
                """;

            var result = RunGenerator(contracts,
                """
                using Inheritance;
                using Moq;

                static class Usage
                {
                    static void Run()
                    {
                        var repo = new Mock<IDerivedRepo>();
                        repo.Find(1).Name = "from-generic-base";
                        repo.ReplaceMe().Name = "hiding-derived-wins";
                        repo.Resolve<ILeaf>(2).Name = "explicit-generic-method";
                        repo.Wrap(Arg<IInferred>.Any).Value.Name = "inferred-generic-method";

                        var svc = new Mock<ConcreteService>();
                        svc.GetItem().Name = "virtual-class-base";
                    }
                }
                """);

            Assert.Empty(result.Diagnostics);
            var hints = SetupHintNames(result);
            Assert.Equal(7, hints.Length);
            Assert.Contains("MockSetupExtensions.Inheritance.ConcreteService.g.cs", hints);
            Assert.Contains("MockSetupExtensions.Inheritance.IBaseChild.g.cs", hints);
            Assert.Contains(hints, h => h.StartsWith("MockSetupExtensions.Inheritance.IBox_Inheritance.IInferred_.", StringComparison.Ordinal));
            Assert.Contains("MockSetupExtensions.Inheritance.IDerivedChild.g.cs", hints);
            Assert.Contains("MockSetupExtensions.Inheritance.IDerivedRepo.g.cs", hints);
            Assert.Contains("MockSetupExtensions.Inheritance.IInferred.g.cs", hints);
            Assert.Contains("MockSetupExtensions.Inheritance.ILeaf.g.cs", hints);
        }

        [Fact]
        public void HandlesCastsAsConditionalAccessAndSplitAliases()
        {
            const string contracts =
                """
                namespace Aliases
                {
                    public interface IBase { IBaseChild Child { get; } }
                    public interface IDerived : IBase { IDerivedChild Special { get; } }
                    public interface IBaseChild { string Name { get; set; } }
                    public interface IDerivedChild { string Title { get; set; } }
                    public interface IExtra { IExtraChild Inner { get; } }
                    public interface IExtraChild { string Value { get; set; } }
                }
                """;

            var result = RunGenerator(contracts,
                """
                using System;
                using Aliases;
                using Moq;

                class Fixture(IMock<IDerived> primaryCtorMock)
                {
                    readonly Mock<IDerived> fieldMock = new();
                    IMock<IBase> PropMock => fieldMock;

                    public void Run(object rawMock, Action<IMock<IDerived>> register)
                    {
                        var d1 = primaryCtorMock.Special;
                        d1.Title = "primary-ctor-split-alias";

                        ((IMock<IDerived>)rawMock).Child.Name = "cast-root";
                        (rawMock as IMock<IDerived>)?.Special.Title.Get().Returns("as-conditional");
                        this.fieldMock.As<IExtra>().Inner.Value = "as-interface";
                        PropMock.Child.Name = "prop-root";

                        register(c => c.Child.Name = "inferred-lambda-param");
                    }
                }
                """);

            Assert.Empty(result.Diagnostics);
            Assert.Equal(
                new[]
                {
                    "MockSetupExtensions.Aliases.IBase.g.cs",
                    "MockSetupExtensions.Aliases.IBaseChild.g.cs",
                    "MockSetupExtensions.Aliases.IDerived.g.cs",
                    "MockSetupExtensions.Aliases.IDerivedChild.g.cs",
                    "MockSetupExtensions.Aliases.IExtra.g.cs",
                    "MockSetupExtensions.Aliases.IExtraChild.g.cs",
                },
                SetupHintNames(result));
        }

        [Fact]
        public void ExcludesUnsupportedChildTypesFromImplicitNavigation()
        {
            const string contracts =
                """
                using System;
                using System.Threading.Tasks;

                namespace Eligibility
                {
                    public sealed class SealedChild { public virtual string Name => ""; }
                    public class NoDefaultCtorChild { public NoDefaultCtorChild(int id) { } public virtual string Name { get; set; } = ""; }
                    public abstract class PrivateCtorChild { private PrivateCtorChild() { } public virtual string Name { get; set; } = ""; }
                    public abstract class ProtectedCtorChild { protected ProtectedCtorChild() { } public virtual string Name { get; set; } = ""; }
                    public delegate int MyHandler(int x);

                    public interface IRoot
                    {
                        SealedChild Sealed { get; }
                        NoDefaultCtorChild NeedsArgs { get; }
                        PrivateCtorChild PrivateCtor { get; }
                        ProtectedCtorChild ProtectedCtor { get; }
                        Task<ProtectedCtorChild> AsyncChild();
                        MyHandler Handler { get; }
                    }
                }
                """;

            var result = RunGenerator(contracts,
                """
                using Eligibility;
                using Moq;

                static class Usage
                {
                    static void Run()
                    {
                        var root = new Mock<IRoot>();
                        root.Sealed.Name = "ignored";
                        root.NeedsArgs.Name = "ignored";
                        root.PrivateCtor.Name = "ignored";
                        root.ProtectedCtor.Name = "allowed";
                        root.AsyncChild().Result.Name = "allowed";
                        root.Handler.Invoke(1).Returns(2);
                    }
                }
                """);

            Assert.Empty(result.Diagnostics);
            Assert.Equal(
                new[]
                {
                    "MockSetupExtensions.Eligibility.IRoot.g.cs",
                    "MockSetupExtensions.Eligibility.ProtectedCtorChild.g.cs",
                },
                SetupHintNames(result));
        }

        [Fact]
        public void BoundsSelfCyclesGrowingGenericsAndMalformedCyclicAliases()
        {
            const string contracts =
                """
                namespace Cycles
                {
                    public interface INode
                    {
                        INode Next { get; }
                        string Label { get; set; }
                    }

                    public interface IGrow<T>
                    {
                        IGrow<IGrow<T>> Deeper { get; }
                        T Value { get; }
                    }

                    public interface ILeaf { string Name { get; set; } }
                }
                """;

            var result = RunGenerator(contracts,
                """
                using Cycles;
                using Moq;

                static class Usage
                {
                    static void Run()
                    {
                        var node = new Mock<INode>();
                        node.Next.Next.Next.Next.Label = "bounded-self-cycle";

                        var grow = new Mock<IGrow<ILeaf>>();
                        grow.Deeper.Value.Value.Name = "bounded-growing";

                        // Malformed self-referential alias must terminate safely:
                        var loop = loop.Next;
                        loop.Label = "safe";
                    }
                }
                """);

            Assert.Empty(result.Diagnostics);
            var hints = SetupHintNames(result);
            Assert.Equal(4, hints.Length);
            Assert.Contains("MockSetupExtensions.Cycles.INode.g.cs", hints);
            Assert.Contains("MockSetupExtensions.Cycles.ILeaf.g.cs", hints);
            Assert.Contains(hints, h => h.StartsWith("MockSetupExtensions.Cycles.IGrow_Cycles.ILeaf_", StringComparison.Ordinal));
            Assert.Contains(hints, h => h.StartsWith("MockSetupExtensions.Cycles.IGrow_Cycles.IGrow_Cycles.ILeaf__", StringComparison.Ordinal));
        }

        [Fact]
        public void ReportsTargetedDiagnosticWithDisambiguationExampleForAmbiguousChains()
        {
            const string contracts =
                """
                namespace Ambiguous
                {
                    public interface IAlpha { string Name { get; set; } }
                    public interface IBeta { string Name { get; set; } }
                    public interface IKey { }

                    public interface IService
                    {
                        IAlpha Get(int id);
                        IBeta Get(long id);

                        IAlpha Find(string? name);
                        IBeta Find(IKey? key);

                        // Same return type across overloads is NOT chain-ambiguous:
                        IAlpha Same(int id);
                        IAlpha Same(long id);
                    }
                }
                """;

            var result = RunGenerator(contracts,
                """
                using Ambiguous;
                using Moq;

                static class Usage
                {
                    static void Run(IAlpha alpha)
                    {
                        var svc = new Mock<IService>();

                        // 1. Ambiguous untyped lambda on navigated chain -> MOQ012
                        svc.Get(x => x > 0).Name = "ambig-lambda";

                        // 2. Ambiguous null literal on navigated chain -> MOQ012
                        svc.Find(null).Name = "ambig-null";

                        // 3. Ambiguous terminal call -> NO MOQ012
                        svc.Get(x => x > 0).Returns(alpha);

                        // 4. Same return type across overloads -> NO MOQ012, resolves IAlpha
                        svc.Same(x => x > 0).Name = "same-return";
                    }
                }
                """);

            var moq012 = result.Diagnostics.Where(d => d.Id == AmbiguousSetupChain.Id).ToArray();
            Assert.Equal(2, moq012.Length);

            var lambdaDiag = Assert.Single(moq012, d => d.GetMessage().Contains("IService.Get"));
            Assert.Contains("(int x) => ...", lambdaDiag.GetMessage());
            Assert.Contains("IAlpha", lambdaDiag.GetMessage());
            Assert.Contains("IBeta", lambdaDiag.GetMessage());

            var nullDiag = Assert.Single(moq012, d => d.GetMessage().Contains("IService.Find"));
            Assert.Contains("(string?)null", nullDiag.GetMessage());

            // Neither ambiguous call emits IBeta; Same(x => x > 0) resolves IAlpha cleanly.
            Assert.Equal(
                new[]
                {
                    "MockSetupExtensions.Ambiguous.IAlpha.g.cs",
                    "MockSetupExtensions.Ambiguous.IService.g.cs",
                },
                SetupHintNames(result));
        }

        [Fact]
        public void DiscoversChainsFromTwoAssemblyFixtureHelperAndParameterRoots()
        {
            // Assembly A defines contracts and a non-generic helper returning IMock<ICompany>.
            var assemblyACompilation = GeneratorTester.CreateCompilation(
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
            var emitResult = assemblyACompilation.Emit(peStream);
            Assert.True(emitResult.Success, string.Join(Environment.NewLine, emitResult.Diagnostics));
            var peRef = MetadataReference.CreateFromImage(peStream.ToArray());

            // Assembly B references Assembly A (PE metadata) and never calls new Mock<ICompany>().
            var consumerSource =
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
                """;

            var assemblyBCompilation = GeneratorTester.CreateCompilation(consumerSource)
                .AddReferences(peRef);

            var result = GeneratorTester.CreateDriver(GeneratorTester.GetParseOptions(assemblyBCompilation), new MockSetupGenerator())
                .RunGenerators(assemblyBCompilation)
                .GetRunResult();

            Assert.Empty(result.Diagnostics);
            Assert.Equal(
                new[]
                {
                    "MockSetupExtensions.Domain.IBilling.g.cs",
                    "MockSetupExtensions.Domain.ICompany.g.cs",
                    "MockSetupExtensions.Domain.IDepartment.g.cs",
                    "MockSetupExtensions.Domain.IManager.g.cs",
                },
                SetupHintNames(result));
        }

        [Fact]
        public void DiscoversIntermediateTypesInAmbientSetupAndVerifyForSimplifySetupAnalyzer()
        {
            const string contracts =
                """
                namespace Parsing
                {
                    public interface IClient
                    {
                        IParser Parser { get; }
                        IFormatter Formatter { get; }
                        IUnused Unused { get; }
                    }

                    public interface IParser
                    {
                        bool TryParse(string input, out int value);
                    }

                    public interface IFormatter
                    {
                        string Format(int value);
                    }

                    public interface IUnused
                    {
                        string Tag { get; }
                    }
                }
                """;

            var result = RunGenerator(contracts,
                """
                using Moq;
                using Parsing;
                using static Moq.Syntax;

                static class Usage
                {
                    static void AmbientObjectSetup()
                    {
                        var mock = new Mock<IClient>();
                        Setup(() => mock.Object.Parser.TryParse("", out _)).Returns(true);
                    }

                    static void AmbientDirectMockAndVerify()
                    {
                        var direct = Mock.Of<IClient>();
                        Verify.Called(() => direct.Formatter.Format(1));
                    }

                    static void NonSetupObjectReadAndTerminalSetup(IUnused unused)
                    {
                        var mock = new Mock<IClient>();
                        // Regular SUT read outside Setup/Verify must NOT discover IUnused:
                        _ = mock.Object.Unused.Tag;
                        // Terminal ambient Setup(() => mock.Object.Unused) must NOT discover IUnused:
                        Setup(() => mock.Object.Unused).Returns(unused);
                    }
                }
                """);

            Assert.Empty(result.Diagnostics);
            Assert.Equal(
                new[]
                {
                    "MockSetupExtensions.Parsing.IClient.g.cs",
                    "MockSetupExtensions.Parsing.IFormatter.g.cs",
                    "MockSetupExtensions.Parsing.IParser.g.cs",
                },
                SetupHintNames(result));
        }

        [Fact]
        public void DiscoversRootFromReferencedProjectViaExplicitIMockAndFixtureHelper()
        {
            // Project A defines domain contracts only (no Moq reference).
            var domainCompilation = CSharpCompilation.Create(
                "DomainProject",
                [GeneratorTester.ParseText(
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
                    """, "Domain.cs")],
                GeneratorTester.CreateCompilation().References,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

            // Project B references Project A via CompilationReference and exposes ParentFixture.Create().
            var fixtureCompilation = GeneratorTester.CreateCompilation(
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
                """)
                .WithAssemblyName("FixtureProject")
                .AddReferences(domainCompilation.ToMetadataReference());

            // Project C references both projects via CompilationReference (in-memory ProjectReference).
            var consumerCompilation = GeneratorTester.CreateCompilation(
                """
                using Fixtures;
                using Moq;
                using ReferencedDomain;

                public static class Tests
                {
                    public static void ExplicitTypedRoot()
                    {
                        IMock<IParent> parent = ParentFixture.Create();
                        parent.Child.Name = "Alice";
                    }

                    public static void VarRoot()
                    {
                        var parent = ParentFixture.Create();
                        parent.Child.Name = "Bob";
                    }
                }
                """)
                .AddReferences(domainCompilation.ToMetadataReference(), fixtureCompilation.ToMetadataReference());

            var result = GeneratorTester.CreateDriver(GeneratorTester.GetParseOptions(consumerCompilation), new MockSetupGenerator())
                .RunGenerators(consumerCompilation)
                .GetRunResult();

            Assert.Empty(result.Diagnostics);
            Assert.Equal(
                new[]
                {
                    "MockSetupExtensions.ReferencedDomain.IChild.g.cs",
                    "MockSetupExtensions.ReferencedDomain.IParent.g.cs",
                },
                SetupHintNames(result));
        }

        [Fact]
        public void RecognizesNewRecursiveHandleAndVerificationWrapperTypes()
        {
            // Stand-in declarations matching the new Moq contract types until Steps 3/7 land in Moq.dll.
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

            var result = RunGenerator(contractTypes, CompanyContracts,
                """
                using System;
                using Domain;
                using Moq;

                static class Usage
                {
                    static void FromRecursiveHandles(
                        IRecursiveSetup<Func<int, IDepartment>, IDepartment> dept,
                        IRecursivePropertySetup<Func<IManager>, IManager> mgr)
                    {
                        dept.Auditor.Report().Returns((IReport)null!);
                        mgr.Title = "Lead";
                    }

                    static void FromVerificationHandles(
                        Verification<ICompany> verify,
                        Verification<string> primitiveVerify,
                        WritableVerificationProperty<IDepartment> writableDept)
                    {
                        verify.Billing.Total.Get().AtLeastOnce();
                        primitiveVerify.Once();
                        writableDept.Manager.Name.Get().Exactly(2);
                    }
                }
                """);

            Assert.Empty(result.Diagnostics);
            Assert.Equal(
                new[]
                {
                    "MockSetupExtensions.Domain.IAuditor.g.cs",
                    "MockSetupExtensions.Domain.IBilling.g.cs",
                    "MockSetupExtensions.Domain.ICompany.g.cs",
                    "MockSetupExtensions.Domain.IDepartment.g.cs",
                    "MockSetupExtensions.Domain.IManager.g.cs",
                },
                SetupHintNames(result));
        }

        [Fact]
        public void DiscoversInheritedProtectedPathsOnlyOnSupportedTargets()
        {
            var result = RunGenerator("""
                using Moq;
                public interface ISetupChild { int Read(); }
                public interface IVerifiedChild { int Read(); }
                public interface IHidden { int Read(); }
                public abstract class Parent
                {
                    protected abstract ISetupChild Find();
                    public virtual IVerifiedChild Child { protected get; set; } = null!;
                    protected class Key { }
                    protected virtual IHidden Hidden(Key key) => throw null!;
                    protected virtual IHidden Replaced() => throw null!;
                }
                public abstract class Derived : Parent
                {
                    public override IVerifiedChild Child { set { } }
                    protected new IHidden Replaced() => throw null!;
                }
                class Usage
                {
                    void Run()
                    {
                        var mock = new Mock<Derived>();
                        mock.Find().Read().Returns(42);
                        mock.Verify.Child.Read().Never();
                        mock.Hidden(default!).Read();
                        mock.Replaced().Read();
                    }
                }
                """);
            var names = SetupHintNames(result);
#if NET10_0_OR_GREATER
            Assert.Contains("MockSetupExtensions.ISetupChild.g.cs", names);
            Assert.Contains("MockSetupExtensions.IVerifiedChild.g.cs", names);
#else
            Assert.DoesNotContain("MockSetupExtensions.ISetupChild.g.cs", names);
            Assert.DoesNotContain("MockSetupExtensions.IVerifiedChild.g.cs", names);
#endif
            Assert.DoesNotContain("MockSetupExtensions.IHidden.g.cs", names);
        }

        [Fact]
        public void ChainDiscoveryAndAmbiguousDiagnosticsAreIncrementallyCached()
        {
            var compilation = GeneratorTester.CreateCompilation(CompanyContracts,
                """
                using Domain;
                using Moq;

                public interface IAmbigA { string Name { get; set; } }
                public interface IAmbigB { string Name { get; set; } }
                public interface IAmbigRoot
                {
                    IAmbigA Pick(int id);
                    IAmbigB Pick(long id);
                }

                static class Usage
                {
                    static void Run()
                    {
                        var company = new Mock<ICompany>();
                        company.Department(1).Manager.Name = "Alice";

                        var ambig = new Mock<IAmbigRoot>();
                        ambig.Pick(x => x > 0).Name = "ambiguous";
                    }
                }
                """);

            new MockSetupGenerator().AssertIncremental(
                compilation,
                compilation.AddSyntaxTrees(GeneratorTester.ParseText("public class Unrelated { public int X => 1; }", "Unrelated.cs")),
                TrackingNames.DistinctTypes, TrackingNames.Setups, TrackingNames.AmbiguousChains);
        }

        static GeneratorDriverRunResult RunGenerator(params string[] sources)
        {
            var compilation = GeneratorTester.CreateCompilation(sources);
            return GeneratorTester.CreateDriver(GeneratorTester.GetParseOptions(compilation), new MockSetupGenerator())
                .RunGenerators(compilation)
                .GetRunResult();
        }

        static string[] SetupHintNames(GeneratorDriverRunResult result) => result.GeneratedTrees
            .Select(tree => Path.GetFileName(tree.FilePath))
            .Where(name => name != PriorityAttributeHintName)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
    }
}
