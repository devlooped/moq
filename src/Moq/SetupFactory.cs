using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;

namespace Moq.Sdk
{
    /// <summary>
    /// What the members invoked within a <see cref="SetupFactory.Begin"/> scope are to its setup.
    /// </summary>
    enum CaptureMode
    {
        /// <summary>
        /// Every member invoked returns a recursive mock, the last one included, as in a verification.
        /// </summary>
        None,
        /// <summary>
        /// The member a typed setup sets up, which gets no recursive mock.
        /// </summary>
        Member,
        /// <summary>
        /// The members of a syntax setup, as <c>Child</c> and <c>Value</c> in
        /// <c>Setup(() => mock.Object.Child.Value)</c>. The last one is the member set up, and
        /// the ones before it are steps towards it, so a member keeps the recursive mock it
        /// returns only once a member is invoked on that mock.
        /// </summary>
        Chain,
    }

    /// <summary>
    /// Creates the typed setups returned by the generated <see cref="IMock{T}"/> 
    /// extensions. Not intended to be used directly.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class SetupFactory
    {
        static readonly AsyncLocal<Scope?> current = new();

        /// <summary>
        /// The mode of the <see cref="Begin"/> scope in the running execution context.
        /// </summary>
        internal static CaptureMode Mode => current.Value?.Mode ?? CaptureMode.None;

        /// <summary>
        /// Invokes a typed setup member and returns the setup it produced.
        /// </summary>
        public static ISetup<TDelegate, TResult> Capture<TDelegate, TResult>(Action invoke)
        {
            using (Begin(CaptureMode.Member))
            {
                invoke();
                return Create<TDelegate, TResult>();
            }
        }

        /// <summary>
        /// Invokes a void typed setup member and returns the setup it produced.
        /// </summary>
        public static ISetup<TDelegate> Capture<TDelegate>(Action invoke)
        {
            using (Begin(CaptureMode.Member))
            {
                invoke();
                return Create<TDelegate>();
            }
        }

        /// <summary>
        /// Invokes a typed setup member through <paramref name="member"/> so ref and out arguments can be passed.
        /// </summary>
        public static ISetup<TDelegate, TResult> Capture<TDelegate, TResult>(TDelegate member, object? argument, params object?[] arguments)
            where TDelegate : Delegate
            => Invoke<TDelegate, TResult>(member, With(argument, arguments));

        /// <summary>
        /// Invokes a void typed setup member through <paramref name="member"/> so ref and out arguments can be passed.
        /// </summary>
        public static ISetup<TDelegate> Capture<TDelegate>(TDelegate member, object? argument, params object?[] arguments)
            where TDelegate : Delegate
            => Invoke<TDelegate>(member, With(argument, arguments));

        /// <summary>
        /// Begins the scope of a setup or a verification, whose setup <see cref="Current"/>
        /// gets once its member was invoked on a mock.
        /// </summary>
        /// <param name="mode">What the members invoked in the scope are to its setup.</param>
        /// <param name="verifying">Whether the scope verifies calls: see <see cref="SetupScope.IsVerifying"/>.</param>
        internal static IDisposable Begin(CaptureMode mode = CaptureMode.None, bool verifying = false)
        {
            MockContext.CurrentSetup = null;
            return new Scope(mode, verifying);
        }

        /// <summary>
        /// Defers <paramref name="keep"/>, which keeps a recursive mock created in a
        /// <see cref="CaptureMode.Chain"/> scope, until a member is invoked on the mock: only then
        /// was it a step. Returns <see langword="false"/> outside such a scope, where the mock is kept at once.
        /// </summary>
        internal static bool Defer(object mock, Action keep)
        {
            if (current.Value is not { Mode: CaptureMode.Chain } scope)
                return false;

            scope.Deferred.Add((mock, keep));
            return true;
        }

        /// <summary>
        /// Keeps the recursive mocks deferred for <paramref name="target"/>, which a member is invoked on.
        /// </summary>
        internal static void Keep(object target)
        {
            if (current.Value is not { } scope)
                return;

            for (var i = scope.Deferred.Count - 1; i >= 0; i--)
            {
                if (scope.Deferred[i].Mock == target)
                {
                    var keep = scope.Deferred[i].Keep;
                    scope.Deferred.RemoveAt(i);
                    keep();
                }
            }
        }

        /// <summary>
        /// Creates the setup for the void member just invoked within a <see cref="Begin"/> scope.
        /// </summary>
        internal static ISetup<TDelegate> Create<TDelegate>() => new SetupHandle<TDelegate>(Current());

        /// <summary>
        /// Creates the setup for the non-void member just invoked within a <see cref="Begin"/> scope.
        /// </summary>
        internal static ISetup<TDelegate, TResult> Create<TDelegate, TResult>() => new SetupHandle<TDelegate, TResult>(Current());

        static ISetup<TDelegate, TResult> Invoke<TDelegate, TResult>(Delegate member, object?[] arguments)
        {
            if (member == null)
                throw new ArgumentNullException(nameof(member));

            using (Begin(CaptureMode.Member))
            {
                member.InvokeUnwrapped(arguments);
                return Create<TDelegate, TResult>();
            }
        }

        static ISetup<TDelegate> Invoke<TDelegate>(Delegate member, object?[] arguments)
        {
            if (member == null)
                throw new ArgumentNullException(nameof(member));

            using (Begin(CaptureMode.Member))
            {
                member.InvokeUnwrapped(arguments);
                return Create<TDelegate>();
            }
        }

        static object?[] With(object? argument, object?[] arguments)
        {
            var values = new object?[arguments.Length + 1];
            values[0] = argument;
            Array.Copy(arguments, 0, values, 1, arguments.Length);
            return values;
        }

        /// <summary>
        /// Creates a lazy setup for a read-only property.
        /// </summary>
        public static IPropertySetup<TGetter, TValue> Property<T, TGetter, TValue>(IMock<T> mock, string name, Action<T> getter) where T : class
            => new PropertySetupHandle<T, TGetter, Action<TValue>, TValue>(mock, name, getter, null, false);

        /// <summary>
        /// Creates a lazy setup for a read-write property.
        /// </summary>
        public static IPropertySetup<TGetter, TSetter, TValue> Property<T, TGetter, TSetter, TValue>(IMock<T> mock, string name, Action<T> getter, Action<T, TValue> setter) where T : class
            => new PropertySetupHandle<T, TGetter, TSetter, TValue>(mock, name, getter, setter, false);

        /// <summary>
        /// Creates a lazy setup for a read-only indexer, capturing the argument 
        /// matchers used for its arguments.
        /// </summary>
        public static IPropertySetup<TGetter, TValue> Indexer<T, TGetter, TValue>(IMock<T> mock, string name, Action<T> getter) where T : class
            => new PropertySetupHandle<T, TGetter, Action<TValue>, TValue>(mock, name, getter, null, true);

        /// <summary>
        /// Creates a lazy setup for a read-write indexer, capturing the argument 
        /// matchers used for its arguments.
        /// </summary>
        public static IPropertySetup<TGetter, TSetter, TValue> Indexer<T, TGetter, TSetter, TValue>(IMock<T> mock, string name, Action<T> getter, Action<T, TValue> setter) where T : class
            => new PropertySetupHandle<T, TGetter, TSetter, TValue>(mock, name, getter, setter, true);

        /// <summary>
        /// Gets the handlers currently subscribed to the given event on the mock, if any.
        /// </summary>
        public static TDelegate? GetEventHandler<TDelegate>(IMock mock, string name) where TDelegate : Delegate
            => MockRuntime.Get(mock.Object).State.TryGetValue<Delegate>(name, out var handler) ? handler as TDelegate : null;

        /// <summary>
        /// Gets the setup of the last member invoked on a mock within a <see cref="Begin"/> scope.
        /// </summary>
        /// <exception cref="InvalidOperationException">No member of a mock was invoked.</exception>
        /// <exception cref="UnusedMatcherException">No argument took an argument matcher pushed for the setup.</exception>
        internal static IMockSetup Current()
        {
            var setup = MockContext.CurrentSetup ?? throw new InvalidOperationException(ThisAssembly.Strings.SetupNotFound);
            MockSetup.ThrowIfUnusedMatchers(setup);
            return setup;
        }

        /// <summary>
        /// A setup scope with a <see cref="CaptureMode"/> and the recursive mocks it deferred, restored
        /// to the enclosing scope when it is disposed. It also removes the argument matchers a failed
        /// setup leaves pushed, so that the next setup does not take them.
        /// </summary>
        sealed class Scope : IDisposable
        {
            readonly SetupScope scope;
            readonly Scope? previous = current.Value;

            public Scope(CaptureMode mode, bool verifying)
            {
                scope = new SetupScope(verifying);
                Mode = mode;
                current.Value = this;
            }

            public CaptureMode Mode { get; }

            public List<(object Mock, Action Keep)> Deferred { get; } = new();

            public void Dispose()
            {
                current.Value = previous;
                scope.Dispose();
                MockSetup.TakeMatchers();
            }
        }
    }
}
