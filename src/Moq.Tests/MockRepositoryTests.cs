using System;
using System.Collections.Generic;
using Moq.Sdk;
using Sample;
using Stunts;
using Xunit;

namespace Moq.Tests
{
    public class MockRepositoryTests
    {
        public interface IFirstExtra
        {
            string First();
        }

        public interface ISecondExtra
        {
            int Second();
        }

        public interface IThirdExtra
        {
            bool Third();
        }

        public class ServiceWithArgs
        {
            public ServiceWithArgs(string name) => Name = name;

            public virtual string Name { get; }
        }

        [Fact]
        public void DefaultBehaviorIsLooseAndStrictRepositoryCreatesStrictMocks()
        {
            var defaultRepo = new MockRepository();
            Assert.Equal(MockBehavior.Default, defaultRepo.Behavior);
            Assert.Equal(MockBehavior.Loose, defaultRepo.Behavior);

            var loose = defaultRepo.Of<ICalculator>();
            Assert.Equal(MockBehavior.Loose, loose.Behavior);
            Assert.Equal(0, loose.Object.Add(1, 2));

            var strictRepo = new MockRepository(MockBehavior.Strict);
            Assert.Equal(MockBehavior.Strict, strictRepo.Behavior);

            var strict = strictRepo.Of<ICalculator>();
            Assert.Equal(MockBehavior.Strict, strict.Behavior);
            Assert.Throws<StrictMockException>(() => strict.Object.Add(1, 2));

            var overridden = strictRepo.Of<ICalculator>(MockBehavior.Loose);
            Assert.Equal(MockBehavior.Loose, overridden.Behavior);
            Assert.Equal(0, overridden.Object.Add(1, 2));
        }

        [Fact]
        public void OfCopiesDefaultsAtCreationAndSharesTheProvider()
        {
            var repo = new MockRepository();
            Assert.False(repo.CallBase);
            Assert.NotSame(new MockRepository().DefaultValue, repo.DefaultValue);
            Assert.Throws<ArgumentNullException>("value", () => repo.DefaultValue = null!);

            var defaults = repo.DefaultValue;
            var first = repo.Of<ICalculator>();
            repo.CallBase = true;
            repo.DefaultValue = new DefaultValueProvider();
            var second = repo.Of<ServiceWithArgs>("base");
            repo.CallBase = false;

            defaults.Register(() => 42);
            Assert.False(first.CallBase);
            Assert.Same(defaults, first.DefaultValue);
            Assert.Equal(42, first.Object.Add(1, 2));
            Assert.True(second.CallBase);
            Assert.Same(repo.DefaultValue, second.DefaultValue);
            Assert.Equal("base", second.Object.Name);
        }

        [Fact]
        public void InlineConfigurationCanOverrideRepositoryDefaultsBeforeTracking()
        {
            var repo = new MockRepository(MockBehavior.Strict) { CallBase = true };
            var replacement = new DefaultValueProvider();
            replacement.Register(() => 42);

            var calc = repo.Of<ICalculator>(m =>
            {
                Assert.Empty(repo.Mocks);
                Assert.True(m.CallBase);
                Assert.Same(repo.DefaultValue, m.DefaultValue);
                m.CallBase = false;
                m.DefaultValue = replacement;
            }, MockBehavior.Loose);

            Assert.Equal(42, calc.Add(1, 2));
            Assert.Same(replacement, Assert.Single(repo.Mocks).DefaultValue);
            Assert.True(repo.CallBase);
            Assert.NotSame(replacement, repo.DefaultValue);
        }

        [Fact]
        public void InlineConfigurationTracksTheConfiguredMockAndUsesRepositoryBehavior()
        {
            var repo = new MockRepository(MockBehavior.Strict);
            var calls = 0;
            IMock<ICalculator>? configured = null;

            ICalculator calc = repo.Of<ICalculator>(m =>
            {
                calls++;
                configured = m;
                m.Add(2, 3).Returns(5);
            });

            Assert.Equal(1, calls);
            Assert.Same(configured, Assert.Single(repo.Mocks));
            Assert.Throws<AggregateException>(() => repo.VerifyAll());
            Assert.Equal(5, calc.Add(2, 3));
            repo.VerifyAll();
            Assert.Throws<StrictMockException>(() => calc.TurnOn());

            var loose = repo.Of<ICalculator>(m => m.Add(2, 3).Returns(5), MockBehavior.Loose);
            Assert.Equal(0, loose.Add(1, 2));
            Assert.Equal(5, loose.Add(2, 3));
            Assert.Equal(2, repo.Mocks.Count);
        }

        [Fact]
        public void FailedInlineConfigurationLeavesRepositoryEmpty()
        {
            var repo = new MockRepository();
            var failure = new InvalidOperationException();

            Assert.Throws<ArgumentNullException>("configure", () => repo.Of<ICalculator>(configure: null!));
            Assert.Same(failure, Assert.Throws<InvalidOperationException>(() =>
                repo.Of<ICalculator>(_ => throw failure)));
            Assert.Empty(repo.Mocks);
        }

