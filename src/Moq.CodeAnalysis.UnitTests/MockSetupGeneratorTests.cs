using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;
using static Moq.CodeAnalysis.MockSetupGenerator;

namespace Moq.CodeAnalysis.UnitTests
{
    public class MockSetupGeneratorTests
    {
        const string Calculator =
            """
            using System;

            namespace Sample
            {
                public enum CalculatorMode { Standard, Scientific }

                public interface ICalculator
                {
                    event EventHandler TurnedOn;
                    bool IsOn { get; }
                    CalculatorMode Mode { get; set; }
                    int Add(int x, int y);
                    int Add(int x, int y, int z);
                    bool TryAdd(ref int x, ref int y, out int? z);
                    void TurnOn();
                    int? this[string name] { get; set; }
                    void Store(string name, int value);
                    int? Recall(string name);
                    void Clear(string name);
                }
            }
            """;

        const string PriorityAttributeHintName = "MockSetupExtensions.OverloadResolutionPriorityAttribute.g.cs";
        const string MockTypeExtensionsHintName = "MockSetupExtensions.MockTypeExtensions.g.cs";

        [Fact]
        public void FriendAssembliesUseTheirOwnMocksAndSetupExtensions()
        {
            var fixture = GeneratorTester.CreateCompilation(
                """
                using Moq;
                [assembly: System.Runtime.CompilerServices.InternalsVisibleTo("TestProject")]

                internal interface IClock { int Hour { get; } }
                internal static class Fixture
                {
                    internal static IMock<IClock> Create() => IClock.Mock();
                }
                """).WithAssemblyName("Fixture");
            new MockSetupGenerator().Run(fixture, out var library);
            using var image = new System.IO.MemoryStream();
            var result = library.Emit(image);
            Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));

            var consumer = GeneratorTester.CreateCompilation(
                """
                using Moq;

                public class Tests
                {
                    public void Run()
                    {
                        IMock<IClock> clock = Fixture.Create();
                        clock.Hour = 9;
                        clock.Verify.Hour.Get().Once();
                        _ = IClock.Mock();
                        _ = new Mock<IClock>();
                        _ = Mock.Of<IClock>();
                        _ = typeof(MockRepository);
                    }
                }
                """).AddReferences(MetadataReference.CreateFromImage(image.ToArray()));

            new MockSetupGenerator().Run(consumer, out var output);

