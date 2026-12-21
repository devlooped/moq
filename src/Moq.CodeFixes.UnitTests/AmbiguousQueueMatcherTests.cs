using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Moq.CodeFixes.UnitTests
{
    public class AmbiguousQueueMatcherTests
    {
        const string ExtraTypes =
            """
            public enum Color
            {
                Red = 0,
                Blue = 1,
            }

            public delegate bool TryParseHandler(string input, out int value);

            public interface IMatchingService
            {
                int Add(int x, int y);
                int Add(int x, int y, int z);
                string? Find(string? name, string? scope = null);
                string Retry(int delay, int times = 3);
                void Store(string? name, int value);
                void Pair(object? a, int b);
                void PairObjStr(object? a, string? b);
                void PairObjects(object? a, object? b);
                void PairNullable(int? a, int b);
                void PairNullables(int? a, int? b);
                void PairLong(long a, long b);
                void PairArrays(int[]? a, string? b);
                void PairGuid(System.Guid a, System.Guid b);
                void PairColor(Color a, Color b);
                void PairBool(bool a, bool b);
                void ReadOnly(in int x, in int y);
                int Total(int first, params int[] values);
                bool TryMatch(int input, out int output);
                bool TryParse(string input, out int value);
                bool TryParse(string input, int radix, out int value);
                IMatchingService GetChild(int x, int y);
                int this[int x, int y] { get; set; }
                string? this[string? key] { get; set; }
            }

            public abstract class VirtualService
            {
                public virtual int Compute(int x, int y) => x + y;
            }
            """;

        static string Source(string body, string usings = "using Moq;\nusing Moq.Sdk;\nusing static Moq.Syntax;") =>
            (usings + "\n\n" +
            """
            public class Tests
            {
                int Helper(int x, int y) => x + y;

                public void Run()
                {
                    var mock = new Mock<IMatchingService>();

            """ +
            string.Join("\n", body.Split('\n').Select(line => "        " + line.TrimEnd('\r'))) + "\n" +
            """
                }
            }

            """ +
            ExtraTypes).Replace("\r\n", "\n");

        [Theory]
        // Both argument orders and default expressions
        [InlineData("Setup(() => mock.Object.Add(0, Any<int>()));", "'x', 'y'")]
        [InlineData("Setup(() => mock.Object.Add(Any<int>(), 0));", "'x', 'y'")]
        [InlineData("Setup(() => mock.Object.Add(default, Any<int>()));", "'x', 'y'")]
        [InlineData("Setup(() => mock.Object.Add(Any<int>(), default(int)));", "'x', 'y'")]
        [InlineData("Setup(() => mock.Object.Add(y: Any<int>(), x: 0));", "'x', 'y'")]
        [InlineData("Setup(() => mock.Object.Add(0, Any<int>(), 1));", "'x', 'y'")]
        [InlineData("Setup(() => mock.Object.Add(0, Any<int>(), 0));", "'x', 'y', 'z'")]
        [InlineData("const int zero = 0; Setup(() => mock.Object.Add(zero, Any<int>()));", "'x', 'y'")]
        // Direct queue matcher forms via MockSyntax.IsQueueMatcher
        [InlineData("Setup(() => mock.Object.Add(0, Arg.Any<int>()));", "'x', 'y'")]
        [InlineData("Setup(() => mock.Object.Add(0, Arg.Any<int>(x => x > 0)));", "'x', 'y'")]
        [InlineData("Setup(() => mock.Object.Add(0, Arg.Not(1)));", "'x', 'y'")]
        [InlineData("Setup(() => mock.Object.Add(0, Any<int>(x => x > 0)));", "'x', 'y'")]
        [InlineData("Setup(() => mock.Object.Add(0, Not(1)));", "'x', 'y'")]
        [InlineData("Setup(() => mock.Object.Add(0, MockSetup.Push<int>(AnyMatcher<int>.Default)));", "'x', 'y'")]
        [InlineData("IArgumentMatcher m = AnyMatcher<int>.Default; Setup(() => mock.Object.Add(0, MockSetup.Push<int>(m)));", "'x', 'y'")]
        // Optional parameters with explicitly written default values
        [InlineData("Setup(() => mock.Object.Find(null, Any<string>()));", "'name', 'scope'")]
        [InlineData("Setup(() => mock.Object.Find(Any<string>(), null));", "'name', 'scope'")]
        [InlineData("Setup(() => mock.Object.Find(default, Any<string>()));", "'name', 'scope'")]
        [InlineData("Setup(() => mock.Object.Retry(0, Any<int>()));", "'delay', 'times'")]
        [InlineData("Setup(() => mock.Object.Retry(Any<int>(), 0));", "'delay', 'times'")]
        // Compatible types and value checks matching MockSetup.Freeze
        [InlineData("Setup(() => mock.Object.Pair(0, Any<int>()));", "'a', 'b'")]
        [InlineData("Setup(() => mock.Object.PairObjStr(null, Any<string>()));", "'a', 'b'")]
        [InlineData("Setup(() => mock.Object.PairObjects(0, Any<int>()));", "'a', 'b'")]
        [InlineData("Setup(() => mock.Object.PairObjects(Any<int>(), 0));", "'a', 'b'")]
        [InlineData("Setup(() => mock.Object.PairNullable(0, Any<int>()));", "'a', 'b'")]
        [InlineData("Setup(() => mock.Object.PairNullables(null, Any<int?>()));", "'a', 'b'")]
        [InlineData("Setup(() => mock.Object.PairNullables(default, Any<int?>()));", "'a', 'b'")]
        [InlineData("Setup(() => mock.Object.PairNullables(default(int?), Any<int?>()));", "'a', 'b'")]
        [InlineData("Setup(() => mock.Object.PairGuid(default, Any<System.Guid>()));", "'a', 'b'")]
        [InlineData("Setup(() => mock.Object.PairGuid(default(System.Guid), Any<System.Guid>()));", "'a', 'b'")]
        [InlineData("Setup(() => mock.Object.PairObjects(default(System.Guid), Any<System.Guid>()));", "'a', 'b'")]
        [InlineData("Setup(() => mock.Object.PairColor(Color.Red, Any<Color>()));", "'a', 'b'")]
        [InlineData("Setup(() => mock.Object.PairBool(false, Any<bool>()));", "'a', 'b'")]
        [InlineData("Setup(() => mock.Object.ReadOnly(0, Any<int>()));", "'x', 'y'")]
        [InlineData("Setup(() => mock.Object.Total(0, Any<int>()));", "'first', 'values'")]
        // Indexers (get and set, both orders)
        [InlineData("Setup(() => mock.Object[0, Any<int>()]);", "'x', 'y'")]
        [InlineData("Setup(() => mock.Object[Any<int>(), 0]);", "'x', 'y'")]
        [InlineData("Setup(() => { mock.Object[Any<string>()] = null; });", "'key', 'value'")]
        [InlineData("Setup(() => { mock.Object[null] = Any<string>(); });", "'key', 'value'")]
        [InlineData("using (Setup()) { _ = mock.Object[0, Any<int>()]; }", "'x', 'y'")]
        [InlineData("Verify.Called(() => mock.Object[0, Any<int>()]);", "'x', 'y'")]
        // Queue-based capture paths: SetupRef, using (Setup()), using var, SetupScope, Verify.*, InvocationsFor
        [InlineData("SetupRef<TryParseHandler>(() => mock.Object.GetChild(0, Any<int>()).TryParse);", "'x', 'y'")]
        [InlineData("SetupRef<TryParseHandler>(mock.Object.GetChild(0, Any<int>()).TryParse);", "'x', 'y'")]
        [InlineData("var svc = Mock.Of<IMatchingService>(); using (Setup()) { svc.Add(0, Any<int>()); }", "'x', 'y'")]
        [InlineData("var svc = Mock.Of<IMatchingService>(); using var _ = Setup(); svc.Add(0, Any<int>());", "'x', 'y'")]
        [InlineData("var svc = Mock.Of<IMatchingService>(); using (new SetupScope()) { svc.Add(0, Any<int>()); }", "'x', 'y'")]
        [InlineData("Verify.Called(() => mock.Object.Add(0, Any<int>()));", "'x', 'y'")]
        [InlineData("Verify.Called(() => mock.Object.Add(Any<int>(), 0), 1);", "'x', 'y'")]
        [InlineData("Verify.NotCalled(() => mock.Object.Add(0, Any<int>()));", "'x', 'y'")]
        [InlineData("Verify.Calls(() => mock.Object.Add(0, Any<int>()), calls => { });", "'x', 'y'")]
        [InlineData("Verify.Called(mock).Object.Add(0, Any<int>());", "'x', 'y'")]
        [InlineData("Verify.NotCalled(mock).Object.Add(Any<int>(), 0);", "'x', 'y'")]
        [InlineData("Verify.Calls(mock).Object.Add(0, Any<int>());", "'x', 'y'")]
        [InlineData("MockRuntime.InvocationsFor(() => mock.Object.Add(0, Any<int>()));", "'x', 'y'")]
        // Delegate and virtual class mocks
        [InlineData("var fn = new Mock<System.Func<int, int, int>>(); Setup(() => fn.Object(0, Any<int>()));", "'arg1', 'arg2'")]
        [InlineData("var svc = new Mock<VirtualService>(); Setup(() => svc.Object.Compute(0, Any<int>()));", "'x', 'y'")]
        public async Task ReportsAmbiguousQueueMatcher(string code, string expectedParameters)
        {
            var document = await CodeFixTester.CreateDocumentAsync(Source(code));
            Assert.Empty(await document.GetErrorsAsync());

            var diagnostic = Assert.Single(await document.GetDiagnosticsAsync(new AmbiguousQueueMatcherAnalyzer()));
            Assert.Equal(MockDiagnostics.AmbiguousQueueMatcher.Id, diagnostic.Id);
            Assert.Contains(expectedParameters, diagnostic.GetMessage());
        }

        [Theory]
        // Non-default constants
        [InlineData("Setup(() => mock.Object.Add(1, Any<int>()));")]
        [InlineData("Setup(() => mock.Object.Add(Any<int>(), 1));")]
        [InlineData("Setup(() => mock.Object.Find(\"a\", Any<string>()));")]
        [InlineData("Setup(() => mock.Object.Find(Any<string>(), \"\"));")]
        [InlineData("Setup(() => mock.Object.Retry(Any<int>(), 3));")]
        [InlineData("Setup(() => mock.Object.PairBool(true, Any<bool>()));")]
        [InlineData("Setup(() => mock.Object.PairColor(Color.Blue, Any<Color>()));")]
        // Omitted optional parameters
        [InlineData("Setup(() => mock.Object.Find(Any<string>()));")]
        [InlineData("Setup(() => mock.Object.Retry(Any<int>()));")]
        // Out parameters
        [InlineData("Setup(() => mock.Object.TryMatch(Any<int>(), out _));")]
        [InlineData("Setup(() => mock.Object.TryParse(Any<string>(), out _));")]
        [InlineData("Setup(() => mock.Object.TryParse(Any<string>(), 0, out _));")]
        // Incompatible types or non-matching default values under MockSetup.Freeze
        [InlineData("Setup(() => mock.Object.Store(null, Any<int>()));")]
        [InlineData("Setup(() => mock.Object.Store(Any<string>(), 0));")]
        [InlineData("Setup(() => mock.Object.PairLong(0L, Any<int>()));")]
        [InlineData("Setup(() => mock.Object.Pair(Any<object>(), 0));")]
        [InlineData("Setup(() => mock.Object.PairObjects(Any<object>(), 0));")]
        [InlineData("Setup(() => mock.Object.PairObjects(Any<int>(), null));")]
        [InlineData("Setup(() => mock.Object.PairObjects(0L, Any<int>()));")]
        [InlineData("Setup(() => mock.Object.PairNullable(null, Any<int>()));")]
        [InlineData("Setup(() => mock.Object.PairNullables(0, Any<int?>()));")]
        [InlineData("Setup(() => mock.Object.PairArrays(null, Any<string>()));")]
        [InlineData("Setup(() => mock.Object.Total(Any<int>(), 0));")]
        // Multiple matchers or no matchers
        [InlineData("Setup(() => mock.Object.Add(Any<int>(), Any<int>()));")]
        [InlineData("Setup(() => mock.Object.Add(Any<int>(x => x == 0), Any<int>()));")]
        [InlineData("Setup(() => mock.Object.Add(Not(0), Any<int>()));")]
        [InlineData("Setup(() => mock.Object.Add(0, 0));")]
        // Non-constant local variable
        [InlineData("int x = 0; Setup(() => mock.Object.Add(x, Any<int>()));")]
        // Non-ambiguous indexers
        [InlineData("Setup(() => mock.Object[1, Any<int>()]);")]
        [InlineData("Setup(() => mock.Object[Any<int>(), Any<int>()]);")]
        [InlineData("Setup(() => { mock.Object[\"a\"] = Any<string>(); });")]
        [InlineData("Setup(() => { mock.Object[Any<string>()] = \"a\"; });")]
        // Generated typed setups and typed verifications (excluded; MOQ004 covers queue matchers in typed calls)
        [InlineData("mock.Add(0, Arg<int>.Any).Returns(1);")]
        [InlineData("mock.Add(Arg<int>.Any, 0).Returns(1);")]
        [InlineData("mock.Add(0, x => x > 0).Returns(1);")]
        [InlineData("mock.Add(0, Any<int>()).Returns(1);")]
        [InlineData("mock.Find(null, Arg<string?>.Any).Returns(\"x\");")]
        [InlineData("mock.Verify.Add(0, Arg<int>.Any).Once();")]
        [InlineData("mock.Verify.Add(0, Any<int>()).Once();")]
        [InlineData("Verify.Called(mock).Add(0, Arg<int>.Any);")]
        [InlineData("Verify.Called(mock).Add(0, Any<int>());")]
        [InlineData("mock.Item(0, Arg<int>.Any).Returns(1);")]
        [InlineData("mock.Verify.Item(0, Arg<int>.Any).Once();")]
        // Non-interceptable helper or outside capture scope
        [InlineData("Setup(() => mock.Object.Add(Helper(0, Any<int>()), 1));")]
        [InlineData("var svc = Mock.Of<IMatchingService>(); svc.Add(0, Any<int>()); using var _ = Setup();")]
        [InlineData("Verify.Calls(() => mock.Object.Add(1, 2), calls => { var svc = Mock.Of<IMatchingService>(); svc.Add(0, Any<int>()); });")]
        public async Task DoesNotReportOnNonAmbiguousOrExcludedCalls(string code)
        {
            var document = await CodeFixTester.CreateDocumentAsync(Source(code));
            Assert.Empty(await document.GetErrorsAsync());

            Assert.Empty(await document.GetDiagnosticsAsync(new AmbiguousQueueMatcherAnalyzer()));
        }
    }
}
