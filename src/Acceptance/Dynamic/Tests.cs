using System;
using Moq;
using Moq.Sdk;
using Sample;
using Stunts;
using Xunit;
using static Moq.Syntax;

/// <summary>
/// Exercises the setup API available below C# 14, where there are no generated typed 
/// setups nor static mocks, against the packaged Moq using dynamic mocks.
/// </summary>
public class Tests
{
    public interface IWriter
    {
        bool Write<T>(T value);
    }

    [Fact]
    public void TypeWildcardsWithoutGeneratedSetups()
    {
        var writer = new Mock<IWriter>();
        Setup(() => writer.Object.Write(AnyWithType<AnyType>((value, type) => type == typeof(int) && Equals(value, 42)))).Returns(true);
        Assert.True(writer.Object.Write(42));
        Assert.False(writer.Object.Write("42"));
        Verify.Called(() => writer.Object.Write(Any<AnyValueType>()), 1);
        Assert.Throws<ArgumentNullException>(() => Any<int>(null!));
        Assert.Throws<ArgumentNullException>(() => Arg<int>.Is(null!));
    }

    [Fact]
    public void UsesDynamicMocks()
    {
        var calc = new Mock<ICalculator>();

        Assert.StartsWith("Castle.Proxies", calc.Object.GetType().FullName, StringComparison.Ordinal);
    }

    [Fact]
    public void StubProperties()
    {
        var calc = Mock.Of<ICalculator>();

        calc.Mode = CalculatorMode.Scientific;

        Assert.Equal(CalculatorMode.Scientific, calc.Mode);
    }

    [Fact]
    public void Setups()
    {
        var calc = new Mock<ICalculator>();

        Setup(() => calc.Object.Add(2, 3)).Returns(5);
        Setup(() => calc.Object.Add(Any<int>(), Any<int>(), Any<int>())).Returns(args => args.Get<int>(0) + args.Get<int>(1) + args.Get<int>(2));
        Setup(() => calc.Object.Mode).Returns(CalculatorMode.Scientific);

        Assert.Equal(5, calc.Object.Add(2, 3));
        Assert.Equal(6, calc.Object.Add(1, 2, 3));
        Assert.Equal(CalculatorMode.Scientific, calc.Object.Mode);
    }

    [Fact]
    public void RecursiveSetup()
    {
        var calc = new Mock<ICalculator, IDisposable>();

        Setup(() => calc.Object.Memory.Recall()).Returns(5);

        Assert.Equal(5, calc.Object.Memory.Recall());
        Assert.IsAssignableFrom<IDisposable>(calc.As<IDisposable>().Object);
    }

