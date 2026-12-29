using System;
using System.Runtime.ExceptionServices;
using Stunts;

namespace Moq.Sdk
{
    /// <summary>
    /// An <see cref="IStuntBehavior"/> that keeps track of backing delegates 
    /// for events, combining and removing handlers from them as += and -= 
    /// are invoked on the mock. Also raises events when an <see cref="EventRaiser"/> 
    /// exists in the <see cref="CallContext"/>.
    /// </summary>
    public class EventBehavior : IStuntBehavior
    {
        /// <summary>
        /// Determines whether the given invocation is an event 
        /// add or remove handler.
        /// </summary>
        public bool AppliesTo(IMethodInvocation invocation)
            => invocation.MethodBase.IsSpecialName &&
               (invocation.MethodBase.Name.StartsWith("add_", StringComparison.Ordinal) ||
               invocation.MethodBase.Name.StartsWith("remove_", StringComparison.Ordinal));

        /// <inheritdoc />
        public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
        {
            if (AppliesTo(invocation))
            {
                var accessor = invocation.MethodBase.Name;
                var adding = accessor.StartsWith("add_", StringComparison.Ordinal);
                var name = accessor.Substring(adding ? 4 : 7);
                if (CallContext<EventRaiser>.GetData() is EventRaiser raiser)
                {
                    try
                    {
                        var mock = ((IMocked)invocation.Target).Runtime;
                        mock.Invocations.Remove(invocation);
                        if (mock.State.TryGetValue<Delegate>(name, out var handler) &&
                            handler != null)
                        {
                            switch (raiser)
                            {
                                case EmptyEventRaiser _:
                                    InvokeEventArgs(handler, invocation.Target, EventArgs.Empty);
                                    break;
                                case EventArgsEventRaiser a:
                                    InvokeEventArgs(handler, invocation.Target, a.EventArgs);
                                    break;
                                case CustomEventRaiser c:
                                    InvokeDynamic(handler, c.Arguments);
                                    break;
                                default:
                                    break;
                            }
                        }
                    }
                    finally
                    {
                        CallContext<EventRaiser>.SetData(null);
                    }
                }
                else
                {
                    if (invocation.Arguments.Count == 1 &&
                        invocation.Arguments.GetValue(0) is Delegate handler)
                    {
                        var mock = ((IMocked)invocation.Target).Runtime;
                        if (adding)
                        {
                            CombineDelegate(name, handler, mock);
                            RecordSubscribe(mock, name, handler);
                        }
                        else if (RemoveDelegate(name, handler, mock))
                        {
                            RecordUnsubscribe(mock, name, handler);
                        }
                    }
                }
            }

            return next(invocation);
        }

        /// <summary>
        /// Clears all event handler subscriptions and subscription metadata stored by <see cref="EventBehavior"/> on <paramref name="runtime"/>.
        /// </summary>
        public static void Clear(IMockRuntime runtime)
        {
            if (runtime == null)
                throw new ArgumentNullException(nameof(runtime));

            runtime.State.RemoveWhere(IsEventKey);
        }

        /// <summary>
        /// Gets whether any handler has ever been subscribed to the event named <paramref name="eventName"/> on <paramref name="runtime"/>.
        /// </summary>
        public static bool WasSubscribed(IMockRuntime runtime, string eventName)
        {
            if (runtime == null)
                throw new ArgumentNullException(nameof(runtime));
            if (eventName == null)
                throw new ArgumentNullException(nameof(eventName));

            return runtime.State.TryGetValue<EventSubscriptionState>(new SubscriptionsKey(eventName), out var state) &&
                state != null &&
                state.WasSubscribed;
        }

        /// <summary>
        /// Gets the number of handlers currently subscribed to the event named <paramref name="eventName"/> on <paramref name="runtime"/>.
        /// </summary>
        public static int GetSubscriberCount(IMockRuntime runtime, string eventName)
        {
            if (runtime == null)
                throw new ArgumentNullException(nameof(runtime));
            if (eventName == null)
                throw new ArgumentNullException(nameof(eventName));

            return runtime.State.TryGetValue<EventSubscriptionState>(new SubscriptionsKey(eventName), out var state) &&
                state != null
                ? state.SubscriberCount
                : 0;
        }

