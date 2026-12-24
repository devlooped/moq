using System;
using System.Collections.Generic;
using Moq.Sdk;
using Xunit;
using static Moq.Syntax;

namespace Moq.Extensions.Tests
{
    public interface IConnection
    {
        string Status();
        int Score(int input);
        bool Connect();
        void Disconnect();
        void Ping();
        int Step();
        string Label { get; set; }
        event EventHandler? Started;
    }

    public class StateMachineTests
    {
        [Fact]
        public void SetStateAndGetStateRoundTripAndClear()
        {
            var mock = new Mock<IConnection>();

            Assert.Null(mock.GetState());

            mock.SetState("Disconnected");
            Assert.Equal("Disconnected", mock.GetState());

            mock.SetState("Connected");
            Assert.Equal("Connected", mock.GetState());

            mock.SetState(null);
            Assert.Null(mock.GetState());
        }

        [Fact]
        public void InStateAllowsDistinctSetupsForSameMemberAndArguments()
        {
            var mock = new Mock<IConnection>();

            mock.InState("Disconnected", m =>
            {
                m.Status().Returns("offline");
                m.Score(1).Returns(0);
                m.Label = "closed";
            });

            mock.InState("Connected", m =>
            {
                m.Status().Returns("online");
                m.Score(1).Returns(100);
                m.Label = "open";
            });

            Assert.Null(mock.Object.Status());
            Assert.Equal(0, mock.Object.Score(1));
            Assert.Null(mock.Object.Label);

            mock.SetState("Disconnected");
            Assert.Equal("offline", mock.Object.Status());
            Assert.Equal(0, mock.Object.Score(1));
            Assert.Equal("closed", mock.Object.Label);

            mock.SetState("Connected");
            Assert.Equal("online", mock.Object.Status());
            Assert.Equal(100, mock.Object.Score(1));
            Assert.Equal("open", mock.Object.Label);

            mock.SetState("Disconnected");
            Assert.Equal("offline", mock.Object.Status());
            Assert.Equal(0, mock.Object.Score(1));
            Assert.Equal("closed", mock.Object.Label);
        }

        [Fact]
        public void WhenStateWorksOnReturningVoidUntypedAndLambdaSetups()
        {
            var mock = new Mock<IConnection>();
            var pingCount = 0;

            mock.Status().WhenState("Disconnected").Returns("offline");
            mock.Status().WhenState("Connected").Returns("online");

            mock.Ping().WhenState("Connected").Callback(() => pingCount++);

            Setup(() => mock.Object.Score(1)).WhenState("Connected").Returns(42);
            Setup(() => mock.Object.Score(1)).WhenState("Disconnected").Returns(-1);

            ISetup untyped = mock.Disconnect();
            var disconnected = 0;
            untyped.WhenState("Connected").Callback(() => disconnected++);

            mock.SetState("Disconnected");
            Assert.Equal("offline", mock.Object.Status());
            Assert.Equal(-1, mock.Object.Score(1));
            mock.Object.Ping();
            mock.Object.Disconnect();
            Assert.Equal(0, pingCount);
            Assert.Equal(0, disconnected);

            mock.SetState("Connected");
            Assert.Equal("online", mock.Object.Status());
            Assert.Equal(42, mock.Object.Score(1));
            mock.Object.Ping();
            mock.Object.Disconnect();
            Assert.Equal(1, pingCount);
            Assert.Equal(1, disconnected);
        }

        [Fact]
        public void WhenStatePreservesExistingUnconditionedFallback()
        {
            var mock = new Mock<IConnection>();

            mock.Status().Returns("default");
            mock.Status().WhenState("Connected").Returns("online");

            Assert.Equal("default", mock.Object.Status());

            mock.SetState("Connected");
            Assert.Equal("online", mock.Object.Status());

            mock.SetState("Other");
            Assert.Equal("default", mock.Object.Status());
        }

        [Fact]
        public void WhenStateCalledAfterReturnsMovesConfiguredBehavior()
        {
            var mock = new Mock<IConnection>();

            mock.Status().Returns("online").WhenState("Connected");

            Assert.Null(mock.Object.Status());

            mock.SetState("Connected");
            Assert.Equal("online", mock.Object.Status());
        }

