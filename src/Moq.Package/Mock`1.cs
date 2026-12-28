using System;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Moq.Sdk;
using Stunts;

namespace Moq
{
    /// <summary>
    /// Creates a mock that inherits or implements the type <typeparamref name="T"/>, 
    /// which is set up by invoking its members on this mock.
    /// </summary>
    /// <remarks>
    /// This class is provided as source, so it can be customized by adding members 
    /// and constructors to it in a partial class, and by implementing 
    /// <see cref="OnCreated"/> to configure every mock it creates.
    /// </remarks>
    [ExcludeFromCodeCoverage]
    [CompilerGenerated]
    [global::Microsoft.CodeAnalysis.Embedded]
    partial class Mock<T> : IMock<T> where T : class
    {
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        readonly T target;
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
#nullable enable annotations
        MockView<T>? view;
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        Verification<T>? verification;
#nullable restore annotations

        MockView<T> View => view ?? (view = new MockView<T>(target));

        /// <summary>
        /// Creates a mock that inherits or implements the type <typeparamref name="T"/>.
        /// </summary>
        /// <param name="constructorArgs">Optional constructor arguments for a mocked class.</param>
        [MockGenerator]
        public Mock(params object[] constructorArgs)
            : this(MockInitializer.DefaultBehavior, constructorArgs) { }

        /// <summary>
        /// Creates a mock that inherits or implements the type <typeparamref name="T"/>.
        /// </summary>
        /// <param name="behavior">Whether the mock is loose or strict.</param>
        /// <param name="constructorArgs">Optional constructor arguments for a mocked class.</param>
        [MockGenerator]
        public Mock(MockBehavior behavior, params object[] constructorArgs)
        {
            target = Mock.Create<T>(behavior, constructorArgs);
            OnCreated();
        }

        /// <summary>
        /// Initializes the mock over the <paramref name="view"/> of a mocked instance, 
        /// invoking <see cref="OnCreated"/> if it was just <paramref name="created"/>.
        /// </summary>
        internal Mock(MockView<T> view, bool created)
        {
            target = view.Object;
            this.view = view;
            if (created)
                OnCreated();
        }

        /// <summary>
        /// Invoked after a new mock is created, to customize it.
        /// </summary>
        partial void OnCreated();

        /// <summary>
        /// The mocked object instance.
        /// </summary>
        public T Object => target;

        /// <summary>Verifies calls on this mock and the mocks its members returned.</summary>
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        public Verification<T> Verify => verification ?? (verification = SetupFactory.Verify(this));

        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        object IMock.Object => Object;

        /// <summary>
        /// The behavior of the mock.
        /// </summary>
        public MockBehavior Behavior
        {
            get => View.Behavior;
            set => View.Behavior = value;
        }

        /// <summary>
        /// The provider of default values for members that are not set up.
        /// </summary>
        public DefaultValueProvider DefaultValue
        {
            get => View.DefaultValue;
            set => View.DefaultValue = value;
        }

        /// <summary>
        /// Whether the base member implementation is invoked by default 
        /// for members that are not set up.
        /// </summary>
        public bool CallBase
        {
            get => View.CallBase;
            set => View.CallBase = value;
        }

        /// <summary>
        /// Gets a mock for setting up the <typeparamref name="TInterface"/> 
        /// implemented by the same mocked object.
        /// </summary>
        /// <exception cref="InvalidCastException">The mock does not implement <typeparamref name="TInterface"/>.</exception>
        public Mock<TInterface> As<TInterface>() where TInterface : class
            => Mock.Get<TInterface>((object)Object);
    }
}
