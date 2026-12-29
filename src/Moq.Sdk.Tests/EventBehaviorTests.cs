using System;
using System.ComponentModel;
using System.Reflection;
using Stunts;
using Xunit;

namespace Moq.Sdk.Tests
{
    public class EventBehaviorTests
    {
        [Fact]
        public void AppliesToAdd()
        {
            var behavior = new EventBehavior();
            Assert.True(behavior.AppliesTo(MethodInvocation.Create(
                new EventfulMock(),
                typeof(EventfulMock).GetEvent(nameof(EventfulMock.Empty)).GetAddMethod(),
                new EventHandler((s, a) => { }))));
        }

        [Fact]
        public void AppliesToRemove()
        {
            var behavior = new EventBehavior();
            Assert.True(behavior.AppliesTo(MethodInvocation.Create(
                new EventfulMock(),
                typeof(EventfulMock).GetEvent(nameof(EventfulMock.Empty)).GetRemoveMethod(),
                new EventHandler((s, a) => { }))));
        }

        [Fact]
        public void AddsHandler()
        {
            var mock = new EventfulMock();
            mock.Behaviors.Add(new EventBehavior());
            mock.AddBehavior((m, n) => m.CreateReturn());

            EventHandler handler = (_, __) => { };
            mock.Empty += handler;

            Assert.True(MockRuntime.Get(mock).State.TryGetValue<Delegate>(nameof(IEventful.Empty), out var e));
            Assert.Contains(handler, e.GetInvocationList());
        }

        [Fact]
        public void RemovesHandler()
        {
            var mock = new EventfulMock();
            mock.Behaviors.Add(new EventBehavior());
            mock.AddBehavior((m, n) => m.CreateReturn());

            EventHandler handler = (_, __) => { };
            mock.Empty += handler;
            mock.Empty -= handler;

            Assert.True(MockRuntime.Get(mock).State.TryGetValue<Delegate>(nameof(IEventful.Empty), out var e));
            Assert.Null(e);

            mock.Empty += handler;
            Assert.True(MockRuntime.Get(mock).State.TryGetValue<Delegate>(nameof(IEventful.Empty), out e));
            Assert.Contains(handler, e.GetInvocationList());
        }

        [Fact]
        public void ClearsEventSubscriptionsWithoutClearingCustomState()
        {
            var mock = new EventfulMock();
            mock.Behaviors.Add(new EventBehavior());
            mock.AddBehavior((m, n) => m.CreateReturn());

            var raised = 0;
            mock.Empty += (_, __) => raised++;
            var runtime = MockRuntime.Get(mock);
            runtime.State.Set("custom", "kept");

            EventBehavior.Clear(runtime);

            Assert.False(runtime.State.TryGetValue<Delegate>(nameof(IEventful.Empty), out _));
            CallContext<EventRaiser>.SetData(EventRaiser.Empty);
            mock.Empty += null;
            Assert.Equal(0, raised);

            Assert.True(runtime.State.TryGetValue<string>("custom", out var custom));
            Assert.Equal("kept", custom);
        }


        [Fact]
        public void RaisesEventHandlerIfRaiserInContextOnAdd()
        {
            var mock = new EventfulMock();
            mock.Behaviors.Add(new EventBehavior());
            mock.AddBehavior((m, n) => m.CreateReturn());

            var called = false;
            EventHandler handler = (_, __) => called = true;
            mock.Empty += handler;

            CallContext<EventRaiser>.SetData(EventRaiser.Empty);
            mock.Empty += null;

            Assert.True(called);
        }

        [Fact]
        public void RaisesEventArgsIfRaiserInContextOnAdd()
        {
            var mock = new EventfulMock();
            mock.Behaviors.Add(new EventBehavior());
            mock.AddBehavior((m, n) => m.CreateReturn());

            var expected = new Args();
            var actual = default(Args);
            EventHandler<Args> handler = (sender, args) => actual = args;
            mock.WithArgs += handler;

            CallContext<EventRaiser>.SetData(new EventArgsEventRaiser(expected));
            mock.WithArgs += null;

            Assert.Same(expected, actual);
        }

        [Fact]
        public void RaisesPropertyChangedIfRaiserInContextOnAdd()
        {
            var mock = new EventfulMock();
            mock.Behaviors.Add(new EventBehavior());
            mock.AddBehavior((m, n) => m.CreateReturn());

            var expected = new PropertyChangedEventArgs("Foo");
            var actual = default(PropertyChangedEventArgs);
            PropertyChangedEventHandler handler = (sender, args) => actual = args;
            mock.PropertyChanged += handler;

            CallContext<EventRaiser>.SetData(new EventArgsEventRaiser(expected));
            mock.PropertyChanged += null;

            Assert.Same(expected, actual);
        }

