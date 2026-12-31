using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Xunit;

namespace Moq.CodeFixes.UnitTests;

public class LegacyMigrationTests
{
    static readonly LegacyApiAnalyzer Analyzer = new();
    static readonly LegacyApiCodeFixProvider Fixer = new();

    static Task<Document> Create(string body) => CodeFixTester.CreateDocumentAsync(
        Samples.Test(body, "using Moq; using Moq.Protected; using System.Threading.Tasks;")
            .Replace("int Mode {", "T Echo<T>(T value); void LogState<TState>(int level, TState state, System.Func<TState, string> formatter); bool Ready { get; } ICalculator Child { get; } ICalculator? MaybeChild { get; } Task DoAsync(); ValueTask DoValueAsync(); Task<int> GetAsync(); ValueTask<int> GetValueAsync(int id); ValueTask<ICalculator> ChildAsync(int id); Task<int> CountAsync { get; } int Accept(ICalculator other); int AcceptSet(WrappedSet value); void OnCreated(int id); int Mode {")
            + "\nclass Other { public void Setup(int n) {} public void Verify() {} }\ninterface ISubCalculator : ICalculator {}\npublic interface IExtra { int Ping(); }\npublic struct WrappedItem {}\npublic struct WrappedSet { public static implicit operator WrappedSet(WrappedItem item) => default; }");

    [Fact]
    public void LegacyCallsThrowActionableErrorsWithoutAnalyzer()
    {
        var error = Assert.Throws<NotSupportedException>(() => It.IsAny<int>());
        Assert.Contains("dnx dotnet-moq migrate", error.Message);
        Assert.Throws<NotSupportedException>(() => new MockSequence());
        Assert.Throws<NotSupportedException>(() => Mock.Of<IDisposable>(m => m != null));
    }

    [Fact]
    public async Task VerifyPropertyAndLegacyMethodsCoexist()
    {
        var document = await Create("""
            mock.Verify.Compute(Arg<int>.Equal(1)).Once();
            mock.Verify(x => x.Compute(1), Times.Once);
            mock.Verify();
            """);
        Assert.Empty(await document.GetErrorsAsync());
        var diagnostics = await document.GetDiagnosticsAsync(Analyzer);
        Assert.Equal(new[] { "Verify", "Once", "Verify" }, diagnostics.Select(d =>
            d.Location.SourceTree!.GetText().ToString(d.Location.SourceSpan)));
        Assert.All(diagnostics, d =>
        {
            Assert.Equal("MOQ100", d.Id);
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        });
    }

    [Fact]
    public async Task DoesNotFlagLiveOrUnrelatedApis()
    {
        var document = await Create("""
            mock.VerifyAll();
            mock.VerifyNoOtherCalls();
            mock.Compute(Arg<int>.Any).Returns(1).Verifiable();
            mock.Verify.Compute(Arg<int>.Equal(1)).Occurs(Moq.Sdk.Times.Once);
            Mock.Of<ICalculator>(m => m.Compute(Arg<int>.Equal(2)).Returns(3));
            var sub = new Mock<ISubCalculator>();
            var view = sub.As<ICalculator>();
            var other = new Other();
            other.Setup(1);
            other.Verify();
            """);
        Assert.Empty(await document.GetDiagnosticsAsync(Analyzer));
    }

