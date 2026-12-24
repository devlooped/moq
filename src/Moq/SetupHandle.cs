using System.Diagnostics;
using Moq.Sdk;

namespace Moq
{
    interface ITypedSetup
    {
        /// <summary>
        /// Whether handlers receive the member arguments.
        /// A syntax setup sets this to <see langword="false"/> and handlers receive the invocation's argument collection.
        /// </summary>
        bool IsTyped { get; }
    }

    [DebuggerDisplay("{Sdk}")]
    class UntypedSetupHandle(IMockSetup setup, bool IsTyped = true) : ISetup, ITypedSetup
    {
        public IMockSetup Sdk => setup;

        public bool IsTyped { get; } = IsTyped;
    }

    [DebuggerDisplay("{Sdk}")]
    class SetupHandle<TDelegate>(IMockSetup setup, bool IsTyped = true) : ISetupRef<TDelegate>, ITypedSetup
    {
        public IMockSetup Sdk => setup;

        public bool IsTyped { get; } = IsTyped;
    }

    [DebuggerDisplay("{Sdk}")]
    class SetupHandle<TDelegate, TResult>(IMockSetup setup, bool IsTyped = true) : IValueSetup<TDelegate, TResult>, ITypedSetup
    {
        public IMockSetup Sdk => setup;

        public bool IsTyped { get; } = IsTyped;

        ISetup<TDelegate, TResult> IValueSetup<TDelegate, TResult>.Returns(TResult value)
            => ReturnsExtension.Returns<TDelegate, TResult>(this, value);
    }

    /// <summary>
    /// A lazy property (or indexer) setup which only invokes the getter or setter 
    /// on the mock when the setup is actually used.
    /// </summary>
    [DebuggerDisplay("{member,nq}")]
    class PropertySetupHandle<T, TGetter, TSetter, TValue> : IPropertySetup<TGetter, TSetter, TValue>, ITypedSetup where T : class
    {
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        readonly IMock<T> mock;
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        readonly string member;
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        readonly System.Action<T> getter;
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        readonly System.Action<T, TValue>? setter;
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        readonly IArgumentMatcher[] matchers;
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        IMockSetup? setup;

        public PropertySetupHandle(IMock<T> mock, string member, System.Action<T> getter, System.Action<T, TValue>? setter, IArgumentMatcher[] matchers)
        {
            this.mock = mock;
            this.member = member;
            this.getter = getter;
            this.setter = setter;
            this.matchers = matchers;
        }

        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        public IMockSetup Sdk => setup ??= SetupGetter();

        public bool IsTyped => true;

        public ISetup<TGetter, TValue> Get()
        {
            _ = Sdk;
            return this;
        }

        public ISetup<TSetter> Set(Arg<TValue> value)
        {
            if (setter == null)
                throw new System.NotSupportedException();

            var setterMatchers = new IArgumentMatcher[matchers.Length + 1];
            if (matchers.Length > 0)
                System.Array.Copy(matchers, setterMatchers, matchers.Length);
            setterMatchers[matchers.Length] = value.ToMatcher();

            var rawValue = value.GetValue();
            var captured = SetupFactory.CaptureSetup(mock, null, () => setter(mock.Object, rawValue), setterMatchers);
            return new SetupHandle<TSetter>(captured);
        }

        IMockSetup SetupGetter()
            => SetupFactory.CaptureSetup(mock, default(TValue), () => getter(mock.Object), matchers);
    }
}