        [Fact]
        public void TransitionsToUpdatesAndClearsStateOnSuccess()
        {
            var mock = new Mock<IConnection>();
            mock.SetState("Disconnected");

            mock.InState("Disconnected", m =>
            {
                m.Status().Returns("offline");
                m.Connect().Returns(true).TransitionsTo("Connected");
            });

            mock.InState("Connected", m =>
            {
                m.Status().Returns("online");
                m.Disconnect().TransitionsTo(null);
            });

            Assert.Equal("offline", mock.Object.Status());
            Assert.True(mock.Object.Connect());
            Assert.Equal("Connected", mock.GetState());
            Assert.Equal("online", mock.Object.Status());

            mock.Object.Disconnect();
            Assert.Null(mock.GetState());
            Assert.Null(mock.Object.Status());
        }

        [Fact]
        public void TransitionsToDoesNotTransitionWhenSetupThrows()
        {
            var mock = new Mock<IConnection>();
            mock.SetState("Disconnected");

            mock.Connect().Throws<InvalidOperationException>().TransitionsTo("Connected");
            mock.Ping().TransitionsTo("Connected").Throws<InvalidOperationException>();

            Assert.Throws<InvalidOperationException>(() => mock.Object.Connect());
            Assert.Equal("Disconnected", mock.GetState());

            Assert.Throws<InvalidOperationException>(() => mock.Object.Ping());
            Assert.Equal("Disconnected", mock.GetState());
        }

        [Fact]
        public void TransitionsToWorksPerStepInsideThenChains()
        {
            var mock = new Mock<IConnection>();
            mock.SetState("Cold");

            mock.Step()
                .Returns(1).TransitionsTo("Warm")
                .Then()
                .Returns(2).TransitionsTo("Hot")
                .Then()
                .Throws<InvalidOperationException>().TransitionsTo("Overheated");

            Assert.Equal(1, mock.Object.Step());
            Assert.Equal("Warm", mock.GetState());

            Assert.Equal(2, mock.Object.Step());
            Assert.Equal("Hot", mock.GetState());

            Assert.Throws<InvalidOperationException>(() => mock.Object.Step());
            Assert.Equal("Hot", mock.GetState());
        }

        [Fact]
        public void TransitionsToComposesWithRaisesInRegistrationOrder()
        {
            var mock = new Mock<IConnection>();
            var observedStates = new List<string?>();

            mock.Object.Started += (_, _) => observedStates.Add(mock.GetState());

            mock.SetState("Disconnected");
            mock.Connect()
                .Returns(true)
                .TransitionsTo("Connected")
                .Raises(mock.Started);

            Assert.True(mock.Object.Connect());
            Assert.Equal("Connected", mock.GetState());
            Assert.Equal(new string?[] { "Connected" }, observedStates);

            observedStates.Clear();
            mock.SetState("Disconnected");
            mock.Ping()
                .Raises(mock.Started)
                .TransitionsTo("Connected");

            mock.Object.Ping();
            Assert.Equal("Connected", mock.GetState());
            Assert.Equal(new string?[] { "Disconnected" }, observedStates);
        }

        [Fact]
        public void ResetIntegrationPreservesOrClearsStateAccordingToFlags()
        {
            var mock = new Mock<IConnection>();
            mock.SetState("Connected");
            mock.InState("Connected", m => m.Status().Returns("online"));

            Assert.Equal("online", mock.Object.Status());

            mock.Reset(Reset.Calls);
            Assert.Equal("Connected", mock.GetState());
            Assert.Equal("online", mock.Object.Status());

            mock.Reset(Reset.Setups);
            Assert.Equal("Connected", mock.GetState());
            Assert.Null(mock.Object.Status());

            mock.Reset(Reset.State);
            Assert.Null(mock.GetState());

            mock.SetState("Connected");
            mock.Reset(Reset.All);
            Assert.Null(mock.GetState());
        }

        [Fact]
        public void NestedInStateRestoresOuterStateEvenOnException()
        {
            var mock = new Mock<IConnection>();

            mock.InState("Outer", m =>
            {
                m.Status().Returns("outer");

                m.InState("Inner", inner =>
                {
                    inner.Status().Returns("inner");
                });

                // Outer state must still be active after inner completes.
                m.Score(1).Returns(10);

                Assert.Throws<InvalidOperationException>(() =>
                    m.InState("Throwing", inner =>
                    {
                        inner.Score(2).Returns(20);
                        throw new InvalidOperationException("boom");
                    }));

                // Outer state must still be active even after inner throws.
                m.Score(2).Returns(200);
            });

            // Unconditioned setup after InState completes must not inherit Outer.
            mock.Score(3).Returns(300);

            Assert.Equal(300, mock.Object.Score(3));
            Assert.Null(mock.Object.Status());

            mock.SetState("Outer");
            Assert.Equal("outer", mock.Object.Status());
            Assert.Equal(10, mock.Object.Score(1));
            Assert.Equal(200, mock.Object.Score(2));

            mock.SetState("Inner");
            Assert.Equal("inner", mock.Object.Status());
            Assert.Equal(0, mock.Object.Score(1));

            mock.SetState("Throwing");
            Assert.Equal(20, mock.Object.Score(2));
        }

