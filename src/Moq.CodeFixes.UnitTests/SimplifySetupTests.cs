using System.Linq;
using System.Threading.Tasks;
using Xunit;
using static Moq.CodeFixes.UnitTests.Samples;

namespace Moq.CodeFixes.UnitTests
{
    public class SimplifySetupTests
    {
        [Theory]
        [InlineData("Setup(() => mock.Object.Add(1, 2)).Returns(3);", "mock.Add(1, 2).Returns(3);")]
        [InlineData("Setup(() => mock.Object.Add(1, 2));", "mock.Add(1, 2);")]
        [InlineData("Setup(() => mock.Object.Add(Any<int>(), 2)).Returns(() => 3).Once();", "mock.Add(Arg<int>.Any, 2).Returns(() => 3).Once();")]
        [InlineData("Setup(() => mock.Object.Add(Arg.Any<int>(), 2)).Returns(3);", "mock.Add(Arg<int>.Any, 2).Returns(3);")]
        [InlineData("Setup(() => mock.Object.Add(Any<int>(x => x > 0), 2)).Returns(3);", "mock.Add(x => x > 0, 2).Returns(3);")]
        [InlineData("Setup(() => mock.Object.Add(AnyWithType<int>((v, t) => v is int), 2)).Returns(3);", "mock.Add(Arg<int>.IsWithType((v, t) => v is int), 2).Returns(3);")]
        [InlineData("Setup(() => mock.Object.Add(Any<int>(x => x > 0), Any<int>(y => y < 0))).Returns(3);", "mock.Add(x => x > 0, y => y < 0).Returns(3);")]
        [InlineData("Setup(() => mock.Object.Add(Any<int>(x => x > 0), Any<int>(y => y > 0), Any<int>(z => z > 0))).Returns(3);", "mock.Add(Arg<int>.Is(x => x > 0), Arg<int>.Is(y => y > 0), Arg<int>.Is(z => z > 0)).Returns(3);")]
        [InlineData("Setup(() => mock.Object.Add(Not(0), 2)).Returns(3);", "mock.Add(Arg<int>.Not(0), 2).Returns(3);")]
        [InlineData("Setup(() => mock.Object.Compute(Any<int>(x => x > 0))).Returns(1);", "mock.Compute(Arg<int>.Is(x => x > 0)).Returns(1);")]
        [InlineData("Setup(() => mock.Object.Mode).Returns(3);", "mock.Mode.Returns(3);")]
        [InlineData("Setup(() => mock.Object[\"a\"]).Returns(3);", "mock.Item(\"a\").Returns(3);")]
        [InlineData("Setup(() => mock.Object[Any<string>()]).Returns(3);", "mock.Item(Arg<string>.Any).Returns(3);")]
        [InlineData("Setup(() => mock.Object[Any<string>(s => s.Length > 0)]).Returns(3);", "mock.Item(Arg<string>.Is(s => s.Length > 0)).Returns(3);")]
        [InlineData("Setup(() => mock.Object.Total(Any<int[]>())).Returns(1);", "mock.Total(Arg<int[]>.Any).Returns(1);")]
        [InlineData("Setup(() => mock.Object.Parser.TryParse(\"\", out _)).Returns(true);", "mock.Parser.TryParse(\"\", out _).Returns(true);")]
        public async Task SimplifiesToTypedSetup(string setup, string simplified)
        {
            var document = await CodeFixTester.CreateDocumentAsync(Test(setup));
            Assert.Empty(await document.GetErrorsAsync());

            var diagnostic = Assert.Single(await document.GetDiagnosticsAsync(new SimplifySetupAnalyzer()));
            Assert.Equal(MockDiagnostics.SimplifySetup.Id, diagnostic.Id);

            var fixedCode = await document.ApplyFixAsync(new SimplifySetupCodeFix(), diagnostic);

            Assert.Equal(Test(simplified), fixedCode);
        }

        [Theory]
        // Handlers receiving the argument collection
        [InlineData("Setup(() => mock.Object.Add(1, 2)).Returns(args => 3);")]
        // Members hidden by the mock
        [InlineData("Setup(() => mock.Object.CallBase).Returns(true);")]
        [InlineData("Setup(() => mock.Object.As());")]
        // Members without typed setups
        [InlineData("Setup(() => mock.Object.GetRef()).Returns(1);")]
        // Setups whose value is consumed
        [InlineData("var setup = Setup(() => mock.Object.Add(1, 2));")]
        // Property setups need a verb to be a valid statement
        [InlineData("Setup(() => mock.Object.Mode);")]
        // Matcher type differs from parameter type (would box or fail to match)
        [InlineData("Setup(() => mock.Object.Log(Any<int>())).Returns(1);")]
        [InlineData("Setup(() => mock.Object.Scale(Any<int>())).Returns(1);")]
        // Nested or expanded params queue matchers are not safely translatable
        [InlineData("Setup(() => mock.Object.Add(Any<int>() + 1, 2)).Returns(1);")]
        [InlineData("Setup(() => mock.Object.Total(Any<int>(), 2)).Returns(1);")]
        // Bare default on an optional parameter with a non-default explicit default changes meaning
        [InlineData("Setup(() => mock.Object.Retry(10, default)).Returns(\"x\");")]
        // ref int variable does not rebind to ref Arg<int>
        [InlineData("int x = 1, y = 2; Setup(() => mock.Object.TryAdd(ref x, ref y, out _)).Returns(true);")]
        // Interface variable does not implicitly convert to Arg<IParser>
        [InlineData("IParser parser = null!; Setup(() => mock.Object.Accept(parser));")]
        // Null condition inside Any<T>(null!) cannot be safely translated
        [InlineData("Setup(() => mock.Object.Add(Any<int>(null!), 2)).Returns(1);")]
        public async Task DoesNotReport(string setup)
        {
            var document = await CodeFixTester.CreateDocumentAsync(Test(setup));
            Assert.Empty(await document.GetErrorsAsync());

            Assert.Empty(await document.GetDiagnosticsAsync(new SimplifySetupAnalyzer()));
        }

        [Fact]
        public async Task SimplifiesAllSetups()
        {
            var document = await CodeFixTester.CreateDocumentAsync(Test(
                """
                Setup(() => mock.Object.Add(1, 2)).Returns(3);
                Setup(() => mock.Object.Mode).Returns(4);
                """));

            var diagnostics = await document.GetDiagnosticsAsync(new SimplifySetupAnalyzer());
            Assert.Equal(2, diagnostics.Length);

            var fixedCode = await document.ApplyFixAsync(new SimplifySetupCodeFix(), diagnostics[0]);
            document = document.WithText(Microsoft.CodeAnalysis.Text.SourceText.From(fixedCode));
            fixedCode = await document.ApplyFixAsync(new SimplifySetupCodeFix(), (await document.GetDiagnosticsAsync(new SimplifySetupAnalyzer())).Single());

            Assert.Equal(Test(
                """
                mock.Add(1, 2).Returns(3);
                mock.Mode.Returns(4);
                """), fixedCode);
        }
    }
}