        /// <summary>
        /// Registers a callback to be invoked whenever a handler subscribes to the event named <paramref name="eventName"/> on <paramref name="runtime"/>.
        /// </summary>
        public static void OnSubscribe(IMockRuntime runtime, string eventName, Action callback)
        {
            var state = GetSubscriptionState(runtime, eventName, callback);
            lock (state)
                state.OnSubscribeCallbacks += _ => callback();
        }

        /// <summary>Invokes the callback with the handler added to the event.</summary>
        public static void OnSubscribe<THandler>(IMockRuntime runtime, string eventName, Action<THandler> callback)
            where THandler : Delegate?
        {
            var state = GetSubscriptionState(runtime, eventName, callback);
            lock (state)
                state.OnSubscribeCallbacks += handler => callback((THandler)handler);
        }

        /// <summary>
        /// Registers a callback to be invoked whenever a subscribed handler unsubscribes from the event named <paramref name="eventName"/> on <paramref name="runtime"/>.
        /// </summary>
        public static void OnUnsubscribe(IMockRuntime runtime, string eventName, Action callback)
        {
            var state = GetSubscriptionState(runtime, eventName, callback);
            lock (state)
                state.OnUnsubscribeCallbacks += _ => callback();
        }

        /// <summary>Invokes the callback with the handler removed from the event.</summary>
        public static void OnUnsubscribe<THandler>(IMockRuntime runtime, string eventName, Action<THandler> callback)
            where THandler : Delegate?
        {
            var state = GetSubscriptionState(runtime, eventName, callback);
            lock (state)
                state.OnUnsubscribeCallbacks += handler => callback((THandler)handler);
        }

        /// <summary>
        /// Raises the event named <paramref name="eventName"/> on <paramref name="runtime"/> with optional <paramref name="args"/>.
        /// When <paramref name="args"/> is <see langword="null"/>, raises <see cref="EventHandler"/> (and two-parameter <see cref="EventArgs"/>)
        /// handlers with <see cref="IMockRuntime.Object"/> and <see cref="EventArgs.Empty"/>, or parameterless handlers with no arguments.
        /// </summary>
        public static void RaiseEvent(IMockRuntime runtime, string eventName, object?[]? args = null)
        {
            if (runtime == null)
                throw new ArgumentNullException(nameof(runtime));
            if (eventName == null)
                throw new ArgumentNullException(nameof(eventName));

            if (!runtime.State.TryGetValue<Delegate>(eventName, out var handler) || handler == null)
                return;

            if (args == null)
            {
                if (handler is EventHandler eh)
                {
                    eh(runtime.Object, EventArgs.Empty);
                    return;
                }

                if (handler is EventHandler<EventArgs> ehg)
                {
                    ehg(runtime.Object, EventArgs.Empty);
                    return;
                }

                if (handler is Action action)
                {
                    action();
                    return;
                }

                var parameters = handler.GetType().GetMethod("Invoke")?.GetParameters();
                if (parameters is { Length: 2 } && parameters[1].ParameterType == typeof(EventArgs))
                {
                    InvokeDynamic(handler, new object?[] { runtime.Object, EventArgs.Empty });
                    return;
                }

                InvokeDynamic(handler, Array.Empty<object?>());
                return;
            }

            if (args.Length == 0 && handler is Action emptyAction)
            {
                emptyAction();
                return;
            }

            if (args.Length == 2 && handler is EventHandler eventHandler && (args[1] == null || args[1] is EventArgs))
            {
                eventHandler(args[0], (EventArgs)args[1]!);
                return;
            }

            InvokeDynamic(handler, args);
        }

        /// <summary>
        /// Raises the event named <paramref name="eventName"/> on <paramref name="runtime"/> with the specified <paramref name="sender"/> and <paramref name="args"/>.
        /// </summary>
        public static void RaiseEvent(IMockRuntime runtime, string eventName, object? sender, EventArgs args)
        {
            if (runtime == null)
                throw new ArgumentNullException(nameof(runtime));
            if (eventName == null)
                throw new ArgumentNullException(nameof(eventName));

            if (!runtime.State.TryGetValue<Delegate>(eventName, out var handler) || handler == null)
                return;

            InvokeEventArgs(handler, sender, args);
        }