        [Fact]
        public void StrictMockRejectsUnmatchedStateAndAcceptsMatchedState()
        {
            var mock = new Mock<IConnection>(MockBehavior.Strict);
            mock.InState("Connected", m => m.Status().Returns("online"));

            Assert.Throws<StrictMockException>(() => mock.Object.Status());

            mock.SetState("Connected");
            Assert.Equal("online", mock.Object.Status());
        }

        [Fact]
        public void NullArgumentGuardsThrowArgumentNullException()
        {
            IMock nullMock = null!;
            IMock<IConnection> nullTypedMock = null!;
            var mock = new Mock<IConnection>();
            ISetup<Func<string>, string> nullReturnSetup = null!;
            ISetup<Action> nullVoidSetup = null!;
            ISetup nullUntypedSetup = null!;

            Assert.Throws<ArgumentNullException>("mock", () => nullMock.SetState("A"));
            Assert.Throws<ArgumentNullException>("mock", () => nullMock.GetState());
            Assert.Throws<ArgumentNullException>("mock", () => nullTypedMock.InState("A", _ => { }));
            Assert.Throws<ArgumentNullException>("state", () => mock.InState(null!, _ => { }));
            Assert.Throws<ArgumentNullException>("configure", () => mock.InState("A", null!));

            Assert.Throws<ArgumentNullException>("setup", () => nullReturnSetup.WhenState("A"));
            Assert.Throws<ArgumentNullException>("state", () => mock.Status().WhenState(null!));
            Assert.Throws<ArgumentNullException>("setup", () => nullVoidSetup.WhenState("A"));
            Assert.Throws<ArgumentNullException>("state", () => mock.Ping().WhenState(null!));
            Assert.Throws<ArgumentNullException>("setup", () => nullUntypedSetup.WhenState("A"));
            Assert.Throws<ArgumentNullException>("state", () => ((ISetup)mock.Ping()).WhenState(null!));

            Assert.Throws<ArgumentNullException>("setup", () => nullReturnSetup.TransitionsTo("A"));

            Assert.Throws<ArgumentNullException>("runtime", () => SetupFactory.BeginCondition(null!, new DummyCondition()));
            Assert.Throws<ArgumentNullException>("condition", () => SetupFactory.BeginCondition(mock.Sdk, null!));
            Assert.Throws<ArgumentNullException>("setup", () => SetupFactory.AddPostBehavior(null!, new DummyBehavior()));
            Assert.Throws<ArgumentNullException>("behavior", () => SetupFactory.AddPostBehavior(mock.Ping(), null!));
            Assert.Throws<ArgumentNullException>("setup", () => SetupFactory.WithCondition(nullReturnSetup, new DummyCondition()));
            Assert.Throws<ArgumentNullException>("condition", () => SetupFactory.WithCondition(mock.Status(), null!));
            Assert.Throws<ArgumentNullException>("setup", () => SetupFactory.WithCondition(nullVoidSetup, new DummyCondition()));
            Assert.Throws<ArgumentNullException>("condition", () => SetupFactory.WithCondition(mock.Ping(), null!));
            Assert.Throws<ArgumentNullException>("setup", () => SetupFactory.WithCondition(nullUntypedSetup, new DummyCondition()));
            Assert.Throws<ArgumentNullException>("condition", () => SetupFactory.WithCondition((ISetup)mock.Ping(), null!));
        }

        sealed class DummyCondition : ISetupCondition
        {
            public bool AppliesTo(IMockRuntime runtime, Stunts.IMethodInvocation invocation) => true;
            public bool Equals(ISetupCondition? other) => other is DummyCondition;
        }

        sealed class DummyBehavior : IMockBehavior
        {
            public Stunts.IMethodReturn Execute(IMockRuntime mock, Stunts.IMethodInvocation invocation, GetNextMockBehavior next)
                => next().Invoke(mock, invocation, next);
        }
    }
}
