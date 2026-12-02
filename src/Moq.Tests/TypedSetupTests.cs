using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Moq.Sdk;
using Sample;
using Stunts;
using Xunit;
using static Moq.Syntax;

namespace Moq.Tests
{
    /// <summary>
    /// Showcases the generated typed setups on <see cref="IMock{T}"/>.
    /// </summary>
    public class TypedSetupTests
    {
        [Fact]
        public void SetupDoesNotRecordInvocation()
        {
            var calculator = Mock.Get(Mock.Of<ICalculator>());

            calculator.TurnOn();
            calculator.Add(2, 3);
            _ = calculator.Mode.Sdk;
            _ = calculator["x"].Sdk;

            Assert.Empty(calculator.Sdk.Invocations);
        }

        [Fact]
        public void ReturnsValue()
        {
            var calculator = Mock.Get(Mock.Of<ICalculator>());

            calculator.Add(2, 3).Returns(5);

            Assert.Equal(5, calculator.Object.Add(2, 3));
            Assert.Equal(0, calculator.Object.Add(1, 1));
        }

        public interface IArguments
        {
            int Count(IArgumentCollection arguments);
            Task<int> CountAsync(IArgumentCollection arguments);
        }

        [Fact]
        public void TypedSetupPassesMemberArgumentCollection()
        {
            var invocation = InvocationWithTwoArguments();
            var query = Mock.Get(Mock.Of<IArguments>());

            query.Count(invocation).Returns(args => args.Count);
            query.CountAsync(invocation).Returns(args => args.Count);

            Assert.Equal(invocation.Count, query.Object.Count(invocation));
            Assert.Equal(invocation.Count, query.Object.CountAsync(invocation).Result);
        }

        [Fact]
        public void SyntaxSetupPassesInvocationArguments()
        {
            var invocation = InvocationWithTwoArguments();
            var query = Mock.Get(Mock.Of<IArguments>());

            Setup(() => query.Object.Count(invocation)).Returns(args => args.Count);

            Assert.Equal(1, query.Object.Count(invocation));
        }

        [Fact]
        public void DefaultArgumentStaysConstantBesideMatcher()
        {
            var calculator = Mock.Get(Mock.Of<ICalculator>());
            var matches = 0;

            calculator.Store(null!, Any<int>()).Callback((string name, int value) => matches++);

            calculator.Object.Store(null!, 7);
            calculator.Object.Store(null!, 1);
            calculator.Object.Store("a", 7);

            Assert.Equal(2, matches);
        }

        public interface IMatching
        {
            string Join(string a, string b, string c);
            string Find(string name, string? scope = null);
            string Retry(int delay, int times = 3);
            bool TryGet(out string value, string key);
            int Count(IEnumerable<int> items);
            int Sum(int[] items);
            int Scale(long factor);
            int Pick(int? index, int? fallback = null);
            int Log(object value);
            int Total(params int[] values);
            long Limit { get; set; }
            int this[long key] { get; }
        }

        [Fact]
        public void DefaultArgumentBesideMatcherOfSameTypeIsAmbiguous()
        {
            var calculator = Mock.Get(Mock.Of<ICalculator>());

            var exception = Assert.Throws<AmbiguousMatcherException>(() => calculator.Add(0, Any<int>()));

            Assert.Contains("Add(int x, int y)", exception.Message);
            Assert.Contains("'x', 'y'", exception.Message);
            // The arguments are the same when the matcher comes first.
            Assert.Throws<AmbiguousMatcherException>(() => calculator.Add(Any<int>(), 0));
            Assert.Throws<AmbiguousMatcherException>(() => Setup(() => calculator.Object.Add(0, Any<int>())));
            Assert.Throws<AmbiguousMatcherException>(() => Verify.Called(calculator).Add(0, Any<int>()));
        }

        [Fact]
        public void MatcherForDefaultValueIsNotAmbiguous()
        {
            var calculator = Mock.Get(Mock.Of<ICalculator>());

            calculator.Add(Any<int>(x => x == 0), Any<int>()).Returns(42);

            Assert.Equal(42, calculator.Object.Add(0, 7));
            Assert.Equal(0, calculator.Object.Add(7, 0));
        }

