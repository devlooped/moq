using System;
using System.ComponentModel;
using Moq.Sdk;

namespace Moq
{
    static class MockEventHelper
    {
        internal static void ValidateConstructor(IMock mock, string eventName)
        {
            if (mock == null)
                throw new ArgumentNullException(nameof(mock));
            if (eventName == null)
                throw new ArgumentNullException(nameof(eventName));
            if (eventName.Length == 0)
                throw new ArgumentException("Event name cannot be empty.", nameof(eventName));
        }

        internal static bool TryGetRuntime(IMock? mock, string? eventName, out IMockRuntime? runtime)
        {
            if (mock == null || string.IsNullOrEmpty(eventName))
                throw new InvalidOperationException("Event handle is not initialized.");

            var obj = mock.Object;
            if (obj is IMockSlim { Slim: { Materialized: false } })
            {
                runtime = null;
                return false;
            }

            runtime = MockRuntime.Get(obj);
            return true;
        }

        internal static IMockRuntime GetRuntime(IMock? mock, string? eventName)
        {
            if (mock == null || string.IsNullOrEmpty(eventName))
                throw new InvalidOperationException("Event handle is not initialized.");

            return MockRuntime.Get(mock.Object);
        }
    }

    /// <summary>
    /// Represents a handle to an event on a mock, providing subscription inspection,
    /// subscription hooks, and event raising.
    /// </summary>
    public readonly struct MockEvent
    {
        internal readonly IMock? Mock;
        internal readonly string? EventName;

        /// <summary>
        /// Initializes a new event handle for <paramref name="eventName"/> on <paramref name="mock"/>.
        /// </summary>
        public MockEvent(IMock mock, string eventName)
        {
            MockEventHelper.ValidateConstructor(mock, eventName);
            Mock = mock;
            EventName = eventName;
        }

        /// <summary>
        /// Gets the number of handlers currently subscribed to this event.
        /// </summary>
        public int Subscribers
            => MockEventHelper.TryGetRuntime(Mock, EventName, out var runtime)
                ? EventBehavior.GetSubscriberCount(runtime!, EventName!)
                : 0;

        /// <summary>
        /// Gets whether any handler has ever been subscribed to this event.
        /// </summary>
        public bool WasSubscribed
            => MockEventHelper.TryGetRuntime(Mock, EventName, out var runtime) &&
               EventBehavior.WasSubscribed(runtime!, EventName!);

        /// <summary>
        /// Registers a callback invoked whenever a handler subscribes to this event.
        /// </summary>
        public MockEvent OnSubscribe(Action callback)
        {
            if (callback == null)
                throw new ArgumentNullException(nameof(callback));

            EventBehavior.OnSubscribe(MockEventHelper.GetRuntime(Mock, EventName), EventName!, callback);
            return this;
        }

        /// <summary>Invokes the callback with the handler added to this event.</summary>
        public MockEvent OnSubscribe<THandler>(Action<THandler> callback) where THandler : Delegate?
        {
            EventBehavior.OnSubscribe(MockEventHelper.GetRuntime(Mock, EventName), EventName!, callback);
            return this;
        }

        /// <summary>
        /// Registers a callback invoked whenever a subscribed handler unsubscribes from this event.
        /// </summary>
        public MockEvent OnUnsubscribe(Action callback)
        {
            if (callback == null)
                throw new ArgumentNullException(nameof(callback));

            EventBehavior.OnUnsubscribe(MockEventHelper.GetRuntime(Mock, EventName), EventName!, callback);
            return this;
        }

        /// <summary>Invokes the callback with the handler removed from this event.</summary>
        public MockEvent OnUnsubscribe<THandler>(Action<THandler> callback) where THandler : Delegate?
        {
            EventBehavior.OnUnsubscribe(MockEventHelper.GetRuntime(Mock, EventName), EventName!, callback);
            return this;
        }

        /// <summary>
        /// Raises the event with the mock as the sender and <see cref="EventArgs.Empty"/>
        /// (or with no arguments for parameterless handlers).
        /// </summary>
        public void Raise()
        {
            if (MockEventHelper.TryGetRuntime(Mock, EventName, out var runtime))
                EventBehavior.RaiseEvent(runtime!, EventName!);
        }

        /// <summary>
        /// Raises the event with the mock as the sender and the specified <paramref name="args"/>.
        /// </summary>
        public void Raise(EventArgs args)
        {
            if (MockEventHelper.TryGetRuntime(Mock, EventName, out var runtime))
                EventBehavior.RaiseEvent(runtime!, EventName!, runtime!.Object, args);
        }

        /// <summary>
        /// Raises the event with the specified <paramref name="sender"/> and <paramref name="args"/>.
        /// </summary>
        public void Raise(object? sender, EventArgs args)
        {
            if (MockEventHelper.TryGetRuntime(Mock, EventName, out var runtime))
                EventBehavior.RaiseEvent(runtime!, EventName!, sender, args);
        }

        /// <summary>
        /// Raises the event with the specified untyped <paramref name="args"/>.
        /// </summary>
        public void Raise(params object?[] args)
        {
            if (MockEventHelper.TryGetRuntime(Mock, EventName, out var runtime))
                EventBehavior.RaiseEvent(runtime!, EventName!, args ?? Array.Empty<object?>());
        }
    }

