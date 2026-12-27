using System;
using System.Threading.Tasks;
using Moq;
using Moq.Sdk;
using Sample;
using Xunit;
using static Moq.Syntax;

/// <summary>
/// Exercises the typed setups generated for C# 14+ against the packaged Moq,
/// using the statically generated mocks.
/// </summary>
public class Tests
{
    [Fact]
    public void UsesCompiledMocks()
    {
        var calc = new Mock<ICalculator>();

        Assert.StartsWith(MockNaming.DefaultRootNamespace, calc.Object.GetType().Namespace, StringComparison.Ordinal);
    }

    [Fact]
    public void ConfiguresMockInline()
    {
        var calls = 0;
        var context = Mock.Of<ICommandProviderContext>(m =>
        {
            calls++;
            m.ProviderId = "test.provider";
            m.SupportsPinning = true;
            m.CanExecute(command => command.Length > 0).Returns(true);
        }, MockBehavior.Strict);

        Assert.Equal(1, calls);
        Assert.Equal("test.provider", context.ProviderId);
        Assert.True(context.SupportsPinning);
        Assert.True(context.CanExecute("open"));
        Assert.Throws<StrictMockException>(() => context.CanExecute(""));
    }

    [Fact]
    public void ConfiguresRecursiveMockInArgument()
    {
        static string Read(ICommandProviderContext context) => context.Provider.GetName();

        Assert.Equal("test", Read(Mock.Of<ICommandProviderContext>(m => m.Provider.GetName().Returns("test"))));
    }

    [Fact]
    public void OpeningExampleWithInlinePredicates()
    {
        var calc = new Mock<ICalculator>();
        calc.Add(0, x => x > 0).Returns(42);

        Assert.Equal(42, calc.Object.Add(0, 7));
        Assert.Equal(0, calc.Object.Add(0, -1));
        Verify.Called(calc).Add(0, x => x > 0).Once();
    }

    [Fact]
    public void StubProperties()
    {
        var calc = Mock.Of<ICalculator>();

        calc.Mode = CalculatorMode.Scientific;

        Assert.Equal(CalculatorMode.Scientific, calc.Mode);

        calc.Mode = CalculatorMode.Standard;

        Assert.Equal(CalculatorMode.Standard, calc.Mode);
    }

    [Fact]
    public void TypedSetups()
    {
        var calc = new Mock<ICalculator>();

        calc.Add(2, 3).Returns(5);
        calc.Add(Arg<int>.Any, Arg<int>.Any, Arg<int>.Any).Returns((x, y, z) => x + y + z);
        calc.Mode.Returns(CalculatorMode.Scientific);
        calc["memory"].Returns(42);

        Assert.Equal(5, calc.Object.Add(2, 3));
        Assert.Equal(6, calc.Object.Add(1, 2, 3));
        Assert.Equal(CalculatorMode.Scientific, calc.Object.Mode);
        Assert.Equal(42, calc.Object["memory"]);
    }

    [Fact]
    public void SwappedDefaultsPredicatePairsAndReusablePredicates()
    {
        var calc = new Mock<ICalculator>();

        calc.Add(0, Arg<int>.Any).Returns(10);
        calc.Add(Arg<int>.Any, 0).Returns(20);
        Assert.Equal(10, calc.Object.Add(0, 7));
        Assert.Equal(20, calc.Object.Add(7, 0));

        var calc2 = new Mock<ICalculator>();
        calc2.Add(Arg<int>.Any, static y => y == 0).Returns(3);
        calc2.Add(y: 0, x: n => n > 0).Returns(1);
        calc2.Add(x => x < 0, y => y > 0).Returns(2);

        Assert.Equal(1, calc2.Object.Add(5, 0));
        Assert.Equal(2, calc2.Object.Add(-3, 4));
        Assert.Equal(3, calc2.Object.Add(-5, 0));

        Predicate<int> positive = n => n > 0;
        var small = Arg<int>.Is(n => n is >= 1 and <= 5);
        var calc3 = new Mock<ICalculator>();
        calc3.Add(small, positive).Returns(99);

        Assert.Equal(99, calc3.Object.Add(3, 8));
        Assert.Equal(0, calc3.Object.Add(9, 8));
        Verify.Called(calc3).Add(small, positive).Once();
        Verify.NotCalled(calc3).Add(small, n => n < 0);
    }

    [Fact]
    public void DeferredSettersAndIndexers()
    {
        var calc = new Mock<ICalculator>();
        var idx = calc[Arg<string>.Is(k => k.StartsWith("a"))];
        Assert.Empty(calc.Sdk.Setups);

        var setCount = 0;
        idx.Returns(k => k.Length);
        idx.Set(Arg<int?>.Is(v => v > 0)).Callback((_, _) => setCount++);

        Assert.Equal(3, calc.Object["abc"]);
        Assert.Null(calc.Object["xyz"]);

        calc.Object["a1"] = 5;
        calc.Object["a2"] = -1;
        calc.Object["b1"] = 5;
        Assert.Equal(1, setCount);

        CalculatorMode? mode = null;
        calc.Mode.Set(Arg<CalculatorMode>.Is(m => m == CalculatorMode.Scientific)).Callback(m => mode = m);
        calc.Object.Mode = CalculatorMode.Standard;
        Assert.Null(mode);
        calc.Object.Mode = CalculatorMode.Scientific;
        Assert.Equal(CalculatorMode.Scientific, mode);
    }