            Assert.DoesNotContain(output.GetDiagnostics(), diagnostic => diagnostic.Id == "CS0436");
        }

        [Fact]
        public void ParallelDiscoveryMatchesSequentialDiscoveryAcrossFiles()
        {
            var files = Enumerable.Range(0, 24).Select(i => $$"""
                using Moq;
                public interface IService{{i}} { int Read(int key); }
                public class Consumer{{i}}
                {
                    public int Run()
                    {
                        var service = new Mock<IService{{i}}>();
                        service.Read(1).Returns({{i}});
                        return service.Object.Read(1);
                    }
                }
                """).ToArray();
            var compilation = GeneratorTester.CreateCompilation(files);
            var parallel = new MockSetupGenerator().Run(compilation.WithOptions(compilation.Options.WithConcurrentBuild(true)), out _);
            var sequential = new MockSetupGenerator().Run(compilation.WithOptions(compilation.Options.WithConcurrentBuild(false)), out _);

            Assert.Equal(files.Length, SetupHintNames(parallel).Length);
            Assert.Equal(sequential.GeneratedTrees.Select(t => (t.FilePath, t.ToString())),
                parallel.GeneratedTrees.Select(t => (t.FilePath, t.ToString())));
        }

        [Fact]
        public void GeneratesNothingWithoutMockUsages()
        {
            var result = new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(Calculator), out _);

            Assert.Empty(result.GeneratedTrees);
        }

        [Fact]
        public void GeneratesNothingWithoutMoqSdk()
        {
            var compilation = CSharpCompilation.Create("NoMoq",
                [GeneratorTester.ParseText(
                    """
                    namespace Moq
                    {
                        [System.AttributeUsage(System.AttributeTargets.Method)]
                        public class MockGeneratorAttribute : System.Attribute { }

                        public static class Factory
                        {
                            [MockGenerator]
                            public static T Of<T>() where T : class => null!;
                        }
                    }

                    public interface IFoo { void Do(); }

                    public static class Usage
                    {
                        public static IFoo Create() => Moq.Factory.Of<IFoo>();
                    }
                    """, "NoMoq.cs")],
                [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            var result = GeneratorTester.CreateDriver(new MockSetupGenerator()).RunGenerators(compilation).GetRunResult();

            Assert.Empty(result.Diagnostics);
            Assert.Empty(result.GeneratedTrees);
        }

        [Fact]
        public void GeneratesOncePerDistinctMockedType()
        {
            var result = new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(Calculator,
                """
                using System;
                using Moq;
                using Sample;

                static class Usage
                {
                    static void Run()
                    {
                        Mock.Of<ICalculator>();
                        Mock.Of<ICalculator, IDisposable>();
                        Mock.Get(Mock.Of<ICalculator>(MockBehavior.Strict));
                        Mock.Of<IServiceProvider>();
                    }
                }
                """), out _);

            Assert.Equal(
                new[]
                {
                    "MockSetupExtensions.Sample.ICalculator.g.cs",
                    "MockSetupExtensions.System.IDisposable.g.cs",
                    "MockSetupExtensions.System.IServiceProvider.g.cs",
                },
                SetupHintNames(result));
        }

        [Fact]
        public void ContractsSharingAnExtensionClassKeepDistinctInvokers()
        {
            var contracts = string.Join("\n", Enumerable.Range(0, 65).Select(i =>
                $"public interface ILookup{i} {{ int Read(int key); }}"));
            var calls = string.Join("\n", Enumerable.Range(0, 65).Select(i =>
                $"var m{i} = new Mock<ILookup{i}>(); m{i}.Read(1).Returns({i}); m{i}.Verify.Read(1).Once();"));
            var source = $$"""
                using Moq;
                {{contracts}}
                namespace Moq { public class __MoqType1 { } }
                public interface IMixed
                {
                    T Map<T>(T __MoqType0);
                    int Read(ref int key);
                }
                static class Usage
                {
                    static void Run()
                    {
                        {{calls}}
                        var mixed = new Mock<IMixed>();
                        mixed.Map<int>(1).Returns(2);
                    }
                }
                """;
            var result = new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(source), out var output);
            Assert.Contains("using __MoqType", GetSource(result, "ILookup0"));
            Assert.DoesNotContain("using __MoqType1 =", GetSource(result, "IMixed"));

            var groups = Enumerable.Range(0, 65)
                .Select(i => GeneratedMembers(output, "ILookup" + i, "Read").Select(m => m.ContainingType.Name).Distinct().Single())
                .Distinct().Count();
            Assert.InRange(groups, 2, 64);
        }

        [Fact]
        public void PredicateForwardersCanShareNamesWithParameters()
        {
            var source = """
                using Moq;
                public interface ILookup { int Read(int Read); int mock(int key); }
                static class Usage
                {
                    static void Run(IMock<ILookup> lookup)
                    {
                        lookup.Read(k => k > 0).Returns(5);
                        lookup.Verify.mock(k => k > 0).Never();
                    }
                }
                """;
            new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(source), out _);
        }

        [Fact]
        public void DiscoversMockedTypesFromMockReferencesAndCreations()
        {
            var result = new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(
                """
                using Moq;

                public interface IParameter { void Run(); }
                public interface IField { void Run(); }
                public interface ICreated { void Run(); }
                public interface ITargetTyped { void Run(); }
                public interface IConstructor { void Run(); }
                public interface IDerived { void Run(); }
                public interface IGot { void Run(); }
                public interface IPrimary { void Run(); }
                public interface IAdditional { void Run(); }
                public interface INotMocked { void Run(); }

                [MockGenerator]
                public class Factory<T> where T : class { }

                public class DerivedFactory<T> : Factory<T> where T : class { }

                public class Constructor<T> where T : class
                {
                    [MockGenerator]
                    public Constructor() { }
                }

                public class Plain<T> { }

                class Usage
                {
                    Moq.IMock<IField>? field;

                    void Run(IMock<IParameter> mock, IGot got)
                    {
                        Mock.Get(got);
                        new Factory<ICreated>();
                        Factory<ITargetTyped> targetTyped = new();
                        new Constructor<IConstructor>();
                        new DerivedFactory<IDerived>();
                        new Plain<INotMocked>();
                        IMock<IPrimary> primary = new Mock<IPrimary, IAdditional>(MockBehavior.Strict);
                    }
                }
                """), out _);

            Assert.Equal(
                new[]
                {
                    "MockSetupExtensions.IAdditional.g.cs",
                    "MockSetupExtensions.IConstructor.g.cs",
                    "MockSetupExtensions.ICreated.g.cs",
                    "MockSetupExtensions.IDerived.g.cs",
                    "MockSetupExtensions.IField.g.cs",
                    "MockSetupExtensions.IGot.g.cs",
                    "MockSetupExtensions.IParameter.g.cs",
                    "MockSetupExtensions.IPrimary.g.cs",
                    "MockSetupExtensions.ITargetTyped.g.cs",
                },
                HintNames(result));
        }

        [Fact]
        public void GeneratesExtensionForEveryInstanceMember()
        {
            new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(Calculator, Usage("Sample.ICalculator")), out var output);

            Assert.Equal(
                new[]
                {
                    "Add(Moq.Arg<int>, Moq.Arg<int>)",
                    "Add(Moq.Arg<int>, Moq.Arg<int>, Moq.Arg<int>)",
                    "Add(Moq.Arg<int>, Moq.Arg<int>, System.Predicate<int>)",
                    "Add(Moq.Arg<int>, System.Predicate<int>)",
                    "Add(Moq.Arg<int>, System.Predicate<int>, Moq.Arg<int>)",
                    "Add(System.Predicate<int>, Moq.Arg<int>)",
                    "Add(System.Predicate<int>, Moq.Arg<int>, Moq.Arg<int>)",
                    "Add(System.Predicate<int>, System.Predicate<int>)",
                    "Clear(Moq.Arg<string>)",
                    "Clear(System.Predicate<string>)",
                    "IsOn",
                    "Item(Moq.Arg<string>)",
                    "Mode",
                    "Recall(Moq.Arg<string>)",
                    "Recall(System.Predicate<string>)",
                    "Store(Moq.AnyArgs)",
                    "Store(Moq.Arg<string>, Moq.Arg<int>)",
                    "Store(Moq.Arg<string>, System.Predicate<int>)",
                    "Store(System.Predicate<string>, Moq.Arg<int>)",
                    "Store(System.Predicate<string>, System.Predicate<int>)",
                    "TryAdd(ref Moq.Arg<int>, ref Moq.Arg<int>, out int?)",
                    "TurnOn()",
                    "TurnedOn",
                },
                Members(output, "Sample.ICalculator"));
        }

        [Fact]
        public void ExtensionsReturnTypedSetups()
        {
            new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(Calculator, Usage("Sample.ICalculator")), out var output);

            string TypeOf(string name, int parameters = -1) => GeneratedMembers(output, "Sample.ICalculator", name)
                .Where(x => parameters == -1 || x is IMethodSymbol method && LogicalParameters(method).Length == parameters)
                .Select(x => x is IMethodSymbol method ? method.ReturnType : ((IPropertySymbol)x).Type)
                .Select(x => x.ToDisplayString())
                .Distinct()
                .Single();

            Assert.Equal("Moq.ISetup<System.Func<int, int, int>, int>", TypeOf("Add", 2));
            Assert.Equal("Moq.ISetup<System.Action>", TypeOf("TurnOn"));
            Assert.Equal("Moq.ISetup<System.Action<string, int>>", TypeOf("Store"));
            Assert.Equal("Moq.ISetup<System.Func<string, int?>, int?>", TypeOf("Recall"));
            Assert.Equal("Moq.ISetup<Moq.MockSetupExtensions.Sample_ICalculator.TryAdd, bool>", TypeOf("TryAdd"));
            Assert.Equal("Moq.PropertyValue<System.Func<bool>, bool>", TypeOf("IsOn"));
            Assert.Equal("Moq.PropertyValue<System.Func<Sample.CalculatorMode>, System.Action<Sample.CalculatorMode>, Sample.CalculatorMode>", TypeOf("Mode"));
            Assert.Equal("Moq.IPropertySetup<System.Func<string, int?>, System.Action<string, int?>, int?>", TypeOf("Item"));
        }

        [Fact]
        public void InvokesTargetWithIsolatedCaptureAndForwarders()
        {
            var result = new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(Calculator, Usage("Sample.ICalculator")), out _);
            var source = GetSource(result, "Sample.ICalculator");

            Assert.Contains(
                """
                            public static global::Moq.ISetup<global::System.Func<int, int, int>, int> Add(this global::Moq.IMock<global::Sample.ICalculator> mock, global::Moq.Arg<int> x, global::Moq.Arg<int> y)
                            {
                                var __arg0 = global::Moq.Sdk.SetupFactory.Value(x);
                                var __arg1 = global::Moq.Sdk.SetupFactory.Value(y);
                                return global::Moq.Sdk.SetupFactory.Capture<global::System.Func<int, int, int>, int>(mock, () => mock.Object.Add(__arg0, __arg1), global::Moq.Sdk.SetupFactory.Matcher(x), global::Moq.Sdk.SetupFactory.Matcher(y));
                            }
                """.Replace("\r\n", "\n"),
                source);

            Assert.Contains(
                """
                            [global::System.Runtime.CompilerServices.OverloadResolutionPriority(-1)]
                            public static global::Moq.ISetup<global::System.Func<int, int, int>, int> Add(this global::Moq.IMock<global::Sample.ICalculator> mock, global::Moq.Arg<int> x, global::System.Predicate<int> y)
                                => Add(mock, x, global::Moq.Arg<int>.Is(y));
                """.Replace("\r\n", "\n"),
                source);

            Assert.Contains(
                """
                            [global::System.Runtime.CompilerServices.OverloadResolutionPriority(-2)]
                            public static global::Moq.ISetup<global::System.Func<int, int, int>, int> Add(this global::Moq.IMock<global::Sample.ICalculator> mock, global::System.Predicate<int> x, global::System.Predicate<int> y)
                                => Add(mock, global::Moq.Arg<int>.Is(x), global::Moq.Arg<int>.Is(y));
                """.Replace("\r\n", "\n"),
                source);

            Assert.Contains("static x => _ = x.Mode, static (x, value) => x.Mode = value));", source);
            Assert.Contains("x => _ = x[__arg0], (x, value) => x[__arg0] = value, global::Moq.Sdk.SetupFactory.Matcher(name));", source);
            Assert.Contains("() => mock.Object.TryAdd(ref __arg0, ref __arg1, out __arg2), global::Moq.Sdk.SetupFactory.Matcher(x), global::Moq.Sdk.SetupFactory.Matcher(y), global::Moq.Sdk.SetupFactory.Out<int?>());", source);
            Assert.Contains("public delegate bool TryAdd(ref int x, ref int y, out int? z);", source);
            Assert.Contains("public global::Moq.MockEvent TurnedOn => new(mock, \"TurnedOn\");", source);
        }

        [Fact]
        public void ExtensionsCanBeUsedWithInferredHandlersAndPredicates()
        {
            new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(Calculator,
                """
                using Moq;
                using Sample;

                static class Usage
                {
                    static void Run()
                    {
                        var calculator = Mock.Get(Mock.Of<ICalculator>());
                        Arg<int> a = 1, b = Arg<int>.Any;

                        calculator.Add(1, 2).Returns(3);
                        calculator.Add(0, x => x > 0).Returns(42);
                        calculator.Add(y: 0, x: n => n > 0).Returns(1);
                        calculator.Add(x => x < 0, y => y > 0).Returns(2);
                        calculator.Add(Arg<int>.Any, static y => y == 0).Returns(3);
                        calculator.Add(Arg<int>.Any, Arg<int>.Any).Returns((x, y) => x + y).Once();
                        calculator.Add(1, 2, 3).Callback((x, y, z) => { }).Returns(() => 6);
                        calculator.TryAdd(ref a, ref b, out var c).Returns((ref x, ref y, out z) =>
                        {
                            z = x + y;
                            return true;
                        });
                        calculator.Mode.Returns(CalculatorMode.Scientific);
                        calculator.Mode.Get().Callback(() => { });
                        calculator.Mode.Set(CalculatorMode.Standard).Callback(mode => { });
                        calculator.Mode.Set(Arg<CalculatorMode>.Any).Callback(mode => { });
                        calculator.IsOn.Returns(true);
                        calculator.Item("foo").Returns(5);
                        calculator.Item(Arg<string>.Any).Set(5).Throws<System.InvalidOperationException>();
                        calculator.TurnOn().Callback(() => { }).Throws(new System.InvalidOperationException());
                        calculator.Store("a", 1).Callback((name, value) => { });
                        calculator.Store(null!, v => v > 0).Callback((name, value) => { });
                        calculator.Recall("a").Returns((int?)null);
                        calculator.TurnedOn.Raise();
                        calculator.TurnedOn.Raise(System.EventArgs.Empty);
                        calculator.TurnedOn.Raise(null, System.EventArgs.Empty);
                    }
                }
                """), out var output);

            Assert.Empty(GeneratedDiagnostics(output));
        }

        [Fact]
        public void MixedAritiesAndParamsKeepTheirOriginalBinding()
        {
            const string usage = """
                using Moq;

                public interface IOverloads
                {
                    int M(string value);
                    int M(params string[] values);
                    int M(int a, int b);
                    int Sum(params int[] values);
                    int Map<__file, __line>(int ___file, int ___line);
                }

                static class Calls
                {
                    static void Run(IMock<IOverloads> mock)
                    {
                        mock.M("x");
                        mock.M("x", "y");
                        mock.M(1, 2);
                        mock.Sum(default, default, default);
                        mock.Sum(Arg<int[]>.Any);
                        mock.Map<int, int>(a => a > 0, 2);
                    }
                }
                """;

            new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(usage), out var output);
            Assert.Equal(new[]
            {
                "M(Moq.Arg<string>)",
                "M(Moq.Arg<string>[])",
                "M(Moq.Arg<int>, Moq.Arg<int>)",
                "Sum(Moq.Arg<int>[])",
                "Sum(Moq.Arg<int[]>)",
                "Map<__file, __line>(System.Predicate<int>, Moq.Arg<int>)",
            }, SelectedSignatures(output, usage));
            Assert.All(GeneratedMembers(output, "IOverloads", "Sum").OfType<IMethodSymbol>(),
                method => Assert.Equal(2, method.Parameters.Length));
            Assert.Empty(GeneratedDiagnostics(output));
        }

        [Fact]
        public void SelectsExpectedOverloadsForLiteralsDefaultsAndPredicates()
        {
            var usage =
                """
                using Moq;
                using Sample;

                static class Calls
                {
                    static void Run(IMock<ICalculator> calc)
                    {
                        /*0*/calc.Add(0, 7);
                        /*1*/calc.Add(default, default);
                        /*2*/calc.Store(null!, 1);
                        /*3*/calc.Add(0, x => x > 0);
                        /*4*/calc.Add(y: 0, x: n => n > 0);
                        /*5*/calc.Add(x => x < 0, y => y > 0);
                        /*6*/calc.Add(Arg<int>.Any, static y => y == 0);
                        /*7*/calc.Add(x => x > 0, Arg<int>.Any, Arg<int>.Any);
                    }
                }
                """;

            new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(Calculator, usage), out var output);

            var selected = SelectedSignatures(output, usage);
            Assert.Equal(
                new[]
                {
                    "Add(Moq.Arg<int>, Moq.Arg<int>)",
                    "Add(Moq.Arg<int>, Moq.Arg<int>)",
                    "Store(Moq.Arg<string>, Moq.Arg<int>)",
                    "Add(Moq.Arg<int>, System.Predicate<int>)",
                    "Add(System.Predicate<int>, Moq.Arg<int>)",
                    "Add(System.Predicate<int>, System.Predicate<int>)",
                    "Add(Moq.Arg<int>, System.Predicate<int>)",
                    "Add(System.Predicate<int>, Moq.Arg<int>, Moq.Arg<int>)",
                },
                selected);
        }

        [Fact]
        public void EmitsLinearOverloadsAndPairOnlyForExactlyTwoEligibleInputs()
        {
            new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(
                """
                using System;

                public interface IArities
                {
                    void Zero();
                    void One(int a);
                    void Two(int a, string b);
                    void Three(int a, int b, int c);
                    void Four(int a, int b, int c, int d);
                    void TwoWithOut(int a, string b, out int c);
                    void TwoWithObjectAndDelegate(int a, object b, string c, Action d);
                    void TwoWithParams(int a, string b, params int[] rest);
                }
                """,
                Usage("IArities")), out var output);

            int CountOf(string name) => GeneratedMembers(output, "IArities", name).OfType<IMethodSymbol>().Count();

            Assert.Equal(1, CountOf("Zero"));
            Assert.Equal(2, CountOf("One"));                     // main + 1 single
            Assert.Equal(5, CountOf("Two"));                     // main + AnyArgs + 2 singles + 1 pair
            Assert.Equal(5, CountOf("Three"));                   // main + AnyArgs + 3 singles (no pairs)
            Assert.Equal(6, CountOf("Four"));                    // main + AnyArgs + 4 singles (no pairs)
            Assert.Equal(4, CountOf("TwoWithOut"));              // main + 2 singles + 1 pair (out excludes AnyArgs)
            Assert.Equal(5, CountOf("TwoWithObjectAndDelegate"));// main + AnyArgs + 2 singles + 1 pair
            Assert.Equal(6, CountOf("TwoWithParams"));           // main + whole-array + AnyArgs + 2 singles + 1 pair

            Assert.Equal(
                new[] { 0, 0, -1, -1, -2 },
                Priorities(output, "IArities", "Two"));
            Assert.Equal(
                new[] { 0, 0, -1, -1, -1 },
                Priorities(output, "IArities", "Three"));
            Assert.Equal(
                new[] { 0, 0, 0, -1, -1, -2 },
                Priorities(output, "IArities", "TwoWithParams"));
        }

        [Fact]
        public void PreservesOptionalAndNamedArgumentsAndRemovesDefaultsThroughLastPredicate()
        {
            var usage =
                """
                using Moq;

                public interface IClient
                {
                    string Find(string name, string? scope = null);
                    void Connect(string host = "localhost", int port = 80, bool tls = false);
                }

                static class Calls
                {
                    static void Run(IMock<IClient> client)
                    {
                        client.Find(n => n.Length > 0);
                        client.Find("a", s => s != null);
                        client.Find(scope: s => s != null, name: "a");
                        client.Find(n => n.Length > 0, s => s != null);
                        client.Connect(h => h.StartsWith("a"));
                        client.Connect("prod", p => p > 1000);
                        client.Connect(port: Arg<int>.Is(p => p > 1000));
                        client.Connect("prod", 443, t => t);
                    }
                }
                """;

            new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(usage), out var output);

            var connectOverloads = GeneratedMembers(output, "IClient", "Connect").OfType<IMethodSymbol>().ToArray();
            Assert.Equal(5, connectOverloads.Length); // main + AnyArgs + 3 singles (no pairs)

            var main = connectOverloads.Single(m => LogicalParameters(m).Length == 3 && LogicalParameters(m).All(p => p.Type.Name == "Arg"));
            Assert.True(LogicalParameters(main).All(p => p.HasExplicitDefaultValue));

            var slot0 = connectOverloads.Single(m => LogicalParameters(m).Length == 3 && LogicalParameters(m)[0].Type.Name == "Predicate");
            Assert.False(LogicalParameters(slot0)[0].HasExplicitDefaultValue);
            Assert.True(LogicalParameters(slot0)[1].HasExplicitDefaultValue);
            Assert.True(LogicalParameters(slot0)[2].HasExplicitDefaultValue);

            var slot1 = connectOverloads.Single(m => LogicalParameters(m).Length == 3 && LogicalParameters(m)[1].Type.Name == "Predicate");
            Assert.False(LogicalParameters(slot1)[0].HasExplicitDefaultValue);
            Assert.False(LogicalParameters(slot1)[1].HasExplicitDefaultValue);
            Assert.True(LogicalParameters(slot1)[2].HasExplicitDefaultValue);

            var slot2 = connectOverloads.Single(m => LogicalParameters(m).Length == 3 && LogicalParameters(m)[2].Type.Name == "Predicate");
            Assert.True(LogicalParameters(slot2).All(p => !p.HasExplicitDefaultValue));

            var selected = SelectedSignatures(output, usage);
            Assert.Equal(
                new[]
                {
                    "Find(System.Predicate<string>, Moq.Arg<string?>)",
                    "Find(Moq.Arg<string>, System.Predicate<string?>)",
                    "Find(Moq.Arg<string>, System.Predicate<string?>)",
                    "Find(System.Predicate<string>, System.Predicate<string?>)",
                    "Connect(System.Predicate<string>, Moq.Arg<int>, Moq.Arg<bool>)",
                    "Connect(Moq.Arg<string>, System.Predicate<int>, Moq.Arg<bool>)",
                    "Connect(Moq.Arg<string>, Moq.Arg<int>, Moq.Arg<bool>)",
                    "Connect(Moq.Arg<string>, Moq.Arg<int>, System.Predicate<bool>)",
                },
                selected);
            Assert.Empty(GeneratedDiagnostics(output));
        }

        [Fact]
        public void SkipsShorthandWhenCompetingMemberAcceptsDelegateInPosition()
        {
            new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(
                """
                using System;
                using Moq;

                public interface ICollisions
                {
                    void WithFunc(int x);
                    void WithFunc(Func<int, bool> filter);

                    void WithPredicate(int x);
                    void WithPredicate(Predicate<int> filter);

                    void WithDelegate(int x);
                    void WithDelegate(Delegate handler);

                    void WithObject(int x);
                    void WithObject(object value);

                    void WithDynamic(int x);
                    void WithDynamic(dynamic value);

                    void PartialCollision(int x, string y);
                    void PartialCollision(Func<int, bool> filter, string y);

                    void DifferentArity(int x);
                    void DifferentArity(Func<int, bool> filter, string y);
                }

                static class Calls
                {
                    static void Run(IMock<ICollisions> mock)
                    {
                        mock.WithFunc(Arg<int>.Is(x => x > 0));
                        mock.WithPredicate(Arg<int>.Is(x => x > 0));
                        mock.WithDelegate(Arg<int>.Is(x => x > 0));
                        mock.WithObject(Arg<int>.Is(x => x > 0));
                        mock.WithDynamic(Arg<int>.Is(x => x > 0));
                        mock.PartialCollision(1, y => y.Length > 0);
                        mock.DifferentArity(x => x > 0);
                    }
                }
                """), out var output);

            var members = Members(output, "ICollisions");

            Assert.DoesNotContain("WithFunc(System.Predicate<int>)", members);
            Assert.DoesNotContain("WithPredicate(System.Predicate<int>)", members);
            Assert.DoesNotContain("WithDelegate(System.Predicate<int>)", members);
            Assert.DoesNotContain("WithObject(System.Predicate<int>)", members);
            Assert.DoesNotContain("WithDynamic(System.Predicate<int>)", members);

            // Slot 0 collides with Func<int, bool>, but slot 1 (string) does not.
            Assert.DoesNotContain("PartialCollision(System.Predicate<int>, Moq.Arg<string>)", members);
            Assert.DoesNotContain("PartialCollision(System.Predicate<int>, System.Predicate<string>)", members);
            Assert.Contains("PartialCollision(Moq.Arg<int>, System.Predicate<string>)", members);
            Assert.Contains("PartialCollision(Moq.Arg<System.Func<int, bool>>, System.Predicate<string>)", members);

            // Non-overlapping arity does not collide.
            Assert.Contains("DifferentArity(System.Predicate<int>)", members);
            Assert.Empty(GeneratedDiagnostics(output));
        }

        [Fact]
        public void ResolvesCompetingNumericOverloadsWithTypedLambdas()
        {
            const string numeric =
                """
                using Moq;

                public interface INumeric
                {
                    int Compute(int x);
                    long Compute(long x);
                }
                """;

            // Explicitly typed lambdas disambiguate cleanly.
            var typedCalls =
                """
                using Moq;

                static class Calls
                {
                    static void Run(IMock<INumeric> mock)
                    {
                        mock.Compute((int x) => x > 0);
                        mock.Compute((long x) => x > 0);
                    }
                }
                """;

            new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(numeric, typedCalls), out var output);
            Assert.Equal(
                new[]
                {
                    "Compute(System.Predicate<int>)",
                    "Compute(System.Predicate<long>)",
                },
                SelectedSignatures(output, typedCalls));

            // Untyped lambda reports CS0121.
            var untyped = GeneratorTester.CreateCompilation(numeric,
                """
                using Moq;

                static class Ambiguous
                {
                    static void Run(IMock<INumeric> mock)
                    {
                        mock.Compute(x => x > 0);
                    }
                }
                """);

            GeneratorTester.CreateDriver(new MockSetupGenerator()).RunGeneratorsAndUpdateCompilation(untyped, out var ambiguousOutput, out _);
            Assert.Contains(ambiguousOutput.GetDiagnostics(), d => d.Id == "CS0121");
        }

        [Fact]
        public void SupportsGenericMethodsWithConstraints()
        {
            new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(
                """
                using System;
                using System.Collections.Generic;
                using Moq;

                public interface IRepository
                {
                    T Get<T>(int id) where T : class, new();
                    void Save<T>(T item) where T : struct, IComparable<T>;
                    TResult Map<TSource, TResult>(TSource source, Func<TSource, TResult> map) where TSource : notnull where TResult : TSource?;
                    void Copy<T>(T[] items) where T : unmanaged;
                    IEnumerable<T> Query<T>() where T : class?;
                    bool TryGet<T>(int id, out T? value) where T : class;
                    void Pair<T>(T first, T second);
                }

                static class Calls
                {
                    static void Run(IMock<IRepository> repo)
                    {
                        repo.Get<object>(id => id > 0);
                        repo.Save<int>(42);
                        repo.Pair(x => x > 0, Arg<int>.Any);
                        repo.TryGet<string>(id => id > 0, out _);
                    }
                }
                """), out var output);

            Assert.Equal(
                new[]
                {
                    "Copy<T>(Moq.Arg<T[]>)",
                    "Get<T>(Moq.Arg<int>)",
                    "Get<T>(System.Predicate<int>)",
                    "Map<TSource, TResult>(Moq.Arg<TSource>, Moq.Arg<System.Func<TSource, TResult>>)",
                    "Map<TSource, TResult>(System.Predicate<TSource>, Moq.Arg<System.Func<TSource, TResult>>)",
                    "Pair<T>(Moq.Arg<T>, Moq.Arg<T>)",
                    "Pair<T>(Moq.Arg<T>, System.Predicate<T>)",
                    "Pair<T>(System.Predicate<T>, Moq.Arg<T>)",
                    "Query<T>()",
                    "Save<T>(Moq.Arg<T>)",
                    "TryGet<T>(Moq.Arg<int>, out T?)",
                    "TryGet<T>(System.Predicate<int>, out T?)",
                },
                Members(output, "IRepository"));
            Assert.Equal(
                "Moq.ISetup<Moq.MockSetupExtensions.IRepository.TryGet<T>, bool>",
                GeneratedMembers(output, "IRepository", "TryGet").OfType<IMethodSymbol>().Select(x => x.ReturnType.ToDisplayString()).Distinct().Single());
            Assert.Empty(GeneratedDiagnostics(output));
        }

        [Theory]
        [InlineData("Entity", false, "Entity", "ITracked")]
        [InlineData("IEntity", true, "ITracked", "IEntity")]
        [InlineData("object", true, "ITracked")]
        public void RendersConstraintsAfterSubstitution(string entity, bool referenceConstraint, params string[] constraints)
        {
            new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(
                """
                public class Entity { }
                public interface IEntity { }
                public interface ITracked { }
                public abstract class DbSet<TEntity> where TEntity : class
                {
                    public abstract TDerived Create<TDerived>() where TDerived : class, TEntity;
                    public abstract TDerived CreateTracked<TDerived>() where TDerived : class, ITracked, TEntity, new();
                }
                """, Usage($"DbSet<{entity}>")), out var output);

            var method = Assert.Single(GeneratedMembers(output, $"DbSet<{entity}>", "CreateTracked").OfType<IMethodSymbol>());
            var derived = Assert.Single(method.TypeParameters);
            Assert.Equal(referenceConstraint, derived.HasReferenceTypeConstraint);
            Assert.Equal(constraints, derived.ConstraintTypes.Select(t => t.Name));
            Assert.True(derived.HasConstructorConstraint);
            Assert.Empty(GeneratedDiagnostics(output));
        }

        [Fact]
        public void PreservesReferenceConstraintWithOpenTypeParameter()
        {
            new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(
                """
                public interface ITracked { }
                public interface IRepository
                {
                    TDerived Create<TEntity, TDerived>() where TEntity : class where TDerived : class, TEntity, ITracked;
                }
                """, Usage("IRepository")), out var output);

            var method = Assert.Single(GeneratedMembers(output, "IRepository", "Create").OfType<IMethodSymbol>());
            var derived = method.TypeParameters[1];
            Assert.True(derived.HasReferenceTypeConstraint);
            Assert.Equal(new[] { "TEntity", "ITracked" }, derived.ConstraintTypes.Select(t => t.Name));
            Assert.Empty(GeneratedDiagnostics(output));
        }

        [Fact]
        public void EmitsOverloadResolutionPriorityAttributeOnlyWhenNeededAndUnavailable()
        {
            var baseCompilation = GeneratorTester.CreateCompilation(Calculator, Usage("Sample.ICalculator"));
            var hasBclAttribute = baseCompilation
                .GetTypesByMetadataName("System.Runtime.CompilerServices.OverloadResolutionPriorityAttribute")
                .Any(t => baseCompilation.IsSymbolAccessibleWithin(t, baseCompilation.Assembly));

            var result = new MockSetupGenerator().Run(baseCompilation, out _);
            if (hasBclAttribute)
                Assert.DoesNotContain(PriorityAttributeHintName, HintNames(result));
            else
                Assert.Contains(PriorityAttributeHintName, HintNames(result));

            // Without any predicate overloads (only 0-arg methods), the attribute is never emitted even without BCL definition.
            var noPredicatesResult = new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(
                """
                public interface INoArgs
                {
                    void Run();
                    int Value { get; set; }
                }
                """,
                Usage("INoArgs")), out _);
            Assert.DoesNotContain(PriorityAttributeHintName, HintNames(noPredicatesResult));

            // When consumer defines an accessible OverloadResolutionPriorityAttribute in source, do not emit a duplicate.
            var withLocalAttr = GeneratorTester.CreateCompilation(
                """
                namespace System.Runtime.CompilerServices
                {
                    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Constructor | AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
                    internal sealed class OverloadResolutionPriorityAttribute(int priority) : Attribute
                    {
                        public int Priority => priority;
                    }
                }
                """,
                Calculator,
                Usage("Sample.ICalculator"));
            var localAttrResult = new MockSetupGenerator().Run(withLocalAttr, out _);
            Assert.DoesNotContain(PriorityAttributeHintName, HintNames(localAttrResult));
        }

        [Fact]
        public void SupportsDefaultValuesParamsAndKeywordNames()
        {
            new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(
                """
                using Moq;

                public enum Level { Info = 1, Error = -1 }

                public interface ILogger
                {
                    void Log(string @event, Level level = Level.Error, string? category = null, double weight = 0.5, params object[] args);
                    void Register(object mock, object setup, object value);
                    string this[int mock] { get; }
                }

                static class Calls
                {
                    static void Run(Moq.IMock<ILogger> logger)
                    {
                        logger.Log("started");
                        logger.Log("done", Level.Info, "app", 1, "a", "b");
                        logger.Log("done", Level.Info, "app", 1, Arg<object[]>.Any);
                        logger.Log(e => e.StartsWith("s"));
                        logger.Register(1, 2, 3).Callback((mock, setup, value) => { });
                        logger.Item(1).Returns("one");
                    }
                }
                """), out var output);

            Assert.Empty(GeneratedDiagnostics(output));
        }

        [Fact]
        public void UsesCustomDelegatesForSignaturesNotRepresentableByFuncOrAction()
        {
            new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(
                """
                using Moq;

                public interface IMath
                {
                    int Sum(in int x, in int y);
                    int Sum(ref int x);
                    void Many(int a1, int a2, int a3, int a4, int a5, int a6, int a7, int a8, int a9, int a10, int a11, int a12, int a13, int a14, int a15, int a16, int a17);
                }

                static class Calls
                {
                    static void Run(Moq.IMock<IMath> math)
                    {
                        Arg<int> a = 1;
                        math.Sum(in a, in a).Returns((in x, in y) => x + y);
                        math.Sum(ref a).Returns((ref x) => x);
                    }
                }
                """), out var output);

            Assert.Equal(
                new[]
                {
                    "Moq.ISetup<Moq.MockSetupExtensions.IMath.Many>",
                    "Moq.ISetup<Moq.MockSetupExtensions.IMath.Sum, int>",
                    "Moq.ISetup<Moq.MockSetupExtensions.IMath.Sum2, int>",
                },
                GeneratedMembers(output, "IMath").OfType<IMethodSymbol>().Where(x => x.MethodKind == MethodKind.Ordinary).Select(x => x.ReturnType.ToDisplayString()).Distinct().OrderBy(x => x, StringComparer.Ordinal));
            Assert.Empty(GeneratedDiagnostics(output));
        }

        [Fact]
        public void DeduplicatesInheritedMembersAndCastsToDeclaringType()
        {
            var result = new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(
                """
                public interface IA { void Run(); int Value { get; } }
                public interface IB { void Run(); void Stop(); }
                public interface IC : IA, IB { new int Value { get; set; } }
                """,
                Usage("IC")), out var output);

            Assert.Equal(new[] { "Run()", "Stop()", "Value" }, Members(output, "IC"));

            var source = GetSource(result, "IC");
            Assert.Contains("((global::IA)mock.Object).Run())", source);
            Assert.Contains("((global::IB)mock.Object).Stop())", source);
            Assert.Contains("static x => _ = x.Value, static (x, value) => x.Value = value));", source);
        }

        [Fact]
        public void SkipsMembersWhoseNameIsTakenByAnotherKindOfMember()
        {
            new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(
                """
                using System;

                public interface IA { int Value { get; } }
                public interface IB { void Value(); }
                public interface IC : IA, IB
                {
                    event EventHandler Changed;
                    void RaiseChanged(string reason);
                }
                """,
                Usage("IC")), out var output);

            Assert.Equal(
                new[] { "Changed", "RaiseChanged(Moq.Arg<string>)", "RaiseChanged(System.Predicate<string>)", "Value" },
                Members(output, "IC"));
        }

        [Fact]
        public void SupportsConstructedGenericTypes()
        {
            new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(Usage("System.Collections.Generic.IList<int>")), out var output);

            var members = Members(output, "System.Collections.Generic.IList<int>");

            Assert.Contains("Add(Moq.Arg<int>)", members);
            Assert.Contains("Add(System.Predicate<int>)", members);
            Assert.Contains("Item(Moq.Arg<int>)", members);
            Assert.Contains("Count", members);
            Assert.Contains("GetEnumerator()", members);
            Assert.Empty(GeneratedDiagnostics(output));
        }

        [Fact]
        public void SupportsDelegateTypes()
        {
            new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(
                """
                using System;
                using Moq;

                public delegate bool TryParse(string value, out int result);

                static class Calls
                {
                    static void Run(IMock<Func<int, string>> format, IMock<TryParse> parse, IMock<Action> run)
                    {
                        format.Invoke(1).Returns("one");
                        format.Invoke(x => x > 0).Returns("pos");
                        parse.Invoke("1", out _).Returns((string value, out int result) =>
                        {
                            result = 1;
                            return true;
                        });
                        parse.Invoke(s => s.Length > 0, out _).Returns(true);
                        run.Invoke().Callback(() => { });
                    }
                }
                """), out var output);

            Assert.Equal(
                "Moq.ISetup<System.Func<int, string>, string>",
                GeneratedMembers(output, "System.Func<int, string>", "Invoke").OfType<IMethodSymbol>().Select(x => x.ReturnType.ToDisplayString()).Distinct().Single());
            Assert.Equal(
                "Moq.ISetup<TryParse, bool>",
                GeneratedMembers(output, "TryParse", "Invoke").OfType<IMethodSymbol>().Select(x => x.ReturnType.ToDisplayString()).Distinct().Single());
            Assert.Empty(GeneratedDiagnostics(output));
        }

        [Fact]
        public void VerificationAloneDiscoversNestedNullableAndQualifiedEvents()
        {
            new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(
                """
                #nullable enable
                using System;
                using Moq;

                public interface IHost { IChild Child { get; } }
                public interface IBase { event Action<string>? Changed; }
                public interface IChild : IBase { event EventHandler? Once; }

                static class Calls
                {
                    static void Run(IMock<IHost> host, EventHandler? handler)
                    {
                        host.Verify.Child.Changed.Add(Arg<Action<string>?>.Is(h => h != null)).Once();
                        IChild.OnceEvent(host.Verify.Child).Remove(handler).Never();
                    }
                }
                """), out var output);

            var member = Assert.Single(GeneratorTester.MembersOf(output, "Moq.Verification<IChild>", "Changed").OfType<IPropertySymbol>());
            Assert.Equal("Moq.VerificationEvent<System.Action<string>?>", member.Type.ToDisplayString());
            Assert.Empty(GeneratedDiagnostics(output));
        }

        [Fact]
        public void QualifiedVerificationAloneDiscoversHiddenInheritedEvent()
        {
            new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(
                """
                using System;
                using Moq;

                public interface IHost { IChild Child { get; } }
                public interface IBase { event Action Changed; void ChangedEvent(); }
                public interface IChild : IBase { new event EventHandler Changed; }

                static class Calls
                {
                    static void Run(IMock<IHost> host, Action handler)
                        => IBase.ChangedEvent_(host.Verify.Child).Remove(handler).Once();
                }
                """), out var output);

            Assert.Empty(GeneratedDiagnostics(output));
        }

        [Fact]
        public void RaisesEventsWithSenderOrMirroredParameters()
        {
            new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(
                """
                using System;
                using System.ComponentModel;
                using Moq;

                public delegate void Progress(int percent, string message);

                public interface IWorker : INotifyPropertyChanged
                {
                    event Progress Progressed;
                    event EventHandler<int> Completed;
                    event Action<string> Logged;
                    event Func<int> Requested;
                }

                static class Calls
                {
                    static void Run(Moq.IMock<IWorker> worker)
                    {
                        worker.PropertyChanged.Raise(new PropertyChangedEventArgs("Name"));
                        worker.Progressed.Raise(50, "half");
                        worker.Completed.Raise(42);
                        worker.Completed.Raise(worker, 42);
                        worker.Logged.Raise("hi");
                        worker.Requested.Raise();
                    }
                }
                """), out var output);

            Assert.Equal(
                new[]
                {
                    "Completed",
                    "Logged",
                    "Progressed",
                    "PropertyChanged",
                    "Requested",
                },
                Members(output, "IWorker"));
            Assert.Equal("Moq.MockEvent<int>", GeneratedMembers(output, "IWorker", "Completed").OfType<IPropertySymbol>().Single().Type.ToDisplayString());
            Assert.Equal("Moq.MockDelegateEvent<string>", GeneratedMembers(output, "IWorker", "Logged").OfType<IPropertySymbol>().Single().Type.ToDisplayString());
            Assert.Equal("Moq.MockDelegateEvent<int, string>", GeneratedMembers(output, "IWorker", "Progressed").OfType<IPropertySymbol>().Single().Type.ToDisplayString());
            Assert.Equal("Moq.MockEvent<System.ComponentModel.PropertyChangedEventArgs>", GeneratedMembers(output, "IWorker", "PropertyChanged").OfType<IPropertySymbol>().Single().Type.ToDisplayString());
            Assert.Equal("Moq.MockDelegateEvent", GeneratedMembers(output, "IWorker", "Requested").OfType<IPropertySymbol>().Single().Type.ToDisplayString());
            Assert.Empty(GeneratedDiagnostics(output));
        }

        [Fact]
        public void EmitsQualifiedExtensionsForCollidingEventsAndFallbackForLargeDelegates()
        {
            new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(
                """
                using System;
                using Moq;

                public delegate void FiveArgs(int a, int b, int c, int d, int e);

                public interface IEventCollisions
                {
                    event EventHandler Once;
                    event EventHandler Object;
                    event EventHandler Raises;
                    event FiveArgs Many;
                }

                static class Calls
                {
                    static void Run(IMock<IEventCollisions> mock)
                    {
                        mock.Once.Raise();
                        mock.Raises.Raise();
                        mock.Many.Raise(1, 2, 3, 4, 5);
                        IEventCollisions.OnceEvent(mock.Verify).Add().Once();
                        IEventCollisions.ObjectEvent(mock.Verify).Remove(Arg<EventHandler>.Any).Never();
                        mock.Event(nameof(IEventCollisions.Object)).Raise();
                    }
                }
                """), out var output);

            Assert.Equal("Moq.MockEvent", GeneratedMembers(output, "IEventCollisions", "Many").OfType<IPropertySymbol>().Single().Type.ToDisplayString());
            var qualified = GeneratorTester.MembersOf(output, "IEventCollisions").OfType<IMethodSymbol>();
            foreach (var receiver in new[] { "Moq.IMock<IEventCollisions>", "Moq.Verification<IEventCollisions>" })
                Assert.Equal(new[] { "ObjectEvent", "OnceEvent", "RaisesEvent" }, qualified
                    .Where(m => m.Parameters[0].Type.ToDisplayString() == receiver)
                    .Select(m => m.Name).OrderBy(name => name, StringComparer.Ordinal));
            Assert.Empty(GeneratedDiagnostics(output));
        }

        [Fact]
        public void SkipsMembersConflictingWithMockApi()
        {
            new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(
                """
                namespace Moq
                {
                    partial class Mock<T>
                    {
                        public void Reset() { }
                    }
                }

                public interface IConflicts
                {
                    object Object { get; }
                    void Behavior();
                    void CallBase(int count);
                    string ToString(int format);
                    int Sdk { get; }
                    void Reset();
                    void As();
                    void Run();
                }
                """,
                Usage("IConflicts")), out var output);

            Assert.Equal(new[] { "Run()" }, Members(output, "IConflicts"));
        }

        [Fact]
        public void SkipsMembersWithRefLikeTypesOrRefReturns()
        {
            new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(
                """
                using System;

                public interface IBuffer
                {
                    void Write(ReadOnlySpan<byte> data);
                    Span<byte> GetSpan();
                    ref int GetRef();
                    void Flush();
                }
                """,
                Usage("IBuffer")), out var output);

            Assert.Equal(new[] { "Flush()" }, Members(output, "IBuffer"));
        }

        [Theory]
        [InlineData("System.Runtime", 8, true, false)]
        [InlineData("System.Runtime", 9, true, false)]
        [InlineData("System.Runtime", 10, false, false)]
        [InlineData("System.Runtime", 10, true, true)]
        [InlineData("System.Private.CoreLib", 11, true, true)]
        [InlineData("mscorlib", 10, true, false)]
        public void GatesProtectedAccessOnTargetReferences(string assembly, int major, bool attribute, bool expected)
            => Assert.Equal(expected, Discovery.SetupAccess.SupportsProtected(
                new AssemblyIdentity(assembly, new Version(major, 0, 0, 0)), attribute));

        [Fact]
        public void IncludesOnlyOverridableAccessibleClassMembers()
        {
            var result = new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(
                """
                public abstract class Base
                {
                    public abstract int Abstract();
                    public virtual void Virtual() { }
                    public virtual void Sealed() { }
                    public virtual void Replaced<T>(T value) { }
                    public virtual int Value { get; protected set; }
                    protected virtual void Protected() { }
                    protected class Hidden { }
                    protected virtual Hidden[] BadResult() => throw null!;
                    protected virtual void BadArgument(Hidden arg) { }
                    protected virtual void BadConstraint<T>() where T : Hidden { }
                    protected void NotVirtual() { }
                    public void NonVirtual() { }
                    public static void Static() { }
                }

                public class Derived : Base
                {
                    public override int Abstract() => 0;
                    public sealed override void Sealed() { }
                    public new void Replaced<U>(U value) { }
                    public virtual event System.EventHandler? Changed;
                    public override string ToString() => "";
                }
                """,
                Usage("Derived")), out var output);

            var source = GetSource(result, "Derived");
