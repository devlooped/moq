using System;
using System.Collections.Generic;
using System.ComponentModel;
using Moq.Sdk;
using Stunts;
using Xunit;
using static Moq.Syntax;

namespace Moq.Tests
{
    public delegate void CustomProgressHandler(int percent, string message);
    public delegate void CustomSenderHandler(object? sender, int value);
    public delegate void FiveParamHandler(int a, int b, int c, int d, int e);

    public interface IEventService : INotifyPropertyChanged
    {
        event EventHandler? Started;
        event EventHandler<int>? Completed;
        event CustomSenderHandler? CustomSender;
        event Action? Pinged;
        event Action<string>? Logged;
        event CustomProgressHandler? Progressed;
        event Action<int, string, bool>? Tripled;
        event Action<int, string, bool, double>? Quadrupled;
        event FiveParamHandler? ManyArgs;

        void Start();
        void Log(string message);
        void Notify2(int a, string b);
        void Notify3(int a, string b, bool c);
        void Notify4(int a, string b, bool c, double d);

        int Compute1(int a);
        int Compute2(int a, int b);
        int Compute3(int a, int b, int c);
        int Compute4(int a, int b, int c, int d);
    }

    public interface ICollidingEvents
    {
        event EventHandler? Once;
        event EventHandler? Object;
        event EventHandler? Raises;
    }

    public interface IEventParent
    {
        ICollidingEvents Child { get; }
    }

    public class EventTests
    {
        [Fact]
        public void VerificationCountsAccessorCallsIndependentlyOfSubscriberState()
        {
            var mock = new Mock<IEventService>();
            EventHandler first = (_, _) => { };
            EventHandler second = (_, _) => { };
            var changed = mock.Verify.Started;
            changed.Add().Never();
            changed.Remove().Never();

            mock.Object.Started += first;
            mock.Object.Started += first;
            mock.Object.Started += second;
            mock.Object.Started -= first;
            mock.Object.Started -= second;
            mock.Object.Started -= second;
            mock.Object.Started += null;
            mock.Object.Started -= null;

            changed.Add().Exactly(4);
            changed.Add(first).Occurs(Times.Exactly(2));
            changed.Add(Arg<EventHandler?>.Is(h => h == second)).Once();
            changed.Remove(Arg.IsSameAs(first)).Once();
            changed.Remove(second).Between(2, 3);
            changed.Add(Arg.IsNull()).Once();
            changed.Remove(Arg<EventHandler?>.Equal(null)).Once();
            changed.Remove().AtLeast(4);
            mock.Verify.Completed.Add().Never();
            Assert.Equal("cleanup", Assert.Throws<VerifyException>(() => changed.Remove().Once("cleanup")).Message);
            Assert.Contains("Started.Add", Assert.Throws<VerifyException>(() => changed.Add().Never()).Message);
            Assert.Equal(1, mock.Started.Subscribers);
            Assert.Equal(8, mock.Sdk.Invocations.Count);
        }

        [Fact]
        public void EventVerificationParticipatesInOrderAndAudit()
        {
            var mock = new Mock<IEventService>();
            static void Handler() { }
            mock.Object.Pinged += Handler;
            mock.Object.Start();
            mock.Object.Pinged -= Handler;

            Assert.Throws<VerifyException>(() => Verify.InOrder(() =>
            {
                mock.Verify.Pinged.Remove().Once();
                mock.Verify.Pinged.Add().Once();
            }));
            Verify.InOrder(() =>
            {
                mock.Verify.Pinged.Add(Handler).Once();
                mock.Verify.Start().Once();
                mock.Verify.Pinged.Remove(Handler).Once();
            });
            mock.VerifyNoOtherCalls();
        }