    [Fact]
    public void TypedRefOutSetup()
    {
        var calc = new Mock<ICalculator>();
        Arg<int> x = Arg<int>.Any, y = Arg<int>.Any;

        calc.TryAdd(ref x, ref y, out _).Returns((ref a, ref b, out sum) =>
        {
            sum = a + b;
            return true;
        });

        int aVal = 2, bVal = 3;
        Assert.True(calc.Object.TryAdd(ref aVal, ref bVal, out var z));
        Assert.Equal(5, z);
    }

    [Fact]
    public void OptionalArgumentsAndParams()
    {
        var finder = new Mock<IFinder>();

        finder.Find(Arg<string>.Any).Returns("found");
        Assert.Equal("found", finder.Object.Find("a"));
        Assert.Null(finder.Object.Find("a", "scope"));

        finder.Retry(10).Returns("three");
        finder.Retry(10, 0).Returns("zero");
        Assert.Equal("three", finder.Object.Retry(10));
        Assert.Equal("three", finder.Object.Retry(10, 3));
        Assert.Equal("zero", finder.Object.Retry(10, 0));

        finder.Count(Arg<string?>.Any, "b").Returns(2);
        finder.Count(Arg<string?[]>.Is(a => a is { Length: 3 })).Returns(3);
        finder.Count(Arg<string?[]>.Equal(null)).Returns(11);
        finder.Count(Arg<string?>.Equal(null)).Returns(22);

        Assert.Equal(2, finder.Object.Count("a", "b"));
        Assert.Equal(0, finder.Object.Count("b", "a"));
        Assert.Equal(3, finder.Object.Count("a", "b", "c"));
        Assert.Equal(11, finder.Object.Count(null!));
        Assert.Equal(22, finder.Object.Count((string?)null));

        finder.Take(Arg<int?>.From(AnyMatcher<int>.Default)).Returns("taken");
        Assert.Equal("taken", finder.Object.Take(5));
        Assert.Null(finder.Object.Take(null));
    }

    [Fact]
    public void LambdaAmbiguousAndUnusedMatchersStillReport()
    {
        var calc = new Mock<ICalculator>();
        var finder = new Mock<IFinder>();

        Assert.Throws<AmbiguousMatcherException>(() => Setup(() => calc.Object.Add(0, Any<int>())));
        Assert.Throws<UnusedMatcherException>(() => Setup(() => finder.Object.Count(Any<string>(), "b")));
        Assert.Throws<UnusedMatcherException>(() => Setup(() => finder.Object.Skip(Any<int>())));
        Assert.Empty(MockSetup.TakeMatchers());
    }

    [Fact]
    public void ZeroSideEffectsAndIsolatedCapture()
    {
        var predicateCalls = 0;
        var providerCalls = 0;
        var callbackCalls = 0;

        var calc = new Mock<TrackingCalculator> { CallBase = true };
        calc.DefaultValue.Register(() => { providerCalls++; return 123; });

        calc.Add(0, x => { predicateCalls++; return x > 0; })
            .Callback(() => callbackCalls++)
            .Returns(42);
        Verify.NotCalled(calc).Add(0, x => { predicateCalls++; return x > 0; });

        Assert.Equal(0, predicateCalls);
        Assert.Equal(0, providerCalls);
        Assert.Equal(0, callbackCalls);
        Assert.Equal(0, calc.Object.BaseAddCalls);
        Assert.Empty(calc.Sdk.Invocations);

        // Outer queue and context survive nested typed capture.
        var other = new Mock<ICalculator>();
        using (Setup())
        {
            _ = other.Object.Add(1, 2);
            var outerSetup = MockContext.CurrentSetup;
            _ = Any<string>();

            calc.Add(1, x => x > 0).Returns(9);

            Assert.Same(outerSetup, MockContext.CurrentSetup);
            Assert.Single(MockSetup.TakeMatchers());
        }

        // Parallel calls on separate mocks.
        Parallel.For(0, 16, i =>
        {
            var m = new Mock<ICalculator>();
            m.Add(i, x => x == i + 1).Returns(i * 2);
            Assert.Equal(i * 2, m.Object.Add(i, i + 1));
            Verify.Called(m).Add(i, x => x == i + 1).Once();
        });
    }

    [Fact]
    public void TypedSetupsOfUnmockedTypes()
    {
        var repo = new Mock<IRepository>();
        var customer = new Customer();
        var session = new Session();

        repo.Current.Returns(customer);
        repo.Find(1).Returns(customer);
        repo.Open().Returns(session);
        repo.Get(typeof(int)).Returns(42);

        AssertReturns(repo.Object, customer, session, 42);
        Verify.Called(repo).Find(1);
    }