#if NET10_0_OR_GREATER
            Assert.Contains("internal static extern void", source);
            Assert.Equal(1, source.Split(new[] { "Name = \"Protected\"" }, StringSplitOptions.None).Length - 1);
            Assert.DoesNotContain("GetMethod(", source);
            Assert.DoesNotContain("MakeGenericMethod", source);
            Assert.DoesNotContain("CreateDelegate", source);
#else
            Assert.DoesNotContain("UnsafeAccessor", source);
#endif
            Assert.Equal(
#if NET10_0_OR_GREATER
                new[] { "Abstract()", "Changed", "Protected()", "Value", "Virtual()" },
#else
                new[] { "Abstract()", "Changed", "Value", "Virtual()" },
#endif
                Members(output, "Derived"));
            Assert.Equal(
#if NET10_0_OR_GREATER
                "Moq.PropertyValue<System.Func<int>, System.Action<int>, int>",
#else
                "Moq.PropertyValue<System.Func<int>, int>",
#endif
                GeneratedMembers(output, "Derived", "Value").OfType<IPropertySymbol>().Single().Type.ToDisplayString());
            Assert.Empty(GeneratedDiagnostics(output));
        }

#if NET10_0_OR_GREATER
        [Theory]
        [InlineData("DynamicProxyGenAssembly2", true)]
        [InlineData("TestProject", false)]
        public void PrivateProtectedRequiresAccessForDynamicProxyAssembly(string friend, bool accessible)
        {
            var result = new MockSetupGenerator().Run(GeneratorTester.CreateCompilation($$"""
                [assembly: System.Runtime.CompilerServices.InternalsVisibleTo("{{friend}}")]
                namespace Moq.Sdk { public class DynamicMockFactory { } }
                public abstract class Contract
                {
                    public abstract void Visible();
                    private protected virtual void Restricted() { }
                    internal virtual void Internal() { }
                    public virtual int Value { get; private protected set; }
                    public virtual int Other { private protected get; set; }
                }
                """, Usage("Contract")), out var output);
            Assert.Empty(GeneratedDiagnostics(output));
            var source = GetSource(result, "Contract");
            Assert.Equal(accessible, source.Contains("Restricted"));
            Assert.Equal(accessible, GeneratedMembers(output, "Contract", "Internal").Any());
            Assert.Equal(accessible, source.Contains("set_Value"));
            Assert.Equal(accessible, GeneratedMembers(output, "Contract", "Other").Any());
            Assert.NotEmpty(GeneratedMembers(output, "Contract", "Value"));
        }

        [Fact]
        public void ProtectedSignaturesPreservePublicOverloadsAndMatchers()
        {
            var result = new MockSetupGenerator().Run(GeneratorTester.CreateCompilation("""
                using Moq;
                public abstract class Parent
                {
                    public abstract int Read(int key, int mode);
                    public abstract string Match(int value);
                    public virtual int Value { get; private set; }
                }
                public abstract class Catalog : Parent
                {
                    protected abstract int Read(string key);
                    protected abstract int Match(long value);
                    protected abstract int Verify();
                    protected abstract void Write(ref int mock, in int x, out int target);
                    protected abstract int Sum(int start = 1, params int[] rest);
                    protected abstract T Find<T>(T key) where T : class, new();
                    protected internal abstract int Shared();
                    private protected abstract int Local();
                    protected virtual int Initial { get; init; }
                }
                class Usage
                {
                    void Run()
                    {
                        var mock = new Mock<Catalog>();
                        mock.Read(Arg.AnyArgs()).Returns(1);
                        mock.Read(i => i > 0, 1).Returns(2);
                        mock.Read("key").Returns(3);
                        mock.Match(x => x > 0).Returns("public");
                        mock.Match(Arg<long>.Any).Returns(4);
                        mock.Value = 4;
                        Catalog.Verify(mock).Returns(5);
                        Arg<int> arg = 0;
                        mock.Write(ref arg, in arg, out _);
                        mock.Verify.Write(ref arg, in arg, out _).Never();
                        mock.Sum().Returns(6);
                        mock.Sum(1, 2, 3).Returns(7);
                        mock.Sum(1, Arg<int[]>.Any).Returns(8);
                        mock.Find<object>(Arg<object>.Any);
                        mock.Shared();
                        mock.Local();
                    }
                }
                """), out var output);
            Assert.Empty(GeneratedDiagnostics(output));
            var source = GetSource(result, "Catalog");
            Assert.Contains("ref int arg0, in int arg1, out int arg2", source);
            Assert.Contains("where T : class, new()", source);
            Assert.DoesNotContain("set_Initial", source);
            Assert.DoesNotContain("set_Value", source);
            Assert.DoesNotContain("Name = \"Shared\"", source);
            Assert.Contains("Name = \"Local\"", source);
        }