        [Fact]
        public void DefaultArgumentBeforeMatchersOfSameTypeIsAmbiguous()
        {
            var mock = new Mock<IMatching>();

            var exception = Assert.Throws<AmbiguousMatcherException>(() => mock.Join(null, Any<string>(), Any<string>()));

            Assert.Contains("'a', 'b', 'c'", exception.Message);

            mock.Join(Any<string>(x => x == null), Any<string>(), Any<string>()).Returns("x");

            Assert.Equal("x", mock.Object.Join(null, "a", "b"));
            Assert.Null(mock.Object.Join("a", "b", null));
        }

        [Fact]
        public void DefaultRefArgumentBesideMatcherIsAmbiguous()
        {
            var calculator = Mock.Get(Mock.Of<ICalculator>());
            int x = Any<int>(), y = 0;

            Assert.Throws<AmbiguousMatcherException>(() => calculator.TryAdd(ref x, ref y, out _));
        }

        [Fact]
        public void MatchersOutOfParameterOrderAreAmbiguous()
        {
            var calculator = Mock.Get(Mock.Of<ICalculator>());
            var matches = 0;

            Assert.Throws<AmbiguousMatcherException>(() => calculator.Store(value: Any<int>(), name: Any<string>()));

            // The failed setup leaves no matcher behind for the next one.
            calculator.Store(null!, 7).Callback(() => matches++);

            calculator.Object.Store("a", 7);
            calculator.Object.Store(null!, 7);

            Assert.Equal(1, matches);
        }

        [Fact]
        public void OmittedOptionalArgumentIsNotAmbiguous()
        {
            var mock = new Mock<IMatching>();

            mock.Find(Any<string>()).Returns("found");

            Assert.Equal("found", mock.Object.Find("a"));
            Assert.Null(mock.Object.Find("a", "scope"));
            // An optional argument is not left out when its value is not the declared default.
            Assert.Throws<AmbiguousMatcherException>(() => mock.Retry(Any<int>(), 0));
            Assert.Throws<AmbiguousMatcherException>(() => mock.Pick(Any<int>(), 0));
        }

        [Fact]
        public void OutArgumentTakesNoMatcher()
        {
            var mock = new Mock<IMatching>();
            var value = "previous";

            mock.TryGet(out _, Any<string>()).Returns(true);

            Assert.True(mock.Object.TryGet(out value, "key"));
        }

        [Fact]
        public void MatchesArgumentOfTypeWithNonNullDefaultValue()
        {
            var mock = new Mock<IMatching>();

            mock.Count(Any<IEnumerable<int>>()).Returns(1);
            mock.Sum(Any<int[]>()).Returns(2);

            Assert.Equal(1, mock.Object.Count(new[] { 1 }));
            Assert.Equal(2, mock.Object.Sum(new[] { 1 }));
        }

        [Fact]
        public void MatcherOfValueTypeMatchesNullableAndObjectParameters()
        {
            var mock = new Mock<IMatching>();

            mock.Pick(Any<int>()).Returns(1);
            mock.Log(Any<int>()).Returns(2);

            Assert.Equal(1, mock.Object.Pick(5));
            Assert.Equal(1, mock.Object.Pick(0));
            // A matcher for int does not match null, or a value of another type.
            Assert.Equal(0, mock.Object.Pick(null));
            Assert.Equal(2, mock.Object.Log(5));
            Assert.Equal(0, mock.Object.Log("5"));
        }

        [Fact]
        public void NullArgumentIsNotMatcherOfValueType()
        {
            var mock = new Mock<IMatching>();

            mock.Pick(null, Any<int>()).Returns(1);

            Assert.Equal(1, mock.Object.Pick(null, 5));
            Assert.Equal(0, mock.Object.Pick(0, 5));
            // Zero is what the matcher returns, so it can be either argument.
            Assert.Throws<AmbiguousMatcherException>(() => mock.Pick(0, Any<int>()));
        }

        [Fact]
        public void MatcherOfTypeConvertedToParameterTypeIsUnused()
        {
            var mock = new Mock<IMatching>();
            var calculator = Mock.Get(Mock.Of<ICalculator>());

            // The int is converted to long, and a matcher for int does not match a long.
            var exception = Assert.Throws<UnusedMatcherException>(() => mock.Scale(Any<int>()));

            Assert.Contains("Scale(long factor)", exception.Message);
            Assert.Contains("Any<int>", exception.Message);

            // The failed setup leaves no matcher behind for the next one.
            calculator.Add(0, 5).Returns(9);
            mock.Scale(Any<long>()).Returns(1);

            Assert.Equal(9, calculator.Object.Add(0, 5));
            Assert.Equal(0, calculator.Object.Add(3, 5));
            Assert.Equal(1, mock.Object.Scale(5));
        }

