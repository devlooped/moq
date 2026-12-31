using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Moq.CodeAnalysis.UnitTests
{
    /// <summary>
    /// Compiles consumers of the generated setups and verifications.
    /// </summary>
    public class RecursiveSetupTests
    {
        const string Company =
            """
            #nullable enable
            using System;
            using System.Collections.Generic;

            namespace Sample
            {
                public interface ICompany
                {
                    IDepartment Department(int number);
                    IDepartment? Find(int number);
                    bool TryFind(string name, out IDepartment? department);
                    IDepartment Open(ref int number);
                    IList<IDepartment?>? All { get; }
                }

                public interface IDepartment
                {
                    IManager Manager { get; }
                    IManager? Deputy { get; set; }
                }

                public interface IPerson { string Name { get; } }

                public interface IManager : IPerson
                {
                    string? Nick { get; set; }
                    void Save();
                    string this[int index] { get; set; }
                    IManager this[string peer] { get; }
                }
            }
            """;

        const string Roots =
            """
            static class Roots
            {
                static void Run(Moq.IMock<Sample.ICompany> a, Moq.IMock<Sample.IDepartment> b, Moq.IMock<Sample.IManager> c) { }
            }
            """;

        [Fact]
        public void OnlyGenericTasksExposeResult()
        {
            const string contract = """
                using System.Threading.Tasks;
                public struct Other { public int Result => 0; }
                public interface IService
                {
                    Task Run();
                    ValueTask Save();
                    Other Read();
                    Task<int> Count();
                    ValueTask<int> Find(int id);
                }
                """;
            Assert.Empty(Errors(contract, "IService", "m.Count().Result = 1; m.Find(1).Result = 2;"));
            foreach (var method in new[] { "Run", "Save", "Read" })
            {
                Assert.NotEmpty(Errors(contract, "IService", $"m.{method}().Result = 1;"));
                Assert.NotEmpty(Errors(contract, "IService", $"m.Verify.{method}().Result.Once();"));
            }
        }

        [Fact]
        public void NavigatesAssignsAndVerifiesNestedMembers()
            => AssertCompiles(
                """
                m.Department(1).Manager.Name = "Alice";
                m.Department(2).Manager.Name.Get().Returns(() => "Bob");
                m.Department(n => n > 2).Manager.Name.Returns("Carol");
                m.Department(Arg<int>.Equal(1)).Manager.Save().Throws<System.IO.IOException>();
                m.Department(1).Manager.Nick = null;
                m.Department(1).Manager.Nick.Set("a").Callback(value => { });
                m.Department(1).Manager.Item(0).Returns("first");
                m.Department(1).Manager.Item("peer").Name = "Peer";
                m.Department(1).Deputy.Name = "Dave";
                m.Department(1).Deputy.Set(Arg<Sample.IManager>.Any);
                m.Department(1).Returns(department);
                m.Department(1).Callback(number => { }).Returns(number => department);
                m.Department(1).Manager.Get().Returns(department.Manager).Once();
                m.Department(1).Manager.Behavior = MockBehavior.Strict;
                m.Verify.Department(1).Manager.Name.Get().Once();
                m.Verify.Department(n => n > 1).Manager.Save().Never();
                m.Verify.Department(1).Exactly(2);
                m.Verify.Department(1).Manager.Nick.Set("a").Once();
                m.Verify.Department(1).Manager.Item(0).Set("b").Never();
                m.Verify.Department(1).Manager.Item("peer").Name.Get().Never();
                m.Verify.Find(1).Deputy.Get().AtLeastOnce();
                """);

        [Fact]
        public void NullableResultsCanBeNavigatedAndKeepTheirDelegates()
        {
            var output = Generate(Company, Roots, out _);

            Assert.Equal(
                "Moq.IRecursiveSetup<System.Func<int, Sample.IDepartment?>, Sample.IDepartment>",
                GeneratorTester.MembersOf(output, "Moq.IMock<Sample.ICompany>", "Find").OfType<IMethodSymbol>().Select(x => x.ReturnType.ToDisplayString()).Distinct().Single());
            Assert.Equal(
                "Moq.IRecursivePropertySetup<System.Func<System.Collections.Generic.IList<Sample.IDepartment?>?>, System.Collections.Generic.IList<Sample.IDepartment?>>",
                GeneratorTester.MembersOf(output, "Moq.IMock<Sample.ICompany>", "All").OfType<IPropertySymbol>().Single().Type.ToDisplayString());

            AssertCompiles(
                """
                m.Find(1).Manager.Save();
                m.Find(1).Returns(number => null);
                m.Find(1).Callback(number => { });
                m.Find(1).Returns((Sample.IDepartment)null!);
                m.Find(1).Returns(department);
                m.Find(1).Manager.Name = "a";
                """);
        }

        [Fact]
        public void SetupsAndVerificationsHaveTheTypeOfTheMember()
        {
            var output = Generate(Company, Roots, out _);
            string TypeOf(string receiver, string name) => GeneratorTester.MembersOf(output, receiver, name)
                .Select(x => x is IMethodSymbol method ? method.ReturnType : ((IPropertySymbol)x).Type)
                .Select(x => x.ToDisplayString()).Distinct().Single();

            Assert.Equal("Moq.IRecursiveSetup<System.Func<int, Sample.IDepartment>, Sample.IDepartment>", TypeOf("Moq.IMock<Sample.ICompany>", "Department"));
            Assert.Equal("Moq.IRecursivePropertySetup<System.Func<Sample.IManager>, Sample.IManager>", TypeOf("Moq.IMock<Sample.IDepartment>", "Manager"));
            Assert.Equal("Moq.IRecursivePropertySetup<System.Func<Sample.IManager?>, System.Action<Sample.IManager?>, Sample.IManager>", TypeOf("Moq.IMock<Sample.IDepartment>", "Deputy"));
            Assert.Equal("Moq.PropertyValue<System.Func<string>, string>", TypeOf("Moq.IMock<Sample.IManager>", "Name"));
            Assert.Equal("Moq.PropertyValue<System.Func<string?>, System.Action<string?>, string?>", TypeOf("Moq.IMock<Sample.IManager>", "Nick"));
            Assert.Empty(Errors(Company + Roots, "Sample.ICompany",
                "IMock<Sample.ICompany> view = m; Verification<Sample.ICompany> root = view.Verify;"));

            Assert.Equal("Moq.Verification<Sample.IDepartment>", TypeOf("Moq.Verification<Sample.ICompany>", "Department"));
            Assert.Equal("Moq.Verification<bool>", TypeOf("Moq.Verification<Sample.ICompany>", "TryFind"));
            Assert.Equal("Moq.VerificationProperty<Sample.IManager>", TypeOf("Moq.Verification<Sample.IDepartment>", "Manager"));
            Assert.Equal("Moq.WritableVerificationProperty<string?>", TypeOf("Moq.Verification<Sample.IManager>", "Nick"));
            Assert.Equal("Moq.Verification", TypeOf("Moq.Verification<Sample.IManager>", "Save"));
        }

        [Fact]
        public void VerificationHasNoSetupVerbsAssignmentsOrRaising()
        {
            var source =
                """
                #nullable enable
                using System;
                using Moq;

                public interface IDevice { event EventHandler On; string Name { get; set; } void Run(); }
                """;

            Assert.Empty(Errors(source, "IDevice", "m.Verify.On.Add().Once();"));
            Assert.NotEmpty(Errors(source, "IDevice", "m.Verify.On.Raise();"));
            Assert.Equal(new[] { "CS0200" }, Errors(source, "IDevice", "m.Verify.Name = null!;"));
            Assert.Equal(new[] { "CS1929" }, Errors(source, "IDevice", "m.Verify.Run().Returns(1);"));
            Assert.Empty(Errors(source, "IDevice", "m.Verify.Run().Once();"));
        }

        [Fact]
        public void VerifyStartsAtTheRoot()
            => Assert.Contains("CS0619", Errors(Company + Roots, "Sample.ICompany", "_ = m.Department(1).Verify;"));

        // Keep in sync with the limits documented for assignments: each is the value as a user would write it.
        [Theory]
        [InlineData("string", "\"a\"")]
        [InlineData("string", "null!")]
        [InlineData("string", "default")]
        [InlineData("string", "$\"a{1}\"")]
        [InlineData("string", "1 switch { 1 => \"a\", _ => \"b\" }")]
        [InlineData("string", "true ? \"a\" : \"b\"")]
        [InlineData("string?", "null")]
        [InlineData("long", "5")]
        [InlineData("byte", "5")]
        [InlineData("decimal", "1")]
        [InlineData("int?", "null")]
        [InlineData("int?", "5")]
        [InlineData("DayOfWeek", "DayOfWeek.Friday")]
        [InlineData("object", "new object()")]
        [InlineData("object", "5")]
        [InlineData("object?", "null")]
        [InlineData("(int, string)", "(1, \"a\")")]
        [InlineData("int[]", "new[] { 1 }")]
        [InlineData("Version", "new Version(1, 0)")]
        [InlineData("List<int>", "new List<int> { 1 }")]
        [InlineData("Func<int, int>", "new Func<int, int>(x => x)")]
        [InlineData("Delegate", "new Action(() => { })")]
        [InlineData("System.Threading.Tasks.Task<int>", "System.Threading.Tasks.Task.FromResult(1)")]
        // No conversion to the type of the setup: use Get().Returns(value).
        [InlineData("string", "null", "CS8625")]
        [InlineData("DayOfWeek", "0", "CS0029")]
        [InlineData("Func<int, int>", "x => x", "CS1660")]
        [InlineData("int[]", "[1, 2]", "CS9174")]
        [InlineData("string", "new Uri(\"a:b\")", "CS0029")]
        // A target-typed new creates the type of the setup, not a value.
        [InlineData("Version", "new(1, 0)", "CS1729")]
        [InlineData("Version", "new()", "CS0619")]
        // A mock is navigated into.
        [InlineData("IDisposable", "null!", "CS0200")]
        public void AssignsConstants(string type, string value, params string[] errors)
        {
            var source = Contract(type);

            Assert.Equal(errors, Errors(source, "IContract", $"m.Value = {value};"));
            Assert.Equal(errors, Errors(source, "IContract", $"m.Writable = {value};"));
            Assert.Equal(errors, Errors(source, "IContract", $"_ = new Mock<IContract> {{ Value = {value} }};"));
            Assert.Empty(Errors(source, "IContract", "m.Value.Get().Returns(value);", type + " value"));
            Assert.Empty(Errors(source, "IContract", "m.Writable.Returns(value);", type + " value"));
        }

        [Theory]
        [InlineData("m.Value += \"a\";", "CS0619")]
        [InlineData("m.Writable += \"a\";", "CS0619")]
        [InlineData("m.Value ??= \"a\";", "CS0019")]
        public void RejectsCompoundAssignments(string statement, string error)
            => Assert.Equal(new[] { error }, Errors(Contract("string"), "IContract", statement));

        [Theory]
        [InlineData("IChild.Get(m.Child, default).Returns(7);")]
        [InlineData("IChild.Get(m.Verify.Child, default).Never();")]
        public void QualifiedCallDiscoversChildWithoutSeparateRoot(string statement)
        {
            const string source =
                """
                public interface IChild { int Get(string key); }
                public interface IParent { IChild Child { get; } }
                """;

            Assert.Empty(Errors(source, "IParent", statement, messages: true));
        }

        [Fact]
        public void QualifiedMembersContinueTheChainOnTheSelectedReturnType()
        {
            const string source =
                """
                namespace Sample
                {
                    public interface ILeaf { int Read(); }
                    public interface IBase { ILeaf Get(string key); int Get(int key); }
                    public interface IChild : IBase { ILeaf Object { get; } }
                    public interface IParent { IChild Child { get; } }
                }
                """;

            Assert.Empty(Errors(source, "Sample.IParent",
                "var key = \"x\"; Sample.IBase.Get(m.Child, key).Read().Returns(7);", messages: true));
            Assert.Empty(Errors(source, "Sample.IParent",
                "Sample.IChild.Object(m.Verify.Child).Read().Never();", messages: true));
        }

        [Fact]
        public void MembersWithTakenNamesHaveQualifiedAlternative()
        {
            const string source =
                """
                #nullable enable
                using System;
                using Moq;

                namespace Sample
                {
                    public interface IChild { IChild Object { get; } string Sdk { get; } int Get(); int Get(int id); int Get(string key); void Set(string value); void Set(IChild child, string key); int Once(); int Verify(string a, int b); void Behavior(ref int x); void Callback(); int Then(); }
                    public interface IValue { int Value { get; } }
                    public interface IMethod { int Value(); }
                    public interface IRoot : IValue, IMethod { IChild Child { get; set; } }
                }

                static class Roots { static void Run(IMock<Sample.IChild> a) { } }
                """;

            var statements =
                """
                Sample.IChild.Object(m.Child).Sdk.ToString();
                Sample.IChild.Sdk(m.Child).Returns("a");
                Sample.IChild.Get(m.Child).Returns(1);
                Sample.IChild.Get(m.Child, id => id > 0).Returns(1);
                Sample.IChild.Set(m.Child, "a").Callback(value => { });
                Sample.IChild.Once(m.Child).Returns(1);
                Sample.IChild.Then(m.Child).Returns(2);
                Sample.IChild.Verify(m.Child, "a", Arg<int>.Any).Returns((a, b) => b);
                Sample.IMethod.Value(m).Returns(1);
                Sample.IChild.Once(m.Verify.Child).Never();
                Sample.IChild.Verify(m.Verify.Child, "a", 1).Once();
                Sample.IMethod.Value(m.Verify).Once();
                m.Value.Returns(1);
                m.Child.Get(1).Returns(1);
                m.Child.Get("key").Returns(2);
                m.Child.Set(Arg<Sample.IChild>.Any, "key").Callback((child, key) => { });
                """;

            Assert.Empty(Errors(source, "Sample.IRoot", statements));
            Assert.Empty(Errors(source, "Sample.IChild", "m.Once().Returns(1); m.Get().Returns(2); m.Then().Returns(3);"));

            // The names bind to the setup of Child, which is why they need an alternative.
            Assert.Equal("Moq.IPropertySetup<System.Func<Sample.IChild>, Sample.IChild>", BoundTo(source, "Sample.IRoot", "m.Child.Get();"));
            Assert.Equal("Moq.OccurrenceExtension", BoundTo(source, "Sample.IRoot", "m.Child.Once();"));
            Assert.Equal("Moq.SequenceExtension", BoundTo(source, "Sample.IRoot", "m.Child.Get().Then();"));
            Assert.Contains("CS0121", Errors(source, "Sample.IRoot", "m.Child.Then();"));
            Assert.Equal("Moq.Verification", BoundTo(source, "Sample.IRoot", "m.Verify.Child.Once();"));
        }

        [Theory]
        [InlineData("interface", "")]
        [InlineData("abstract class", "public abstract ")]
#if NET10_0_OR_GREATER
        [InlineData("abstract class", "protected abstract ")]
#endif
        public void EveryFluentMemberHasQualifiedAlternative(string kind, string modifiers)
        {
            // The extensions of ISetup, and the instance members of setups and verifications.
            var extensions = typeof(ISetup).Assembly.GetExportedTypes()
                .Where(type => type.Name.EndsWith("Extension", StringComparison.Ordinal))
                .SelectMany(type => type.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
                .Select(method => method.Name);
            var members = new[] { typeof(IPropertySetup<,,>), typeof(IPropertySetup<,>), typeof(ISetup), typeof(WritableVerificationProperty<>) }
                .SelectMany(type => type.GetMethods())
                .Where(method => method.DeclaringType != typeof(object) && !method.IsSpecialName)
                .Select(method => method.Name);
            var names = extensions.Concat(members).Except(typeof(object).GetMethods().Select(x => x.Name)).Distinct().ToArray();
            Assert.Contains("Once", names);

            var contract = $"public {kind} IContract {{ " + string.Concat(names.Select(name => $"{modifiers}void {name}(); ")) + "}";
            var output = Generate(contract, "static class U { static void Run(Moq.IMock<IContract> m) { } }", out _);

            Assert.Equal(
                names.OrderBy(x => x, StringComparer.Ordinal),
                GeneratorTester.MembersOf(output, "IContract").Select(x => x.Name).Distinct().OrderBy(x => x, StringComparer.Ordinal));
        }

        [Fact]
        public void NoStaticExtensionBlockEmittedWithoutCollisions()
        {
            var output = Generate(Company, Roots, out _);
            var moqNs = output.GlobalNamespace.GetNamespaceMembers().Single(x => x.Name == "Moq");
            var staticExtTypes = moqNs.GetTypeMembers()
                .Where(t => t.Name.StartsWith("MockSetupExtensions_", StringComparison.Ordinal))
                .ToArray();

            Assert.Empty(staticExtTypes);
        }

        [Fact]
        public void OnlyTypesThatCanBeMockedWithoutArgumentsAreNavigated()
        {
            var output = Generate(
                """
                using System;
                using System.Collections.Generic;
                using System.Threading.Tasks;

                public class Virtual { public virtual int Value => 0; }
                public class SealedOverride : Virtual { public sealed override int Value => 1; }
                public class HiddenVirtual : Virtual { public new int Value => 2; }
                public class NoVirtual { public int Value => 0; public override string ToString() => ""; }
                public class WithArguments { public WithArguments(int x) { } public virtual int Value => 0; }
                public class Hidden { private Hidden() { } public virtual int Value => 0; }
                public sealed class Sealed { }

                public interface IResults
                {
                    IDisposable Interface();
                    IList<int> Constructed();
                    IList<T> Generic<T>();
                    Virtual Virtual();
                    SealedOverride SealedOverride();
                    HiddenVirtual HiddenVirtual();
                    NoVirtual NoVirtual();
                    WithArguments WithArguments();
                    Hidden Hidden();
                    Sealed Sealed();
                    string String();
                    object Object2();
                    int Struct();
                    T TypeParameter<T>() where T : class;
                    IDisposable[] Array();
                    Func<int> Delegate();
                    Task<int> Task();
                }
                """,
                "static class U { static void Run(Moq.IMock<IResults> m) { } }", out _);

            Assert.Equal(
                new[] { "Constructed", "Generic", "Interface", "Virtual" },
                GeneratorTester.MembersOf(output, "Moq.IMock<IResults>").OfType<IMethodSymbol>()
                    .Where(x => x.ReturnType.Name == "IRecursiveSetup").Select(x => x.Name).OrderBy(x => x, StringComparer.Ordinal));
        }

        [Fact]
        public void RendersSettersOfExtensionIndexersAfterCSharp14()
        {
            var compilation = GeneratorTester.CreateCompilation(LanguageVersion.Preview, Company, Roots);
            var result = GeneratorTester.CreateDriver(GeneratorTester.GetParseOptions(compilation), new MockSetupGenerator())
                .RunGenerators(compilation).GetRunResult();
            var source = result.GeneratedTrees.Single(x => x.FilePath.EndsWith("Sample.IManager.g.cs")).ToString();

            Assert.Contains("string> this[global::Moq.Arg<int> index, [global::System.Runtime.CompilerServices.CallerFilePath]", source);
            Assert.Contains("set => global::Moq.Sdk.SetupFactory.Assign<global::System.Func<int, string>, string>(mock[index, __file: __file, __line: __line], value.Value);", source);
            Assert.Contains("global::Moq.Sdk.SetupFactory.RecursiveIndexer<", source);
        }

        static string Contract(string type) =>
            $$"""
            #nullable enable
            using System;
            using System.Collections.Generic;
            using Moq;

            public interface IContract
            {
                {{type}} Value { get; }
                {{type}} Writable { get; set; }
            }
            """;

        static void AssertCompiles(string statements)
            => Assert.Empty(Errors(Company + Roots, "Sample.ICompany", statements, "Sample.IDepartment department", messages: true));

        /// <summary>
        /// Gets the warnings and errors in the statements, which use the mock <c>m</c> of the type.
        /// </summary>
        static string[] Errors(string source, string type, string statements, string? parameter = null, bool messages = false)
        {
            var output = Generate(source, Usage(type, statements, parameter), out var usage);
            return output.GetSemanticModel(usage).GetDiagnostics()
                .Where(x => x.Severity >= DiagnosticSeverity.Warning)
                .Select(x => messages ? x.ToString() + ": " + usage.GetText().Lines[x.Location.GetLineSpan().StartLinePosition.Line] : x.Id)
                .Distinct()
                .ToArray();
        }

        static string BoundTo(string source, string type, string statement)
        {
            var output = Generate(source, Usage(type, statement), out var usage);
            var invocation = usage.GetRoot().DescendantNodes().OfType<ExpressionStatementSyntax>().Single().Expression;
            return output.GetSemanticModel(usage).GetSymbolInfo(invocation).Symbol!.ContainingType.ToDisplayString();
        }

        static string Usage(string type, string statements, string? parameter = null) =>
            $$"""
            #nullable enable
            using System;
            using System.Collections.Generic;
            using Moq;

            static class Usage
            {
                static void Run(Mock<{{type}}> m{{(parameter == null ? "" : ", " + parameter)}})
                {
                    {{statements}}
                }
            }
            """;

        static Compilation Generate(string source, string usage, out SyntaxTree usageTree)
        {
            var compilation = GeneratorTester.CreateCompilation(source, usage);
            GeneratorTester.CreateDriver(new MockSetupGenerator()).RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);

            Assert.Empty(diagnostics);
            Assert.Empty(output.GetDiagnostics().Where(x => x.Severity >= DiagnosticSeverity.Warning && x.Location.SourceTree?.FilePath.EndsWith(".g.cs") == true));

            usageTree = output.SyntaxTrees.Single(x => x.ToString() == usage);
            return output;
        }
    }
}