    /// <summary>
    /// Represents a strongly-typed handle to a sender-and-args event on a mock,
    /// providing subscription inspection, subscription hooks, and event raising.
    /// </summary>
    /// <typeparam name="TEventArgs">The event arguments type.</typeparam>
    public readonly struct MockEvent<TEventArgs>
    {
        internal readonly IMock? Mock;
        internal readonly string? EventName;

        /// <summary>
        /// Initializes a new typed event handle for <paramref name="eventName"/> on <paramref name="mock"/>.
        /// </summary>
        public MockEvent(IMock mock, string eventName)
        {
            MockEventHelper.ValidateConstructor(mock, eventName);
            Mock = mock;
            EventName = eventName;
        }

        /// <summary>
        /// Gets the number of handlers currently subscribed to this event.
        /// </summary>
        public int Subscribers
            => MockEventHelper.TryGetRuntime(Mock, EventName, out var runtime)
                ? EventBehavior.GetSubscriberCount(runtime!, EventName!)
                : 0;

        /// <summary>
        /// Gets whether any handler has ever been subscribed to this event.
        /// </summary>
        public bool WasSubscribed
            => MockEventHelper.TryGetRuntime(Mock, EventName, out var runtime) &&
               EventBehavior.WasSubscribed(runtime!, EventName!);

        /// <summary>
        /// Registers a callback invoked whenever a handler subscribes to this event.
        /// </summary>
        public MockEvent<TEventArgs> OnSubscribe(Action callback)
        {
            if (callback == null)
                throw new ArgumentNullException(nameof(callback));

            EventBehavior.OnSubscribe(MockEventHelper.GetRuntime(Mock, EventName), EventName!, callback);
            return this;
        }

        /// <summary>Invokes the callback with the handler added to this event.</summary>
        public MockEvent<TEventArgs> OnSubscribe<THandler>(Action<THandler> callback) where THandler : Delegate?
        {
            EventBehavior.OnSubscribe(MockEventHelper.GetRuntime(Mock, EventName), EventName!, callback);
            return this;
        }

        /// <summary>
        /// Registers a callback invoked whenever a subscribed handler unsubscribes from this event.
        /// </summary>
        public MockEvent<TEventArgs> OnUnsubscribe(Action callback)
        {
            if (callback == null)
                throw new ArgumentNullException(nameof(callback));

            EventBehavior.OnUnsubscribe(MockEventHelper.GetRuntime(Mock, EventName), EventName!, callback);
            return this;
        }

        /// <summary>Invokes the callback with the handler removed from this event.</summary>
        public MockEvent<TEventArgs> OnUnsubscribe<THandler>(Action<THandler> callback) where THandler : Delegate?
        {
            EventBehavior.OnUnsubscribe(MockEventHelper.GetRuntime(Mock, EventName), EventName!, callback);
            return this;
        }

        /// <summary>
        /// Raises the event with the mock as the sender and the specified <paramref name="args"/>.
        /// </summary>
        public void Raise(TEventArgs args)
        {
            if (MockEventHelper.TryGetRuntime(Mock, EventName, out var runtime))
                EventBehavior.RaiseEvent(runtime!, EventName!, runtime!.Object, args);
        }

        /// <summary>
        /// Raises the event with the specified <paramref name="sender"/> and <paramref name="args"/>.
        /// </summary>
        public void Raise(object? sender, TEventArgs args)
        {
            if (MockEventHelper.TryGetRuntime(Mock, EventName, out var runtime))
                EventBehavior.RaiseEvent(runtime!, EventName!, sender, args);
        }
    }