        [Fact]
        public void MatcherInsideParamsArrayIsUnused()
        {
            var mock = new Mock<IMatching>();

            var exception = Assert.Throws<UnusedMatcherException>(() => mock.Total(Any<int>(), 2));

            Assert.Contains("Total(params int[] values)", exception.Message);
            Assert.Contains("Any<int>", exception.Message);

            mock.Total(Any<int[]>(x => x.Length == 2 && x[1] == 2)).Returns(1);

            Assert.Equal(1, mock.Object.Total(7, 2));
            Assert.Equal(0, mock.Object.Total(7, 3));
        }

        [Fact]
        public void UnusedMatcherFailsEverySetupAndVerification()
        {
            var mock = new Mock<IMatching>();

            Assert.Throws<UnusedMatcherException>(() => Setup(() => mock.Object.Scale(Any<int>())));
            Assert.Throws<UnusedMatcherException>(() => Setup(() => { mock.Object.Scale(Any<int>()); }));
            Assert.Throws<UnusedMatcherException>(() => mock.Limit.Set(Any<int>()));
            Assert.Throws<UnusedMatcherException>(() => mock[Any<int>()].Get());
            // A verification reports the matcher rather than its own outcome, which is not the one written.
            Assert.Throws<UnusedMatcherException>(() => Verify.Called(() => mock.Object.Scale(Any<int>())));
            Assert.Throws<UnusedMatcherException>(() => Verify.NotCalled(() => mock.Object.Scale(Any<int>())));
            Assert.Throws<UnusedMatcherException>(() => Verify.Calls(() => mock.Object.Scale(Any<int>()), calls => { }));
            Assert.Throws<UnusedMatcherException>(() => Verify.Calls(() => { mock.Object.Scale(Any<int>()); }, calls => { }));
            Assert.Throws<UnusedMatcherException>(() => Verify.Called(mock).Scale(Any<int>()));
            Assert.Throws<UnusedMatcherException>(() => Verify.NotCalled(mock).Scale(Any<int>()));
            Assert.Throws<UnusedMatcherException>(() => MockRuntime.InvocationsFor(() => mock.Object.Scale(Any<int>())));

            Assert.Empty(MockSetup.TakeMatchers());
        }

        [Fact]
        public void FailedSetupLeavesNoMatcher()
        {
            Assert.Throws<InvalidOperationException>(() => Setup(() => Any<int>()));

            Assert.Empty(MockSetup.TakeMatchers());
        }

        [Fact]
        public void MatcherVariableGoesToLastInvocationOfSetup()
        {
            var mock = new Mock<SetupTests.IRecursiveRoot>();
            int x = Any<int>(), y = Any<int>();

            // Getting the calculator takes no matcher, and leaves both for the member set up.
            Setup(() => mock.Object.Calculator.TryAdd(ref x, ref y, out _)).Returns(true);

            x = 2;
            y = 3;
            Assert.True(mock.Object.Calculator.TryAdd(ref x, ref y, out _));
        }

        static IArgumentCollection InvocationWithTwoArguments()
        {
            var calculator = Mock.Get(Mock.Of<ICalculator>());
            IArgumentCollection? invocation = null;
            Setup(() => calculator.Object.Add(2, 3)).Callback(args => invocation = args);
            calculator.Object.Add(2, 3);
            return invocation!;
        }

        [Fact]
        public void ReturnsFromInferredHandler()
        {
            var calculator = Mock.Get(Mock.Of<ICalculator>());

            calculator.Add(Any<int>(), Any<int>()).Returns((x, y) => x * y);

            Assert.Equal(6, calculator.Object.Add(2, 3));
        }

        [Fact]
        public void ReturnsFromRefOutHandler()
        {
            var calculator = Mock.Get(Mock.Of<ICalculator>());
            int a = 0, b = 0;

            calculator.TryAdd(ref a, ref b, out _).Returns((ref x, ref y, out z) =>
            {
                z = x + y;
                return true;
            });

            Assert.True(calculator.Object.TryAdd(ref a, ref b, out var result));
            Assert.Equal(0, result);
        }

        [Fact]
        public void ReturnsFromRefOutHandlerWithMatchers()
        {
            var calculator = Mock.Get(Mock.Of<ICalculator>());
            int a = Any<int>(), b = Any<int>();

            calculator.TryAdd(ref a, ref b, out _).Returns((ref x, ref y, out z) =>
            {
                z = x + y;
                x = 0;
                return true;
            });

            a = 2;
            b = 3;
            Assert.True(calculator.Object.TryAdd(ref a, ref b, out var result));
            Assert.Equal(5, result);
            Assert.Equal(0, a);
        }