        [Fact]
        public void RaisesActionIfRaiserInContextOnAdd()
        {
            var mock = new EventfulMock();
            mock.Behaviors.Add(new EventBehavior());
            mock.AddBehavior((m, n) => m.CreateReturn());

            var expected = 5;
            var actual = 0;
            Action<int> handler = i => actual = i;
            mock.Action += handler;

            CallContext<EventRaiser>.SetData(new CustomEventRaiser(new object[] { expected }));
            mock.Action += null;

            Assert.Equal(expected, actual);
        }

        [Fact]
        public void RaisesCustomDelegateIfRaiserInContextOnAdd()
        {
            var mock = new EventfulMock();
            mock.Behaviors.Add(new EventBehavior());
            mock.AddBehavior((m, n) => m.CreateReturn());

            var (id, name) = (5, "foo");
            var (id2, name2) = (0, "");

            CustomDelegate handler = (i, n) => { id2 = i; name2 = n; };
            mock.Custom += handler;

            CallContext<EventRaiser>.SetData(new CustomEventRaiser(new object[] { id, name }));
            mock.Custom += null;

            Assert.Equal(id, id2);
            Assert.Equal(name, name2);
        }

        [Fact]
        public void TypedCallbacksUseASnapshotAndAreClearedWithSubscriptions()
        {
            var mock = new EventfulMock();
            mock.Behaviors.Add(new EventBehavior());
            mock.AddBehavior((m, n) => m.CreateReturn());
            var runtime = MockRuntime.Get(mock);
            const string name = nameof(IEventful.Empty);
            EventHandler handler = (_, _) => { };
            var callbacks = 0;
            EventBehavior.OnSubscribe<EventHandler>(runtime, name, added =>
            {
                Assert.Same(handler, added);
                EventBehavior.OnSubscribe(runtime, name, () => callbacks++);
            });
            EventBehavior.OnUnsubscribe<EventHandler>(runtime, name, removed =>
            {
                Assert.Same(handler, removed);
                callbacks++;
            });
            mock.Empty += handler;
            Assert.Equal(0, callbacks);
            mock.Empty += handler;
            mock.Empty -= handler;
            Assert.Equal(2, callbacks);

            EventBehavior.Clear(runtime);
            mock.Empty += handler;
            mock.Empty -= handler;
            Assert.Equal(2, callbacks);
        }

        [Fact]
        public void TracksSubscribersWasSubscribedAndCallbacks()
        {
            var mock = new EventfulMock();
            mock.Behaviors.Add(new EventBehavior());
            mock.AddBehavior((m, n) => m.CreateReturn());

            var runtime = MockRuntime.Get(mock);
            Assert.False(EventBehavior.WasSubscribed(runtime, nameof(IEventful.Empty)));
            Assert.Equal(0, EventBehavior.GetSubscriberCount(runtime, nameof(IEventful.Empty)));

            var subscribed = 0;
            var unsubscribed = 0;
            EventBehavior.OnSubscribe(runtime, nameof(IEventful.Empty), () => subscribed++);
            EventBehavior.OnUnsubscribe(runtime, nameof(IEventful.Empty), () => unsubscribed++);

            EventHandler h1 = (_, __) => { };
            EventHandler h2 = (_, __) => { };

            // Removing a handler that was never subscribed is a no-op.
            mock.Empty -= h1;
            Assert.False(EventBehavior.WasSubscribed(runtime, nameof(IEventful.Empty)));
            Assert.Equal(0, EventBehavior.GetSubscriberCount(runtime, nameof(IEventful.Empty)));
            Assert.Equal(0, unsubscribed);

            mock.Empty += h1;
            Assert.True(EventBehavior.WasSubscribed(runtime, nameof(IEventful.Empty)));
            Assert.Equal(1, EventBehavior.GetSubscriberCount(runtime, nameof(IEventful.Empty)));
            Assert.Equal(1, subscribed);

            // Subscribing the same handler again increments count.
            mock.Empty += h1;
            Assert.Equal(2, EventBehavior.GetSubscriberCount(runtime, nameof(IEventful.Empty)));
            Assert.Equal(2, subscribed);

            // Removing an unsubscribed handler does not decrement or fire OnUnsubscribe.
            mock.Empty -= h2;
            Assert.Equal(2, EventBehavior.GetSubscriberCount(runtime, nameof(IEventful.Empty)));
            Assert.Equal(0, unsubscribed);

            mock.Empty -= h1;
            Assert.Equal(1, EventBehavior.GetSubscriberCount(runtime, nameof(IEventful.Empty)));
            Assert.Equal(1, unsubscribed);

            mock.Empty -= h1;
            Assert.Equal(0, EventBehavior.GetSubscriberCount(runtime, nameof(IEventful.Empty)));
            Assert.True(EventBehavior.WasSubscribed(runtime, nameof(IEventful.Empty)));
            Assert.Equal(2, unsubscribed);

            // Extra unsubscribe does not go negative or fire OnUnsubscribe.
            mock.Empty -= h1;
            Assert.Equal(0, EventBehavior.GetSubscriberCount(runtime, nameof(IEventful.Empty)));
            Assert.Equal(2, unsubscribed);

            // Clear resets WasSubscribed, counts, and callbacks.
            EventBehavior.Clear(runtime);
            Assert.False(EventBehavior.WasSubscribed(runtime, nameof(IEventful.Empty)));
            Assert.Equal(0, EventBehavior.GetSubscriberCount(runtime, nameof(IEventful.Empty)));

            mock.Empty += h2;
            Assert.Equal(2, subscribed);
            Assert.Equal(1, EventBehavior.GetSubscriberCount(runtime, nameof(IEventful.Empty)));
        }