    /// <summary>
    /// Represents a handle to a parameterless delegate event on a mock,
    /// providing subscription inspection, subscription hooks, and event raising.
    /// </summary>
    public readonly struct MockDelegateEvent
    {
        internal readonly IMock? Mock;
        internal readonly string? EventName;

        /// <summary>
        /// Initializes a new delegate event handle for <paramref name="eventName"/> on <paramref name="mock"/>.
        /// </summary>
        public MockDelegateEvent(IMock mock, string eventName)
        {
            MockEventHelper.ValidateConstructor(mock, eventName);
            Mock = mock;
            EventName = eventName;
        }

        /// <summary>
        /// Gets the number of handlers currently subscribed to this event.
        /// </summary>
        public int Subscribers
            => MockEventHelper.TryGetRuntime(Mock, EventName, out var runtime)
                ? EventBehavior.GetSubscriberCount(runtime!, EventName!)
                : 0;

        /// <summary>
        /// Gets whether any handler has ever been subscribed to this event.
        /// </summary>
        public bool WasSubscribed
            => MockEventHelper.TryGetRuntime(Mock, EventName, out var runtime) &&
               EventBehavior.WasSubscribed(runtime!, EventName!);

        /// <summary>
        /// Registers a callback invoked whenever a handler subscribes to this event.
        /// </summary>
        public MockDelegateEvent OnSubscribe(Action callback)
        {
            if (callback == null)
                throw new ArgumentNullException(nameof(callback));

            EventBehavior.OnSubscribe(MockEventHelper.GetRuntime(Mock, EventName), EventName!, callback);
            return this;
        }

        /// <summary>Invokes the callback with the handler added to this event.</summary>
        public MockDelegateEvent OnSubscribe<THandler>(Action<THandler> callback) where THandler : Delegate?
        {
            EventBehavior.OnSubscribe(MockEventHelper.GetRuntime(Mock, EventName), EventName!, callback);
            return this;
        }

        /// <summary>
        /// Registers a callback invoked whenever a subscribed handler unsubscribes from this event.
        /// </summary>
        public MockDelegateEvent OnUnsubscribe(Action callback)
        {
            if (callback == null)
                throw new ArgumentNullException(nameof(callback));

            EventBehavior.OnUnsubscribe(MockEventHelper.GetRuntime(Mock, EventName), EventName!, callback);
            return this;
        }

        /// <summary>Invokes the callback with the handler removed from this event.</summary>
        public MockDelegateEvent OnUnsubscribe<THandler>(Action<THandler> callback) where THandler : Delegate?
        {
            EventBehavior.OnUnsubscribe(MockEventHelper.GetRuntime(Mock, EventName), EventName!, callback);
            return this;
        }

        /// <summary>
        /// Raises the event with no arguments.
        /// </summary>
        public void Raise()
        {
            if (MockEventHelper.TryGetRuntime(Mock, EventName, out var runtime))
                EventBehavior.RaiseDelegate(runtime!, EventName!);
        }
    }