        [Fact]
        public void TypedHooksReceiveTheActualDelegateInRegistrationOrder()
        {
            var mock = new Mock<IEventService>();
            var calls = new List<string>();
            CustomProgressHandler handler = (_, message) => calls.Add(message);
            mock.Progressed.OnSubscribe(() => calls.Add("before"))
                .OnSubscribe<CustomProgressHandler>(h => h(1, "added"))
                .OnSubscribe(() => calls.Add("after"))
                .OnUnsubscribe((CustomProgressHandler h) =>
                {
                    Assert.Same(handler, h);
                    h(2, "removed");
                });

            mock.Object.Progressed -= handler;
            mock.Object.Progressed += handler;
            mock.Object.Progressed -= handler;
            mock.Verify.Progressed.Add(handler).Once();
            mock.Verify.Progressed.Remove(handler).Exactly(2);
            Assert.Equal(new[] { "before", "added", "after", "removed" }, calls);
        }

        [Fact]
        public void HookExceptionsPropagateAfterSubscriptionChanges()
        {
            var mock = new Mock<IEventService>();
            var error = new InvalidOperationException();
            EventHandler<int> handler = (_, _) => { };
            mock.Completed.OnSubscribe<EventHandler<int>>(h => throw error)
                .OnUnsubscribe<EventHandler<int>>(h => throw error);

            Assert.Same(error, Assert.Throws<InvalidOperationException>(() => mock.Object.Completed += handler));
            Assert.Equal(1, mock.Completed.Subscribers);
            Assert.Same(error, Assert.Throws<InvalidOperationException>(() => mock.Object.Completed -= handler));
            Assert.Equal(0, mock.Completed.Subscribers);
            mock.Verify.Completed.Add(handler).Once();
            mock.Verify.Completed.Remove(handler).Once();
            Assert.Throws<ArgumentNullException>(() => mock.Completed.OnSubscribe<EventHandler<int>>(null!));
            Assert.Throws<ArgumentNullException>(() => mock.Completed.OnUnsubscribe<EventHandler<int>>(null!));
        }

        [Fact]
        public void QualifiedEventsWorkOnRecordedChildren()
        {
            var parent = new Mock<IEventParent>();
            ICollidingEvents.OnceEvent(parent.Verify.Child).Add().Never();
            Assert.Empty(parent.Sdk.Invocations);
            EventHandler handler = (_, _) => { };
            ICollidingEvents.OnceEvent(parent.Child).OnSubscribe<EventHandler>(h => Assert.Same(handler, h));
            parent.Object.Child.Once += handler;
            parent.Object.Child.Object -= handler;
            ICollidingEvents.OnceEvent(parent.Verify.Child).Add(handler).Once();
            ICollidingEvents.ObjectEvent(parent.Verify.Child).Remove(handler).Once();
            parent.VerifyNoOtherCalls();
        }

        [Fact]
        public void SubscriptionInspectionAndHooks()
        {
            var mock = new Mock<IEventService>();
            var events = new List<string>();

            Assert.Equal(0, mock.Started.Subscribers);
            Assert.False(mock.Started.WasSubscribed);

            mock.Started
                .OnSubscribe(() => events.Add("sub"))
                .OnUnsubscribe(() => events.Add("unsub"));

            EventHandler h1 = (_, _) => { };
            EventHandler h2 = (_, _) => { };

            // Removing non-existent handler does not fire OnUnsubscribe or decrement below 0.
            mock.Object.Started -= h1;
            Assert.Equal(0, mock.Started.Subscribers);
            Assert.False(mock.Started.WasSubscribed);
            Assert.Empty(events);

            mock.Object.Started += h1;
            Assert.Equal(1, mock.Started.Subscribers);
            Assert.True(mock.Started.WasSubscribed);

            mock.Object.Started += h2;
            Assert.Equal(2, mock.Started.Subscribers);

            mock.Object.Started -= h1;
            Assert.Equal(1, mock.Started.Subscribers);

            // Removing h1 again does nothing.
            mock.Object.Started -= h1;
            Assert.Equal(1, mock.Started.Subscribers);

            mock.Object.Started -= h2;
            Assert.Equal(0, mock.Started.Subscribers);
            Assert.True(mock.Started.WasSubscribed);

            Assert.Equal(new[] { "sub", "sub", "unsub", "unsub" }, events);
        }