    [Fact]
    public void DelegateOut()
    {
        var mock = new Mock<IParser>();

        SetupRef<TryParse>(mock.Object.TryParse)
            .Returns((string input, out DateTimeOffset date) => DateTimeOffset.TryParse(input, out date));

        var expected = DateTimeOffset.Now;

        Assert.True(mock.Object.TryParse(expected.ToString("O"), out var actual));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void StrictMock()
    {
        var calc = new Mock<ICalculator>(MockBehavior.Strict);

        Setup(() => calc.Object.Add(1, 1)).Returns(2);

        Assert.Equal(2, calc.Object.Add(1, 1));
        Assert.Throws<StrictMockException>(() => calc.Object.TurnOn());
    }

    [Fact]
    public void Verification()
    {
        var calc = new Mock<ICalculator>();

        calc.Object.Add(2, 3);

        Verify.Called(() => calc.Object.Add(2, 3), 1);
        Verify.NotCalled(() => calc.Object.TurnOn());
        Assert.Throws<VerifyException>(() => Verify.Called(() => calc.Object.TurnOn()));
    }

    [Fact]
    public void WrapAndSetTarget()
    {
        var real = new Calculator();
        var wrapped = Mock.Wrap<ICalculator>(real);
        Setup(() => wrapped.Object.Add(2, 2)).Returns(5);

        Assert.Same(real, wrapped.GetTarget());
        Assert.Equal(5, wrapped.Object.Add(2, 2));
        Assert.Equal(7, wrapped.Object.Add(3, 4));

        Mock.SetTarget(wrapped, null);
        Assert.Null(Mock.GetTarget(wrapped));
        Assert.Equal(0, wrapped.Object.Add(3, 4));
    }

    [Fact]
    public void VerifyAllNoOtherCallsAndInOrder()
    {
        var first = new Mock<ICalculator>();
        var second = new Mock<ICalculator>();

        Setup(() => first.Object.Add(2, 3)).Returns(5);
        Setup(() => second.Object.Add(1, 1)).Returns(2);

        Assert.Equal(5, first.Object.Add(2, 3));
        Assert.Throws<VerifyException>(() => Mock.VerifyAll(second));

        Assert.Equal(2, second.Object.Add(1, 1));
        Mock.VerifyAll(first);
        Mock.VerifyAll(second);

        Assert.Throws<VerifyException>(() => Mock.VerifyNoOtherCalls(first));

        Mock.VerifyInOrder(() =>
        {
            Verify.Called(() => first.Object.Add(2, 3), 1);
            Verify.Called(() => second.Object.Add(1, 1), 1);
        });

        Mock.VerifyNoOtherCalls(first);
        Mock.VerifyNoOtherCalls(second);

        Assert.Throws<VerifyException>(() => Mock.VerifyInOrder(() =>
        {
            Verify.Called(() => second.Object.Add(1, 1), 1);
            Verify.Called(() => first.Object.Add(2, 3), 1);
        }));
    }

    [Fact]
    public void ResetMock()
    {
        var calc = new Mock<ICalculator>();
        Setup(() => calc.Object.Add(2, 3)).Returns(5);
        calc.Object.Mode = CalculatorMode.Scientific;
        MockRuntime.Get(calc.Object).State.Set("custom", "val");

        Assert.Equal(5, calc.Object.Add(2, 3));
        Verify.Called(() => calc.Object.Add(2, 3), 1);

        calc.Reset();
        Verify.NotCalled(() => calc.Object.Add(2, 3));
        Assert.Equal(5, calc.Object.Add(2, 3));
        Assert.Equal(CalculatorMode.Scientific, calc.Object.Mode);
        Assert.True(MockRuntime.Get(calc.Object).State.TryGetValue<string>("custom", out _));

        calc.Reset(Reset.State);
        Assert.False(MockRuntime.Get(calc.Object).State.TryGetValue<string>("custom", out _));
        Assert.Equal(5, calc.Object.Add(2, 3));
        Assert.Equal(CalculatorMode.Scientific, calc.Object.Mode);

        Mock.Reset(calc, Reset.Setups);
        Assert.Equal(0, calc.Object.Add(2, 3));
        Assert.Equal(default, calc.Object.Mode);

        Mock.Reset(calc, Reset.All);
        Verify.NotCalled(() => calc.Object.Add(2, 3));
        Assert.Equal(0, calc.Object.Add(2, 3));
        Assert.Equal(default, calc.Object.Mode);
        Verify.Called(calc).Object.Add(2, 3);
    }

    [Fact]
    public void EventsAndRaises()
    {
        var calc = new Mock<ICalculator>();
        var raised = 0;

        Assert.Equal(0, calc.Event(nameof(ICalculator.TurnedOn)).Subscribers);
        Assert.False(Mock.Event(calc, nameof(ICalculator.TurnedOn)).WasSubscribed);

        calc.Object.TurnedOn += (s, e) => raised++;

        Assert.Equal(1, calc.Event(nameof(ICalculator.TurnedOn)).Subscribers);
        Assert.True(Mock.Event(calc, nameof(ICalculator.TurnedOn)).WasSubscribed);

        calc.Event(nameof(ICalculator.TurnedOn)).Raise();
        Assert.Equal(1, raised);

        Setup(() => calc.Object.TurnOn()).Raises(nameof(ICalculator.TurnedOn));
        calc.Object.TurnOn();
        Assert.Equal(2, raised);
    }

    [Fact]
    public void RepositoryBatchOperations()
    {
        var repo = new MockRepository();
        var calc = repo.Of<ICalculator>();
        var wrapped = repo.Wrap<ICalculator>(new Calculator());
        var external = new Mock<ICalculator>();
        repo.Track(external);

        Setup(() => calc.Object.Add(1, 2)).Returns(3);
        Setup(() => wrapped.Object.Add(2, 2)).Returns(5);
        Setup(() => external.Object.Add(3, 4)).Returns(7);

        Assert.Equal(3, repo.Mocks.Count);
        Assert.Throws<AggregateException>(() => repo.VerifyAll());

        Assert.Equal(3, calc.Object.Add(1, 2));
        Assert.Equal(5, wrapped.Object.Add(2, 2));
        Assert.Equal(9, wrapped.Object.Add(4, 5));
        Assert.Equal(7, external.Object.Add(3, 4));
        repo.VerifyAll();

        Assert.Throws<AggregateException>(() => repo.VerifyNoOtherCalls());

        Verify.Called(() => calc.Object.Add(1, 2), 1);
        Verify.Called(() => wrapped.Object.Add(2, 2), 1);
        Verify.Called(() => wrapped.Object.Add(4, 5), 1);
        Verify.Called(() => external.Object.Add(3, 4), 1);
        repo.VerifyNoOtherCalls();

        repo.Reset();
        Verify.NotCalled(() => calc.Object.Add(1, 2));
        Assert.Equal(3, calc.Object.Add(1, 2));

        repo.Reset(Reset.All);
        Assert.Equal(0, calc.Object.Add(1, 2));
    }

    [Fact]
    public void DefaultBehavior()
    {
        var original = Mock.DefaultBehavior;
        try
        {
            Assert.Equal(MockBehavior.Loose, Mock.DefaultBehavior);
            Mock.DefaultBehavior = MockBehavior.Strict;

            var mock = new Mock<ICalculator>();
            Assert.Equal(MockBehavior.Strict, mock.Behavior);
            Setup(() => mock.Object.Add(1, 2)).Returns(3);
            Assert.Equal(3, mock.Object.Add(1, 2));
            Assert.Throws<StrictMockException>(() => mock.Object.TurnOn());

            var direct = Mock.Of<ICalculator>();
            Assert.Equal(MockBehavior.Strict, Mock.Get(direct).Behavior);
            Assert.Throws<StrictMockException>(() => direct.TurnOn());

            var wrapped = Mock.Wrap<ICalculator>(new Calculator());
            Assert.Equal(MockBehavior.Strict, wrapped.Behavior);
            Assert.Throws<StrictMockException>(() => wrapped.Object.Add(3, 4));

            var repo = new MockRepository();
            Assert.Equal(MockBehavior.Strict, repo.Behavior);
            var repoMock = repo.Of<ICalculator>();
            Assert.Throws<StrictMockException>(() => repoMock.Object.TurnOn());

            var looseMock = new Mock<ICalculator>(MockBehavior.Loose);
            Assert.Equal(0, looseMock.Object.Add(1, 2));

            var looseDirect = Mock.Of<ICalculator>(MockBehavior.Loose);
            Assert.Equal(0, looseDirect.Add(1, 2));

            var looseWrapped = Mock.Wrap<ICalculator>(MockBehavior.Loose, new Calculator());
            Assert.Equal(7, looseWrapped.Object.Add(3, 4));

            var looseRepo = new MockRepository(MockBehavior.Loose);
            Assert.Equal(MockBehavior.Loose, looseRepo.Behavior);
            Assert.Equal(0, looseRepo.Of<ICalculator>().Object.Add(1, 2));
        }
        finally
        {
            Mock.DefaultBehavior = original;
        }
    }

    [Fact]
    public void Diagnostics()
    {
        var calc = new Mock<ICalculator>();
        Setup(() => calc.Object.Add(2, 3)).Returns(5);
        Setup(() => calc.Object.Add(4, 5)).Returns(9);

        Assert.Equal(5, calc.Object.Add(2, 3));
        calc.Object.TurnOn();
        Verify.Called(() => calc.Object.Add(2, 3), 1);

        var diagnostics = MockRuntime.Get(calc.Object).GetDiagnostics();

        Assert.Equal(2, diagnostics.TotalSetups);
        Assert.Equal(1, diagnostics.ExercisedSetups);
        Assert.Single(diagnostics.UnusedSetups);
        Assert.Equal(nameof(ICalculator.TurnOn), Assert.Single(diagnostics.UnmatchedCalls).MethodBase.Name);
        Assert.Equal(nameof(ICalculator.TurnOn), Assert.Single(diagnostics.UnverifiedCalls).MethodBase.Name);
        Assert.Contains("Setups: 1/2 exercised (1 unused)", diagnostics.ToString(), StringComparison.Ordinal);
    }

    delegate bool TryParse(string input, out DateTimeOffset date);
}

public interface IParser
{
    bool TryParse(string input, out DateTimeOffset date);
}