#endif

        [Theory]
        [InlineData("Provider")]
        [InlineData("Provider, System.IDisposable")]
        public void ClassMembersWithFluentNamesKeepBothForms(string contracts)
        {
            new MockSetupGenerator().Run(GeneratorTester.CreateCompilation($$"""
                using Moq;
                public interface IProvider
                {
                    bool TryGet(string key, out string? value);
                    void Set(string key, string? value);
                }
                public abstract class Provider : IProvider
                {
                    public virtual bool TryGet(string key, out string? value) { value = null; return false; }
                    public virtual void Set(string key, string? value) { }
                    public virtual void Set(string key, params int[] values) { }
                    public virtual T Get<T>(T key) => key;
                    public virtual int Once { get; set; }
                }
                class Usage
                {
                    void Run()
                    {
                        var mock = new Mock<{{contracts}}>();
                        mock.Set("key", "value").Callback((key, value) => { });
                        mock.Set(key => key != "", "value");
                        mock.Set("key", value => value != null);
                        mock.Set(key => key != "", value => value != null);
                        mock.Set("key", 1, 2);
                        mock.Set("key", Arg<int[]>.Any);
                        mock.Get<int>(1).Returns(2);
                        mock.Once.Returns(1);
                        mock.Verify.Set("key", "value").Never();
                        mock.Verify.Set(key => key != "", value => value != null).Never();

                        Provider.Set(mock, "key", "value").Callback((key, value) => { });
                        Provider.Set(mock, key => key != "", "value");
                        Provider.Set(mock, "key", value => value != null);
                        Provider.Set(mock, key => key != "", value => value != null);
                        Provider.Set(mock, "key", 1, 2);
                        Provider.Set(mock, "key", Arg<int[]>.Any);
                        Provider.Get<int>(mock, 1).Returns(2);
                        Provider.Once(mock).Returns(1);
                        Provider.Set(mock.Verify, "key", "value").Never();
                        Provider.Set(mock.Verify, key => key != "", value => value != null).Never();
                    }
                }
                """), out var output);

            Assert.Empty(GeneratedDiagnostics(output));
        }

        [Fact]
        public void ProtectedSetupDoesNotExposeTheMemberOnObject()
        {
            var compilation = GeneratorTester.CreateCompilation("""
                public abstract class Catalog { protected abstract int Load(); }
                class Usage { int Read() => new Moq.Mock<Catalog>().Object.Load(); }
                """);
            GeneratorTester.CreateDriver(new MockSetupGenerator())
                .RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);

            Assert.Equal("CS0122", Assert.Single(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).Id);
        }

        [Fact]
        public void PrefersMostDerivedMockedType()
        {
            new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(Calculator,
                """
                using Moq;
                using Sample;

                public class Calculator : ICalculator
                {
                    public virtual event System.EventHandler? TurnedOn;
                    public virtual bool IsOn { get; }
                    public virtual CalculatorMode Mode { get; set; }
                    public virtual int Add(int x, int y) => x + y;
                    public virtual int Add(int x, int y, int z) => x + y + z;
                    public virtual bool TryAdd(ref int x, ref int y, out int? z) { z = x + y; return true; }
                    public virtual void TurnOn() { }
                    public virtual int? this[string name] { get => null; set { } }
                    public virtual void Store(string name, int value) { }
                    public virtual int? Recall(string name) => null;
                    public virtual void Clear(string name) { }
                }

                static class Calls
                {
                    static void Run(IMock<ICalculator> calculator, IMock<Calculator> concrete)
                    {
                        calculator.Add(1, 2).Returns(3);
                        concrete.Add(1, 2).Returns(3);
                        concrete.Add(0, x => x > 0).Returns(42);
                        concrete.Mode.Returns(CalculatorMode.Scientific);
                        concrete.Item("a").Returns(1);
                        concrete.TurnedOn.Raise();
                    }
                }
                """), out var output);

            Assert.Empty(GeneratedDiagnostics(output));
        }

        [Fact]
        public void PropagatesObsoleteAndSkipsObsoleteErrors()
        {
            var result = new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(
                """
                public interface ILegacy
                {
                    [System.Obsolete("Use New")] void Old();
                    [System.Obsolete("Gone", true)] void Removed();
                    void New();
                }
                """,
                Usage("ILegacy")), out var output);

            Assert.Equal(new[] { "New()", "Old()" }, Members(output, "ILegacy"));
            Assert.Contains("[global::System.Obsolete(\"Use New\")]", GetSource(result, "ILegacy"));
            Assert.Empty(GeneratedDiagnostics(output));
        }