        [Fact]
        public void ImperativeRaiseCoversAllDelegateShapesAndDynamicFallback()
        {
            var mock = new Mock<IEventService>();

            object? startedSender = null;
            EventArgs? startedArgs = null;
            mock.Object.Started += (s, e) => { startedSender = s; startedArgs = e; };
            mock.Started.Raise();
            Assert.Same(mock.Object, startedSender);
            Assert.Same(EventArgs.Empty, startedArgs);

            var customSender = new object();
            var customEventArgs = new EventArgs();
            mock.Started.Raise(customSender, customEventArgs);
            Assert.Same(customSender, startedSender);
            Assert.Same(customEventArgs, startedArgs);

            int completedValue = 0;
            object? completedSender = null;
            mock.Object.Completed += (s, v) => { completedSender = s; completedValue = v; };
            mock.Completed.Raise(42);
            Assert.Same(mock.Object, completedSender);
            Assert.Equal(42, completedValue);
            mock.Completed.Raise(customSender, 99);
            Assert.Same(customSender, completedSender);
            Assert.Equal(99, completedValue);

            string? changedProp = null;
            mock.Object.PropertyChanged += (_, e) => changedProp = e.PropertyName;
            mock.PropertyChanged.Raise(new PropertyChangedEventArgs("Status"));
            Assert.Equal("Status", changedProp);

            int customSenderVal = 0;
            mock.Object.CustomSender += (_, v) => customSenderVal = v;
            mock.CustomSender.Raise(123);
            Assert.Equal(123, customSenderVal);

            var pinged = 0;
            mock.Object.Pinged += () => pinged++;
            mock.Pinged.Raise();
            Assert.Equal(1, pinged);

            string? logged = null;
            mock.Object.Logged += m => logged = m;
            mock.Logged.Raise("hello");
            Assert.Equal("hello", logged);

            (int pct, string msg) progress = default;
            mock.Object.Progressed += (p, m) => progress = (p, m);
            mock.Progressed.Raise(75, "almost");
            Assert.Equal((75, "almost"), progress);

            (int, string, bool) triple = default;
            mock.Object.Tripled += (a, b, c) => triple = (a, b, c);
            mock.Tripled.Raise(1, "two", true);
            Assert.Equal((1, "two", true), triple);

            (int, string, bool, double) quad = default;
            mock.Object.Quadrupled += (a, b, c, d) => quad = (a, b, c, d);
            mock.Quadrupled.Raise(1, "two", true, 4.5);
            Assert.Equal((1, "two", true, 4.5), quad);

            int manySum = 0;
            mock.Object.ManyArgs += (a, b, c, d, e) => manySum = a + b + c + d + e;
            mock.ManyArgs.Raise(1, 2, 3, 4, 5);
            Assert.Equal(15, manySum);

            // Dynamic fallback mock.Event("...") and Mock.Event(mock, "...")
            var dynamicRaised = 0;
            mock.Object.Started += (_, _) => dynamicRaised++;
            mock.Event(nameof(IEventService.Started)).Raise();
            Mock.Event(mock, nameof(IEventService.Started)).Raise();
            Assert.Equal(2, dynamicRaised);
            Assert.Equal(2, mock.Event(nameof(IEventService.Started)).Subscribers);
            Assert.True(mock.Event(nameof(IEventService.Started)).WasSubscribed);
        }

        [Fact]
        public void SetupRaisesForMockEventAndDelegateEvents()
        {
            var mock = new Mock<IEventService>();
            var customSender = new object();
            var startedCount = 0;
            object? lastSender = null;
            mock.Object.Started += (s, _) => { startedCount++; lastSender = s; };

            var pinged = 0;
            mock.Object.Pinged += () => pinged++;

            var logs = new List<string>();
            mock.Object.Logged += logs.Add;

            var progress = new List<(int, string)>();
            mock.Object.Progressed += (p, m) => progress.Add((p, m));

            var triples = new List<(int, string, bool)>();
            mock.Object.Tripled += (a, b, c) => triples.Add((a, b, c));

            var quads = new List<(int, string, bool, double)>();
            mock.Object.Quadrupled += (a, b, c, d) => quads.Add((a, b, c, d));

            mock.Start()
                .Raises(mock.Started)
                .Raises(mock.Started, customSender, EventArgs.Empty)
                .Raises(mock.Started, () => EventArgs.Empty)
                .Raises(mock.Pinged)
                .Raises(mock.Logged, "fixed")
                .Raises(mock.Logged, () => "factory")
                .Raises(mock.Progressed, 50, "half")
                .Raises(mock.Tripled, 1, "a", true)
                .Raises(mock.Quadrupled, 2, "b", false, 3.5);

            mock.Object.Start();

            Assert.Equal(3, startedCount);
            Assert.Same(mock.Object, lastSender);
            Assert.Equal(1, pinged);
            Assert.Equal(new[] { "fixed", "factory" }, logs);
            Assert.Equal(new[] { (50, "half") }, progress);
            Assert.Equal(new[] { (1, "a", true) }, triples);
            Assert.Equal(new[] { (2, "b", false, 3.5) }, quads);
        }