        [Fact]
        public void CallbackReceivesArguments()
        {
            var calculator = Mock.Get(Mock.Of<ICalculator>());
            string? name = null;
            var value = 0;

            calculator.Store(Any<string>(), Any<int>()).Callback((n, v) => (name, value) = (n, v));

            calculator.Object.Store("x", 5);

            Assert.Equal("x", name);
            Assert.Equal(5, value);
        }

        [Fact]
        public void PropertyReturnsValue()
        {
            var calculator = Mock.Get(Mock.Of<ICalculator>());

            calculator.Mode.Returns(CalculatorMode.Scientific);
            calculator.IsOn.Returns(true);

            Assert.Equal(CalculatorMode.Scientific, calculator.Object.Mode);
            Assert.True(calculator.Object.IsOn);
        }

        [Fact]
        public void PropertySetterCallback()
        {
            var calculator = Mock.Get(Mock.Of<ICalculator>());
            CalculatorMode? mode = null;

            calculator.Mode.Set(Any<CalculatorMode>()).Callback(value => mode = value);

            calculator.Object.Mode = CalculatorMode.Scientific;

            Assert.Equal(CalculatorMode.Scientific, mode);
        }

        [Fact]
        public void IndexerReturnsValue()
        {
            var calculator = Mock.Get(Mock.Of<ICalculator>());

            calculator["x"].Returns(10);
            calculator[Any<string>(x => x.StartsWith("a"))].Returns(key => key.Length);

            Assert.Equal(10, calculator.Object["x"]);
            Assert.Equal(3, calculator.Object["abc"]);
            Assert.Null(calculator.Object["y"]);
        }

        [Fact]
        public void RecursiveMockSetup()
        {
            var calculator = Mock.Get(Mock.Of<ICalculator>());
            ICalculatorMemory memory;

            using (Setup())
                memory = calculator.Object.Memory;

            Mock.Get(memory).Recall().Returns(42);

            Assert.Same(memory, calculator.Object.Memory);
            Assert.Equal(42, calculator.Object.Memory.Recall());
        }

        public class Customer { }

        public interface IRepository
        {
            Customer Current { get; }
            Customer this[int id] { get; }
            Customer Find(int id);
            Customer TryFind(int id, out bool found);
        }

        [Fact]
        public void SetupOfMockableMemberCreatesNoMock()
        {
            var repository = new Mock<IRepository>();

            repository.Current.Get();
            repository[1].Get();
            repository.Find(1);
            repository.TryFind(1, out _);

            Assert.Null(repository.Object.Current);
            Assert.Null(repository.Object[1]);
            Assert.Null(repository.Object.Find(1));
            Assert.Null(repository.Object.TryFind(1, out _));
        }

        [Fact]
        public void SetupOfMockableMemberKeepsReturnedValue()
        {
            var repository = new Mock<IRepository>();
            var customer = new Customer();
            var calls = 0;

            repository.Find(1).Returns(customer);
            // Neither a second setup of the member nor its verification replaces the value with a mock.
            repository.Find(1).Callback(() => calls++);

            Assert.Same(customer, repository.Object.Find(1));
            Verify.Called(repository).Find(1);
            Assert.Same(customer, repository.Object.Find(1));
            Assert.Equal(2, calls);
        }

        [Fact]
        public void SetupOfMockableMemberKeepsRecursiveMock()
        {
            var calculator = Mock.Get(Mock.Of<ICalculator>());
            var reads = 0;

            Setup(() => calculator.Object.Memory.Recall()).Returns(42);
            calculator.Memory.Get().Callback(() => reads++);

            Assert.Equal(42, calculator.Object.Memory.Recall());
            Assert.Equal(1, reads);
        }

        [Fact]
        public void RaisesEvents()
        {
            var calculator = Mock.Get(Mock.Of<ICalculator>());
            object? sender = null;
            calculator.Object.TurnedOn += (s, e) => sender = s;

            calculator.RaiseTurnedOn();
            Assert.Same(calculator.Object, sender);

            calculator.RaiseTurnedOn(this, EventArgs.Empty);
            Assert.Same(this, sender);
        }