        [Fact]
        public void RaiseEventAndRaiseDelegateInvokeDirectAndDynamicHandlers()
        {
            var mock = new EventfulMock();
            mock.Behaviors.Add(new EventBehavior());
            mock.AddBehavior((m, n) => m.CreateReturn());
            var runtime = MockRuntime.Get(mock);

            object? emptySender = null;
            EventArgs? emptyArgs = null;
            mock.Empty += (s, e) => { emptySender = s; emptyArgs = e; };
            EventBehavior.RaiseEvent(runtime, nameof(IEventful.Empty));
            Assert.Same(mock, emptySender);
            Assert.Same(EventArgs.Empty, emptyArgs);

            Args? typedArgs = null;
            mock.WithArgs += (_, e) => typedArgs = e;
            var expectedArgs = new Args();
            EventBehavior.RaiseEvent(runtime, nameof(IEventful.WithArgs), mock, expectedArgs);
            Assert.Same(expectedArgs, typedArgs);

            string? propName = null;
            mock.PropertyChanged += (_, e) => propName = e.PropertyName;
            EventBehavior.RaiseEvent(runtime, nameof(IEventful.PropertyChanged), mock, new PropertyChangedEventArgs("Title"));
            Assert.Equal("Title", propName);

            int actionVal = 0;
            mock.Action += v => actionVal = v;
            EventBehavior.RaiseDelegate(runtime, nameof(IEventful.Action), 42);
            Assert.Equal(42, actionVal);

            int customId = 0;
            string? customName = null;
            mock.Custom += (i, n) => { customId = i; customName = n; };
            EventBehavior.RaiseDelegate(runtime, nameof(IEventful.Custom), 7, "ok");
            Assert.Equal(7, customId);
            Assert.Equal("ok", customName);
        }

        [Fact]
        public void RaiseUnwrapsSubscriberExceptionsFromDynamicInvoke()
        {
            var mock = new EventfulMock();
            mock.Behaviors.Add(new EventBehavior());
            mock.AddBehavior((m, n) => m.CreateReturn());
            var runtime = MockRuntime.Get(mock);

            mock.Custom += (_, _) => throw new InvalidOperationException("boom");

            var ex = Assert.Throws<InvalidOperationException>(() => EventBehavior.RaiseDelegate(runtime, nameof(IEventful.Custom), 1, "x"));
            Assert.Equal("boom", ex.Message);
        }

        public class EventfulMock : FakeMock, IEventful
        {
            public event EventHandler Empty
            {
                add => Pipeline.Execute<EventHandler>(MethodInvocation.Create(this, MethodBase.GetCurrentMethod(), value));
                remove => Pipeline.Execute<EventHandler>(MethodInvocation.Create(this, MethodBase.GetCurrentMethod(), value));
            }

            public event EventHandler<Args> WithArgs
            {
                add => Pipeline.Execute<EventHandler<Args>>(MethodInvocation.Create(this, MethodBase.GetCurrentMethod(), value));
                remove => Pipeline.Execute<EventHandler<Args>>(MethodInvocation.Create(this, MethodBase.GetCurrentMethod(), value));
            }

            public event PropertyChangedEventHandler PropertyChanged
            {
                add => Pipeline.Execute<PropertyChangedEventHandler>(MethodInvocation.Create(this, MethodBase.GetCurrentMethod(), value));
                remove => Pipeline.Execute<PropertyChangedEventHandler>(MethodInvocation.Create(this, MethodBase.GetCurrentMethod(), value));
            }

            public event CustomDelegate Custom
            {
                add => Pipeline.Execute<CustomDelegate>(MethodInvocation.Create(this, MethodBase.GetCurrentMethod(), value));
                remove => Pipeline.Execute<CustomDelegate>(MethodInvocation.Create(this, MethodBase.GetCurrentMethod(), value));
            }

            public event Action<int> Action
            {
                add => Pipeline.Execute<Action<int>>(MethodInvocation.Create(this, MethodBase.GetCurrentMethod(), value));
                remove => Pipeline.Execute<Action<int>>(MethodInvocation.Create(this, MethodBase.GetCurrentMethod(), value));
            }
        }

        public interface IEventful
        {
            event EventHandler Empty;
            event EventHandler<Args> WithArgs;
            event PropertyChangedEventHandler PropertyChanged;
            event CustomDelegate Custom;
            event Action<int> Action;
        }

        public delegate void CustomDelegate(int id, string name);

        public class Args : EventArgs { }
    }
}