    /// <summary>
    /// Represents a strongly-typed handle to a single-argument delegate event on a mock.
    /// </summary>
    /// <typeparam name="T1">The first argument type.</typeparam>
    public readonly struct MockDelegateEvent<T1>
    {
        internal readonly IMock? Mock;
        internal readonly string? EventName;

        /// <summary>
        /// Initializes a new delegate event handle for <paramref name="eventName"/> on <paramref name="mock"/>.
        /// </summary>
        public MockDelegateEvent(IMock mock, string eventName)
        {
            MockEventHelper.ValidateConstructor(mock, eventName);
            Mock = mock;
            EventName = eventName;
        }

        /// <summary>
        /// Gets the number of handlers currently subscribed to this event.
        /// </summary>
        public int Subscribers
            => MockEventHelper.TryGetRuntime(Mock, EventName, out var runtime)
                ? EventBehavior.GetSubscriberCount(runtime!, EventName!)
                : 0;

        /// <summary>
        /// Gets whether any handler has ever been subscribed to this event.
        /// </summary>
        public bool WasSubscribed
            => MockEventHelper.TryGetRuntime(Mock, EventName, out var runtime) &&
               EventBehavior.WasSubscribed(runtime!, EventName!);

        /// <summary>
        /// Registers a callback invoked whenever a handler subscribes to this event.
        /// </summary>
        public MockDelegateEvent<T1> OnSubscribe(Action callback)
        {
            if (callback == null)
                throw new ArgumentNullException(nameof(callback));

            EventBehavior.OnSubscribe(MockEventHelper.GetRuntime(Mock, EventName), EventName!, callback);
            return this;
        }

        /// <summary>Invokes the callback with the handler added to this event.</summary>
        public MockDelegateEvent<T1> OnSubscribe<THandler>(Action<THandler> callback) where THandler : Delegate?
        {
            EventBehavior.OnSubscribe(MockEventHelper.GetRuntime(Mock, EventName), EventName!, callback);
            return this;
        }

        /// <summary>
        /// Registers a callback invoked whenever a subscribed handler unsubscribes from this event.
        /// </summary>
        public MockDelegateEvent<T1> OnUnsubscribe(Action callback)
        {
            if (callback == null)
                throw new ArgumentNullException(nameof(callback));

            EventBehavior.OnUnsubscribe(MockEventHelper.GetRuntime(Mock, EventName), EventName!, callback);
            return this;
        }

        /// <summary>Invokes the callback with the handler removed from this event.</summary>
        public MockDelegateEvent<T1> OnUnsubscribe<THandler>(Action<THandler> callback) where THandler : Delegate?
        {
            EventBehavior.OnUnsubscribe(MockEventHelper.GetRuntime(Mock, EventName), EventName!, callback);
            return this;
        }

        /// <summary>
        /// Raises the event with the specified argument.
        /// </summary>
        public void Raise(T1 arg1)
        {
            if (MockEventHelper.TryGetRuntime(Mock, EventName, out var runtime))
                EventBehavior.RaiseDelegate(runtime!, EventName!, arg1);
        }
    }

    /// <summary>
    /// Represents a strongly-typed handle to a two-argument delegate event on a mock.
    /// </summary>
    /// <typeparam name="T1">The first argument type.</typeparam>
    /// <typeparam name="T2">The second argument type.</typeparam>
    public readonly struct MockDelegateEvent<T1, T2>
    {
        internal readonly IMock? Mock;
        internal readonly string? EventName;

        /// <summary>
        /// Initializes a new delegate event handle for <paramref name="eventName"/> on <paramref name="mock"/>.
        /// </summary>
        public MockDelegateEvent(IMock mock, string eventName)
        {
            MockEventHelper.ValidateConstructor(mock, eventName);
            Mock = mock;
            EventName = eventName;
        }

        /// <summary>
        /// Gets the number of handlers currently subscribed to this event.
        /// </summary>
        public int Subscribers
            => MockEventHelper.TryGetRuntime(Mock, EventName, out var runtime)
                ? EventBehavior.GetSubscriberCount(runtime!, EventName!)
                : 0;

        /// <summary>
        /// Gets whether any handler has ever been subscribed to this event.
        /// </summary>
        public bool WasSubscribed
            => MockEventHelper.TryGetRuntime(Mock, EventName, out var runtime) &&
               EventBehavior.WasSubscribed(runtime!, EventName!);

        /// <summary>
        /// Registers a callback invoked whenever a handler subscribes to this event.
        /// </summary>
        public MockDelegateEvent<T1, T2> OnSubscribe(Action callback)
        {
            if (callback == null)
                throw new ArgumentNullException(nameof(callback));

            EventBehavior.OnSubscribe(MockEventHelper.GetRuntime(Mock, EventName), EventName!, callback);
            return this;
        }

        /// <summary>Invokes the callback with the handler added to this event.</summary>
        public MockDelegateEvent<T1, T2> OnSubscribe<THandler>(Action<THandler> callback) where THandler : Delegate?
        {
            EventBehavior.OnSubscribe(MockEventHelper.GetRuntime(Mock, EventName), EventName!, callback);
            return this;
        }

        /// <summary>
        /// Registers a callback invoked whenever a subscribed handler unsubscribes from this event.
        /// </summary>
        public MockDelegateEvent<T1, T2> OnUnsubscribe(Action callback)
        {
            if (callback == null)
                throw new ArgumentNullException(nameof(callback));

            EventBehavior.OnUnsubscribe(MockEventHelper.GetRuntime(Mock, EventName), EventName!, callback);
            return this;
        }

        /// <summary>Invokes the callback with the handler removed from this event.</summary>
        public MockDelegateEvent<T1, T2> OnUnsubscribe<THandler>(Action<THandler> callback) where THandler : Delegate?
        {
            EventBehavior.OnUnsubscribe(MockEventHelper.GetRuntime(Mock, EventName), EventName!, callback);
            return this;
        }

        /// <summary>
        /// Raises the event with the specified arguments.
        /// </summary>
        public void Raise(T1 arg1, T2 arg2)
        {
            if (MockEventHelper.TryGetRuntime(Mock, EventName, out var runtime))
                EventBehavior.RaiseDelegate(runtime!, EventName!, arg1, arg2);
        }
    }