    [Theory]
    [InlineData("mock.Setup(m => m.Compute(It.IsAny<int>())).Returns(2);", "mock.Compute(Arg<int>.Any).Returns(2)")]
    [InlineData("int result = mock.Object.Compute(It.IsAny<int>());", "mock.Object.Compute(default(int))")]
    [InlineData("mock.Setup(m => m.Compute(It.IsAny<int>())).Returns(mock.Object.Compute(It.IsAny<int>()));", "mock.Compute(Arg<int>.Any).Returns(mock.Object.Compute(default(int)))")]
    [InlineData("mock.VerifySet(m => m.Mode = It.IsAny<int>());", "mock.Verify.Mode.Set(Arg<int>.Any).AtLeastOnce()")]
    [InlineData("mock.Setup(m => m[It.IsAny<string>()]).Returns(4);", "mock.Item(Arg<string>.Any).Get().Returns(4)")]
    [InlineData("mock.Setup(m => m.Echo(1)).Returns(3);", "mock.Echo<int>(1).Returns(3)")]
    [InlineData("mock.Setup(m => m.Log(It.IsAny<int>())).Returns(1);", "mock.Log(Arg<object>.IsOfType<int>())")]
    [InlineData("mock.Setup(m => m.Mode).Returns(3);", "mock.Mode = 3")]
    [InlineData("mock.Setup(m => m.Mode) /* fallback */ .Returns(3);", "mock.Mode.Get() /* fallback */ .Returns(3)")]
    [InlineData("mock.SetupGet(m => m.Mode).Returns(() => 3);", "mock.Mode.Get().Returns(() => 3)")]
    [InlineData("mock.SetupSet(m => m.Mode = 4);", "mock.Mode.Set(4)")]
    [InlineData("mock.Setup(m => m[\"key\"]).Returns(4);", "mock.Item(\"key\").Get().Returns(4)")]
    [InlineData("mock.SetupSequence(m => m.GetAsync()).ReturnsAsync(1).ThrowsAsync(new System.Exception());", "mock.GetAsync().Returns(1).Then().Throws(")]
    [InlineData("mock.SetupSequence(m => m.Store(\"x\", 1)).Pass().Throws<System.Exception>();", "mock.Store(\"x\", 1).Returns().Then().Throws(")]
    [InlineData("mock.SetupSequence(m => m.GetAsync()).ReturnsAsync(1);", "mock.GetAsync().Returns(1).Then();")]
    [InlineData("mock.SetupSequence(m => m.Store(\"x\", 1)).Throws<System.Exception>();", "mock.Store(\"x\", 1).Throws(() => new System.Exception()).Then();")]
    [InlineData("mock.SetupSequence(m => m.Mode);", "mock.Mode.Get().Then();")]
    [InlineData("mock.SetupSequence(m => m[\"key\"]).Returns(4);", "mock.Item(\"key\").Get().Returns(4).Then();")]
    [InlineData("mock.Setup(m => m.GetAsync()).ReturnsAsync(() => 4);", "mock.GetAsync().Returns(() => 4)")]
    [InlineData("mock.Setup(m => m.GetAsync().Result).Returns(42);", "mock.GetAsync().Result = 42")]
    [InlineData("mock.Setup(m => m.GetAsync().Result).Returns(() => 4);", "mock.GetAsync().Returns(() => 4)")]
    [InlineData("mock.Setup(m => m.ChildAsync(1).Result).Returns(null!);", "mock.ChildAsync(1).Returns((global::ICalculator)null!)")]
    [InlineData("mock.SetupSequence(m => m.GetAsync().Result).Returns(default).Returns(42);", "mock.GetAsync().Returns((int)default).Then().Returns(42)")]
    [InlineData("mock.Setup(m => m.GetAsync().Result).Throws(new System.Exception());", "mock.GetAsync().Throws(new System.Exception())")]
    [InlineData("mock.SetupGet(m => m.CountAsync.Result).Returns(42);", "mock.CountAsync.Result = 42")]
    [InlineData("mock.Setup(m => m.ChildAsync(It.IsAny<int>()).Result.Mode).Returns(7);", "mock.ChildAsync(Arg<int>.Any).Result.Mode = 7")]
    [InlineData("mock.Verify(m => m.GetAsync().Result, Times.Once());", "mock.Verify.GetAsync().Once()")]
    [InlineData("mock.Verify(m => m.ChildAsync(1).Result.Store(\"a\", 1), Times.Once());", "mock.Verify.ChildAsync(1).Result.Store(\"a\", 1).Once()")]
    [InlineData("var x = Mock.Of<ICalculator>(m => m.ChildAsync(1).Result.GetAsync().Result == 5);", "m.ChildAsync(1).Result.GetAsync().Returns(5)")]
    [InlineData("mock.Setup(m => m.GetAsync()).ThrowsAsync<System.InvalidOperationException>();", "mock.GetAsync().Throws<System.InvalidOperationException>()")]
    [InlineData("mock.SetupSequence(m => m.GetAsync()).ReturnsAsync(1).ThrowsAsync<System.InvalidOperationException>();", "mock.GetAsync().Returns(1).Then().Throws(() => new System.InvalidOperationException())")]
    [InlineData("mock.Setup(m => m.DoAsync()).Throws(new System.InvalidOperationException(\"boom\"));", "{ var moqException0 = new System.InvalidOperationException(\"boom\"); mock.DoAsync().Returns(() => throw moqException0); }")]
    [InlineData("var ex = new System.InvalidOperationException(\"boom\"); mock.Setup(m => m.DoAsync()).Throws(ex);", "mock.DoAsync().Returns(() => throw ex)")]
    [InlineData("mock.Setup(m => m.DoAsync()).Throws<System.InvalidOperationException>();", "mock.DoAsync().Returns(() => throw new System.InvalidOperationException())")]
    [InlineData("mock.Setup(m => m.DoAsync()).ThrowsAsync(new System.InvalidOperationException(\"boom\"));", "mock.DoAsync().Throws(new System.InvalidOperationException(\"boom\"))")]
    [InlineData("mock.Setup(m => m.GetAsync()).Throws(new System.InvalidOperationException(\"boom\"));", "{ var moqException0 = new System.InvalidOperationException(\"boom\"); mock.GetAsync().Returns(() => throw moqException0); }")]
    [InlineData("var ex = new System.InvalidOperationException(\"boom\"); mock.Setup(m => m.GetAsync()).Throws(ex);", "mock.GetAsync().Returns(() => throw ex)")]
    [InlineData("var ex = new System.InvalidOperationException(\"first\"); mock.Setup(m => m.GetAsync()).Throws(ex); ex = new System.InvalidOperationException(\"second\");", "{ var moqException0 = ex; mock.GetAsync().Returns(() => throw moqException0); }")]
    [InlineData("mock.Setup(m => m.GetAsync()).Throws<System.InvalidOperationException>();", "mock.GetAsync().Returns(() => throw new System.InvalidOperationException())")]
    [InlineData("mock.Setup(m => m.GetAsync()).Throws(() => new System.InvalidOperationException(\"lazy\"));", "mock.GetAsync().Returns(() => throw new System.InvalidOperationException(\"lazy\"))")]
    [InlineData("mock.Setup(m => m.GetAsync()).Callback(() => { }).Throws(new System.InvalidOperationException(\"boom\"));", "{ var moqException0 = new System.InvalidOperationException(\"boom\"); mock.GetAsync().Callback(() => { }).Returns(() => throw moqException0); }")]
    [InlineData("mock.Setup(m => m.GetAsync()).Throws(new System.InvalidOperationException(\"boom\")).Verifiable();", "{ var moqException0 = new System.InvalidOperationException(\"boom\"); mock.GetAsync().Returns(() => throw moqException0).Verifiable(); }")]
    [InlineData("mock.Setup(m => m.GetAsync()).Throws(new());", "{ global::System.Exception moqException0 = new(); mock.GetAsync().Returns(() => throw moqException0); }")]
    [InlineData("mock.SetupGet(m => m.CountAsync).Throws(new System.InvalidOperationException(\"boom\"));", "{ var moqException0 = new System.InvalidOperationException(\"boom\"); mock.CountAsync.Get().Returns(() => throw moqException0); }")]
    [InlineData("mock.SetupSequence(m => m.GetAsync()).ReturnsAsync(1).Throws(new System.InvalidOperationException(\"sync\")).ThrowsAsync(new System.InvalidOperationException(\"async\"));", "{ var moqException0 = new System.InvalidOperationException(\"sync\"); mock.GetAsync().Returns(1).Then().Returns(() => throw moqException0).Then().Throws(new System.InvalidOperationException(\"async\")); }")]
    [InlineData("mock.Setup(m => m.DoValueAsync()).Throws(new System.InvalidOperationException(\"boom\"));", "{ var moqException0 = new System.InvalidOperationException(\"boom\"); mock.DoValueAsync().Returns(() => throw moqException0); }")]
    [InlineData("var ex = new System.InvalidOperationException(\"boom\"); mock.Setup(m => m.DoValueAsync()).Throws(ex);", "mock.DoValueAsync().Returns(() => throw ex)")]
    [InlineData("mock.Setup(m => m.DoValueAsync()).Throws<System.InvalidOperationException>();", "mock.DoValueAsync().Returns(() => throw new System.InvalidOperationException())")]
    [InlineData("mock.Setup(m => m.DoValueAsync()).ThrowsAsync(new System.InvalidOperationException(\"boom\"));", "mock.DoValueAsync().Throws(new System.InvalidOperationException(\"boom\"))")]
    [InlineData("mock.Setup(m => m.GetValueAsync(1)).Throws(new System.InvalidOperationException(\"boom\"));", "{ var moqException0 = new System.InvalidOperationException(\"boom\"); mock.GetValueAsync(1).Returns(() => throw moqException0); }")]
    [InlineData("var ex = new System.InvalidOperationException(\"boom\"); mock.Setup(m => m.GetValueAsync(1)).Throws(ex);", "mock.GetValueAsync(1).Returns(() => throw ex)")]
    [InlineData("mock.Setup(m => m.GetValueAsync(1)).Throws<System.InvalidOperationException>();", "mock.GetValueAsync(1).Returns(() => throw new System.InvalidOperationException())")]
    [InlineData("mock.Setup(m => m.GetValueAsync(1)).ThrowsAsync(new System.InvalidOperationException(\"boom\"));", "mock.GetValueAsync(1).Throws(new System.InvalidOperationException(\"boom\"))")]
    [InlineData("mock.Setup(m => m.ChildAsync(1)).Throws(new System.InvalidOperationException(\"boom\"));", "{ var moqException0 = new System.InvalidOperationException(\"boom\"); mock.ChildAsync(1).Returns(() => throw moqException0); }")]
    [InlineData("mock.Setup(m => m.ChildAsync(1).Result).Throws(new System.InvalidOperationException(\"boom\"));", "mock.ChildAsync(1).Throws(new System.InvalidOperationException(\"boom\"))")]
    [InlineData("mock.Setup(m => m.Store(It.IsAny<string>(), It.IsAny<int>())).Callback<string, int>((k, v) => { });", "mock.Store(Arg<string>.Any, Arg<int>.Any).Callback((k, v) => { })")]
    [InlineData("mock.Setup(m => m.Echo<string>(It.IsAny<string>())).Returns<string>(null);", "mock.Echo<string>(Arg<string>.Any).Returns((string)null)")]
    [InlineData("mock.Setup(m => m.Log(It.Is<string>(s => s.Length > 0))).Returns(1);", "mock.Log(Arg<object>.Is(value => value is string s && (s.Length > 0))).Returns(1)")]
    [InlineData("mock.Setup(m => m.Log(It.Is<string>(s => s.Length > 0 /* Required */)));", "mock.Log(Arg<object>.Is(value => value is string s && (s.Length > 0) /* Required */))")]
    [InlineData("mock.Setup(m => m.Log(It.Is<string>(_ => true))).Returns(1);", "mock.Log(Arg<object>.Is(value => value is string)).Returns(1)")]
    [InlineData("mock.Setup(m => m.Log(It.IsNotNull<string>())).Returns(1);", "mock.Log(Arg<object>.Is(value => value is string)).Returns(1)")]
    [InlineData("ICalculator other = mock.Object; mock.Setup(m => m.Accept(other)).Returns(1);", "mock.Accept(Arg<global::ICalculator>.Equal(other)).Returns(1)")]
    [InlineData("WrappedItem item = default; mock.Setup(m => m.AcceptSet(item)).Returns(1);", "mock.AcceptSet(Arg<global::WrappedSet>.Equal(item)).Returns(1)")]
    [InlineData("mock.Setup(m => m.MaybeChild!.Mode).Returns(7);", "mock.MaybeChild.Mode = 7")]
    [InlineData("bool ok = true; mock.Verify(m => m.Compute(1), ok ? Times.Once() : Times.Never());", "mock.Verify.Compute(Arg<int>.Equal(1)).Exactly(ok ? 1 : 0)")]
    [InlineData("mock.Setup(m => m.OnCreated(1));", "global::ICalculator.OnCreated(mock, 1)")]
    [InlineData("var repo = new MockRepository(); var created = repo.Create<ICalculator>();", "repo.Of<ICalculator>()")]
    [InlineData("var configured = mock.SetupAllProperties();", "var configured = mock;")]
    [InlineData("mock.Verify(m => m.Compute(1), Times.Once);", "mock.Verify.Compute(Arg<int>.Equal(1)).Once()")]
    [InlineData("mock.Verify(m => m.Compute(1), Times.Never(), \"why\");", "mock.Verify.Compute(Arg<int>.Equal(1)).Never(\"why\")")]
    [InlineData("mock.Verify(m => m.Compute(1), Times.Never(), /* Reason */ \"why\");", "mock.Verify.Compute(Arg<int>.Equal(1)).Never( /* Reason */ \"why\")")]
    [InlineData("mock.Verify(m => m.Compute(1), \"why\");", "mock.Verify.Compute(Arg<int>.Equal(1)).AtLeastOnce(\"why\")")]
    [InlineData("mock.VerifyGet(m => m.Mode, Times.Exactly(3));", "mock.Verify.Mode.Get().Exactly(3)")]
    [InlineData("mock.VerifySet(m => m.Mode = 2);", "mock.Verify.Mode.Set(2).AtLeastOnce()")]
    [InlineData("mock.Verify();", "Verify.Called(mock)")]
    [InlineData("mock.Verify(m => m.Store(\"a\", 1), Times.AtMostOnce);", ".AtMostOnce()")]
    [InlineData("mock.Verify(m => m.Store(\"a\", 1), Times.AtLeast(2));", ".AtLeast(2)")]
    [InlineData("mock.Verify(m => m.Store(\"a\", 1), Times.Between(1, 4, Range.Inclusive));", ".Between(1, 4)")]
    [InlineData("mock.Verify(m => m.Child.Store(\"a\", 1));", "mock.Verify.Child.Store(\"a\", 1).AtLeastOnce()")]
    [InlineData("mock.SetReturnsDefault<int>(10);", "mock.DefaultValue.Register<int>(() => 10)")]
    [InlineData("mock.Invocations.Clear();", "mock.Sdk.Invocations.Clear()")]
    [InlineData("mock.SetupProperty(m => m.Mode, 5);", "mock.Object.Mode = 5")]
    [InlineData("mock.Raise(m => m.Changed += null, System.EventArgs.Empty);", "mock.Changed.Raise(System.EventArgs.Empty)")]
    [InlineData("mock.SetupAdd(m => m.Changed += It.IsAny<System.EventHandler>()).Callback(() => { });", "mock.Changed.OnSubscribe(")]
    [InlineData("mock.SetupAdd(m => m.Changed += It.IsAny<System.EventHandler>()).Callback<System.EventHandler>(h => { });", "mock.Changed.OnSubscribe<System.EventHandler>(h => { })")]
    [InlineData("mock.VerifyAdd(m => m.Changed += It.IsAny<System.EventHandler>(), Times.Once());", "mock.Verify.Changed.Add().Once()")]
    [InlineData("System.EventHandler h = (_, _) => { }; mock.VerifyAdd(m => m.Changed += h, Times.Once());", "mock.Verify.Changed.Add(h).Once()")]
    [InlineData("mock.VerifyRemove(m => m.Changed -= It.IsAny<System.EventHandler>(), Times.Never());", "mock.Verify.Changed.Remove().Never()")]
    [InlineData("mock.Verify(m => m.LogState(1, It.Is<It.IsAnyType>((v, t) => v.ToString() == \"x\"), It.IsAny<System.Func<It.IsAnyType, string>>()), Times.Once());", "mock.Verify.LogState<global::Moq.AnyType>(1, Arg<AnyType>.IsWithType((v, t) => v.ToString() == \"x\"), Arg<System.Func<AnyType, string>>.Any).Once()")]
    [InlineData("mock.Setup(m => m.Echo(It.IsAny<It.IsValueType>()));", "mock.Echo<global::Moq.AnyValueType>(Arg<AnyValueType>.Any)")]
    [InlineData("mock.Setup(m => m.Echo(It.IsAny<It.IsSubtype<System.Exception>>()));", "mock.Echo<global::Moq.Subtype<global::System.Exception>>(Arg<Subtype<System.Exception>>.Any)")]
    [InlineData("int v; mock.Setup(m => m.Parser.TryParse(\"a\", out v)).Returns(true).Verifiable();", "mock.Parser.TryParse(\"a\", out _).Returns((string moqParam0, out int moqParam1) => { moqParam1 = default!; return true; }).Verifiable()")]
    [InlineData("var x = Mock.Of<ICalculator>(m => m.Ready && m.Compute(1) == 2);", "m.Ready.Get().Returns(true); m.Compute(Arg<int>.Equal(1)).Returns(2);")]
    [InlineData("var x = new MockRepository().OneOf<ICalculator>(m => m.Mode == 1);", ".Of<ICalculator>(m => m.Mode.Get().Returns(1))")]
    [InlineData("var x = Mock.Of<ICalculator>(m => m.Child == Mock.Of<ICalculator>(c => !c.Ready));", "m.Child.Get().Returns(Mock.Of<ICalculator>(c => c.Ready.Get().Returns(false)))")]
#if NET10_0_OR_GREATER
    [InlineData("var h = Mock.Of<System.Net.Http.DelegatingHandler>(m => m.InnerHandler == Mock.Of<System.Net.Http.DelegatingHandler>());", "m.Object.InnerHandler = Mock.Of<System.Net.Http.DelegatingHandler>()")]
#endif
    [InlineData("var x = new Mock<Other>(() => new Other());", "new Mock<Other>()")]
    [InlineData("mock.Setup(m => m.Store(It.IsRegex(\"abc\"), It.IsInRange(1, 2, Range.Inclusive)));", "mock.Store(Arg.Matches(\"abc\"), Arg.IsInRange(1, 2))")]
    [InlineData("mock.Setup(m => m.Store(It.IsNotNull<string>(), It.Is<int>(n => n > 0)));", "Arg<string>.IsNotNull, Arg<int>.Is(n => n > 0)")]
    [InlineData("mock.Setup(m => m.Compute(Match.Create<int>(i => i > 0)));", "Arg<int>.From(")]
    [InlineData("mock.Setup(m => m.Store(It.IsIn(\"one\", \"two\"), It.IsNotIn(1, 2)));", "Arg<string>.In(\"one\", \"two\"), Arg<int>.NotIn(1, 2)")]
    [InlineData("int v = 4; mock.Setup(m => m.Parser.TryParse(\"a\", out v)).Returns(true);", "mock.Parser.TryParse(\"a\", out _).Returns(")]
    [InlineData("int a = 0; mock.Setup(m => m.TryAdd(ref a, ref It.Ref<int>.IsAny, out It.Ref<int?>.IsAny));", "mock.TryAdd(ref moqArg0, ref moqArg1, out _)")]
    public async Task MigratesAndRecompiles(string before, string expected)
    {
        var document = await Create(before);
        Assert.Empty(await document.GetErrorsAsync());
        var diagnostics = await document.GetDiagnosticsAsync(Analyzer);
        Assert.NotEmpty(diagnostics);
        var after = await Apply(document, diagnostics[0]);
        Assert.Contains(expected, after);
        await Check(after);
    }

