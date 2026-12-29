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
    /// Showcases and verifies the generated typed setups on <see cref="IMock{T}"/>,
    /// <see cref="Arg{T}"/> descriptors, inline predicates, and isolated setup capture.
    /// </summary>
    public class TypedSetupTests
    {
        public interface IItem { }
        public class ItemImpl : IItem { }

        public interface IMatching
        {
            string Join(string a, string b, string c);
            string Find(string name, string? scope = null);
            string Retry(int delay, int times = 3);
            bool TryGet(out string value, string key);
            int SumIn(in int x, ref readonly int y);
            int Count(IEnumerable<int> items);
            int Sum(int[] items);
            int Scale(long factor);
            int Pick(int? index, int? fallback = null);
            int Log(object value);
            int Total(params int[] values);
            int CountStrings(params string?[] values);
            string Format(string prefix, int level = 3, params object[] args);
            string Accept(IItem item);
            T Echo<T>(T value);
            long Limit { get; set; }
            int this[long key] { get; }
        }

        public interface IArguments
        {
            int Count(IArgumentCollection arguments);
            Task<int> CountAsync(IArgumentCollection arguments);
        }

        public class Customer { }

        public interface IRepository
        {
            Customer Current { get; }
            Customer this[int id] { get; }
            Customer Find(int id);
            Customer TryFind(int id, out bool found);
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

        [Fact]
        public void OpeningExampleWithInlinePredicatesAndVerification()
        {
            var calc = new Mock<ICalculator>();
            calc.Add(0, x => x > 0).Returns(42);

            Assert.Equal(42, calc.Object.Add(0, 7));
            Assert.Equal(0, calc.Object.Add(0, -1));
            Verify.Called(calc).Add(0, x => x > 0).Once();
        }

        [Fact]
        public void ArgDescriptorEqualityNotIsAndFromValidation()
        {
            Assert.True(Arg<int>.Any.ToMatcher().Matches(42));
            Assert.False(Arg<int>.Any.ToMatcher().Matches(null));
            Assert.True(Arg<int?>.Any.ToMatcher().Matches(null));
            Assert.True(Arg<string>.Any.ToMatcher().Matches(null));

            Arg<int> implicitFive = 5;
            Assert.Equal(Arg<int>.Equal(5), implicitFive);
            Assert.True(implicitFive.ToMatcher().Matches(5));
            Assert.False(implicitFive.ToMatcher().Matches(6));

            Assert.True(Arg<int>.Not(5).ToMatcher().Matches(6));
            Assert.False(Arg<int>.Not(5).ToMatcher().Matches(5));

            // default(Arg<T>) matches default(T) when required, and declared default when optional.
            Assert.True(default(Arg<int>).ToMatcher().Matches(0));
            Assert.False(default(Arg<int>).ToMatcher().Matches(3));
            Assert.True(default(Arg<int>).ToMatcher(3).Matches(3));
            Assert.False(default(Arg<int>).ToMatcher(3).Matches(0));
            Assert.True(Arg<int>.Equal(default).ToMatcher(3).Matches(0));
            Assert.False(Arg<int>.Equal(default).ToMatcher(3).Matches(3));

            // Is adapts Predicate<T> to ConditionalMatcher<T> without invoking it.
            var evaluations = 0;
            var pred = Arg<int>.Is(x => { evaluations++; return x > 10; });
            Assert.Equal(0, evaluations);
            Assert.IsType<ConditionalMatcher<int>>(pred.ToMatcher());
            Assert.Equal(0, evaluations);
            Assert.True(pred.ToMatcher().Matches(11));
            Assert.Equal(1, evaluations);
            Assert.False(pred.ToMatcher().Matches(5));
            Assert.Equal(2, evaluations);

            Assert.Throws<ArgumentNullException>(() => Arg<int>.Is(null!));

            // From validates null and assignability.
            Assert.Throws<ArgumentNullException>(() => Arg<int>.From(null!));
            Assert.Throws<ArgumentException>(() => Arg<long>.From(AnyMatcher<int>.Default));
            Assert.Throws<ArgumentException>(() => Arg<int>.From(AnyMatcher<object>.Default));
            Assert.Throws<ArgumentException>(() => Arg<string>.From(AnyMatcher<int>.Default));
            Assert.Throws<ArgumentException>(() => Arg<ItemImpl>.From(AnyMatcher<IItem>.Default));

            var intForNullable = Arg<int?>.From(AnyMatcher<int>.Default).ToMatcher();
            Assert.True(intForNullable.Matches(5));
            Assert.False(intForNullable.Matches(null));

            var intForObject = Arg<object>.From(AnyMatcher<int>.Default).ToMatcher();
            Assert.True(intForObject.Matches(5));
            Assert.False(intForObject.Matches("5"));
            Assert.False(intForObject.Matches(null));

            var derivedForInterface = Arg<IItem>.From(AnyMatcher<ItemImpl>.Default).ToMatcher();
            Assert.True(derivedForInterface.Matches(new ItemImpl()));
        }

        [Fact]
        public void SwappedDefaultsNamedArgumentsPairsAndReusablePredicates()
        {
            var calc = new Mock<ICalculator>();

            // Swapped defaults are unambiguous by position.
            calc.Add(0, Arg<int>.Any).Returns(10);
            calc.Add(Arg<int>.Any, 0).Returns(20);

            Assert.Equal(10, calc.Object.Add(0, 7));
            Assert.Equal(20, calc.Object.Add(7, 0));
            Assert.Equal(20, calc.Object.Add(0, 0)); // latest wins

            var calc2 = new Mock<ICalculator>();
            calc2.Add(Arg<int>.Any, static y => y == 0).Returns(3);
            calc2.Add(y: 0, x: n => n > 0).Returns(1);
            calc2.Add(x => x < 0, y => y > 0).Returns(2);

            Assert.Equal(1, calc2.Object.Add(5, 0));
            Assert.Equal(2, calc2.Object.Add(-3, 4));
            Assert.Equal(3, calc2.Object.Add(-5, 0));

            // Named arguments with swapped order on isolated mock.
            var calc3 = new Mock<ICalculator>();
            calc3.Add(y: 0, x: n => n > 0).Returns(1);
            Assert.Equal(1, calc3.Object.Add(5, 0));
            Assert.Equal(0, calc3.Object.Add(0, 5));
            Assert.Equal(0, calc3.Object.Add(-1, 0));

            // Reusable predicates and Arg<T> descriptors across setups and verifications.
            Predicate<int> positive = n => n > 0;
            var small = Arg<int>.Is(n => n is >= 1 and <= 5);
            var calc4 = new Mock<ICalculator>();
            calc4.Add(small, positive).Returns(99);

            Assert.Equal(99, calc4.Object.Add(3, 10));
            Assert.Equal(0, calc4.Object.Add(9, 10));
            Verify.Called(calc4).Add(small, positive).Once();
            Verify.NotCalled(calc4).Add(small, n => n < 0);
        }

        [Fact]
        public void RejectsNullPredicateBeforeCapture()
        {
            var calc = new Mock<ICalculator>();
            Predicate<int>? nullPredicate = null;

            Assert.Throws<ArgumentNullException>(() => calc.Add(0, nullPredicate!));
            Assert.Throws<ArgumentNullException>(() => calc.Add(nullPredicate!, 0));
            Assert.Throws<ArgumentNullException>(() => calc.Add(nullPredicate!, x => x > 0));
            Assert.Throws<ArgumentNullException>(() => calc.Add(x => x > 0, nullPredicate!));
            Assert.Empty(calc.Sdk.Setups);
            Assert.Empty(calc.Sdk.Invocations);
        }

        [Fact]
        public void OptionalParametersUseDeclaredDefaultOnOmissionAndBareDefault()
        {
            var mock = new Mock<IMatching>();

            mock.Find(Arg<string>.Any).Returns("found");
            Assert.Equal("found", mock.Object.Find("a"));
            Assert.Null(mock.Object.Find("a", "scope"));

            mock.Retry(Arg<int>.Any).Returns("default-three");
            Assert.Equal("default-three", mock.Object.Retry(10));
            Assert.Equal("default-three", mock.Object.Retry(10, 3));
            Assert.Null(mock.Object.Retry(10, 0));

            // Bare default also uses the declared default (3).
            var mock2 = new Mock<IMatching>();
            mock2.Retry(10, default).Returns("declared-three");
            Assert.Equal("declared-three", mock2.Object.Retry(10, 3));
            Assert.Null(mock2.Object.Retry(10, 0));

            // Explicit 0 and Arg<int>.Equal(default) match zero, not the declared default.
            mock2.Retry(10, 0).Returns("explicit-zero");
            mock2.Retry(20, Arg<int>.Equal(default)).Returns("equal-default-zero");
            Assert.Equal("explicit-zero", mock2.Object.Retry(10, 0));
            Assert.Equal("declared-three", mock2.Object.Retry(10, 3));
            Assert.Equal("equal-default-zero", mock2.Object.Retry(20, 0));
            Assert.Null(mock2.Object.Retry(20, 3));

            // Predicate on optional parameter.
            mock2.Retry(30, t => t > 5).Returns("many");
            Assert.Equal("many", mock2.Object.Retry(30, 8));
            Assert.Null(mock2.Object.Retry(30, 3));
        }

        [Fact]
        public void InterfaceVariablesAndGenericInferenceHelpersWorkWithExplicitArg()
        {
            var mock = new Mock<IMatching>();
            IItem item = new ItemImpl();

            mock.Accept(Arg<IItem>.Equal(item)).Returns("matched");
            mock.Echo<int>(42).Returns(84);
            mock.Echo(Arg<string>.Any).Returns(s => s + "!");

            Assert.Equal("matched", mock.Object.Accept(item));
            Assert.Null(mock.Object.Accept(new ItemImpl()));
            Assert.Equal(84, mock.Object.Echo(42));
            Assert.Equal(0, mock.Object.Echo(1));
            Assert.Equal("hi!", mock.Object.Echo("hi"));
        }

        [Fact]
        public void ParamsMatchesOrderedElementsSnapshotsAndOffersWholeArrayOverload()
        {
            var mock = new Mock<IMatching>();

            // Empty params matches empty array only.
            mock.Total().Returns(100);
            Assert.Equal(100, mock.Object.Total());
            Assert.Equal(0, mock.Object.Total(1));
            Assert.Equal(0, mock.Object.Total(null!));

            // Ordered positional elements.
            mock.Total(Arg<int>.Any, 2).Returns(1);
            Assert.Equal(1, mock.Object.Total(7, 2));
            Assert.Equal(1, mock.Object.Total(0, 2));
            Assert.Equal(0, mock.Object.Total(2, 7));
            Assert.Equal(0, mock.Object.Total(7, 3));
            Assert.Equal(0, mock.Object.Total(7, 2, 1));

            // Snapshots caller's Arg<E>[] array.
            var snapshotMock = new Mock<IMatching>();
            var args = new Arg<int>[] { 1, 2 };
            snapshotMock.Total(args).Returns(10);
            args[0] = 99;
            Assert.Equal(10, snapshotMock.Object.Total(1, 2));
            Assert.Equal(0, snapshotMock.Object.Total(99, 2));

            // Whole-array overload matches arbitrary array predicates.
            mock.Total(Arg<int[]>.Is(a => a is { Length: 3 } && a[2] == 9)).Returns(33);
            Assert.Equal(33, mock.Object.Total(1, 2, 9));
            Assert.Equal(0, mock.Object.Total(1, 2, 8));

            // Preceding arguments are required on whole-array overload.
            mock.Format("hi", 3, Arg<object[]>.Is(a => a.Length == 2)).Returns("two");
            Assert.Equal("two", mock.Object.Format("hi", 3, "a", "b"));
            Assert.Null(mock.Object.Format("hi", 3, "a"));

            // Distinguish a null array vs one null element using explicit Equal types.
            mock.CountStrings(Arg<string?[]>.Equal(null)).Returns(11);
            mock.CountStrings(Arg<string?>.Equal(null)).Returns(22);

            Assert.Equal(11, mock.Object.CountStrings(null!));
            Assert.Equal(22, mock.Object.CountStrings((string?)null));
            Assert.Equal(0, mock.Object.CountStrings(null, null));
            Assert.Equal(0, mock.Object.CountStrings("a"));

            mock.CountStrings(null, "b").Returns(33);
            Assert.Equal(33, mock.Object.CountStrings(null, "b"));
        }

        [Fact]
        public void ByReferenceDescriptorsPreserveModifiersAndKeepCallerVariablesUnchanged()
        {
            var calculator = new Mock<ICalculator>();
            Arg<int> x = 0;
            Arg<int> y = Arg<int>.Is(n => n > 0);

            calculator.TryAdd(ref x, ref y, out _).Returns((ref int a, ref int b, out int? sum) =>
            {
                sum = a + b;
                a = 99;
                return true;
            });

            // Descriptors were not mutated by setup capture.
            Assert.Equal(Arg<int>.Equal(0), x);

            int aVal = 0, bVal = 5;
            Assert.True(calculator.Object.TryAdd(ref aVal, ref bVal, out var sum));
            Assert.Equal(5, sum);
            Assert.Equal(99, aVal);

            aVal = 1;
            bVal = 5;
            Assert.False(calculator.Object.TryAdd(ref aVal, ref bVal, out _));

            // in and ref readonly parameters.
            var matching = new Mock<IMatching>();
            Arg<int> ix = Arg<int>.Is(n => n > 0);
            Arg<int> iy = 10;
            matching.SumIn(in ix, in iy).Returns((in int a, ref readonly int b) => a + b);

            int p = 7, q = 10;
            Assert.Equal(17, matching.Object.SumIn(in p, in q));
            p = -1;
            Assert.Equal(0, matching.Object.SumIn(in p, in q));
        }

        [Fact]
        public void DeferredPropertyAndIndexerAccessorsRetainKeyDescriptorsWithoutQueue()
        {
            var calculator = new Mock<ICalculator>();

            // Creating handles does not register setups.
            var modeHandle = calculator.Mode;
            var keyHandle = calculator[Arg<string>.Is(k => k.StartsWith("a"))];
            Assert.Empty(calculator.Sdk.Setups);

            // Abandoned handle leaves nothing behind.
            _ = calculator[Arg<string>.Any];
            Assert.Empty(calculator.Sdk.Setups);

            // Key handle supports getter and multiple Set calls independently.
            var positiveSets = 0;
            var zeroSets = 0;
            keyHandle.Returns(k => k.Length);
            keyHandle.Set(Arg<int?>.Is(v => v > 0)).Callback((_, _) => positiveSets++);
            keyHandle.Set(0).Callback((_, _) => zeroSets++);

            Assert.Equal(3, calculator.Object["abc"]);
            Assert.Null(calculator.Object["xyz"]);

            calculator.Object["a1"] = 5;
            calculator.Object["a2"] = 0;
            calculator.Object["b1"] = 5;
            Assert.Equal(1, positiveSets);
            Assert.Equal(1, zeroSets);

            CalculatorMode? storedMode = null;
            modeHandle.Set(Arg<CalculatorMode>.Is(m => m == CalculatorMode.Scientific)).Callback(m => storedMode = m);
            calculator.Object.Mode = CalculatorMode.Standard;
            Assert.Null(storedMode);
            calculator.Object.Mode = CalculatorMode.Scientific;
            Assert.Equal(CalculatorMode.Scientific, storedMode);
        }

        [Fact]
        public void SetupExecutesZeroPredicatesProvidersCallbacksAndBaseMethods()
        {
            var predicateCalls = 0;
            var providerCalls = 0;
            var callbackCalls = 0;

            var calc = new Mock<TrackingCalculator> { CallBase = true };
            calc.DefaultValue.Register(() => { providerCalls++; return 123; });

            calc.Add(0, x => { predicateCalls++; return x > 0; })
                .Callback(() => callbackCalls++)
                .Returns(42);

            // A second setup and a verification must also execute zero predicates, providers, callbacks or base calls.
            calc.Add(0, x => { predicateCalls++; return x > 0; });
            Verify.NotCalled(calc).Add(0, x => { predicateCalls++; return x > 0; });

            Assert.Equal(0, predicateCalls);
            Assert.Equal(0, providerCalls);
            Assert.Equal(0, callbackCalls);
            Assert.Equal(0, calc.Object.BaseAddCalls);
            Assert.Empty(calc.Sdk.Invocations);
        }

        [Fact]
        public void IsolatedCapturePreservesOuterQueueContextAndSurvivesErrorsAndParallelism()
        {
            var calc = new Mock<ICalculator>();
            var other = new Mock<ICalculator>();

            // Nested typed capture inside an outer SetupScope with a pending queue matcher.
            using (Setup())
            {
                _ = calc.Object.Add(1, 2);
                var outerInvocation = MockContext.CurrentInvocation;
                var outerSetup = MockContext.CurrentSetup;

                // Queue a matcher for the outer scope.
                _ = Any<string>();

                // Run a typed setup on another mock (and even the same mock) — must leave outer queue and context untouched.
                other.Add(0, x => x > 0).Returns(99);
                calc.Add(5, x => x < 0).Returns(-5);

                Assert.Same(outerInvocation, MockContext.CurrentInvocation);
                Assert.Same(outerSetup, MockContext.CurrentSetup);
                var remaining = MockSetup.TakeMatchers();
                Assert.Single(remaining);
                Assert.Equal(typeof(string), remaining[0].ArgumentType);
            }

            Assert.Equal(99, other.Object.Add(0, 7));
            Assert.Equal(-5, calc.Object.Add(5, -2));

            // Abandoned setup mid-expression (argument throws before capture).
            _ = Any<int>();
            Assert.Throws<InvalidOperationException>(() => calc.Add(ThrowArg(), x => x > 0));
            Assert.Single(MockSetup.TakeMatchers());

            // Missing interception restores frame and fails cleanly.
            _ = Any<int>();
            Assert.Throws<InvalidOperationException>(() => SetupFactory.Capture<Action>(calc, () => { }));
            Assert.Single(MockSetup.TakeMatchers());

            // Wrong target inside capture does not consume frame.
            var otherCallsBefore = other.Sdk.Invocations.Count;
            Assert.Throws<InvalidOperationException>(() => SetupFactory.Capture<Action>(calc, () => other.Object.TurnOn()));
            Assert.Equal(otherCallsBefore + 1, other.Sdk.Invocations.Count);

            // Throwing inside capture restores frame in finally.
            _ = Any<int>();
            Assert.Throws<ApplicationException>(() => SetupFactory.Capture<Action>(calc, () => throw new ApplicationException("boom")));
            Assert.Single(MockSetup.TakeMatchers());

            // Missing SetupScopeBehavior at index 0 is rejected before dispatch.
            var broken = new Mock<ICalculator>();
            broken.Sdk.Behaviors.RemoveAt(0);
            Assert.Throws<InvalidOperationException>(() => broken.Add(1, 2));

            // Subsequent normal typed setups continue to work cleanly.
            calc.Add(2, 3).Returns(5);
            Assert.Equal(5, calc.Object.Add(2, 3));

            // Parallel typed setups and verifications on separate mocks across threads.
            Parallel.For(0, 32, i =>
            {
                var m = new Mock<ICalculator>();
                m.Add(i, x => x == i * 2).Returns(i * 3);
                Assert.Equal(i * 3, m.Object.Add(i, i * 2));
                Assert.Equal(0, m.Object.Add(i, i * 2 + 1));
                Verify.Called(m).Add(i, x => x == i * 2).Once();
                Verify.NotCalled(m).Add(i, x => x == i * 2 + 2);
            });
        }

        [Fact]
        public void VerifierCallsAndOccurrenceChecksDoNotRegisterVerifierSetups()
        {
            var calc = new Mock<ICalculator>();

            calc.Object.Add(0, 5);
            calc.Object.Add(0, 9);

            var calledVerifier = Verify.Called(calc);
            calledVerifier.Add(0, x => x > 0).Exactly(2);
            Assert.Empty(calledVerifier.Sdk.Setups);

            var callsVerifier = Verify.Calls(calc);
            callsVerifier.Add(0, x => x > 0).Exactly(2);
            callsVerifier.Add(0, x => x < 0).Never();
            Assert.Empty(callsVerifier.Sdk.Setups);

            var notCalledVerifier = Verify.NotCalled(calc);
            notCalledVerifier.Add(0, x => x < 0);
            Assert.Empty(notCalledVerifier.Sdk.Setups);

            Assert.Throws<VerifyException>(() => Verify.Called(calc).Add(0, x => x < 0));
            Assert.Throws<VerifyException>(() => Verify.NotCalled(calc).Add(0, x => x > 0));
            Assert.Throws<VerifyException>(() => Verify.Calls(calc).Add(0, x => x > 0).Once());
            Assert.Empty(calc.Sdk.Setups);
        }

        [Fact]
        public void BareTypedSetupSatisfiesStrictMock()
        {
            var calc = new Mock<ICalculator>(MockBehavior.Strict);

            calc.Add(0, x => x > 0);
            calc.TurnOn();

            Assert.Equal(0, calc.Object.Add(0, 5));
            calc.Object.TurnOn();
            Assert.Throws<StrictMockException>(() => calc.Object.Add(0, -1));
        }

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

        [Fact]
        public void TypedSetupPassesMemberArgumentCollection()
        {
            var invocation = InvocationWithTwoArguments();
            var query = Mock.Get(Mock.Of<IArguments>());

            query.Count(Arg<IArgumentCollection>.Equal(invocation)).Returns(args => args.Count);
            query.CountAsync(Arg<IArgumentCollection>.Equal(invocation)).Returns(args => args.Count);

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

            calculator.Store(null!, Arg<int>.Any).Callback((string name, int value) => matches++);

            calculator.Object.Store(null!, 7);
            calculator.Object.Store(null!, 1);
            calculator.Object.Store("a", 7);

            Assert.Equal(2, matches);
        }

        [Fact]
        public void LambdaSetupAmbiguousAndUnusedMatchersStillReportErrors()
        {
            var calculator = Mock.Get(Mock.Of<ICalculator>());
            var mock = new Mock<IMatching>();

            var ambiguous = Assert.Throws<AmbiguousMatcherException>(() => Setup(() => calculator.Object.Add(0, Any<int>())));
            Assert.Contains("Add(int x, int y)", ambiguous.Message);
            Assert.Contains("'x', 'y'", ambiguous.Message);
            Assert.Throws<AmbiguousMatcherException>(() => Setup(() => calculator.Object.Add(Any<int>(), 0)));
            Assert.Throws<AmbiguousMatcherException>(() => Verify.Called(() => calculator.Object.Add(0, Any<int>())));

            Assert.Throws<UnusedMatcherException>(() => Setup(() => mock.Object.Scale(Any<int>())));
            Assert.Throws<UnusedMatcherException>(() => Setup(() => { mock.Object.Scale(Any<int>()); }));
            Assert.Throws<UnusedMatcherException>(() => Verify.Called(() => mock.Object.Scale(Any<int>())));
            Assert.Throws<UnusedMatcherException>(() => Verify.NotCalled(() => mock.Object.Scale(Any<int>())));
            Assert.Throws<UnusedMatcherException>(() => Verify.Calls(() => mock.Object.Scale(Any<int>()), calls => { }));
            Assert.Throws<UnusedMatcherException>(() => Verify.Calls(() => { mock.Object.Scale(Any<int>()); }, calls => { }));
            Assert.Throws<UnusedMatcherException>(() => MockRuntime.InvocationsFor(() => mock.Object.Scale(Any<int>())));
            Assert.Throws<InvalidOperationException>(() => Setup(() => Any<int>()));

            Assert.Empty(MockSetup.TakeMatchers());
        }

        [Fact]
        public void MatcherVariableGoesToLastInvocationOfLambdaSetup()
        {
            var mock = new Mock<SetupTests.IRecursiveRoot>();
            int x = Any<int>(), y = Any<int>();

            Setup(() => mock.Object.Calculator.TryAdd(ref x, ref y, out _)).Returns(true);

            x = 2;
            y = 3;
            Assert.True(mock.Object.Calculator.TryAdd(ref x, ref y, out _));
        }

        [Fact]
        public void OutArgumentTakesNoMatcher()
        {
            var mock = new Mock<IMatching>();
            var value = "previous";

            mock.TryGet(out _, Arg<string>.Any).Returns(true);

            Assert.True(mock.Object.TryGet(out value, "key"));
        }

        [Fact]
        public void MatchesArgumentOfTypeWithNonNullDefaultValue()
        {
            var mock = new Mock<IMatching>();

            mock.Count(Arg<IEnumerable<int>>.Any).Returns(1);
            mock.Sum(Arg<int[]>.Any).Returns(2);

            Assert.Equal(1, mock.Object.Count(new[] { 1 }));
            Assert.Equal(2, mock.Object.Sum(new[] { 1 }));
        }

        [Fact]
        public void MatcherFromValueTypeMatchesNullableAndObjectParameters()
        {
            var mock = new Mock<IMatching>();

            mock.Pick(Arg<int?>.From(AnyMatcher<int>.Default)).Returns(1);
            mock.Log(Arg<object>.From(AnyMatcher<int>.Default)).Returns(2);

            Assert.Equal(1, mock.Object.Pick(5));
            Assert.Equal(1, mock.Object.Pick(0));
            Assert.Equal(0, mock.Object.Pick(null));
            Assert.Equal(2, mock.Object.Log(5));
            Assert.Equal(0, mock.Object.Log("5"));
        }

        [Fact]
        public void ReturnsFromInferredHandler()
        {
            var calculator = Mock.Get(Mock.Of<ICalculator>());

            calculator.Add(Arg<int>.Any, Arg<int>.Any).Returns((x, y) => x * y);

            Assert.Equal(6, calculator.Object.Add(2, 3));
        }

        [Fact]
        public void ReturnsFromRefOutHandler()
        {
            var calculator = Mock.Get(Mock.Of<ICalculator>());
            Arg<int> a = 0, b = 0;

            calculator.TryAdd(ref a, ref b, out _).Returns((ref x, ref y, out z) =>
            {
                z = x + y;
                return true;
            });

            int xVal = 0, yVal = 0;
            Assert.True(calculator.Object.TryAdd(ref xVal, ref yVal, out var result));
            Assert.Equal(0, result);
        }

        [Fact]
        public void ReturnsFromRefOutHandlerWithMatchers()
        {
            var calculator = Mock.Get(Mock.Of<ICalculator>());
            Arg<int> a = Arg<int>.Any, b = Arg<int>.Any;

            calculator.TryAdd(ref a, ref b, out _).Returns((ref x, ref y, out z) =>
            {
                z = x + y;
                x = 0;
                return true;
            });

            int xVal = 2, yVal = 3;
            Assert.True(calculator.Object.TryAdd(ref xVal, ref yVal, out var result));
            Assert.Equal(5, result);
            Assert.Equal(0, xVal);
        }

        [Fact]
        public void CallbackReceivesArguments()
        {
            var calculator = Mock.Get(Mock.Of<ICalculator>());
            string? name = null;
            var value = 0;

            calculator.Store(Arg<string>.Any, Arg<int>.Any).Callback((n, v) => (name, value) = (n, v));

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

            calculator.Mode.Set(Arg<CalculatorMode>.Any).Callback(value => mode = value);

            calculator.Object.Mode = CalculatorMode.Scientific;

            Assert.Equal(CalculatorMode.Scientific, mode);
        }

        [Fact]
        public void IndexerReturnsValue()
        {
            var calculator = Mock.Get(Mock.Of<ICalculator>());

            calculator["x"].Returns(10);
            calculator[Arg<string>.Is(x => x.StartsWith("a"))].Returns(key => key.Length);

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

            calculator.TurnedOn.Raise();
            Assert.Same(calculator.Object, sender);

            calculator.TurnedOn.Raise(this, EventArgs.Empty);
            Assert.Same(this, sender);
        }

        [Fact]
        public void RaisesCustomEvents()
        {
            var notify = Mock.Get(Mock.Of<INotifyPropertyChanged>());
            string? property = null;
            notify.Object.PropertyChanged += (s, e) => property = e.PropertyName;

            notify.PropertyChanged.Raise(new PropertyChangedEventArgs("Mode"));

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
            Verify.Called(calculator).Add(2, y => y > 0).Exactly(2);
            Verify.Called(calculator).Mode.Set(CalculatorMode.Scientific);
            Verify.NotCalled(calculator).TurnOn();
            Verify.NotCalled(calculator).Mode.Get();

            Assert.Throws<VerifyException>(() => Verify.Called(calculator).TurnOn());
            Assert.Throws<VerifyException>(() => Verify.Called(calculator).Add(2, 3).Once());
            Assert.Throws<VerifyException>(() => Verify.NotCalled(calculator).Add(Arg<int>.Any, Arg<int>.Any));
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

            var setup = calculator.Add(Arg<int>.Any, i => i > 5).Sdk;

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

            Assert.Equal(2, calculator.Sdk.Invocations.Count(calculator.Store("a", Arg<int>.Any).Sdk.AppliesTo));
        }

        static Arg<int> ThrowArg() => throw new InvalidOperationException("argument failed");

        static IArgumentCollection InvocationWithTwoArguments()
        {
            var calculator = Mock.Get(Mock.Of<ICalculator>());
            IArgumentCollection? invocation = null;
            Setup(() => calculator.Object.Add(2, 3)).Callback(args => invocation = args);
            calculator.Object.Add(2, 3);
            return invocation!;
        }

        static IMethodInvocation Invocation(IMock<ICalculator> mock, Action<ICalculator> action)
        {
            action(mock.Object);
            return mock.Sdk.Invocations.Last();
        }
    }
}