        [Fact]
        public void MultiInterfaceOverloadsAndConstructorArgsCreateAndTrackMocks()
        {
            var repo = new MockRepository(MockBehavior.Strict) { CallBase = true };

            var oneExtra = repo.Of<ICalculator, IFirstExtra>();
            Assert.Equal(MockBehavior.Strict, oneExtra.Behavior);
            Assert.IsAssignableFrom<IFirstExtra>(oneExtra.Object);

            var oneExtraLoose = repo.Of<ICalculator, IFirstExtra>(MockBehavior.Loose);
            Assert.Equal(MockBehavior.Loose, oneExtraLoose.Behavior);
            Assert.IsAssignableFrom<IFirstExtra>(oneExtraLoose.Object);

            var twoExtra = repo.Of<ICalculator, IFirstExtra, ISecondExtra>();
            Assert.Equal(MockBehavior.Strict, twoExtra.Behavior);
            Assert.IsAssignableFrom<IFirstExtra>(twoExtra.Object);
            Assert.IsAssignableFrom<ISecondExtra>(twoExtra.Object);

            var twoExtraLoose = repo.Of<ICalculator, IFirstExtra, ISecondExtra>(MockBehavior.Loose);
            Assert.Equal(MockBehavior.Loose, twoExtraLoose.Behavior);
            Assert.IsAssignableFrom<IFirstExtra>(twoExtraLoose.Object);
            Assert.IsAssignableFrom<ISecondExtra>(twoExtraLoose.Object);

            var threeExtra = repo.Of<ICalculator, IFirstExtra, ISecondExtra, IThirdExtra>();
            Assert.Equal(MockBehavior.Strict, threeExtra.Behavior);
            Assert.IsAssignableFrom<IFirstExtra>(threeExtra.Object);
            Assert.IsAssignableFrom<ISecondExtra>(threeExtra.Object);
            Assert.IsAssignableFrom<IThirdExtra>(threeExtra.Object);

            var threeExtraLoose = repo.Of<ICalculator, IFirstExtra, ISecondExtra, IThirdExtra>(MockBehavior.Loose);
            Assert.Equal(MockBehavior.Loose, threeExtraLoose.Behavior);
            Assert.IsAssignableFrom<IFirstExtra>(threeExtraLoose.Object);
            Assert.IsAssignableFrom<ISecondExtra>(threeExtraLoose.Object);
            Assert.IsAssignableFrom<IThirdExtra>(threeExtraLoose.Object);

            var withArgs = repo.Of<ServiceWithArgs>(MockBehavior.Loose, "alpha");
            Assert.Equal("alpha", withArgs.Object.Name);

            Assert.Equal(7, repo.Mocks.Count);
            Assert.All(repo.Mocks, mock =>
            {
                Assert.True(mock.CallBase);
                Assert.Same(repo.DefaultValue, mock.DefaultValue);
            });
        }

        [Fact]
        public void WrapForwardsOverridesAndTracksMocks()
        {
            var repo = new MockRepository();
            var real = new Calculator();

            var wrapped = repo.Wrap<ICalculator>(real);
            wrapped.Add(2, 2).Returns(5);

            Assert.Single(repo.Mocks);
            Assert.Same(wrapped, repo.Mocks[0]);
            Assert.Same(real, wrapped.GetTarget());
            Assert.Equal(5, wrapped.Object.Add(2, 2));
            Assert.Equal(7, wrapped.Object.Add(3, 4));

            var strictWrapped = repo.Wrap<ICalculator>(MockBehavior.Strict, real);
            Assert.Equal(MockBehavior.Strict, strictWrapped.Behavior);
            Assert.Throws<StrictMockException>(() => strictWrapped.Object.Add(1, 2));
            Assert.Equal(2, repo.Mocks.Count);

            Assert.Throws<ArgumentNullException>(() => repo.Wrap<ICalculator>(null!));
            Assert.Equal(2, repo.Mocks.Count);
        }

        [Fact]
        public void TrackAddsDeduplicatesValidatesAndSnapshots()
        {
            var repo = new MockRepository();
            Assert.Throws<ArgumentNullException>(() => repo.Track(null!));

            var existing = new Mock<ICalculator>();
            repo.Track(existing);
            repo.Track(existing);

            var snapshot = repo.Mocks;
            Assert.Single(snapshot);
            Assert.Same(existing, snapshot[0]);

            var second = repo.Of<ICalculator>();
            Assert.Single(snapshot);
            Assert.Equal(2, repo.Mocks.Count);
            Assert.Same(second, repo.Mocks[1]);
        }