        /// <summary>
        /// Raises the typed event named <paramref name="eventName"/> on <paramref name="runtime"/> with the specified <paramref name="sender"/> and <paramref name="args"/>.
        /// </summary>
        public static void RaiseEvent<TEventArgs>(IMockRuntime runtime, string eventName, object? sender, TEventArgs args)
        {
            if (runtime == null)
                throw new ArgumentNullException(nameof(runtime));
            if (eventName == null)
                throw new ArgumentNullException(nameof(eventName));

            if (!runtime.State.TryGetValue<Delegate>(eventName, out var handler) || handler == null)
                return;

            if (handler is EventHandler<TEventArgs> typed)
            {
                typed(sender, args);
                return;
            }

            if (handler is EventHandler standard && (args == null || args is EventArgs))
            {
                standard(sender, (EventArgs)(object?)args!);
                return;
            }

            InvokeDynamic(handler, new object?[] { sender, args });
        }

        /// <summary>
        /// Raises the parameterless delegate event named <paramref name="eventName"/> on <paramref name="runtime"/>.
        /// </summary>
        public static void RaiseDelegate(IMockRuntime runtime, string eventName)
        {
            if (runtime == null)
                throw new ArgumentNullException(nameof(runtime));
            if (eventName == null)
                throw new ArgumentNullException(nameof(eventName));

            if (!runtime.State.TryGetValue<Delegate>(eventName, out var handler) || handler == null)
                return;

            if (handler is Action action)
            {
                action();
                return;
            }

            InvokeDynamic(handler, Array.Empty<object?>());
        }

        /// <summary>
        /// Raises the single-argument delegate event named <paramref name="eventName"/> on <paramref name="runtime"/>.
        /// </summary>
        public static void RaiseDelegate<T1>(IMockRuntime runtime, string eventName, T1 arg1)
        {
            if (runtime == null)
                throw new ArgumentNullException(nameof(runtime));
            if (eventName == null)
                throw new ArgumentNullException(nameof(eventName));

            if (!runtime.State.TryGetValue<Delegate>(eventName, out var handler) || handler == null)
                return;

            if (handler is Action<T1> action)
            {
                action(arg1);
                return;
            }

            InvokeDynamic(handler, new object?[] { arg1 });
        }

        /// <summary>
        /// Raises the two-argument delegate event named <paramref name="eventName"/> on <paramref name="runtime"/>.
        /// </summary>
        public static void RaiseDelegate<T1, T2>(IMockRuntime runtime, string eventName, T1 arg1, T2 arg2)
        {
            if (runtime == null)
                throw new ArgumentNullException(nameof(runtime));
            if (eventName == null)
                throw new ArgumentNullException(nameof(eventName));

            if (!runtime.State.TryGetValue<Delegate>(eventName, out var handler) || handler == null)
                return;

            if (handler is Action<T1, T2> action)
            {
                action(arg1, arg2);
                return;
            }

            InvokeDynamic(handler, new object?[] { arg1, arg2 });
        }

        /// <summary>
        /// Raises the three-argument delegate event named <paramref name="eventName"/> on <paramref name="runtime"/>.
        /// </summary>
        public static void RaiseDelegate<T1, T2, T3>(IMockRuntime runtime, string eventName, T1 arg1, T2 arg2, T3 arg3)
        {
            if (runtime == null)
                throw new ArgumentNullException(nameof(runtime));
            if (eventName == null)
                throw new ArgumentNullException(nameof(eventName));

            if (!runtime.State.TryGetValue<Delegate>(eventName, out var handler) || handler == null)
                return;

            if (handler is Action<T1, T2, T3> action)
            {
                action(arg1, arg2, arg3);
                return;
            }

            InvokeDynamic(handler, new object?[] { arg1, arg2, arg3 });
        }

        /// <summary>
        /// Raises the four-argument delegate event named <paramref name="eventName"/> on <paramref name="runtime"/>.
        /// </summary>
        public static void RaiseDelegate<T1, T2, T3, T4>(IMockRuntime runtime, string eventName, T1 arg1, T2 arg2, T3 arg3, T4 arg4)
        {
            if (runtime == null)
                throw new ArgumentNullException(nameof(runtime));
            if (eventName == null)
                throw new ArgumentNullException(nameof(eventName));

            if (!runtime.State.TryGetValue<Delegate>(eventName, out var handler) || handler == null)
                return;

            if (handler is Action<T1, T2, T3, T4> action)
            {
                action(arg1, arg2, arg3, arg4);
                return;
            }

            InvokeDynamic(handler, new object?[] { arg1, arg2, arg3, arg4 });
        }

        internal static bool IsEventKey(object key)
            => key is SubscriptionsKey ||
               (key is ValueTuple<object, Type> pair &&
                ((pair.Item1 is string && pair.Item2 == typeof(Delegate)) ||
                 pair.Item1 is SubscriptionsKey));