#if NET5_0_OR_GREATER
        [Fact]
        public void HandlesCustomObsoleteDiagnosticIdOnInheritedMemberUnderWarningsAsErrors()
        {
            const string contract =
                """
                using System;

                namespace LegacyDomain
                {
                    public class BaseService
                    {
                        [Obsolete("Use Active instead.", DiagnosticId = "CUSTOM001", UrlFormat = "https://example.test/warnings/{0}")]
                        public virtual object? Legacy() => null;
                    }

                    public class DerivedService : BaseService
                    {
                        public virtual int Active() => 1;
                    }
                }
                """;

            var cleanCompilation = GeneratorTester.CreateCompilation(
                contract,
                """
                using Moq;

                static class CleanConsumer
                {
                    static void Run()
                    {
                        var mock = new Mock<LegacyDomain.DerivedService>();
                        mock.Active().Returns(42);
                        mock.Verify.Active().Once();
                    }
                }
                """);
            cleanCompilation = cleanCompilation.WithOptions(cleanCompilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error));

            var result = new MockSetupGenerator().Run(cleanCompilation, out var cleanOutput);
            var generated = GetSource(result, "LegacyDomain.DerivedService");

            Assert.Contains("#pragma warning disable CS0612, CS0618, CUSTOM001", generated);
            Assert.Contains(
                "[global::System.Obsolete(\"Use Active instead.\", DiagnosticId = \"CUSTOM001\", UrlFormat = \"https://example.test/warnings/{0}\")]",
                generated);
            Assert.Empty(cleanOutput.GetDiagnostics().Where(d => d.Severity >= DiagnosticSeverity.Warning));
            Assert.Empty(GeneratedDiagnostics(cleanOutput));

            var callerCompilation = GeneratorTester.CreateCompilation(
                contract,
                """
                using Moq;

                static class ObsoleteCaller
                {
                    static void Run()
                    {
                        var mock = new Mock<LegacyDomain.DerivedService>();
                        mock.Legacy().Returns(null);
                        mock.Verify.Legacy().Once();
                        _ = new LegacyDomain.DerivedService().Legacy();
                    }
                }
                """);
            callerCompilation = callerCompilation.WithOptions(callerCompilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error));

            GeneratorTester.CreateDriver(GeneratorTester.GetParseOptions(callerCompilation), new MockSetupGenerator())
                .RunGeneratorsAndUpdateCompilation(callerCompilation, out var callerOutput, out var generatorDiagnostics);

            Assert.Empty(generatorDiagnostics);
            Assert.Empty(GeneratedDiagnostics(callerOutput));

            var consumerDiagnostics = callerOutput.GetDiagnostics()
                .Where(d => d.Severity >= DiagnosticSeverity.Warning && d.Location.SourceTree?.FilePath == "Test1.cs")
                .ToArray();
            Assert.Equal(3, consumerDiagnostics.Length);
            Assert.All(consumerDiagnostics, diagnostic =>
            {
                Assert.Equal("CUSTOM001", diagnostic.Id);
                Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
                Assert.Contains("Use Active instead.", diagnostic.GetMessage());
                Assert.Equal("https://example.test/warnings/CUSTOM001", diagnostic.Descriptor.HelpLinkUri);
            });
        }

        [Fact]
        public void HandlesMarshalByRefObjectInheritedObsoleteUnderWarningsAsErrors()
        {
            const string contract =
                """
                using System;

                namespace RemoteDomain
                {
                    public class DerivedRemote : MarshalByRefObject
                    {
                        public virtual int Ping() => 1;
                    }
                }
                """;

            var cleanCompilation = GeneratorTester.CreateCompilation(
                contract,
                """
                using Moq;

                static class CleanConsumer
                {
                    static void Run()
                    {
                        var mock = new Mock<RemoteDomain.DerivedRemote>();
                        mock.Ping().Returns(7);
                        mock.Verify.Ping().Once();
                    }
                }
                """);
            cleanCompilation = cleanCompilation.WithOptions(cleanCompilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error));

            var result = new MockSetupGenerator().Run(cleanCompilation, out var cleanOutput);
            var generated = GetSource(result, "RemoteDomain.DerivedRemote");

            Assert.Contains("#pragma warning disable CS0612, CS0618, SYSLIB0010", generated);
            Assert.Empty(cleanOutput.GetDiagnostics().Where(d => d.Severity >= DiagnosticSeverity.Warning));
            Assert.Empty(GeneratedDiagnostics(cleanOutput));

            var callerCompilation = GeneratorTester.CreateCompilation(
                contract,
                """
                using Moq;

                static class ObsoleteCaller
                {
                    static void Run()
                    {
                        var mock = new Mock<RemoteDomain.DerivedRemote>();
                        mock.InitializeLifetimeService().Returns(null!);
                        mock.Verify.InitializeLifetimeService().Once();
                    }
                }
                """);
            callerCompilation = callerCompilation.WithOptions(callerCompilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error));

            GeneratorTester.CreateDriver(GeneratorTester.GetParseOptions(callerCompilation), new MockSetupGenerator())
                .RunGeneratorsAndUpdateCompilation(callerCompilation, out var callerOutput, out var generatorDiagnostics);

            Assert.Empty(generatorDiagnostics);
            Assert.Empty(GeneratedDiagnostics(callerOutput));

            var consumerDiagnostics = callerOutput.GetDiagnostics()
                .Where(d => d.Severity >= DiagnosticSeverity.Warning && d.Location.SourceTree?.FilePath == "Test1.cs")
                .ToArray();
            Assert.Equal(2, consumerDiagnostics.Length);
            Assert.All(consumerDiagnostics, diagnostic =>
            {
                Assert.Equal("SYSLIB0010", diagnostic.Id);
                Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
                Assert.Equal("https://aka.ms/dotnet-warnings/SYSLIB0010", diagnostic.Descriptor.HelpLinkUri);
            });
        }

        [Fact]
        public void HandlesCustomObsoleteDiagnosticIdsOnTypesNamedOnlyAttributesAndInvalidPragmaIds()
        {
            var validCompilation = GeneratorTester.CreateCompilation(
                """
                using System;
                using Moq;

                namespace MixedObsolete
                {
                    [Obsolete("Old arg", DiagnosticId = "CUSTOM003")]
                    public class OldArg { }

                    public interface IService
                    {
                        [Obsolete(DiagnosticId = "CUSTOM002")]
                        int Legacy(int value);
                """ + "\n#pragma warning disable CUSTOM003\n" + """
                        void Use(OldArg arg);
                """ + "\n#pragma warning restore CUSTOM003\n" + """
                        int Active();
                    }

                    static class CleanConsumer
                    {
                        static void Run()
                        {
                            var mock = new Mock<IService>();
                            mock.Active().Returns(1);
                        }
                    }
                }
                """);
            validCompilation = validCompilation.WithOptions(validCompilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error));

            var validResult = new MockSetupGenerator().Run(validCompilation, out var validOutput);
            var validSource = GetSource(validResult, "MixedObsolete.IService");

            Assert.Contains("#pragma warning disable CS0612, CS0618, CUSTOM002, CUSTOM003", validSource);
            Assert.Contains("[global::System.Obsolete(DiagnosticId = \"CUSTOM002\")]", validSource);
            Assert.Empty(validOutput.GetDiagnostics().Where(d => d.Severity >= DiagnosticSeverity.Warning));
            Assert.Empty(GeneratedDiagnostics(validOutput));

            var nonPragmaCompilation = GeneratorTester.CreateCompilation(
                """
                using System;
                using Moq;

                namespace NonPragmaObsolete
                {
                    public interface IService
                    {
                        [Obsolete("Non-identifier id", DiagnosticId = "CUSTOM-004")]
                        void Legacy();
                        int Active();
                    }

                    static class CleanConsumer
                    {
                        static void Run()
                        {
                            var mock = new Mock<IService>();
                            mock.Active().Returns(1);
                        }
                    }
                }
                """);
            nonPragmaCompilation = nonPragmaCompilation.WithOptions(nonPragmaCompilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error));

            var nonPragmaResult = new MockSetupGenerator().Run(nonPragmaCompilation, out var nonPragmaOutput);
            Assert.Contains("#pragma warning disable\n", GetSource(nonPragmaResult, "NonPragmaObsolete.IService"));
            Assert.Empty(nonPragmaOutput.GetDiagnostics().Where(d => d.Severity >= DiagnosticSeverity.Warning));
            Assert.Empty(GeneratedDiagnostics(nonPragmaOutput));

            var nonPragmaCaller = GeneratorTester.CreateCompilation(
                """
                using System;
                using Moq;

                namespace NonPragmaObsolete
                {
                    public interface IService
                    {
                        [Obsolete("Non-identifier id", DiagnosticId = "CUSTOM-004")]
                        void Legacy();
                    }

                    static class Caller
                    {
                        static void Run()
                        {
                            var mock = new Mock<IService>();
                            mock.Legacy();
                        }
                    }
                }
                """);
            nonPragmaCaller = nonPragmaCaller.WithOptions(nonPragmaCaller.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error));

            GeneratorTester.CreateDriver(GeneratorTester.GetParseOptions(nonPragmaCaller), new MockSetupGenerator())
                .RunGeneratorsAndUpdateCompilation(nonPragmaCaller, out var nonPragmaCallerOutput, out var nonPragmaGenDiagnostics);

            Assert.Empty(nonPragmaGenDiagnostics);
            Assert.Empty(GeneratedDiagnostics(nonPragmaCallerOutput));
            var diag = Assert.Single(nonPragmaCallerOutput.GetDiagnostics(),
                d => d.Severity >= DiagnosticSeverity.Warning && d.Location.SourceTree?.FilePath == "Test0.cs");
            Assert.Equal("CUSTOM-004", diag.Id);
            Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        }