        [Fact]
        public void VerifyAllPassesWhenExercisedAndAggregatesMultipleFailures()
        {
            var repo = new MockRepository();
            var first = repo.Of<ICalculator>();
            var second = repo.Of<ICalculator>();
            var external = new Mock<ICalculator>();
            repo.Track(external);

            first.Add(1, 2).Returns(3);
            second.Add(2, 3).Returns(5);
            external.Add(3, 4).Returns(7);

            // None exercised -> all 3 fail and are collected into one AggregateException.
            var ex = Assert.Throws<AggregateException>(() => repo.VerifyAll());
            Assert.Equal(3, ex.InnerExceptions.Count);
            Assert.All(ex.InnerExceptions, inner => Assert.IsType<VerifyException>(inner));

            // Exercise one -> 2 failures remain.
            Assert.Equal(3, first.Object.Add(1, 2));
            var partial = Assert.Throws<AggregateException>(() => repo.VerifyAll());
            Assert.Equal(2, partial.InnerExceptions.Count);

            // Exercise remaining -> passes cleanly.
            Assert.Equal(5, second.Object.Add(2, 3));
            Assert.Equal(7, external.Object.Add(3, 4));
            repo.VerifyAll();
        }

        [Fact]
        public void VerifyNoOtherCallsPassesWhenVerifiedAndAggregatesMultipleFailures()
        {
            var repo = new MockRepository();
            var first = repo.Of<ICalculator>();
            var second = repo.Of<ICalculator>();

            first.Object.Add(1, 2);
            second.Object.Add(3, 4);

            // Both have unverified calls -> collected into one AggregateException.
            var ex = Assert.Throws<AggregateException>(() => repo.VerifyNoOtherCalls());
            Assert.Equal(2, ex.InnerExceptions.Count);
            Assert.All(ex.InnerExceptions, inner => Assert.IsType<VerifyException>(inner));

            // Verify first only -> 1 failure remains.
            first.Verify.Add(1, 2).Once();
            var partial = Assert.Throws<AggregateException>(() => repo.VerifyNoOtherCalls());
            Assert.Single(partial.InnerExceptions);
            Assert.IsType<VerifyException>(partial.InnerExceptions[0]);

            // Verify second -> passes cleanly.
            second.Verify.Add(3, 4).Once();
            repo.VerifyNoOtherCalls();
        }

        [Fact]
        public void ResetSupportsCallsSetupsStateAndAllAcrossTrackedMocks()
        {
            var repo = new MockRepository();
            var first = repo.Of<ICalculator>();
            var second = repo.Of<ICalculator>();

            first.Add(1, 2).Returns(3);
            second.Add(2, 3).Returns(5);
            first.Object.Mode = CalculatorMode.Scientific;
            second.Object.Mode = CalculatorMode.Scientific;
            first.Sdk.State.Set("tag", "one");
            second.Sdk.State.Set("tag", "two");

            Assert.Equal(3, first.Object.Add(1, 2));
            Assert.Equal(5, second.Object.Add(2, 3));
            first.Verify.Add(1, 2).Once();
            second.Verify.Add(2, 3).Once();

            // Default Reset() resets calls only.
            repo.Reset();
            first.Verify.Add(1, 2).Never();
            second.Verify.Add(2, 3).Never();
            Assert.Equal(3, first.Object.Add(1, 2));
            Assert.Equal(5, second.Object.Add(2, 3));
            Assert.Equal(CalculatorMode.Scientific, first.Object.Mode);
            Assert.True(first.Sdk.State.TryGetValue<string>("tag", out _));
            Assert.True(second.Sdk.State.TryGetValue<string>("tag", out _));

            // Reset.State clears custom state only.
            repo.Reset(Reset.State);
            Assert.False(first.Sdk.State.TryGetValue<string>("tag", out _));
            Assert.False(second.Sdk.State.TryGetValue<string>("tag", out _));
            Assert.Equal(3, first.Object.Add(1, 2));
            Assert.Equal(5, second.Object.Add(2, 3));

            // Reset.Setups clears setups and stub properties, preserving calls.
            repo.Reset(Reset.Setups);
            first.Verify.Add(1, 2).Exactly(2);
            second.Verify.Add(2, 3).Exactly(2);
            Assert.Equal(0, first.Object.Add(1, 2));
            Assert.Equal(0, second.Object.Add(2, 3));
            Assert.Equal(default, first.Object.Mode);
            Assert.Equal(default, second.Object.Mode);

            // Reset.All clears calls, setups, and state.
            first.Add(4, 5).Returns(9);
            second.Add(5, 6).Returns(11);
            first.Sdk.State.Set("tag", "again");
            Assert.Equal(9, first.Object.Add(4, 5));
            Assert.Equal(11, second.Object.Add(5, 6));

            repo.Reset(Reset.All);
            first.Verify.Add(4, 5).Never();
            second.Verify.Add(5, 6).Never();
            Assert.Equal(0, first.Object.Add(4, 5));
            Assert.Equal(0, second.Object.Add(5, 6));
            Assert.False(first.Sdk.State.TryGetValue<string>("tag", out _));
        }
    }
}