    [Theory]
    [InlineData(FixAllScope.Document)]
    [InlineData(FixAllScope.Project)]
    [InlineData(FixAllScope.Solution)]
    public async Task BatchFixesNestedAndIndependentCalls(FixAllScope scope)
    {
        var document = await Create("""
            mock.SetupAllProperties();
            mock.SetupProperty(x => x.Mode);
            mock.Setup(x => x.Compute(It.IsAny<int>())).Returns(42);
            mock.Verify(x => x.Compute(2), Times.Once());
            """);
        var diagnostics = await document.GetDiagnosticsAsync(Analyzer);
        var context = new FixAllContext(document, Fixer, scope, nameof(LegacyApiCodeFixProvider),
            Fixer.FixableDiagnosticIds, new Provider(diagnostics), CancellationToken.None);
        var action = await Fixer.GetFixAllProvider().GetFixAsync(context);
        var after = await Result(document, action!);
        Assert.Contains("mock.Verify.Compute(Arg<int>.Equal(2)).Once()", after);
        Assert.Contains("mock.Compute(Arg<int>.Any).Returns(42)", after);
        Assert.DoesNotContain("mock.Setup", after);
        await Check(after);
    }

    [Fact]
    public async Task MigratedSequencesExhaustWithoutRepeatingEffects()
    {
        var document = await CodeFixTester.CreateDocumentAsync("""
            using Moq;
            using System.Threading.Tasks;

            public interface IService
            {
                byte[] Read();
                bool Ready { get; }
                Task<int> Fetch();
                Task<object> Load();
                Task Save();
                Task<int> Fail();
                Task<object> Explicit();
                void Reset();
                int Next();
            }

            public class Tests
            {
                public static void Run(System.Action<object?, object?> equal)
                {
                    var mock = new Mock<IService>(MockBehavior.Strict);
                    var calls = 0;
                    mock.SetupSequence(m => m.Read()).Returns(new byte[] { 42 });
                    mock.SetupSequence(m => m.Ready).Returns(false).Returns(true);
                    mock.SetupSequence(m => m.Fetch()).ReturnsAsync(7);
                    mock.SetupSequence(m => m.Load()).ReturnsAsync(new object());
                    mock.SetupSequence(m => m.Save()).Returns(Task.CompletedTask);
                    mock.SetupSequence(m => m.Fail()).Throws<System.FormatException>();
                    var task = Task.FromResult<object>(42);
                    mock.SetupSequence(m => m.Explicit()).Returns(task);
                    mock.SetupSequence(m => m.Reset()).Pass().Throws<System.FormatException>();
                    mock.SetupSequence(m => m.Next()).Returns(() => ++calls);
                    var service = mock.Object;
                    service.Reset();
                    try
                    {
                        service.Reset();
                        throw new System.Exception("Expected the second reset to fail.");
                    }
                    catch (System.FormatException) { }
                    service.Reset();
                    equal((byte)42, service.Read()[0]);
                    equal(null, service.Read());
                    equal(null, service.Read());
                    equal(false, service.Ready);
                    equal(true, service.Ready);
                    equal(false, service.Ready);
                    equal(7, service.Fetch().Result);
                    equal(null, service.Fetch());
                    equal(null, service.Fetch());
                    equal(true, service.Load().Result != null);
                    equal(null, service.Load());
                    equal(true, service.Save().IsCompleted);
                    equal(null, service.Save());
                    try
                    {
                        service.Fail();
                        throw new System.Exception("Expected a synchronous failure.");
                    }
                    catch (System.FormatException) { }
                    equal(null, service.Fail());
                    equal(task, service.Explicit());
                    equal(null, service.Explicit());
                    equal(1, service.Next());
                    equal(0, service.Next());
                    equal(1, calls);
                }
            }
            """);
        Assert.Empty(await document.GetErrorsAsync());
        var diagnostics = await document.GetDiagnosticsAsync(Analyzer);
        var context = new FixAllContext(document, Fixer, FixAllScope.Document, nameof(LegacyApiCodeFixProvider),
            Fixer.FixableDiagnosticIds, new Provider(diagnostics), CancellationToken.None);
        var action = await Fixer.GetFixAllProvider().GetFixAsync(context);
        var after = await Result(document, action!);
        var migrated = await CodeFixTester.CreateDocumentAsync(after);
        Assert.Empty(await migrated.GetDiagnosticsAsync(Analyzer));

        using var stream = new MemoryStream();
        var compilation = await migrated.Project.GetCompilationAsync();
        var result = compilation!.Emit(stream);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics) + "\n" + after);
        // Initialize the test project's dynamic proxy factory before running the emitted assembly.
        _ = Mock.DefaultBehavior;
        var run = Assembly.Load(stream.ToArray()).GetType("Tests")!.GetMethod("Run")!;
        Action<object?, object?> equal = Assert.Equal;
        run.Invoke(null, new object[] { equal });
    }

    [Fact]
    public async Task MigratesFileWithoutUsingMoqDirective()
    {
        var source = """
            public interface IService { int Read(string key); }
            class Holder { public Moq.IMock<IService> Service { get; } = new Moq.Mock<IService>(); }
            class Tests
            {
                void Run(Holder holder)
                {
                    holder.Service.Setup(x => x.Read("a")).Returns(1);
                }
            }
            """;
        var document = await CodeFixTester.CreateDocumentAsync(source);
        var diagnostics = await document.GetDiagnosticsAsync(Analyzer);
        Assert.NotEmpty(diagnostics);
        var after = await Apply(document, diagnostics[0]);
        Assert.Contains("using Moq;", after);
        Assert.Contains("holder.Service.Read(\"a\").Returns(1)", after);
        await Check(after);
    }

    [Theory]
    [InlineData("Mock<IService>", "")]
    [InlineData("Moq.Mock<IService>", "")]
    // The targets of the package add this part of the class to every project.
    [InlineData("Mock<IService>", "namespace Moq { partial class Mock { } }")]
    [InlineData("Moq.Mock<IService>", "namespace Moq { partial class Mock { } }")]
    public async Task ReportsVerifyWhenMockSourcesAreMissing(string type, string sources)
    {
        var document = await CodeFixTester.CreateDocumentAsync($$"""
            #nullable disable // Roslyn 5.0 can crash analyzing calls on mocks that do not bind.
            using Moq;
            public interface IService { int Read(string key); }
            class Tests
            {
                void Run()
                {
                    var mock = new {{type}}();
                    mock.Verify(x => x.Read("a"), Times.Once);
                    mock.Verify();
                    mock.Verify.Read(Arg<string>.Any).Once();
                    mock.Sdk.Invocations.Clear();
                }
            }
            class Unrelated { void Run(Missing<int> other) => other.Verify(1); }
            {{sources}}
            """, moqSources: false);
        var diagnostics = await document.GetDiagnosticsAsync(Analyzer);
        Assert.Equal(["Verify", "Once", "Verify"], diagnostics.Select(d =>
            d.Location.SourceTree!.GetText().ToString(d.Location.SourceSpan)));
        Assert.Contains("mock.Verify.Read(\"a\").Once();", await Apply(document, diagnostics[0]));
    }

    [Fact]
    public async Task BatchHoistsAsInterfacesOntoMockCreation()
    {
        var document = await Create("""
            var local = new Mock<ICalculator>();
            local.As<IExtra>();
            local.As<IExtra>().Setup(x => x.Ping()).Returns(7);
            """);
        var diagnostics = await document.GetDiagnosticsAsync(Analyzer);
        var context = new FixAllContext(document, Fixer, FixAllScope.Document, nameof(LegacyApiCodeFixProvider),
            Fixer.FixableDiagnosticIds, new Provider(diagnostics), CancellationToken.None);
        var action = await Fixer.GetFixAllProvider().GetFixAsync(context);
        var after = await Result(document, action!);
        Assert.Contains("new Mock<ICalculator, IExtra>()", after);
        Assert.Contains("local.As<IExtra>().Ping().Returns(7)", after);
        await Check(after);
    }

    [Fact]
    public async Task MigratesDynamicTimesAndConditionalSetupAllPropertiesAndEventThrows()
    {
        var document = await Create("""
            var helper = new System.Action<Mock<ICalculator>, Times>((m, t) =>
            {
                m.Verify(x => x.Add(1, 2), t);
            });
            helper(mock, Times.AtLeastOnce());
            helper(mock, Times.Never());
            var cond = true;
            if (cond)
                mock.SetupAllProperties();
            mock.SetupRemove(x => x.Changed -= It.IsAny<System.EventHandler>()).Throws(new System.InvalidOperationException("boom"));
            var chained = new Mock<ICalculator>().As<IExtra>();
            """);
        var diagnostics = await document.GetDiagnosticsAsync(Analyzer);
        var context = new FixAllContext(document, Fixer, FixAllScope.Document, nameof(LegacyApiCodeFixProvider),
            Fixer.FixableDiagnosticIds, new Provider(diagnostics), CancellationToken.None);
        var action = await Fixer.GetFixAllProvider().GetFixAsync(context);
        var after = await Result(document, action!);
        Assert.Contains("global::Moq.Sdk.Times", after);
        Assert.Contains("m.Verify.Add(1, 2).Occurs(t)", after);
        Assert.Contains("global::Moq.Sdk.Times.AtLeastOnce", after);
        Assert.Contains("global::Moq.Sdk.Times.Never", after);
        Assert.Contains("mock.Changed.OnUnsubscribe(() => throw new System.InvalidOperationException(\"boom\"))", after);
        Assert.Contains("new Mock<ICalculator, IExtra>().As<IExtra>()", after);
        await Check(after);
    }

    [Fact]
    public async Task PreservesMultilineVerificationArguments()
    {
        var document = await Create("""
            mock.Verify(m => m.Retry(
                It.Is<int>(delay => delay > 0 // Only delayed calls.
                ),
                default(int) /* Explicit zero. */),
                Times.Once());
            """);
        Assert.Empty(await document.GetErrorsAsync());
        var after = await Apply(document, (await document.GetDiagnosticsAsync(Analyzer))[0]);
        Assert.Contains("""
                    mock.Verify.Retry(
                        Arg<int>.Is(delay => delay > 0 // Only delayed calls.
                        ),
                        Arg<int>.Equal(default(int)) /* Explicit zero. */).Once();
            """.Replace("\r\n", "\n"), after);
        await Check(after);
    }

    [Fact]
    public async Task MigratesProtectedSetupsAndVerificationsOnNet10Plus()
    {
        var source = """
            using System;
            using System.Threading;
            using System.Threading.Tasks;
            using Moq;
            using Moq.Protected;

            public abstract class HandlerBase
            {
                protected abstract Task<string> SendAsync(string request, CancellationToken cancellationToken);
                protected virtual void Dispose(bool disposing) { }
                protected virtual int Secret { get; set; }
                protected virtual int Step(int n) => n;
            }

            public class Tests
            {
                public void Run()
                {
                    var handler = new Mock<HandlerBase>();
                    handler.Protected()
                        .Setup<Task<string>>("SendAsync", ItExpr.Is<string>(s => s.Length > 0), ItExpr.IsAny<CancellationToken>())
                        .ReturnsAsync("ok");
                    handler.Protected()
                        .Setup<Task<string>>("SendAsync", ItExpr.IsAny<string>(), ItExpr.IsAny<CancellationToken>())
                        .Returns<string, CancellationToken>((req, _) => Task.FromResult(req));
                    handler.Protected()
                        .Setup<Task<string>>("SendAsync", "sync", ItExpr.IsAny<CancellationToken>())
                        .Throws(new InvalidOperationException("sync"));
                    handler.Protected()
                        .Setup<Task<string>>("SendAsync", "async", ItExpr.IsAny<CancellationToken>())
                        .ThrowsAsync(new InvalidOperationException("async"));
                    handler.Protected()
                        .Setup("Dispose", ItExpr.IsAny<bool>())
                        .Throws(new InvalidOperationException("nope"));
                    handler.Protected()
                        .SetupGet<int>("Secret")
                        .Returns(7);
                    handler.Protected()
                        .SetupSet<int>("Secret", 9);
                    handler.Protected()
                        .SetupSequence<int>("Step", ItExpr.IsAny<int>())
                        .Returns(1)
                        .Returns(2);
                    handler.Protected().SetupSequence<int>("Secret").Returns(9);
                    handler.Protected().Verify("SendAsync", Times.Once(), ItExpr.IsAny<string>(), ItExpr.IsAny<CancellationToken>());
                    handler.Protected().Verify(
                        "SendAsync",
                        Times.Exactly(1), // One external request.
                        ItExpr.Is<string>(request =>
                            request.Length > 0 // Non-empty request.
                            && request == "/items" // Expected URI.
                        ),
                        ItExpr.IsAny<CancellationToken>()
                    );
                    handler.Protected().VerifyGet<int>("Secret", Times.Once());
                    handler.Protected().VerifySet<int>("Secret", Times.Once(), 9);
                }
            }
            """;
        var document = await CodeFixTester.CreateDocumentAsync(source);
        var diagnostics = await document.GetDiagnosticsAsync(Analyzer);
        Assert.NotEmpty(diagnostics);
#if NET10_0_OR_GREATER
        var context = new FixAllContext(document, Fixer, FixAllScope.Document, nameof(LegacyApiCodeFixProvider),
            Fixer.FixableDiagnosticIds, new Provider(diagnostics), CancellationToken.None);
        var action = await Fixer.GetFixAllProvider().GetFixAsync(context);
        Assert.NotNull(action);
        var after = await Result(document, action!);
        Assert.DoesNotContain("using Moq.Protected;", after);
        Assert.Contains("handler.SendAsync(Arg<string>.Is(s => s.Length > 0), Arg<CancellationToken>.Any).Returns(\"ok\")", after);
        Assert.Contains("handler.SendAsync(Arg<string>.Any, Arg<CancellationToken>.Any).Returns((req, _) => Task.FromResult(req))", after);
        Assert.Contains("{ var moqException0 = new InvalidOperationException(\"sync\"); handler.SendAsync(\"sync\", Arg<CancellationToken>.Any).Returns(() => throw moqException0); }", after);
        Assert.Contains("handler.SendAsync(\"async\", Arg<CancellationToken>.Any).Throws(new InvalidOperationException(\"async\"))", after);
        Assert.Contains("handler.Dispose(Arg<bool>.Any).Throws(new InvalidOperationException(\"nope\"))", after);
        Assert.Contains("handler.Secret = 7", after);
        Assert.Contains("handler.Secret.Set(9)", after);
        Assert.Contains("handler.Step(Arg<int>.Any).Returns(1).Then().Returns(2)", after);
        Assert.Contains("handler.Secret.Get().Returns(9).Then();", after);
        Assert.Contains("handler.Verify.SendAsync(Arg<string>.Any, Arg<CancellationToken>.Any).Once()", after);
        Assert.Contains("""
                    handler.Verify.SendAsync(
                        Arg<string>.Is(request =>
                            request.Length > 0 // Non-empty request.
                            && request == "/items" // Expected URI.
                        ),
                        Arg<CancellationToken>.Any
                    ) // One external request.
                        .Exactly(1);
            """, after);
        Assert.Contains("handler.Verify.Secret.Get().Once()", after);
        Assert.Contains("handler.Verify.Secret.Set(9).Once()", after);
        await Check(after);
#else
        foreach (var diagnostic in diagnostics)
            await document.AssertNoFixAsync(Fixer, diagnostic);
#endif
    }

    [Fact]
    public async Task PreservesNullableOutParametersAndRemovesOrphanedLocals()
    {
        var source = NullableOutTest("""
            string? message;
            validator.Setup(v => v.TryValidate("token", out message)).Returns(false);

            string? expected = GetExpected();
            bool revoked;
            validator.Setup(v => v.TryLookup("key", out revoked)).Returns(expected);

            string? refValue = null;
            validator.Setup(v => v.TryRef(ref refValue));
            """);

        var after = await ApplyFixAll(source);
        Assert.DoesNotContain("string? message;", after);
        Assert.DoesNotContain("bool revoked;", after);
        Assert.Contains("string? expected = GetExpected();", after);
        Assert.Contains("string? moqResult = expected;", after);
        Assert.Contains("(string? moqParam0, out string? moqParam1) => { moqParam1 = default!; return false; }", after);
        Assert.Contains("(string moqParam0, out bool moqParam1) => { moqParam1 = default!; return moqResult; }", after);
        Assert.Contains("var moqArg0 = Arg<string?>.Equal(refValue);", after);
        await Check(after, warningsAsErrors: true);
    }

    [Fact]
    public async Task KeepsSharedLocalUntilEveryReferenceIsEliminated()
    {
        var source = NullableOutTest("""
            string? message;
            validator.Setup(v => v.TryValidate("a", out message)).Returns(false);
            validator.Verify(v => v.TryValidate("a", out message), Times.Never);
            """);

        // Single fix on Setup must keep the declaration while Verify still references it.
        var document = await CodeFixTester.CreateDocumentAsync(source);
        var diagnostics = await document.GetDiagnosticsAsync(Analyzer);
        var afterFirst = await Apply(document, diagnostics[0]);
        Assert.Contains("string? message;", afterFirst);
        Assert.Contains("out string? moqParam1", afterFirst);
        Assert.Contains("validator.Verify(v => v.TryValidate(\"a\", out message), Times.Never);", afterFirst);

        // Single fix on the remaining Verify eliminates the last reference and removes the declaration.
        var secondDoc = await CodeFixTester.CreateDocumentAsync(afterFirst);
        var secondDiagnostics = await secondDoc.GetDiagnosticsAsync(Analyzer);
        var afterSecond = await Apply(secondDoc, secondDiagnostics[0]);
        Assert.DoesNotContain("string? message;", afterSecond);
        Assert.Contains("validator.Verify.TryValidate(\"a\", out _).Never();", afterSecond);
        await Check(afterSecond, warningsAsErrors: true);

        // FixAll migrates both calls and removes the orphaned local in one pass.
        var afterBatch = await ApplyFixAll(source);
        Assert.DoesNotContain("string? message;", afterBatch);
        Assert.Contains("out string? moqParam1", afterBatch);
        Assert.Contains("validator.Verify.TryValidate(\"a\", out _).Never();", afterBatch);
        await Check(afterBatch, warningsAsErrors: true);
    }

    [Fact]
    public async Task PreservesInitializedCapturedValuesUnrelatedUsesAndSideEffects()
    {
        var source = NullableOutTest("""
            string? captured = "invalid";
            validator.Setup(v => v.TryValidate("captured", out captured)).Returns(false);

            string? nullCaptured = null;
            validator.Setup(v => v.TryValidate("null", out nullCaptured)).Returns(false);

            string? reused;
            validator.Setup(v => v.TryValidate("reused", out reused)).Returns(false);
            reused = "later";
            Use(reused);

            string? named;
            validator.Setup(v => v.TryValidate("named", out named)).Returns(false);
            Use(nameof(named));

            string? sideEffect = CreateMessage();
            validator.Verify(v => v.TryValidate("effect", out sideEffect), Times.Never);

            // Leading comment stays when the orphaned declaration is removed.
            string? verifyOnly;
            validator.Verify(v => v.TryValidate("v1", out verifyOnly), Times.Never);

            string? verifyNull = null;
            validator.Verify(v => v.TryValidate("v2", out verifyNull), Times.Never);

            string? dropFirst, keepSecond;
            validator.Setup(v => v.TryValidate("split", out dropFirst)).Returns(false);
            keepSecond = "kept";
            Use(keepSecond);

            string? dropA, dropB;
            validator.Setup(v => v.TryBoth(out dropA, out dropB)).Returns(true);

            string? sharedSetups;
            validator.Setup(v => v.TryValidate("s1", out sharedSetups)).Returns(false);
            validator.Setup(v => v.TryValidate("s2", out sharedSetups)).Returns(true);
            """);

        var after = await ApplyFixAll(source);
        Assert.Contains("string? captured = \"invalid\";", after);
        Assert.Contains("var moqOut1 = captured;", after);
        Assert.Contains("string? nullCaptured = null;", after);
        Assert.Contains("var moqOut1 = nullCaptured;", after);
        Assert.Contains("string? reused;", after);
        Assert.Contains("string? named;", after);
        Assert.Contains("string? sideEffect = CreateMessage();", after);
        Assert.Contains("// Leading comment stays when the orphaned declaration is removed.", after);
        Assert.DoesNotContain("verifyOnly", after);
        Assert.DoesNotContain("verifyNull", after);
        Assert.DoesNotContain("dropFirst", after);
        Assert.Contains("string? keepSecond;", after);
        Assert.DoesNotContain("string?  keepSecond;", after);
        Assert.DoesNotContain("dropA", after);
        Assert.DoesNotContain("dropB", after);
        Assert.DoesNotContain("sharedSetups", after);
        await Check(after, warningsAsErrors: true);
    }

    [Fact]
    public async Task AvoidsNullableReferenceAnnotationsInNullableDisabledContext()
    {
        var source = $$"""
            #nullable enable
            using Moq;
            {{NotNullWhenPolyfill}}
            public interface ITokenValidator
            {
                bool TryValidate(string? input, [System.Diagnostics.CodeAnalysis.NotNullWhen(false)] out string? message);
                string? TryLookup(string key, out bool revoked);
            }
            #nullable disable
            public class Tests
            {
                static string GetExpected() => null;

                public void Run()
                {
                    var validator = new Mock<ITokenValidator>();
                    string message;
                    validator.Setup(v => v.TryValidate("token", out message)).Returns(false);

                    string expected = GetExpected();
                    bool revoked;
                    validator.Setup(v => v.TryLookup("key", out revoked)).Returns(expected);
                }
            }
            """;

        var after = await ApplyFixAll(source);
        Assert.DoesNotContain("string message;", after);
        Assert.DoesNotContain("bool revoked;", after);
        Assert.Contains("(string moqParam0, out string moqParam1) => { moqParam1 = default!; return false; }", after);
        Assert.Contains("string moqResult = expected;", after);
        await Check(after, warningsAsErrors: true);
    }

    [Fact]
    public async Task LeavesCallManualWhenZeroWouldSelectByteOverLong()
    {
        var document = await CodeFixTester.CreateDocumentAsync("""
            using Moq;
            class Client
            {
                void Send(byte value) { }
                void Send(long value) { }
                void Run() => Send(It.IsAny<int>());
            }
            """);
        Assert.Empty(await document.GetErrorsAsync());
        var diagnostic = Assert.Single(await document.GetDiagnosticsAsync(Analyzer));
        await document.AssertNoFixAsync(Fixer, diagnostic);
    }

    [Fact]
    public async Task BatchMigratesSplitTaskThrowsAndLeavesUnsafeSplitManual()
    {
        var safe = await Create("""
            var ex = new System.InvalidOperationException("boom");
            var setup1 = mock.Setup(x => x.GetAsync());
            setup1.Throws(ex);
            var setup2 = mock.Setup(x => x.GetValueAsync(1));
            setup2.Throws(new System.InvalidOperationException("fresh"));
            """);
        var safeDiagnostics = await safe.GetDiagnosticsAsync(Analyzer);
        var safeContext = new FixAllContext(safe, Fixer, FixAllScope.Document, nameof(LegacyApiCodeFixProvider),
            Fixer.FixableDiagnosticIds, new Provider(safeDiagnostics), CancellationToken.None);
        var safeAction = await Fixer.GetFixAllProvider().GetFixAsync(safeContext);
        var after = await Result(safe, safeAction!);
        Assert.Contains("var setup1 = mock.GetAsync();", after);
        Assert.Contains("setup1.Returns(() => throw ex);", after);
        Assert.Contains("var setup2 = mock.GetValueAsync(1);", after);
        Assert.Contains("{ var moqException0 = new System.InvalidOperationException(\"fresh\"); setup2.Returns(() => throw moqException0); }", after);
        await Check(after);

        var unsafeDoc = await Create("""
            var setup = mock.Setup(x => x.GetAsync());
            var result = setup.Throws(new System.InvalidOperationException("cannot-hoist"));
            """);
        var unsafeDiagnostics = await unsafeDoc.GetDiagnosticsAsync(Analyzer);
        Assert.NotEmpty(unsafeDiagnostics);
        foreach (var diagnostic in unsafeDiagnostics)
            await unsafeDoc.AssertNoFixAsync(Fixer, diagnostic);
    }

    [Theory]
    [InlineData("var sequence = mock.SetupSequence(m => m.Compute(1));")]
    [InlineData("mock.SetupSequence(m => m.Unknown()).Returns(1);")]
    [InlineData("int value = 4; mock.SetupSequence(m => m.Parser.TryParse(\"a\", out value)).Returns(true);")]
    public async Task LeavesUnsafeSequencesForManualMigration(string source)
    {
        var document = await Create(source);
        var diagnostics = await document.GetDiagnosticsAsync(Analyzer);
        Assert.Contains(diagnostics, d => d.Id == "MOQ100" && d.GetMessage().Contains("whole sequence"));
        foreach (var diagnostic in diagnostics)
            await document.AssertNoFixAsync(Fixer, diagnostic);
    }

    [Theory]
    [InlineData("mock.Protected().Setup(\"Foo\");")]
    [InlineData("mock.Setup(x => x.GetAsync()).ReturnsAsync(3, System.TimeSpan.Zero);")]
    [InlineData("var x = Mock.Of<ICalculator>(m => m.GetAsync().Result == 42L);")]
    [InlineData("var repo = new MockRepository(); repo.Verify();")]
    [InlineData("mock.Object.Compute(It.Is<int>(x => x > 0));")]
    [InlineData("var matcher = It.IsAny<int>();")]
    [InlineData("System.Linq.Expressions.Expression<System.Func<ICalculator, int>> path = x => x.Compute(It.IsAny<int>());")]
    [InlineData("var s = mock.Setup(x => x.GetAsync()).Throws(new System.InvalidOperationException());")]
    [InlineData("System.Action run = () => mock.Setup(x => x.GetAsync()).Throws(new System.InvalidOperationException());")]
    [InlineData("new System.Action<System.Action>(f => f())(() => mock.Setup(x => x.GetAsync()).Throws(new System.InvalidOperationException()));")]
    [InlineData("var ex = new System.InvalidOperationException(); var s = mock.Setup(x => x.GetAsync()).Throws(ex); ex = new System.InvalidOperationException();")]
    [InlineData("int n = 0; mock.SetupSequence(x => x.GetAsync()).ReturnsAsync(++n).Throws(new System.InvalidOperationException(n.ToString()));")]
    [InlineData("System.Func<Mock<ICalculator>> get = () => mock; get().Setup(x => x.GetAsync()).Throws(new System.InvalidOperationException());")]
    [InlineData("mock.Setup(x => x.GetAsync()).Throws(new System.InvalidOperationException()).Callback(() => { });")]
    [InlineData("mock.Setup(x => x.GetAsync()).Throws((System.Exception)null!);")]
    public async Task LeavesManualCasesIntact(string source)
    {
        var document = await Create(source);
        var diagnostics = await document.GetDiagnosticsAsync(Analyzer);
        Assert.NotEmpty(diagnostics);
        foreach (var diagnostic in diagnostics)
            await document.AssertNoFixAsync(Fixer, diagnostic);
    }

    static string NotNullWhenPolyfill =>