        [Fact]
        public void SetupRaisesComputedFromArgumentsForReturningAndVoidSetups()
        {
            var mock = new Mock<IEventService>();
            var completed = new List<int>();
            var logged = new List<string>();
            mock.Object.Completed += (_, v) => completed.Add(v);
            mock.Object.Logged += logged.Add;

            // Returning setups 1..4 args
            mock.Compute1(Arg<int>.Any).Returns(a => a).Raises(mock.Completed, a => a * 10);
            mock.Compute2(Arg<int>.Any, Arg<int>.Any).Returns((a, b) => a + b).Raises(mock.Completed, (a, b) => a + b);
            mock.Compute3(Arg<int>.Any, Arg<int>.Any, Arg<int>.Any).Returns(0).Raises(mock.Completed, (a, b, c) => a + b + c);
            mock.Compute4(Arg<int>.Any, Arg<int>.Any, Arg<int>.Any, Arg<int>.Any).Returns(0).Raises(mock.Completed, (a, b, c, d) => a + b + c + d);

            // Void setups 1..4 args
            mock.Log(Arg<string>.Any).Raises(mock.Logged, m => "log:" + m);
            mock.Notify2(Arg<int>.Any, Arg<string>.Any).Raises(mock.Completed, (a, b) => a + b.Length);
            mock.Notify3(Arg<int>.Any, Arg<string>.Any, Arg<bool>.Any).Raises(mock.Completed, (a, b, c) => c ? a + b.Length : 0);
            mock.Notify4(Arg<int>.Any, Arg<string>.Any, Arg<bool>.Any, Arg<double>.Any).Raises(mock.Completed, (a, b, c, d) => (int)(a + d));

            // 1-arg returning setup raising MockDelegateEvent<T1>
            mock.Compute1(5).Returns(5).Raises(mock.Logged, a => $"five:{a}");

            // Syntax setup (ITypedSetup { IsTyped: false })
            var syntaxMock = new Mock<IEventService>();
            var syntaxCompleted = new List<int>();
            var syntaxLogged = new List<string>();
            syntaxMock.Object.Completed += (_, v) => syntaxCompleted.Add(v);
            syntaxMock.Object.Logged += syntaxLogged.Add;

            Setup(() => syntaxMock.Object.Compute1(Any<int>())).Returns(1).Raises(syntaxMock.Completed, args => args.Get<int>(0) * 2);
            Setup(() => syntaxMock.Object.Log(Any<string>())).Raises(syntaxMock.Logged, args => "syntax:" + args.Get<string>(0));

            Assert.Equal(3, mock.Object.Compute1(3));
            Assert.Equal(5, mock.Object.Compute1(5));
            Assert.Equal(7, mock.Object.Compute2(3, 4));
            mock.Object.Compute3(1, 2, 3);
            mock.Object.Compute4(1, 2, 3, 4);
            mock.Object.Log("hi");
            mock.Object.Notify2(10, "abc");
            mock.Object.Notify3(20, "ab", true);
            mock.Object.Notify4(5, "x", false, 2.0);

            syntaxMock.Object.Compute1(7);
            syntaxMock.Object.Log("ok");

            Assert.Equal(new[] { 30, 7, 6, 10, 13, 22, 7 }, completed);
            Assert.Equal(new[] { "five:5", "log:hi" }, logged);
            Assert.Equal(new[] { 14 }, syntaxCompleted);
            Assert.Equal(new[] { "syntax:ok" }, syntaxLogged);
        }