#endif

        [Fact]
        public void SkipsInaccessibleOpenAndUnmockableTypes()
        {
            var result = new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(
                """
                using Moq;

                public sealed class Sealed { public void Run() { } }

                public class Outer
                {
                    private interface IPrivate { void Run(); }

                    static void Run<T>() where T : class
                    {
                        Mock.Of<IPrivate>();
                        Mock.Of<T>();
                        Mock.Of<Sealed>();
                        Mock.Of<System.Collections.Generic.IList<T>>();
                    }
                }
                """), out _);

            Assert.Empty(result.GeneratedTrees);
        }

        [Fact]
        public void RendersIndexersAsItemInCSharp14AndExtensionIndexersAfterCSharp14()
        {
            // C# 14: Item method with Arg<T> key and no Predicate<T> forwarder
            var cs14 = GeneratorTester.CreateCompilation(LanguageVersion.CSharp14, Calculator,
                """
                using Moq;
                using Sample;

                static class Calls
                {
                    static void Run(IMock<ICalculator> calc)
                    {
                        calc.Item("x").Returns(1);
                        calc.Item(Arg<string>.Is(k => k.Length > 0)).Set(Arg<int?>.Any);
                    }
                }
                """);
            var cs14Result = new MockSetupGenerator().Run(cs14, out var cs14Output);
            var cs14Source = GetSource(cs14Result, "Sample.ICalculator");
            Assert.Contains("Item(this global::Moq.IMock<global::Sample.ICalculator> mock, global::Moq.Arg<string> name, [global::System.Runtime.CompilerServices.CallerFilePath]", cs14Source);
            Assert.DoesNotContain("Item(this global::Moq.IMock<global::Sample.ICalculator> mock, global::System.Predicate<string>", cs14Source);
            Assert.DoesNotContain("this[global::Moq.Arg<string>", cs14Source);
            Assert.Empty(GeneratedDiagnostics(cs14Output));

            // After C# 14 (Preview): extension indexer with Arg<T> key and no Predicate<T> forwarder
            // (Roslyn 5.0 does not yet compile extension indexers, so inspect the generated source directly.)
            var preview = GeneratorTester.CreateCompilation(LanguageVersion.Preview, Calculator, Usage("Sample.ICalculator"));
            var previewResult = GeneratorTester.CreateDriver(GeneratorTester.GetParseOptions(preview), new MockSetupGenerator())
                .RunGenerators(preview).GetRunResult();
            var previewSource = GetSource(previewResult, "Sample.ICalculator");
            Assert.Contains("global::System.Action<string, int?>, int?> this[global::Moq.Arg<string> name, [global::System.Runtime.CompilerServices.CallerFilePath]", previewSource);
            Assert.DoesNotContain(" Item(global::Moq.Arg<string> name)", previewSource);
            Assert.DoesNotContain("this[global::System.Predicate<string>", previewSource);
        }

        [Fact]
        public void ReportsUnsupportedLanguageVersion()
        {
            var compilation = GeneratorTester.CreateCompilation(LanguageVersion.CSharp13, Calculator, Usage("Sample.ICalculator"));

            var result = GeneratorTester.CreateDriver(GeneratorTester.GetParseOptions(compilation), new MockSetupGenerator())
                .RunGenerators(compilation).GetRunResult();

            Assert.Empty(result.GeneratedTrees);
            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal(LanguageVersionNotSupported.Id, diagnostic.Id);
            Assert.Contains("13.0", diagnostic.GetMessage());
        }

        [Fact]
        public void DoesNotReportUnsupportedLanguageVersionWithoutMocks()
        {
            var compilation = GeneratorTester.CreateCompilation(LanguageVersion.CSharp13, Calculator);

            var result = GeneratorTester.CreateDriver(GeneratorTester.GetParseOptions(compilation), new MockSetupGenerator())
                .RunGenerators(compilation).GetRunResult();

            Assert.Empty(result.Diagnostics);
        }

        [Fact]
        public void IgnoresShadowedMockReceiver()
        {
            var result = new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(
                """
                using Moq;

                public interface IShadowedParam { void Run(); }
                public interface IShadowedLocal { void Run(); }
                public interface IShadowedProperty { void Run(); }
                public interface IReal { void Run(); }

                public sealed class FakeMock
                {
                    public T? Of<T>() where T : class => null;
                }

                class Usage
                {
                    FakeMock Mock { get; } = new();

                    void ByParam(FakeMock Mock)
                    {
                        Mock.Of<IShadowedParam>();
                    }

                    static void ByLocal()
                    {
                        var Mock = new FakeMock();
                        Mock.Of<IShadowedLocal>();
                    }

                    void ByProperty()
                    {
                        Mock.Of<IShadowedProperty>();
                    }

                    static void Real()
                    {
                        Moq.Mock.Of<IReal>();
                    }
                }
                """), out _);

            Assert.Equal(
                new[] { "MockSetupExtensions.IReal.g.cs" },
                SetupHintNames(result));
        }

        [Fact]
        public void RendersParallelBatchAcrossManyTypes()
        {
            var source =
                """
                using Moq;

                public interface IB0 { int A(); }
                public interface IB1 { int A(); }
                public interface IB2 { int A(); }
                public interface IB3 { int A(); }
                public interface IB4 { int A(); }
                public interface IB5 { int A(); }
                public interface IB6 { int A(); }
                public interface IB7 { int A(); }
                public interface IB8 { int A(); }
                public interface IB9 { int A(); }

                static class Usage
                {
                    static void Run<T>() where T : class
                    {
                        Mock.Of<T>();
                        Mock.Of<IB0>();
                        Mock.Of<IB1>();
                        Mock.Of<IB2>();
                        Mock.Of<IB3>();
                        Mock.Of<IB4>();
                        Mock.Of<IB5>();
                        Mock.Of<IB6>();
                        Mock.Of<IB7>();
                        Mock.Of<IB8>();
                        Mock.Of<IB9>();
                    }
                }
                """;

            var result = new MockSetupGenerator().Run(GeneratorTester.CreateCompilation(source), out var output);

            Assert.Equal(10, result.GeneratedTrees.Length);
            Assert.Empty(GeneratedDiagnostics(output));
        }

        [Fact]
        public void EmitsMockTypeExtensionsOnlyWhenUsed()
        {
            var withoutStaticMock = new MockSetupGenerator().Run(
                GeneratorTester.CreateCompilation(Calculator, Usage("Sample.ICalculator")),
                out _);

            Assert.DoesNotContain(MockTypeExtensionsHintName, HintNames(withoutStaticMock));

            var withStaticMock = new MockSetupGenerator().Run(
                GeneratorTester.CreateCompilation(
                    """
                    using Moq;

                    namespace Sample
                    {
                        public interface IMemory
                        {
                            int Recall();
                        }

                        public interface ICalc
                        {
                            IMemory Memory { get; }
                            int Add(int x, int y);
                        }

                        public class MyService
                        {
                            public MyService(string name) => Name = name;
                            public string Name { get; }
                            public virtual int Run() => 0;
                        }

                        static class Usage
                        {
                            static void Run()
                            {
                                var calc = ICalc.Mock();
                                calc.Add(1, 2).Returns(3);
                                calc.Memory.Recall().Returns(42);
                                calc.Verify.Memory.Recall().Once();

                                var strict = ICalc.Mock(MockBehavior.Strict);
                                strict.Add(2, 3).Returns(5);

                                var svc = MyService.Mock("test");
                                svc.Run().Returns(7);

                                ICalc.Mock().Memory.Recall().Returns(99);
                            }
                        }
                    }
                    """),
                out var output);

            Assert.Contains(MockTypeExtensionsHintName, HintNames(withStaticMock));
            Assert.Contains("MockSetupExtensions.Sample.ICalc.g.cs", HintNames(withStaticMock));
            Assert.Contains("MockSetupExtensions.Sample.IMemory.g.cs", HintNames(withStaticMock));
            Assert.Contains("MockSetupExtensions.Sample.MyService.g.cs", HintNames(withStaticMock));
            Assert.Empty(GeneratedDiagnostics(output));

            var csharp13Compilation = GeneratorTester.CreateCompilation(
                LanguageVersion.CSharp13,
                Calculator,
                """
                using Moq;
                using Sample;

                static class Usage
                {
                    static void Run()
                    {
                        _ = ICalculator.Mock();
                    }
                }
                """);
            var csharp13Result = GeneratorTester.CreateDriver(GeneratorTester.GetParseOptions(csharp13Compilation), new MockSetupGenerator())
                .RunGenerators(csharp13Compilation)
                .GetRunResult();

            Assert.DoesNotContain(MockTypeExtensionsHintName, HintNames(csharp13Result));
            Assert.Contains(csharp13Result.Diagnostics, d => d.Id == LanguageVersionNotSupported.Id);
        }

        [Fact]
        public void UnchangedCompilationIsCached()
            => new MockSetupGenerator().AssertIncremental(
                GeneratorTester.CreateCompilation(Calculator, Usage("Sample.ICalculator")),
                TrackingNames.MockedTypes, TrackingNames.DistinctTypes, TrackingNames.Setups);

        [Fact]
        public void UnrelatedChangeIsCached()
        {
            var compilation = GeneratorTester.CreateCompilation(Calculator, Usage("Sample.ICalculator"));

            new MockSetupGenerator().AssertIncremental(
                compilation,
                compilation.AddSyntaxTrees(GeneratorTester.ParseText("public class Unrelated { public void Run() { } }", "Unrelated.cs")),
                TrackingNames.DistinctTypes, TrackingNames.Setups);
        }

        [Fact]
        public void AdditionalUsageOfSameTypeIsCached()
        {
            var compilation = GeneratorTester.CreateCompilation(Calculator, Usage("Sample.ICalculator"));

            new MockSetupGenerator().AssertIncremental(
                compilation,
                compilation.AddSyntaxTrees(GeneratorTester.ParseText(Usage("Sample.ICalculator", "More"), "More.cs")),
                TrackingNames.DistinctTypes, TrackingNames.Setups);
        }

        [Fact]
        public void DiscoversMockedTypesFromAssemblyMockAttribute()
        {
            var compilation = GeneratorTester.CreateCompilation(Calculator,
                """
                using Moq;

                [assembly: Mock<Sample.ICalculator>]
                """);

            var result = new MockSetupGenerator().Run(compilation, out var output);

            Assert.Equal(new[] { "MockSetupExtensions.Sample.ICalculator.g.cs" }, SetupHintNames(result));
            Assert.Empty(GeneratedDiagnostics(output));

            new MockSetupGenerator().AssertIncremental(
                compilation,
                TrackingNames.MockedTypes, TrackingNames.DistinctTypes, TrackingNames.Setups);
        }

        [Fact]
        public void DiscoversAllTypeArgumentsFromMultiInterfaceMockAttribute()
        {
            var interfaces = string.Join("\n", Enumerable.Range(0, 17).Select(i =>
                $"public interface IMulti{i} {{ int Read{i}(int x); }}"));
            var typeArgs = string.Join(", ", Enumerable.Range(0, 17).Select(i => $"IMulti{i}"));

            var compilation = GeneratorTester.CreateCompilation(
                $$"""
                using Moq;
                using Stunts;

                [assembly: Mock<{{typeArgs}}>]
                [assembly: Mock<SealedTarget, int>]
                [assembly: Stunt<IStuntOnly>]
                [assembly: Other.Mock<IOtherOnly>]

                {{interfaces}}
                public sealed class SealedTarget { }
                public interface IStuntOnly { void Run(); }
                public interface IOtherOnly { void Run(); }

                namespace Other
                {
                    [System.AttributeUsage(System.AttributeTargets.Assembly, AllowMultiple = true)]
                    public sealed class MockAttribute<T> : System.Attribute where T : class { }
                }
                """);

            var result = new MockSetupGenerator().Run(compilation, out var output);

            var expected = Enumerable.Range(0, 17)
                .Select(i => $"MockSetupExtensions.IMulti{i}.g.cs")
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();

            Assert.Equal(expected, SetupHintNames(result));
            Assert.Empty(GeneratedDiagnostics(output));
        }

        static string Usage(string type, string name = "Usage") =>
            $$"""
            static class {{name}}
            {
                static object Run() => Moq.Mock.Of<{{type}}>();
            }
            """;

        static string[] HintNames(GeneratorDriverRunResult result) => result.GeneratedTrees
            .Select(tree => System.IO.Path.GetFileName(tree.FilePath))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        static string[] SetupHintNames(GeneratorDriverRunResult result) => HintNames(result)
            .Where(name => name != PriorityAttributeHintName)
            .ToArray();

        static string GetSource(GeneratorDriverRunResult result, string typeName) => result.GeneratedTrees
            .Single(tree => System.IO.Path.GetFileName(tree.FilePath) == $"MockSetupExtensions.{typeName}.g.cs")
            .ToString();

        /// <summary>
        /// Gets the extensions of the mocks of the type, without the ones that verify it.
        /// </summary>
        static ISymbol[] GeneratedMembers(Compilation output, string mockedType, string? name = null)
            => GeneratorTester.MembersOf(output, $"Moq.IMock<{mockedType}>", name);

        static IParameterSymbol[] LogicalParameters(IMethodSymbol method)
            => method.Parameters.Skip(method.IsExtensionMethod && method.ReducedFrom is null ? 1 : 0)
                .Where(p => !p.GetAttributes().Any(a => a.AttributeClass?.Name is "CallerFilePathAttribute" or "CallerLineNumberAttribute"))
                .ToArray();

        static string[] Members(Compilation output, string mockedType) => GeneratedMembers(output, mockedType)
            .Select(member => member switch
            {
                IMethodSymbol { MethodKind: MethodKind.Ordinary } method => FormatSignature(method),
                IPropertySymbol { IsIndexer: true } indexer => $"this[{string.Join(", ", indexer.Parameters.Select(Parameter))}]",
                IPropertySymbol property => property.Name,
                _ => null,
            })
            .OfType<string>()
            .OrderBy(signature => signature, StringComparer.Ordinal)
            .ToArray();

        static string[] SelectedSignatures(Compilation output, string sourceText)
        {
            var tree = output.SyntaxTrees.First(t => t.ToString() == sourceText);
            var semantic = output.GetSemanticModel(tree);
            var list = new List<string>();
            foreach (var statement in tree.GetRoot().DescendantNodes().OfType<ExpressionStatementSyntax>())
            {
                if (statement.Expression is InvocationExpressionSyntax invocation &&
                    semantic.GetSymbolInfo(invocation).Symbol is IMethodSymbol method)
                {
                    list.Add(FormatSignature(method));
                }
            }

            return list.ToArray();
        }

        static int[] Priorities(Compilation output, string mockedType, string methodName) => GeneratedMembers(output, mockedType, methodName)
            .OfType<IMethodSymbol>()
            .Select(m => m.GetAttributes()
                .FirstOrDefault(a => a.AttributeClass?.Name == "OverloadResolutionPriorityAttribute")
                ?.ConstructorArguments.FirstOrDefault().Value is int value ? value : 0)
            .OrderByDescending(p => p)
            .ToArray();

        static string FormatSignature(IMethodSymbol method)
            => $"{method.Name}{TypeParameters(method)}({string.Join(", ", LogicalParameters(method).Select(Parameter))})";

        static string TypeParameters(IMethodSymbol method) => method.TypeParameters.Length == 0 ? "" :
            $"<{string.Join(", ", method.TypeParameters.Select(parameter => parameter.Name))}>";

        static string Parameter(IParameterSymbol parameter) => parameter.RefKind switch
        {
            RefKind.Ref => "ref ",
            RefKind.Out => "out ",
            RefKind.In => "in ",
            RefKind.RefReadOnlyParameter => "ref readonly ",
            _ => "",
        } + parameter.Type.ToDisplayString();

        static Diagnostic[] GeneratedDiagnostics(Compilation output) => output.GetDiagnostics()
            .Where(diagnostic => diagnostic.Location.SourceTree?.FilePath.EndsWith(".g.cs") == true)
            .ToArray();

        [Fact]
        public void DiscoversMockRepositoryOfWrapMultiInterfaceAndRecursiveChains()
        {
            var compilation = GeneratorTester.CreateCompilation(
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
                        service.Compute(1).Returns(2);

                        var combo = repo.Of<RepoDomain.IRepoOnlyService, IDisposable>();
                        combo.As<IDisposable>().Dispose();

                        var wrapped = repo.Wrap<RepoDomain.IRepoWrapService>(new RepoDomain.RealWrap());
                        wrapped.Run().Returns(3);

                        RepoDomain.IRepoInferredWrapService inferredTarget = new RepoDomain.RealInferredWrap();
                        var inferredWrapped = fieldRepo.Wrap(inferredTarget);
                        inferredWrapped.Run().Returns(4);

                        repo.Of<RepoDomain.IRepoParent>().Child.Value.Get().Returns(42);
                        fieldRepo.Of<RepoDomain.IRepoParent>().Child.Ping().Returns(7);
                    }
                }
                """);

            var result = new MockSetupGenerator().Run(compilation, out var output);

            Assert.Empty(GeneratedDiagnostics(output));
            Assert.NotEmpty(GeneratedMembers(output, "RepoDomain.IRepoOnlyService", "Compute"));
            Assert.NotEmpty(GeneratedMembers(output, "System.IDisposable", "Dispose"));
            Assert.NotEmpty(GeneratedMembers(output, "RepoDomain.IRepoWrapService", "Run"));
            Assert.NotEmpty(GeneratedMembers(output, "RepoDomain.IRepoInferredWrapService", "Run"));
            Assert.NotEmpty(GeneratedMembers(output, "RepoDomain.IRepoParent", "Child"));
            Assert.NotEmpty(GeneratedMembers(output, "RepoDomain.IRepoChild", "Value"));
            Assert.NotEmpty(GeneratedMembers(output, "RepoDomain.IRepoChild", "Ping"));
        }
    }
}
