using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Moq.Sdk;
using Stunts;

namespace Moq
{
    /// <summary>
    /// Extensions for raising events after a mock member invocation succeeds.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class RaisesExtension
    {
        #region MockEvent

        /// <summary>
        /// Raises <paramref name="event"/> after the configured invocation succeeds.
        /// </summary>
        public static TSetup Raises<TSetup>(this TSetup setup, MockEvent @event) where TSetup : ISetup
        {
            ValidateSetup(setup);
            ValidateEvent(@event.Mock, @event.EventName, nameof(@event));

            setup.AddPostBehavior(new RaisesBehavior((_, _) => @event.Raise()));
            return setup;
        }

        /// <summary>
        /// Raises <paramref name="event"/> with the specified <paramref name="args"/> after the configured invocation succeeds.
        /// </summary>
        public static TSetup Raises<TSetup>(this TSetup setup, MockEvent @event, EventArgs args) where TSetup : ISetup
        {
            ValidateSetup(setup);
            ValidateEvent(@event.Mock, @event.EventName, nameof(@event));

            setup.AddPostBehavior(new RaisesBehavior((_, _) => @event.Raise(args)));
            return setup;
        }

        /// <summary>
        /// Raises <paramref name="event"/> with the specified <paramref name="sender"/> and <paramref name="args"/>
        /// after the configured invocation succeeds.
        /// </summary>
        public static TSetup Raises<TSetup>(this TSetup setup, MockEvent @event, object? sender, EventArgs args) where TSetup : ISetup
        {
            ValidateSetup(setup);
            ValidateEvent(@event.Mock, @event.EventName, nameof(@event));

            setup.AddPostBehavior(new RaisesBehavior((_, _) => @event.Raise(sender, args)));
            return setup;
        }

        /// <summary>
        /// Raises <paramref name="event"/> with event arguments produced by <paramref name="argsFactory"/>
        /// after the configured invocation succeeds.
        /// </summary>
        public static TSetup Raises<TSetup>(this TSetup setup, MockEvent @event, Func<EventArgs> argsFactory) where TSetup : ISetup
        {
            ValidateSetup(setup);
            ValidateEvent(@event.Mock, @event.EventName, nameof(@event));
            if (argsFactory == null)
                throw new ArgumentNullException(nameof(argsFactory));

            setup.AddPostBehavior(new RaisesBehavior((_, _) => @event.Raise(argsFactory())));
            return setup;
        }

        #endregion

        #region MockEvent<TEventArgs>

        /// <summary>
        /// Raises <paramref name="event"/> with the specified <paramref name="args"/> after the configured invocation succeeds.
        /// </summary>
        public static TSetup Raises<TSetup, TEventArgs>(this TSetup setup, MockEvent<TEventArgs> @event, TEventArgs args) where TSetup : ISetup
        {
            ValidateSetup(setup);
            ValidateEvent(@event.Mock, @event.EventName, nameof(@event));

            setup.AddPostBehavior(new RaisesBehavior((_, _) => @event.Raise(args)));
            return setup;
        }

        /// <summary>
        /// Raises <paramref name="event"/> with the specified <paramref name="sender"/> and <paramref name="args"/>
        /// after the configured invocation succeeds.
        /// </summary>
        public static TSetup Raises<TSetup, TEventArgs>(this TSetup setup, MockEvent<TEventArgs> @event, object? sender, TEventArgs args) where TSetup : ISetup
        {
            ValidateSetup(setup);
            ValidateEvent(@event.Mock, @event.EventName, nameof(@event));

            setup.AddPostBehavior(new RaisesBehavior((_, _) => @event.Raise(sender, args)));
            return setup;
        }

        /// <summary>
        /// Raises <paramref name="event"/> with event arguments produced by <paramref name="argsFactory"/>
        /// after the configured invocation succeeds.
        /// </summary>
        public static TSetup Raises<TSetup, TEventArgs>(this TSetup setup, MockEvent<TEventArgs> @event, Func<TEventArgs> argsFactory) where TSetup : ISetup
        {
            ValidateSetup(setup);
            ValidateEvent(@event.Mock, @event.EventName, nameof(@event));
            if (argsFactory == null)
                throw new ArgumentNullException(nameof(argsFactory));

            setup.AddPostBehavior(new RaisesBehavior((_, _) => @event.Raise(argsFactory())));
            return setup;
        }

        /// <summary>
        /// Raises <paramref name="event"/> with event arguments computed from the invocation arguments
        /// after the configured invocation succeeds.
        /// </summary>
        [OverloadResolutionPriority(-1)]
        public static TSetup Raises<TSetup, TEventArgs>(this TSetup setup, MockEvent<TEventArgs> @event, Func<IArgumentCollection, TEventArgs> argsFactory) where TSetup : ISetup
        {
            ValidateSetup(setup);
            ValidateEvent(@event.Mock, @event.EventName, nameof(@event));
            if (argsFactory == null)
                throw new ArgumentNullException(nameof(argsFactory));

            setup.AddPostBehavior(new RaisesBehavior((_, args) => @event.Raise(argsFactory(args))));
            return setup;
        }

        /// <summary>
        /// Raises <paramref name="event"/> with event arguments computed from the first invocation argument
        /// after the configured invocation succeeds.
        /// </summary>
        public static ISetup<Func<T1, TResult>, TResult> Raises<T1, TResult, TEventArgs>(this ISetup<Func<T1, TResult>, TResult> setup, MockEvent<TEventArgs> @event, Func<T1, TEventArgs> argsFactory)
        {
            ValidateSetup(setup);
            ValidateEvent(@event.Mock, @event.EventName, nameof(@event));
            if (argsFactory == null)
                throw new ArgumentNullException(nameof(argsFactory));

            if (setup is ITypedSetup { IsTyped: false } && argsFactory is Func<IArgumentCollection, TEventArgs> syntax)
                setup.AddPostBehavior(new RaisesBehavior((_, args) => @event.Raise(syntax(args))));
            else
                setup.AddPostBehavior(new RaisesBehavior((_, args) => @event.Raise(argsFactory((T1)args.GetValue(0)!))));

            return setup;
        }

        /// <summary>
        /// Raises <paramref name="event"/> with event arguments computed from the first two invocation arguments
        /// after the configured invocation succeeds.
        /// </summary>
        public static ISetup<Func<T1, T2, TResult>, TResult> Raises<T1, T2, TResult, TEventArgs>(this ISetup<Func<T1, T2, TResult>, TResult> setup, MockEvent<TEventArgs> @event, Func<T1, T2, TEventArgs> argsFactory)
        {
            ValidateSetup(setup);
            ValidateEvent(@event.Mock, @event.EventName, nameof(@event));
            if (argsFactory == null)
                throw new ArgumentNullException(nameof(argsFactory));

            setup.AddPostBehavior(new RaisesBehavior((_, args) => @event.Raise(argsFactory((T1)args.GetValue(0)!, (T2)args.GetValue(1)!))));
            return setup;
        }

        /// <summary>
        /// Raises <paramref name="event"/> with event arguments computed from the first three invocation arguments
        /// after the configured invocation succeeds.
        /// </summary>
        public static ISetup<Func<T1, T2, T3, TResult>, TResult> Raises<T1, T2, T3, TResult, TEventArgs>(this ISetup<Func<T1, T2, T3, TResult>, TResult> setup, MockEvent<TEventArgs> @event, Func<T1, T2, T3, TEventArgs> argsFactory)
        {
            ValidateSetup(setup);
            ValidateEvent(@event.Mock, @event.EventName, nameof(@event));
            if (argsFactory == null)
                throw new ArgumentNullException(nameof(argsFactory));

            setup.AddPostBehavior(new RaisesBehavior((_, args) => @event.Raise(argsFactory((T1)args.GetValue(0)!, (T2)args.GetValue(1)!, (T3)args.GetValue(2)!))));
            return setup;
        }

        /// <summary>
        /// Raises <paramref name="event"/> with event arguments computed from the first four invocation arguments
        /// after the configured invocation succeeds.
        /// </summary>
        public static ISetup<Func<T1, T2, T3, T4, TResult>, TResult> Raises<T1, T2, T3, T4, TResult, TEventArgs>(this ISetup<Func<T1, T2, T3, T4, TResult>, TResult> setup, MockEvent<TEventArgs> @event, Func<T1, T2, T3, T4, TEventArgs> argsFactory)
        {
            ValidateSetup(setup);
            ValidateEvent(@event.Mock, @event.EventName, nameof(@event));
            if (argsFactory == null)
                throw new ArgumentNullException(nameof(argsFactory));

            setup.AddPostBehavior(new RaisesBehavior((_, args) => @event.Raise(argsFactory((T1)args.GetValue(0)!, (T2)args.GetValue(1)!, (T3)args.GetValue(2)!, (T4)args.GetValue(3)!))));
            return setup;
        }

        /// <summary>
        /// Raises <paramref name="event"/> with event arguments computed from the first invocation argument
        /// after the configured void invocation succeeds.
        /// </summary>
        public static ISetup<Action<T1>> Raises<T1, TEventArgs>(this ISetup<Action<T1>> setup, MockEvent<TEventArgs> @event, Func<T1, TEventArgs> argsFactory)
        {
            ValidateSetup(setup);
            ValidateEvent(@event.Mock, @event.EventName, nameof(@event));
            if (argsFactory == null)
                throw new ArgumentNullException(nameof(argsFactory));

            if (setup is ITypedSetup { IsTyped: false } && argsFactory is Func<IArgumentCollection, TEventArgs> syntax)
                setup.AddPostBehavior(new RaisesBehavior((_, args) => @event.Raise(syntax(args))));
            else
                setup.AddPostBehavior(new RaisesBehavior((_, args) => @event.Raise(argsFactory((T1)args.GetValue(0)!))));

            return setup;
        }

        /// <summary>
        /// Raises <paramref name="event"/> with event arguments computed from the first two invocation arguments
        /// after the configured void invocation succeeds.
        /// </summary>
        public static ISetup<Action<T1, T2>> Raises<T1, T2, TEventArgs>(this ISetup<Action<T1, T2>> setup, MockEvent<TEventArgs> @event, Func<T1, T2, TEventArgs> argsFactory)
        {
            ValidateSetup(setup);
            ValidateEvent(@event.Mock, @event.EventName, nameof(@event));
            if (argsFactory == null)
                throw new ArgumentNullException(nameof(argsFactory));

            setup.AddPostBehavior(new RaisesBehavior((_, args) => @event.Raise(argsFactory((T1)args.GetValue(0)!, (T2)args.GetValue(1)!))));
            return setup;
        }

        /// <summary>
        /// Raises <paramref name="event"/> with event arguments computed from the first three invocation arguments
        /// after the configured void invocation succeeds.
        /// </summary>
        public static ISetup<Action<T1, T2, T3>> Raises<T1, T2, T3, TEventArgs>(this ISetup<Action<T1, T2, T3>> setup, MockEvent<TEventArgs> @event, Func<T1, T2, T3, TEventArgs> argsFactory)
        {
            ValidateSetup(setup);
            ValidateEvent(@event.Mock, @event.EventName, nameof(@event));
            if (argsFactory == null)
                throw new ArgumentNullException(nameof(argsFactory));

            setup.AddPostBehavior(new RaisesBehavior((_, args) => @event.Raise(argsFactory((T1)args.GetValue(0)!, (T2)args.GetValue(1)!, (T3)args.GetValue(2)!))));
            return setup;
        }

        /// <summary>
        /// Raises <paramref name="event"/> with event arguments computed from the first four invocation arguments
        /// after the configured void invocation succeeds.
        /// </summary>
        public static ISetup<Action<T1, T2, T3, T4>> Raises<T1, T2, T3, T4, TEventArgs>(this ISetup<Action<T1, T2, T3, T4>> setup, MockEvent<TEventArgs> @event, Func<T1, T2, T3, T4, TEventArgs> argsFactory)
        {
            ValidateSetup(setup);
            ValidateEvent(@event.Mock, @event.EventName, nameof(@event));
            if (argsFactory == null)
                throw new ArgumentNullException(nameof(argsFactory));

            setup.AddPostBehavior(new RaisesBehavior((_, args) => @event.Raise(argsFactory((T1)args.GetValue(0)!, (T2)args.GetValue(1)!, (T3)args.GetValue(2)!, (T4)args.GetValue(3)!))));
            return setup;
        }

        #endregion

        #region MockDelegateEvent

        /// <summary>
        /// Raises <paramref name="event"/> after the configured invocation succeeds.
        /// </summary>
        public static TSetup Raises<TSetup>(this TSetup setup, MockDelegateEvent @event) where TSetup : ISetup
        {
            ValidateSetup(setup);
            ValidateEvent(@event.Mock, @event.EventName, nameof(@event));

            setup.AddPostBehavior(new RaisesBehavior((_, _) => @event.Raise()));
            return setup;
        }

        /// <summary>
        /// Raises <paramref name="event"/> with <paramref name="arg1"/> after the configured invocation succeeds.
        /// </summary>
        public static TSetup Raises<TSetup, T1>(this TSetup setup, MockDelegateEvent<T1> @event, T1 arg1) where TSetup : ISetup
        {
            ValidateSetup(setup);
            ValidateEvent(@event.Mock, @event.EventName, nameof(@event));

            setup.AddPostBehavior(new RaisesBehavior((_, _) => @event.Raise(arg1)));
            return setup;
        }

        /// <summary>
        /// Raises <paramref name="event"/> with an argument produced by <paramref name="argFactory"/>
        /// after the configured invocation succeeds.
        /// </summary>
        public static TSetup Raises<TSetup, T1>(this TSetup setup, MockDelegateEvent<T1> @event, Func<T1> argFactory) where TSetup : ISetup
        {
            ValidateSetup(setup);
            ValidateEvent(@event.Mock, @event.EventName, nameof(@event));
            if (argFactory == null)
                throw new ArgumentNullException(nameof(argFactory));

            setup.AddPostBehavior(new RaisesBehavior((_, _) => @event.Raise(argFactory())));
            return setup;
        }

        /// <summary>
        /// Raises <paramref name="event"/> with an argument computed from the invocation arguments
        /// after the configured invocation succeeds.
        /// </summary>
        [OverloadResolutionPriority(-1)]
        public static TSetup Raises<TSetup, T1>(this TSetup setup, MockDelegateEvent<T1> @event, Func<IArgumentCollection, T1> argFactory) where TSetup : ISetup
        {
            ValidateSetup(setup);
            ValidateEvent(@event.Mock, @event.EventName, nameof(@event));
            if (argFactory == null)
                throw new ArgumentNullException(nameof(argFactory));

            setup.AddPostBehavior(new RaisesBehavior((_, args) => @event.Raise(argFactory(args))));
            return setup;
        }

        /// <summary>
        /// Raises <paramref name="event"/> with an argument computed from the first invocation argument
        /// after the configured invocation succeeds.
        /// </summary>
        public static ISetup<Func<TArg1, TResult>, TResult> Raises<TArg1, TResult, T1>(this ISetup<Func<TArg1, TResult>, TResult> setup, MockDelegateEvent<T1> @event, Func<TArg1, T1> argFactory)
        {
            ValidateSetup(setup);
            ValidateEvent(@event.Mock, @event.EventName, nameof(@event));
            if (argFactory == null)
                throw new ArgumentNullException(nameof(argFactory));

            if (setup is ITypedSetup { IsTyped: false } && argFactory is Func<IArgumentCollection, T1> syntax)
                setup.AddPostBehavior(new RaisesBehavior((_, args) => @event.Raise(syntax(args))));
            else
                setup.AddPostBehavior(new RaisesBehavior((_, args) => @event.Raise(argFactory((TArg1)args.GetValue(0)!))));

            return setup;
        }

        /// <summary>
        /// Raises <paramref name="event"/> with an argument computed from the first invocation argument
        /// after the configured void invocation succeeds.
        /// </summary>
        public static ISetup<Action<TArg1>> Raises<TArg1, T1>(this ISetup<Action<TArg1>> setup, MockDelegateEvent<T1> @event, Func<TArg1, T1> argFactory)
        {
            ValidateSetup(setup);
            ValidateEvent(@event.Mock, @event.EventName, nameof(@event));
            if (argFactory == null)
                throw new ArgumentNullException(nameof(argFactory));

            if (setup is ITypedSetup { IsTyped: false } && argFactory is Func<IArgumentCollection, T1> syntax)
                setup.AddPostBehavior(new RaisesBehavior((_, args) => @event.Raise(syntax(args))));
            else
                setup.AddPostBehavior(new RaisesBehavior((_, args) => @event.Raise(argFactory((TArg1)args.GetValue(0)!))));

            return setup;
        }

        /// <summary>
        /// Raises <paramref name="event"/> with the specified arguments after the configured invocation succeeds.
        /// </summary>
        public static TSetup Raises<TSetup, T1, T2>(this TSetup setup, MockDelegateEvent<T1, T2> @event, T1 arg1, T2 arg2) where TSetup : ISetup
        {
            ValidateSetup(setup);
            ValidateEvent(@event.Mock, @event.EventName, nameof(@event));

            setup.AddPostBehavior(new RaisesBehavior((_, _) => @event.Raise(arg1, arg2)));
            return setup;
        }

        /// <summary>
        /// Raises <paramref name="event"/> with the specified arguments after the configured invocation succeeds.
        /// </summary>
        public static TSetup Raises<TSetup, T1, T2, T3>(this TSetup setup, MockDelegateEvent<T1, T2, T3> @event, T1 arg1, T2 arg2, T3 arg3) where TSetup : ISetup
        {
            ValidateSetup(setup);
            ValidateEvent(@event.Mock, @event.EventName, nameof(@event));

            setup.AddPostBehavior(new RaisesBehavior((_, _) => @event.Raise(arg1, arg2, arg3)));
            return setup;
        }

        /// <summary>
        /// Raises <paramref name="event"/> with the specified arguments after the configured invocation succeeds.
        /// </summary>
        public static TSetup Raises<TSetup, T1, T2, T3, T4>(this TSetup setup, MockDelegateEvent<T1, T2, T3, T4> @event, T1 arg1, T2 arg2, T3 arg3, T4 arg4) where TSetup : ISetup
        {
            ValidateSetup(setup);
            ValidateEvent(@event.Mock, @event.EventName, nameof(@event));

            setup.AddPostBehavior(new RaisesBehavior((_, _) => @event.Raise(arg1, arg2, arg3, arg4)));
            return setup;
        }

        #endregion

        #region String fallback

        /// <summary>
        /// Raises the event named <paramref name="eventName"/> on the target mock after the configured invocation succeeds.
        /// </summary>
        public static TSetup Raises<TSetup>(this TSetup setup, string eventName) where TSetup : ISetup
        {
            ValidateSetup(setup);
            ValidateEventName(eventName);

            setup.AddPostBehavior(new RaisesBehavior((mock, _) => EventBehavior.RaiseEvent(mock, eventName)));
            return setup;
        }

        /// <summary>
        /// Raises the event named <paramref name="eventName"/> on the target mock with <paramref name="args"/>
        /// after the configured invocation succeeds.
        /// </summary>
        public static TSetup Raises<TSetup>(this TSetup setup, string eventName, EventArgs args) where TSetup : ISetup
        {
            ValidateSetup(setup);
            ValidateEventName(eventName);

            setup.AddPostBehavior(new RaisesBehavior((mock, _) => EventBehavior.RaiseEvent(mock, eventName, mock.Object, args)));
            return setup;
        }

        /// <summary>
        /// Raises the event named <paramref name="eventName"/> on the target mock with the specified <paramref name="args"/>
        /// after the configured invocation succeeds.
        /// </summary>
        public static TSetup Raises<TSetup>(this TSetup setup, string eventName, params object?[] args) where TSetup : ISetup
        {
            ValidateSetup(setup);
            ValidateEventName(eventName);

            var capturedArgs = args ?? Array.Empty<object?>();
            setup.AddPostBehavior(new RaisesBehavior((mock, _) => EventBehavior.RaiseEvent(mock, eventName, capturedArgs)));
            return setup;
        }

        #endregion

        static void ValidateSetup(ISetup setup)
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));
        }

        static void ValidateEvent(IMock? mock, string? eventName, string paramName)
        {
            if (mock == null || string.IsNullOrEmpty(eventName))
                throw new ArgumentException("Event handle is not initialized.", paramName);
        }

        static void ValidateEventName(string eventName)
        {
            if (eventName == null)
                throw new ArgumentNullException(nameof(eventName));
            if (eventName.Length == 0)
                throw new ArgumentException("Event name cannot be empty.", nameof(eventName));
        }

        [DebuggerDisplay("Raises", Name = "Raises", Type = nameof(RaisesBehavior))]
        [EditorBrowsable(EditorBrowsableState.Never)]
        sealed class RaisesBehavior(Action<IMockRuntime, IArgumentCollection> raise) : IPostExecutionBehavior
        {
            public IMethodReturn Execute(IMockRuntime mock, IMethodInvocation invocation, GetNextMockBehavior next)
            {
                var result = next().Invoke(mock, invocation, next);
                if (result.Exception == null)
                    raise(mock, invocation.Arguments);
                return result;
            }
        }
    }
}