        [Fact]
        public void SetupRaisesRunsAfterReturnAndCallbackAndSkipsOnException()
        {
            var mock = new Mock<IEventService>();
            var order = new List<string>();

            mock.Object.Started += (_, _) => order.Add("event1");
            mock.Object.Pinged += () => order.Add("event2");

            mock.Compute1(1)
                .Callback(_ => order.Add("callback"))
                .Returns(_ =>
                {
                    order.Add("return");
                    return 42;
                })
                .Raises(mock.Started)
                .Raises(mock.Pinged);

            Assert.Equal(42, mock.Object.Compute1(1));
            Assert.Equal(new[] { "callback", "return", "event1", "event2" }, order);

            // Does not raise when setup throws.
            order.Clear();
            mock.Compute1(2)
                .Throws<InvalidOperationException>()
                .Raises(mock.Started);

            Assert.Throws<InvalidOperationException>(() => mock.Object.Compute1(2));
            Assert.Empty(order);
        }

        [Fact]
        public void SetupRaisesWorksPerStepInThenSequence()
        {
            var mock = new Mock<IEventService>();
            var order = new List<string>();

            mock.Object.Completed += (_, v) => order.Add($"completed:{v}");
            mock.Object.Logged += m => order.Add($"logged:{m}");

            mock.Compute1(1)
                .Returns(10)
                .Raises(mock.Completed, 1)
                .Raises(mock.Logged, "first")
                .Then()
                .Throws(new InvalidOperationException())
                .Raises(mock.Completed, 2)
                .Then()
                .Returns(30)
                .Raises(mock.Completed, 3);

            Assert.Equal(10, mock.Object.Compute1(1));
            Assert.Equal(new[] { "completed:1", "logged:first" }, order);

            order.Clear();
            Assert.Throws<InvalidOperationException>(() => mock.Object.Compute1(1));
            Assert.Empty(order);

            Assert.Equal(30, mock.Object.Compute1(1));
            Assert.Equal(new[] { "completed:3" }, order);

            order.Clear();
            Assert.Equal(0, mock.Object.Compute1(1));
            Assert.Empty(order);
        }

        [Fact]
        public void SetupRaisesWorksAcrossDifferentMocksAndWithStringFallback()
        {
            var source = new Mock<IEventService>();
            var target = new Mock<IEventService>();

            var targetRaised = 0;
            target.Object.Started += (_, _) => targetRaised++;

            source.Start().Raises(target.Started);
            source.Object.Start();
            Assert.Equal(1, targetRaised);

            // String fallback overloads
            var fallbackStarted = 0;
            var fallbackLogged = "";
            source.Object.Started += (_, _) => fallbackStarted++;
            source.Object.Logged += m => fallbackLogged = m;

            source.Log("a").Raises(nameof(IEventService.Started)).Raises(nameof(IEventService.Logged), "from-string");
            source.Object.Log("a");
            Assert.Equal(1, fallbackStarted);
            Assert.Equal("from-string", fallbackLogged);
        }

        [Fact]
        public void ResetPreservesEventsForCallsSetupsStateAndClearsForAll()
        {
            var mock = new Mock<IEventService>();
            var subCalls = 0;
            var raised = 0;

            mock.Started.OnSubscribe(() => subCalls++);
            mock.Object.Started += (_, _) => raised++;

            Assert.Equal(1, subCalls);
            Assert.Equal(1, mock.Started.Subscribers);
            Assert.True(mock.Started.WasSubscribed);

            mock.Reset(Reset.Calls);
            mock.Reset(Reset.Setups);
            mock.Reset(Reset.State);

            Assert.Equal(1, mock.Started.Subscribers);
            Assert.True(mock.Started.WasSubscribed);
            mock.Started.Raise();
            Assert.Equal(1, raised);

            // Hook still active before Reset.All
            EventHandler extra = (_, _) => raised++;
            mock.Object.Started += extra;
            Assert.Equal(2, subCalls);
            Assert.Equal(2, mock.Started.Subscribers);

            mock.Reset(Reset.All);

            Assert.Equal(0, mock.Started.Subscribers);
            Assert.False(mock.Started.WasSubscribed);
            mock.Started.Raise();
            Assert.Equal(1, raised);

            // Hook was also cleared by Reset.All
            mock.Object.Started += extra;
            Assert.Equal(2, subCalls);
            Assert.Equal(1, mock.Started.Subscribers);
        }