    /// <summary>
    /// Represents a strongly-typed handle to a three-argument delegate event on a mock.
    /// </summary>
    /// <typeparam name="T1">The first argument type.</typeparam>
    /// <typeparam name="T2">The second argument type.</typeparam>
    /// <typeparam name="T3">The third argument type.</typeparam>
    public readonly struct MockDelegateEvent<T1, T2, T3>
    {
        internal readonly IMock? Mock;
        internal readonly string? EventName;

        /// <summary>
        /// Initializes a new delegate event handle for <paramref name="eventName"/> on <paramref name="mock"/>.
        /// </summary>
        public MockDelegateEvent(IMock mock, string eventName)
        {
            MockEventHelper.ValidateConstructor(mock, eventName);
            Mock = mock;
            EventName = eventName;
        }

        /// <summary>
        /// Gets the number of handlers currently subscribed to this event.
        /// </summary>
        public int Subscribers
            => MockEventHelper.TryGetRuntime(Mock, EventName, out var runtime)
                ? EventBehavior.GetSubscriberCount(runtime!, EventName!)
                : 0;

        /// <summary>
        /// Gets whether any handler has ever been subscribed to this event.
        /// </summary>
        public bool WasSubscribed
            => MockEventHelper.TryGetRuntime(Mock, EventName, out var runtime) &&
               EventBehavior.WasSubscribed(runtime!, EventName!);

        /// <summary>
        /// Registers a callback invoked whenever a handler subscribes to this event.
        /// </summary>
        public MockDelegateEvent<T1, T2, T3> OnSubscribe(Action callback)
        {
            if (callback == null)
                throw new ArgumentNullException(nameof(callback));

            EventBehavior.OnSubscribe(MockEventHelper.GetRuntime(Mock, EventName), EventName!, callback);
            return this;
        }

        /// <summary>Invokes the callback with the handler added to this event.</summary>
        public MockDelegateEvent<T1, T2, T3> OnSubscribe<THandler>(Action<THandler> callback) where THandler : Delegate?
        {
            EventBehavior.OnSubscribe(MockEventHelper.GetRuntime(Mock, EventName), EventName!, callback);
            return this;
        }

        /// <summary>
        /// Registers a callback invoked whenever a subscribed handler unsubscribes from this event.
        /// </summary>
        public MockDelegateEvent<T1, T2, T3> OnUnsubscribe(Action callback)
        {
            if (callback == null)
                throw new ArgumentNullException(nameof(callback));

            EventBehavior.OnUnsubscribe(MockEventHelper.GetRuntime(Mock, EventName), EventName!, callback);
            return this;
        }

        /// <summary>Invokes the callback with the handler removed from this event.</summary>
        public MockDelegateEvent<T1, T2, T3> OnUnsubscribe<THandler>(Action<THandler> callback) where THandler : Delegate?
        {
            EventBehavior.OnUnsubscribe(MockEventHelper.GetRuntime(Mock, EventName), EventName!, callback);
            return this;
        }

        /// <summary>
        /// Raises the event with the specified arguments.
        /// </summary>
        public void Raise(T1 arg1, T2 arg2, T3 arg3)
        {
            if (MockEventHelper.TryGetRuntime(Mock, EventName, out var runtime))
                EventBehavior.RaiseDelegate(runtime!, EventName!, arg1, arg2, arg3);
        }
    }