        [Fact]
        public void RaisesCustomEvents()
        {
            var notify = Mock.Get(Mock.Of<INotifyPropertyChanged>());
            string? property = null;
            notify.Object.PropertyChanged += (s, e) => property = e.PropertyName;

            notify.RaisePropertyChanged(new PropertyChangedEventArgs("Mode"));

            Assert.Equal("Mode", property);
        }

        [Fact]
        public void StrictMockCanBeSetUp()
        {
            var calculator = Mock.Get(Mock.Of<ICalculator>(MockBehavior.Strict));

            calculator.Add(2, 3).Returns(5);
            calculator.Mode.Returns(CalculatorMode.Standard);

            Assert.Equal(5, calculator.Object.Add(2, 3));
            Assert.Equal(CalculatorMode.Standard, calculator.Object.Mode);
            Assert.Throws<StrictMockException>(() => calculator.Object.Add(1, 1));
        }

        [Fact]
        public void ClassMockCanCallBase()
        {
            var calculator = Mock.Get(Mock.Of<Calculator>());

            calculator.Add(2, 3).CallBase();

            Assert.Equal(5, calculator.Object.Add(2, 3));
            Assert.Equal(0, calculator.Object.Add(1, 1));
        }

        [Fact]
        public void VerifiesWithGeneratedMembers()
        {
            var calculator = Mock.Get(Mock.Of<ICalculator>());

            calculator.Object.Add(2, 3);
            calculator.Object.Add(2, 3);
            calculator.Object.Mode = CalculatorMode.Scientific;

            Verify.Called(calculator).Add(2, 3).Exactly(2);
            Verify.Called(calculator).Mode.Set(CalculatorMode.Scientific);
            Verify.NotCalled(calculator).TurnOn();
            Verify.NotCalled(calculator).Mode.Get();

            Assert.Throws<VerifyException>(() => Verify.Called(calculator).TurnOn());
            Assert.Throws<VerifyException>(() => Verify.Called(calculator).Add(2, 3).Once());
            Assert.Throws<VerifyException>(() => Verify.NotCalled(calculator).Add(Any<int>(), Any<int>()));
        }

        [Fact]
        public void VerifiesOccurrenceConstraints()
        {
            var calculator = Mock.Get(Mock.Of<ICalculator>());

            calculator.TurnOn().Once();
            calculator.Mode.Never();

            Assert.Throws<VerifyException>(() => Verify.Called(calculator));

            calculator.Object.TurnOn();
            Verify.Called(calculator);

            _ = calculator.Object.Mode;
            Assert.Throws<VerifyException>(() => Verify.Called(calculator));
        }

        [Fact]
        public void SetupExposesSdkInvocation()
        {
            var calculator = new Mock<ICalculator>();

            var setup = calculator.Add(2, 3).Sdk;

            Assert.Equal(nameof(ICalculator.Add), setup.Invocation.MethodBase.Name);
            Assert.True(setup.AppliesTo(Invocation(calculator, c => c.Add(2, 3))));
            Assert.False(setup.AppliesTo(Invocation(calculator, c => c.Add(3, 2))));
        }

        [Fact]
        public void SetupUsesArgumentMatchers()
        {
            var calculator = new Mock<ICalculator>();

            var setup = calculator.Add(Any<int>(), Any<int>(i => i > 5)).Sdk;

            Assert.True(setup.AppliesTo(Invocation(calculator, c => c.Add(1, 10))));
            Assert.False(setup.AppliesTo(Invocation(calculator, c => c.Add(1, 2))));
        }

        [Fact]
        public void SetupDistinguishesOverloads()
        {
            var calculator = new Mock<ICalculator>();

            var setup = calculator.Add(1, 2, 3).Sdk;

            Assert.Equal(3, setup.Invocation.Arguments.Count);
            Assert.False(setup.AppliesTo(Invocation(calculator, c => c.Add(1, 2))));
        }

        [Fact]
        public void CanCountInvocationsAgainstSetup()
        {
            var calculator = new Mock<ICalculator>();

            calculator.Object.Store("a", 1);
            calculator.Object.Store("b", 2);
            calculator.Object.Store("a", 3);

            Assert.Equal(2, calculator.Sdk.Invocations.Count(calculator.Store("a", Any<int>()).Sdk.AppliesTo));
        }

        static IMethodInvocation Invocation(IMock<ICalculator> mock, Action<ICalculator> action)
        {
            action(mock.Object);
            return mock.Sdk.Invocations.Last();
        }
    }
}
