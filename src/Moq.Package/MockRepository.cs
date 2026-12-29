using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Moq.Sdk;
using Stunts;

#nullable enable

namespace Moq
{
    /// <summary>
    /// A container that creates and tracks mocks, enabling batch <see cref="VerifyAll"/>,
    /// <see cref="VerifyNoOtherCalls"/>, and <see cref="Reset(global::Moq.Reset)"/> operations.
    /// </summary>
    [ExcludeFromCodeCoverage]
    [CompilerGenerated]
    [global::Microsoft.CodeAnalysis.Embedded]
    partial class MockRepository
    {
        readonly List<IMock> mocks = new List<IMock>();
        DefaultValueProvider defaultValue = new DefaultValueProvider();

        /// <summary>
        /// Creates a repository using <see cref="Mock.DefaultBehavior"/> for mocks it creates.
        /// </summary>
        public MockRepository()
            : this(MockInitializer.DefaultBehavior)
        {
        }

        /// <summary>
        /// Creates a repository with the specified default <paramref name="behavior"/>.
        /// </summary>
        public MockRepository(MockBehavior behavior) => Behavior = behavior;

        /// <summary>
        /// Gets the default <see cref="MockBehavior"/> used by this repository.
        /// </summary>
        public MockBehavior Behavior { get; }

        /// <summary>Whether new mocks created by Of call base implementations by default.</summary>
        public bool CallBase { get; set; }

        /// <summary>The provider shared by new mocks created by Of for members without setups.</summary>
        public DefaultValueProvider DefaultValue
        {
            get => defaultValue;
            set => defaultValue = value ?? throw new ArgumentNullException(nameof(value));
        }

        /// <summary>
        /// Gets all mocks tracked by this repository.
        /// </summary>
        public IReadOnlyList<IMock> Mocks
        {
            get
            {
                lock (mocks)
                    return mocks.ToArray();
            }
        }

        /// <summary>
        /// Adds an existing mock to this repository for batch operations.
        /// </summary>
        public void Track(IMock mock)
        {
            if (mock == null)
                throw new ArgumentNullException(nameof(mock));

            lock (mocks)
            {
                if (!mocks.Contains(mock))
                    mocks.Add(mock);
            }
        }

        /// <summary>
        /// Invokes <paramref name="configure"/> once, tracks the configured mock, and returns its object.
        /// Uses the repository's <see cref="Behavior"/> when <paramref name="behavior"/> is omitted.
        /// </summary>
        /// <exception cref="ArgumentNullException"><paramref name="configure"/> is null.</exception>
        [MockGenerator]
        public T Of<T>(Action<IMock<T>> configure, MockBehavior? behavior = null) where T : class
        {
            if (configure == null)
                throw new ArgumentNullException(nameof(configure));

            return Create(Mock.Create<T>(behavior ?? Behavior, Array.Empty<object>()), configure).Object;
        }

        Mock<T> Create<T>(T instance, Action<IMock<T>>? configure = null) where T : class
        {
            var mock = new Mock<T>(new MockView<T>(instance), created: true);
            MockInitializer.ApplyDefaults(mock, CallBase, DefaultValue);
            configure?.Invoke(mock);
            Track(mock);
            return mock;
        }

        /// <summary>
        /// Creates and tracks a mock of <typeparamref name="T"/> using this repository's <see cref="Behavior"/>.
        /// </summary>
        [MockGenerator]
        public Mock<T> Of<T>(params object[] constructorArgs) where T : class
            => Of<T>(Behavior, constructorArgs);

        /// <summary>
        /// Creates and tracks a mock of <typeparamref name="T"/> with the specified <paramref name="behavior"/>.
        /// </summary>
        [MockGenerator]
        public Mock<T> Of<T>(MockBehavior behavior, params object[] constructorArgs) where T : class
            => Create(Mock.Create<T>(behavior, constructorArgs));

        /// <summary>
        /// Creates and tracks a mock implementing <typeparamref name="T"/> and <typeparamref name="T1"/>.
        /// </summary>
        [MockGenerator]
        public Mock<T> Of<T, T1>(params object[] constructorArgs) where T : class
            => Of<T, T1>(Behavior, constructorArgs);

        /// <summary>
        /// Creates and tracks a mock implementing <typeparamref name="T"/> and <typeparamref name="T1"/> with the specified <paramref name="behavior"/>.
        /// </summary>
        [MockGenerator]
        public Mock<T> Of<T, T1>(MockBehavior behavior, params object[] constructorArgs) where T : class
            => Create(Mock.Create<T>(behavior, constructorArgs, typeof(T1)));