    /// <summary>
    /// Represents a strongly-typed handle to a four-argument delegate event on a mock.
    /// </summary>
    /// <typeparam name="T1">The first argument type.</typeparam>
    /// <typeparam name="T2">The second argument type.</typeparam>
    /// <typeparam name="T3">The third argument type.</typeparam>
    /// <typeparam name="T4">The fourth argument type.</typeparam>
    public readonly struct MockDelegateEvent<T1, T2, T3, T4>
    {
        internal readonly IMock? Mock;
        internal readonly string? EventName;

        /// <summary>
        /// Initializes a new delegate event handle for <paramref name="eventName"/> on <paramref name="mock"/>.
        /// </summary>
        public MockDelegateEvent(IMock mock, string eventName)
        {
            MockEventHelper.ValidateConstructor(mock, eventName);
            Mock = mock;
            EventName = eventName;
        }

        /// <summary>
        /// Gets the number of handlers currently subscribed to this event.
        /// </summary>
        public int Subscribers
            => MockEventHelper.TryGetRuntime(Mock, EventName, out var runtime)
                ? EventBehavior.GetSubscriberCount(runtime!, EventName!)
                : 0;

        /// <summary>
        /// Gets whether any handler has ever been subscribed to this event.
        /// </summary>
        public bool WasSubscribed
            => MockEventHelper.TryGetRuntime(Mock, EventName, out var runtime) &&
               EventBehavior.WasSubscribed(runtime!, EventName!);

        /// <summary>
        /// Registers a callback invoked whenever a handler subscribes to this event.
        /// </summary>
        public MockDelegateEvent<T1, T2, T3, T4> OnSubscribe(Action callback)
        {
            if (callback == null)
                throw new ArgumentNullException(nameof(callback));

            EventBehavior.OnSubscribe(MockEventHelper.GetRuntime(Mock, EventName), EventName!, callback);
            return this;
        }

        /// <summary>Invokes the callback with the handler added to this event.</summary>
        public MockDelegateEvent<T1, T2, T3, T4> OnSubscribe<THandler>(Action<THandler> callback) where THandler : Delegate?
        {
            EventBehavior.OnSubscribe(MockEventHelper.GetRuntime(Mock, EventName), EventName!, callback);
            return this;
        }

        /// <summary>
        /// Registers a callback invoked whenever a subscribed handler unsubscribes from this event.
        /// </summary>
        public MockDelegateEvent<T1, T2, T3, T4> OnUnsubscribe(Action callback)
        {
            if (callback == null)
                throw new ArgumentNullException(nameof(callback));

            EventBehavior.OnUnsubscribe(MockEventHelper.GetRuntime(Mock, EventName), EventName!, callback);
            return this;
        }

        /// <summary>Invokes the callback with the handler removed from this event.</summary>
        public MockDelegateEvent<T1, T2, T3, T4> OnUnsubscribe<THandler>(Action<THandler> callback) where THandler : Delegate?
        {
            EventBehavior.OnUnsubscribe(MockEventHelper.GetRuntime(Mock, EventName), EventName!, callback);
            return this;
        }

        /// <summary>
        /// Raises the event with the specified arguments.
        /// </summary>
        public void Raise(T1 arg1, T2 arg2, T3 arg3, T4 arg4)
        {
            if (MockEventHelper.TryGetRuntime(Mock, EventName, out var runtime))
                EventBehavior.RaiseDelegate(runtime!, EventName!, arg1, arg2, arg3, arg4);
        }
    }

    /// <summary>
    /// Extensions for accessing mock event handles by name.
    /// Defined on <see cref="IMock"/> so generated <see cref="IMock{T}"/> contract members always take
    /// precedence during overload resolution.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class MockEventExtensions
    {
        /// <summary>
        /// Gets an event handle for the event named <paramref name="eventName"/> on <paramref name="mock"/>.
        /// </summary>
        public static MockEvent Event(this IMock mock, string eventName) => new(mock, eventName);
    }
}