#if NETCOREAPP
        "";
#else
        """
        namespace System.Diagnostics.CodeAnalysis
        {
            [System.AttributeUsage(System.AttributeTargets.Parameter, Inherited = false)]
            internal sealed class NotNullWhenAttribute : System.Attribute
            {
                public NotNullWhenAttribute(bool returnValue) => ReturnValue = returnValue;
                public bool ReturnValue { get; }
            }
        }
        """;
#endif

    static string NullableOutTest(string body) => $$"""
        using Moq;
        {{NotNullWhenPolyfill}}
        public interface ITokenValidator
        {
            bool TryValidate(string? input, [System.Diagnostics.CodeAnalysis.NotNullWhen(false)] out string? message);
            string? TryLookup(string key, out bool revoked);
            bool TryBoth(out string? first, out string? second);
            void TryRef(ref string? value);
        }

        public class Tests
        {
            static string? GetExpected() => null;
            static string? CreateMessage() => "created";
            static void Use(string? value) { }

            public void Run()
            {
                var validator = new Mock<ITokenValidator>();
        {{string.Join("\n", body.Split('\n').Select(line => "        " + line.TrimEnd('\r')))}}
            }
        }
        """;

    static async Task<string> ApplyFixAll(string source)
    {
        var document = await CodeFixTester.CreateDocumentAsync(source);
        Assert.Empty(await document.GetErrorsAsync());
        var diagnostics = await document.GetDiagnosticsAsync(Analyzer);
        Assert.NotEmpty(diagnostics);
        var context = new FixAllContext(document, Fixer, FixAllScope.Document, nameof(LegacyApiCodeFixProvider),
            Fixer.FixableDiagnosticIds, new Provider(diagnostics), CancellationToken.None);
        var action = await Fixer.GetFixAllProvider().GetFixAsync(context);
        Assert.NotNull(action);
        return await Result(document, action!);
    }

    static async Task<string> Apply(Document document, Diagnostic diagnostic)
    {
        var actions = new List<CodeAction>();
        await Fixer.RegisterCodeFixesAsync(new CodeFixContext(document, diagnostic,
            (action, _) => actions.Add(action), CancellationToken.None));
        return await Result(document, Assert.Single(actions));
    }

    static async Task<string> Result(Document document, CodeAction action)
    {
        var operation = (await action.GetOperationsAsync(CancellationToken.None)).OfType<ApplyChangesOperation>().Single();
        return (await operation.ChangedSolution.GetDocument(document.Id)!.GetTextAsync()).ToString();
    }

    static async Task Check(string source, bool warningsAsErrors = false)
    {
        // Regenerate the typed setup surface from the migrated syntax.
        var document = await CodeFixTester.CreateDocumentAsync(source, warningsAsErrors: warningsAsErrors);
        var errors = await document.GetErrorsAsync();
        Assert.True(errors.Length == 0, string.Join("\n", errors.Select(e => e.ToString())) + "\n" + source);
        Assert.Empty(await document.GetDiagnosticsAsync(Analyzer));
    }

    sealed class Provider(Diagnostic[] diagnostics) : FixAllContext.DiagnosticProvider
    {
        public override Task<IEnumerable<Diagnostic>> GetAllDiagnosticsAsync(Project project, CancellationToken token)
            => Task.FromResult<IEnumerable<Diagnostic>>(diagnostics);

        public override Task<IEnumerable<Diagnostic>> GetProjectDiagnosticsAsync(Project project, CancellationToken token)
            => Task.FromResult(Enumerable.Empty<Diagnostic>());

        public override async Task<IEnumerable<Diagnostic>> GetDocumentDiagnosticsAsync(Document document, CancellationToken token)
        {
            var tree = await document.GetSyntaxTreeAsync(token);
            return diagnostics.Where(d => d.Location.SourceTree == tree);
        }
    }
}