    // Reads the members away from the test: an access through the mock there would make the
    // mock generator compile a mock of each returned type, which a typed setup must not need.
    static void AssertReturns(IRepository repo, Customer customer, ISession session, object value)
    {
        Assert.Same(customer, repo.Current);
        Assert.Same(customer, repo.Find(1));
        Assert.Same(session, repo.Open());
        Assert.Equal(value, repo.Get(typeof(int)));
    }

    [Fact]
    public void RecursiveSetup()
    {
        var calc = new Mock<ICalculator, IDisposable>();

        Setup(() => calc.Object.Memory.Recall()).Returns(5);

        Assert.Equal(5, calc.Object.Memory.Recall());
        Assert.IsAssignableFrom<IDisposable>(calc.Object);
        Assert.Same(calc.Object, calc.As<IDisposable>().Object);
    }

    [Fact]
    public void RecursiveSetupBase()
    {
        var calc = new Mock<CalculatorBase, IDisposable>();

        Setup(() => calc.Object.Memory.Recall()).Returns(5);

        Assert.Equal(5, calc.Object.Memory.Recall());
        Assert.IsAssignableFrom<IDisposable>(calc.Object);
    }

    [Fact]
    public void GetsMockFromObject()
    {
        var calc = Mock.Of<ICalculator>();

        Mock.Get(calc).Add(1, 1).Returns(3);

        Assert.Equal(3, calc.Add(1, 1));
    }

    [Fact]
    public void DelegateOut()
    {
        var mock = new Mock<IParser>();

        SetupRef<TryParse>(mock.Object.TryParse)
            .Returns((string input, out DateTimeOffset date) => DateTimeOffset.TryParse(input, out date));

        var expected = DateTimeOffset.Now;
        var value = expected.ToString("O");

        Assert.True(mock.Object.TryParse(value, out var actual));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void RecursiveDelegateOut()
    {
        var mock = new Mock<IEnvironment>();

        var expected = DateTimeOffset.Now;
        var value = expected.ToString("O");

        SetupRef<TryParse>(() => mock.Object.Parser.TryParse)
            .Returns((string input, out DateTimeOffset date) => DateTimeOffset.TryParse(value, out date));

        Assert.True(mock.Object.Parser.TryParse(value, out var actual));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void RaisesEvents()
    {
        var calc = new Mock<ICalculator>();
        var raised = false;
        calc.Object.TurnedOn += (sender, args) => raised = true;

        calc.TurnedOn.Raise();

        Assert.True(raised);
    }

    [Fact]
    public void StrictMock()
    {
        var calc = new Mock<ICalculator>(MockBehavior.Strict);

        calc.Add(1, 1).Returns(2);
        calc.Add(0, x => x > 0);

        Assert.Equal(2, calc.Object.Add(1, 1));
        Assert.Equal(0, calc.Object.Add(0, 5));
        Assert.Throws<StrictMockException>(() => calc.Object.Add(0, -1));
        Assert.Throws<StrictMockException>(() => calc.Object.TurnOn());
    }

    [Fact]
    public void Verification()
    {
        var calc = new Mock<ICalculator>();

        calc.Object.Add(2, 3);
        calc.Object.Add(2, 5);

        Verify.Called(calc).Add(2, 3).Once();
        Verify.Called(calc).Add(2, y => y > 0).Exactly(2);
        Verify.Calls(calc).Add(2, y => y > 0).Exactly(2);
        Verify.Calls(calc).Add(2, y => y < 0).Never();
        Verify.NotCalled(calc).TurnOn();
        Verify.Called(() => calc.Object.Add(2, 3), 1);
        Assert.Throws<VerifyException>(() => Verify.Called(calc).TurnOn());
    }

    [Fact]
    public void CustomizesMockCreation()
    {
        var mock = new Mock<ICustomized>();

        Assert.Equal("customized", mock.Sdk.Name);
    }

    delegate bool TryParse(string input, out DateTimeOffset date);
}

public class TrackingCalculator : Calculator
{
    public int BaseAddCalls { get; private set; }

    public override int Add(int x, int y)
    {
        BaseAddCalls++;
        return base.Add(x, y);
    }
}

public interface ICommandProviderContext
{
    string ProviderId { get; }
    bool SupportsPinning { get; }
    ICommandProvider Provider { get; }
    bool CanExecute(string command);
}

public interface ICommandProvider
{
    string GetName();
}

public interface IEnvironment
{
    IParser Parser { get; }
}

public interface IParser
{
    bool TryParse(string input, out DateTimeOffset date);
}

public interface IFinder
{
    string? Find(string name, string? scope = null);
    string? Retry(int delay, int times = 3);
    string? Take(int? count);
    string? Skip(long count);
    int Count(params string?[] names);
}

public interface ICustomized { }

public interface IRepository
{
    Customer Current { get; }
    Customer Find(int id);
    ISession Open();
    object Get(Type type);
}

public class Customer { }

public interface ISession { }

public class Session : ISession { }

namespace Moq
{
    partial class Mock<T>
    {
        partial void OnCreated()
        {
            if (Object is ICustomized)
                this.Sdk.Name = "customized";
        }
    }
}
