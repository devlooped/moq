using System.Linq;
using System.Threading.Tasks;
using Xunit;
using static Moq.CodeFixes.UnitTests.Samples;

namespace Moq.CodeFixes.UnitTests
{
    public class TypedSetupUsageTests
    {
        [Theory]
        [InlineData("mock.Add(Any<int>(), 2).Returns(3);")]
        [InlineData("mock.Add(Arg.Any<int>(), 2).Returns(3);")]
        [InlineData("mock.Add(Any<int>(x => x > 0), 2).Returns(3);")]
        [InlineData("mock.Add(Not(0), 2).Returns(3);")]
        [InlineData("mock.Add(Arg.Not(0), 2).Returns(3);")]
        [InlineData("mock.Mode.Set(Any<int>());")]
        [InlineData("mock.Item(Any<string>()).Returns(1);")]
        [InlineData("mock.Total(Any<int>(), 2).Returns(1);")]
        [InlineData("mock.Scale(Any<int>()).Returns(1);")]
        public async Task ReportsQueueMatcherInTypedSetup(string code)
        {
            var document = await CodeFixTester.CreateDocumentAsync(Test(code));
            Assert.Empty(await document.GetErrorsAsync());

            var diagnostic = Assert.Single(await document.GetDiagnosticsAsync(new TypedSetupUsageAnalyzer()));
            Assert.Equal(MockDiagnostics.QueueMatcherInTypedSetup.Id, diagnostic.Id);
        }

        [Theory]
        [InlineData("mock.Log(Arg<int>.Any).Returns(1);")]
        [InlineData("mock.Format(\"a\", Arg<int>.Any);")]
        [InlineData("mock.Tag.Set(Arg<int>.Any);")]
        [InlineData("Arg<object> x = Arg<int>.Any; _ = x;")]
        [InlineData("mock.Log(Arg<object>.Equal(Arg<int>.Any));")]
        [InlineData("Setup(() => mock.Object.Log(Arg<int>.Any)).Returns(1);")]
        public async Task ReportsBoxedArgDescriptor(string code)
        {
            var document = await CodeFixTester.CreateDocumentAsync(Test(code));
            Assert.Empty(await document.GetErrorsAsync());

            var diagnostic = Assert.Single(await document.GetDiagnosticsAsync(new TypedSetupUsageAnalyzer()));
            Assert.Equal(MockDiagnostics.BoxedArgDescriptor.Id, diagnostic.Id);
        }

        [Theory]
        [InlineData("mock.Add(null!, 2).Returns(1);")]
        [InlineData("mock.Add(2, null!).Returns(1);")]
        [InlineData("mock.Add((System.Predicate<int>)null!, 2).Returns(1);")]
        [InlineData("mock.Add(x => x > 0, null!).Returns(1);")]
        public async Task ReportsNullLiteralBoundToPredicateSlot(string code)
        {
            var document = await CodeFixTester.CreateDocumentAsync(Test(code));
            Assert.Empty(await document.GetErrorsAsync());

            var diagnostic = Assert.Single(await document.GetDiagnosticsAsync(new TypedSetupUsageAnalyzer()));
            Assert.Equal(MockDiagnostics.NullPredicateInTypedSetup.Id, diagnostic.Id);
        }

        [Theory]
        // Valid typed setups and explicit matchers
        [InlineData("mock.Add(0, x => x > 0).Returns(42);")]
        [InlineData("mock.Add(Arg<int>.Any, Arg<int>.Not(0)).Returns(42);")]
        [InlineData("mock.Add(default, default).Returns(1);")]
        [InlineData("mock.Store(null!, 1);")]
        [InlineData("mock.Log(Arg<object>.Any).Returns(1);")]
        [InlineData("mock.Log(Arg<object>.From(Moq.Sdk.AnyMatcher<int>.Default)).Returns(1);")]
        [InlineData("mock.TakesArg(Arg<int>.Any);")]
        [InlineData("mock.Total(Arg<int>.Any, 2).Returns(1);")]
        [InlineData("mock.Mode.Set(Arg<int>.Any);")]
        // Queue matchers are valid in lambda setups and lambda verifications
        [InlineData("Setup(() => mock.Object.Add(Any<int>(), 2)).Returns(3);")]
        [InlineData("Verify.Called(() => mock.Object.Add(Any<int>(), 2));")]
        // Non-mock boxing is not reported
        [InlineData("System.Console.WriteLine(Arg<int>.Any);")]
        public async Task DoesNotReportOnValidUsages(string code)
        {
            var document = await CodeFixTester.CreateDocumentAsync(Test(code));
            Assert.Empty(await document.GetErrorsAsync());

            Assert.Empty(await document.GetDiagnosticsAsync(new TypedSetupUsageAnalyzer()));
        }
    }
}