        static void InvokeEventArgs(Delegate handler, object? sender, object? args)
        {
            if (handler is EventHandler standard && (args == null || args is EventArgs))
            {
                standard(sender, (EventArgs)args!);
                return;
            }

            if (handler is EventHandler<EventArgs> generic && (args == null || args is EventArgs))
            {
                generic(sender, (EventArgs)args!);
                return;
            }

            InvokeDynamic(handler, new object?[] { sender, args });
        }

        static void InvokeDynamic(Delegate handler, object?[]? args)
        {
            try
            {
                handler.DynamicInvoke(args);
            }
            catch (System.Reflection.TargetInvocationException e) when (e.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(e.InnerException).Throw();
            }
        }

        static EventSubscriptionState GetSubscriptionState(IMockRuntime runtime, string eventName, Delegate callback)
        {
            if (runtime == null)
                throw new ArgumentNullException(nameof(runtime));
            if (eventName == null)
                throw new ArgumentNullException(nameof(eventName));
            if (callback == null)
                throw new ArgumentNullException(nameof(callback));

            return runtime.State.GetOrAdd(new SubscriptionsKey(eventName), static () => new EventSubscriptionState());
        }

        static void RecordSubscribe(IMockRuntime runtime, string eventName, Delegate handler)
        {
            var state = runtime.State.GetOrAdd(new SubscriptionsKey(eventName), static () => new EventSubscriptionState());
            Action<Delegate>? callbacks;
            lock (state)
            {
                state.WasSubscribed = true;
                state.SubscriberCount++;
                callbacks = state.OnSubscribeCallbacks;
            }

            callbacks?.Invoke(handler);
        }

        static void RecordUnsubscribe(IMockRuntime runtime, string eventName, Delegate handler)
        {
            if (!runtime.State.TryGetValue<EventSubscriptionState>(new SubscriptionsKey(eventName), out var state) || state == null)
                return;

            Action<Delegate>? callbacks;
            lock (state)
            {
                if (state.SubscriberCount > 0)
                    state.SubscriberCount--;
                callbacks = state.OnUnsubscribeCallbacks;
            }

            callbacks?.Invoke(handler);
        }

        static void CombineDelegate(string name, Delegate handler, IMockRuntime mock)
        {
            while (true)
            {
                if (!mock.State.TryGetValue<Delegate>(name, out var state))
                {
                    if (mock.State.TryAdd(name, handler))
                        return;
                    continue;
                }

                var newState = Delegate.Combine(state, handler);
                if (mock.State.TryUpdate(name, newState, state))
                    return;

                lock (mock.State)
                {
                    if (!mock.State.TryGetValue<Delegate>(name, out state))
                    {
                        if (mock.State.TryAdd(name, handler))
                            return;
                        continue;
                    }

                    newState = Delegate.Combine(state, handler);
                    if (mock.State.TryUpdate(name, newState, state))
                        return;
                }
            }
        }

        static bool RemoveDelegate(string name, Delegate handler, IMockRuntime mock)
        {
            while (true)
            {
                if (!mock.State.TryGetValue<Delegate>(name, out var state) || state == null)
                    return false;

                var newState = Delegate.Remove(state, handler);
                if (newState == state)
                    return false;

                if (mock.State.TryUpdate(name, newState, state))
                    return true;

                lock (mock.State)
                {
                    if (!mock.State.TryGetValue<Delegate>(name, out state) || state == null)
                        return false;

                    newState = Delegate.Remove(state, handler);
                    if (newState == state)
                        return false;

                    if (mock.State.TryUpdate(name, newState, state))
                        return true;
                }
            }
        }

        readonly struct SubscriptionsKey : IEquatable<SubscriptionsKey>
        {
            public readonly string Name;

            public SubscriptionsKey(string name) => Name = name;

            public bool Equals(SubscriptionsKey other) => string.Equals(Name, other.Name, StringComparison.Ordinal);

            public override bool Equals(object? obj) => obj is SubscriptionsKey other && Equals(other);

            public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Name);
        }

        sealed class EventSubscriptionState
        {
            public volatile bool WasSubscribed;
            public volatile int SubscriberCount;
            public Action<Delegate>? OnSubscribeCallbacks;
            public Action<Delegate>? OnUnsubscribeCallbacks;
        }
    }
}