        /// <summary>
        /// Creates and tracks a mock implementing <typeparamref name="T"/>, <typeparamref name="T1"/>, and <typeparamref name="T2"/>.
        /// </summary>
        [MockGenerator]
        public Mock<T> Of<T, T1, T2>(params object[] constructorArgs) where T : class
            => Of<T, T1, T2>(Behavior, constructorArgs);

        /// <summary>
        /// Creates and tracks a mock implementing <typeparamref name="T"/>, <typeparamref name="T1"/>, and <typeparamref name="T2"/> with the specified <paramref name="behavior"/>.
        /// </summary>
        [MockGenerator]
        public Mock<T> Of<T, T1, T2>(MockBehavior behavior, params object[] constructorArgs) where T : class
            => Create(Mock.Create<T>(behavior, constructorArgs, typeof(T1), typeof(T2)));

        /// <summary>
        /// Creates and tracks a mock implementing <typeparamref name="T"/>, <typeparamref name="T1"/>, <typeparamref name="T2"/>, and <typeparamref name="T3"/>.
        /// </summary>
        [MockGenerator]
        public Mock<T> Of<T, T1, T2, T3>(params object[] constructorArgs) where T : class
            => Of<T, T1, T2, T3>(Behavior, constructorArgs);

        /// <summary>
        /// Creates and tracks a mock implementing <typeparamref name="T"/>, <typeparamref name="T1"/>, <typeparamref name="T2"/>, and <typeparamref name="T3"/> with the specified <paramref name="behavior"/>.
        /// </summary>
        [MockGenerator]
        public Mock<T> Of<T, T1, T2, T3>(MockBehavior behavior, params object[] constructorArgs) where T : class
            => Create(Mock.Create<T>(behavior, constructorArgs, typeof(T1), typeof(T2), typeof(T3)));

        /// <summary>
        /// Creates and tracks a wrap mock around <paramref name="target"/> using this repository's <see cref="Behavior"/>.
        /// </summary>
        [MockGenerator]
        public Mock<T> Wrap<T>(T target, params object[] constructorArgs) where T : class
            => Wrap(Behavior, target, constructorArgs);

        /// <summary>
        /// Creates and tracks a wrap mock around <paramref name="target"/> with the specified <paramref name="behavior"/>.
        /// </summary>
        [MockGenerator]
        public Mock<T> Wrap<T>(MockBehavior behavior, T target, params object[] constructorArgs) where T : class
        {
            var mock = new Mock<T>(new MockView<T>(MockInitializer.Wrap(typeof(Mock).Assembly, behavior, target, constructorArgs)), created: true);
            Track(mock);
            return mock;
        }

        /// <summary>
        /// Calls <see cref="Verify.All(IMock)"/> on every tracked mock.
        /// Gathers failures from all mocks and throws an <see cref="AggregateException"/> if any fail.
        /// </summary>
        public void VerifyAll()
        {
            var snapshot = Mocks;
            List<Exception>? failures = null;
            for (var i = 0; i < snapshot.Count; i++)
            {
                try
                {
                    Verify.All(snapshot[i]);
                }
                catch (Exception ex)
                {
                    (failures ??= new List<Exception>()).Add(ex);
                }
            }

            if (failures != null)
                throw new AggregateException("One or more mocks failed VerifyAll.", failures);
        }

        /// <summary>
        /// Calls <see cref="Verify.NoOtherCalls(IMock)"/> on every tracked mock.
        /// Gathers failures from all mocks and throws an <see cref="AggregateException"/> if any fail.
        /// </summary>
        public void VerifyNoOtherCalls()
        {
            var snapshot = Mocks;
            List<Exception>? failures = null;
            for (var i = 0; i < snapshot.Count; i++)
            {
                try
                {
                    Verify.NoOtherCalls(snapshot[i]);
                }
                catch (Exception ex)
                {
                    (failures ??= new List<Exception>()).Add(ex);
                }
            }

            if (failures != null)
                throw new AggregateException("One or more mocks failed VerifyNoOtherCalls.", failures);
        }

        /// <summary>
        /// Calls <see cref="ResetExtensions.Reset(IMock, global::Moq.Reset)"/> on every tracked mock.
        /// </summary>
        public void Reset(global::Moq.Reset what = global::Moq.Reset.Calls)
        {
            var snapshot = Mocks;
            for (var i = 0; i < snapshot.Count; i++)
                ResetExtensions.Reset(snapshot[i], what);
        }
    }
}
#nullable restore