        [Fact]
        public void CollidingEventNamesWorkOnRootChildAndViaEventFallback()
        {
            var root = new Mock<ICollidingEvents>();
            var rootOnce = 0;
            var rootRaises = 0;
            var rootObject = 0;
            root.Object.Once += (_, _) => rootOnce++;
            root.Object.Raises += (_, _) => rootRaises++;
            root.Object.Object += (_, _) => rootObject++;

            root.Once.Raise();
            root.Raises.Raise();
            root.Event(nameof(ICollidingEvents.Object)).Raise();

            Assert.Equal(1, rootOnce);
            Assert.Equal(1, rootRaises);
            Assert.Equal(1, rootObject);

            var parent = new Mock<IEventParent>();
            var onceFired = 0;
            var objectFired = 0;
            var raisesFired = 0;

            var child = parent.Child.Object;
            child.Once += (_, _) => onceFired++;
            child.Object += (_, _) => objectFired++;
            child.Raises += (_, _) => raisesFired++;

            ((IMock<ICollidingEvents>)parent.Child).Once.Raise();
            parent.Child.Event(nameof(ICollidingEvents.Object)).Raise();
            ((IMock<ICollidingEvents>)parent.Child).Raises.Raise();

            Assert.Same(child, parent.Object.Child);
            Assert.Equal(1, onceFired);
            Assert.Equal(1, objectFired);
            Assert.Equal(1, raisesFired);
        }

        [Fact]
        public void GuardsAgainstNullAndDefaultStructHandles()
        {
            var mock = new Mock<IEventService>();

            Assert.Throws<ArgumentNullException>(() => new MockEvent(null!, "Started"));
            Assert.Throws<ArgumentNullException>(() => new MockEvent(mock, null!));
            Assert.Throws<ArgumentException>(() => new MockEvent(mock, ""));

            Assert.Throws<InvalidOperationException>(() => _ = default(MockEvent).Subscribers);
            Assert.Throws<InvalidOperationException>(() => _ = default(MockEvent).WasSubscribed);
            Assert.Throws<InvalidOperationException>(() => default(MockEvent).Raise());
            Assert.Throws<InvalidOperationException>(() => _ = default(MockEvent<int>).Subscribers);
            Assert.Throws<InvalidOperationException>(() => _ = default(MockDelegateEvent).Subscribers);

            Assert.Throws<ArgumentNullException>(() => mock.Started.OnSubscribe(null!));
            Assert.Throws<ArgumentNullException>(() => mock.Started.OnUnsubscribe(null!));

            Assert.Throws<ArgumentException>(() => mock.Start().Raises(default(MockEvent)));
            Assert.Throws<ArgumentException>(() => mock.Start().Raises(default(MockEvent<int>), 1));
            Assert.Throws<ArgumentException>(() => mock.Start().Raises(default(MockDelegateEvent)));
            Assert.Throws<ArgumentException>(() => mock.Start().Raises(default(MockDelegateEvent<string>), "a"));
            Assert.Throws<ArgumentNullException>(() => mock.Start().Raises(mock.Started, (Func<EventArgs>)null!));
            Assert.Throws<ArgumentNullException>(() => mock.Start().Raises(mock.Completed, (Func<int>)null!));
            Assert.Throws<ArgumentNullException>(() => mock.Start().Raises(mock.Logged, (Func<string>)null!));
            Assert.Throws<ArgumentNullException>(() => mock.Start().Raises((string)null!));
            Assert.Throws<ArgumentException>(() => mock.Start().Raises(""));
        }
    }
}
