using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Moq.Sdk;

#nullable enable

namespace Moq
{
    /// <summary>
    /// Instantiates mocks for the specified types.
    /// </summary>
    [ExcludeFromCodeCoverage]
    [CompilerGenerated]
    [global::Microsoft.CodeAnalysis.Embedded]
    partial class Mock
    {
        /// <summary>
        /// Gets or sets the default <see cref="MockBehavior"/> used when creating mocks
        /// without specifying an explicit behavior. Defaults to <see cref="MockBehavior.Loose"/>.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">
        /// The value is not a valid <see cref="MockBehavior"/> value.
        /// </exception>
        public static MockBehavior DefaultBehavior
        {
            get => MockInitializer.DefaultBehavior;
            set => MockInitializer.DefaultBehavior = value;
        }

        /// <summary>
        /// Creates a mock, invokes <paramref name="configure"/> once, and returns the mocked object.
        /// Uses <see cref="DefaultBehavior"/> when <paramref name="behavior"/> is omitted.
        /// </summary>
        /// <exception cref="ArgumentNullException"><paramref name="configure"/> is null.</exception>
        [MockGenerator]
        public static T Of<T>(Action<IMock<T>> configure, MockBehavior? behavior = null) where T : class
            => CreateConfigured(configure, behavior ?? DefaultBehavior).Object;

        internal static Mock<T> CreateConfigured<T>(Action<IMock<T>> configure, MockBehavior behavior) where T : class
        {
            if (configure == null)
                throw new ArgumentNullException(nameof(configure));

            var mock = new Mock<T>(behavior);
            configure(mock);
            return mock;
        }

        /// <summary>
        /// Gets the configuration and introspection for the given mocked instance.
        /// </summary>
        /// <exception cref="ArgumentException">The <paramref name="instance"/> is not a mock.</exception>
        public static Mock<T> Get<T>(T instance) where T : class => new Mock<T>(new MockView<T>(instance), created: false);

        /// <summary>
        /// Gets the configuration and introspection for the given mocked instance 
        /// as the <typeparamref name="T"/> it implements.
        /// </summary>
        /// <exception cref="ArgumentException">The <paramref name="instance"/> is not a mock.</exception>
        /// <exception cref="InvalidCastException">The mock does not implement <typeparamref name="T"/>.</exception>
        public static Mock<T> Get<T>(object instance) where T : class => new Mock<T>(new MockView<T>((T)instance), created: false);

        /// <summary>
        /// Creates a wrap mock around an existing <paramref name="target"/> instance using <see cref="DefaultBehavior"/>.
        /// Configured setups override the target; unconfigured loose-mode calls forward to it.
        /// </summary>
        [MockGenerator]
        public static Mock<T> Wrap<T>(T target, params object[] constructorArgs) where T : class
            => Wrap(MockInitializer.DefaultBehavior, target, constructorArgs);

        /// <summary>
        /// Creates a wrap mock around an existing <paramref name="target"/> instance with the specified <paramref name="behavior"/>.
        /// </summary>
        [MockGenerator]
        public static Mock<T> Wrap<T>(MockBehavior behavior, T target, params object[] constructorArgs) where T : class
            => new Mock<T>(new MockView<T>(MockInitializer.Wrap(typeof(Mock).Assembly, behavior, target, constructorArgs)), created: true);

        /// <summary>
        /// Sets or clears the target instance that receives unconfigured loose-mode calls on <paramref name="mock"/>.
        /// </summary>
        public static void SetTarget<T>(IMock<T> mock, T? target) where T : class
            => MockTargetExtensions.SetTarget(mock, target);

        /// <summary>
        /// Gets the target instance currently receiving unconfigured loose-mode calls on <paramref name="mock"/>,
        /// or <see langword="null"/> if no target is attached.
        /// </summary>
        public static T? GetTarget<T>(IMock<T> mock) where T : class
            => MockTargetExtensions.GetTarget(mock);

        /// <summary>
        /// Verifies that the calls asserted inside <paramref name="assertions"/> occurred in chronological order across all mocks.
        /// </summary>
        public static void VerifyInOrder(Action assertions) => Verify.InOrder(assertions);

        /// <summary>
        /// Verifies that every setup registered on <paramref name="mock"/> was invoked at least once
        /// (and satisfies any explicit occurrence constraint).
        /// </summary>
        public static void VerifyAll(IMock mock) => Verify.All(mock);

        /// <summary>
        /// Fails if any recorded invocation on <paramref name="mock"/> was not matched by a prior verification.
        /// </summary>
        public static void VerifyNoOtherCalls(IMock mock) => Verify.NoOtherCalls(mock);

        /// <summary>
        /// Resets the specified parts of <paramref name="mock"/>.
        /// Defaults to <see cref="global::Moq.Reset.Calls"/>.
        /// </summary>
        public static void Reset(IMock mock, global::Moq.Reset what = global::Moq.Reset.Calls)
            => ResetExtensions.Reset(mock, what);

        /// <summary>
        /// Gets an event handle for the event named <paramref name="eventName"/> on <paramref name="mock"/>.
        /// </summary>
        public static MockEvent Event(IMock mock, string eventName)
            => MockEventExtensions.Event(mock, eventName);

        /// <summary>
        /// Creates the mock instance by using the specified types to 
        /// lookup the mock type in the assembly defining this class.
        /// </summary>
        internal static T Create<T>(MockBehavior behavior, object[] constructorArgs, params Type[] interfaces) where T : class
            => MockInitializer.CreateRegistered<T>(typeof(Mock).Assembly, behavior, interfaces, constructorArgs);
    }
}
#nullable restore
