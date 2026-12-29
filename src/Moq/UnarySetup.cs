using System;
using System.Collections.Generic;
using Moq.Sdk;

namespace Moq
{
    interface IConstantSetup<in TResult>
    {
        bool TrySet(TResult result, SetupLocation location);
    }

    // User-defined Equals may run arbitrary code. Only compare values with known
    // object equality semantics while holding the MockSlim lock.
    static class ExactArgument<T>
    {
        internal static readonly bool Supported = typeof(T).IsPrimitive || typeof(T).IsEnum ||
            typeof(T) == typeof(string) || typeof(T) == typeof(decimal) || typeof(T) == typeof(Guid);
    }

    abstract class UnarySetup(MockSlim owner) : MockSlim.Call(owner)
    {
        internal UnarySetup? Next;
        internal abstract void Register(IMockRuntime runtime);
        internal abstract void ResetCalls();
    }

    sealed class UnarySetup<TArg, TResult> : UnarySetup, IValueSetup<Func<TArg, TResult>, TResult>,
        ITypedSetup, IConstantSetup<TResult>
    {
        readonly UnaryMethod<TArg, TResult> method;
        readonly TArg argument;
        SetupLocation location;
        TArg firstArgument = default!;
        IMockSetup? setup;
        bool configured;
        TResult result = default!;

        internal UnarySetup(MockSlim owner, UnaryMethod<TArg, TResult> method, TArg argument, SetupLocation location) : base(owner)
        {
            this.method = method;
            this.argument = argument;
            this.location = location;
        }

        public bool IsTyped => true;

        public ISetup<Func<TArg, TResult>, TResult> Returns(TResult value, string? file, int line)
            => ReturnsExtension.Returns<Func<TArg, TResult>, TResult>(this, value, file, line);

        internal int Count;
        internal int VerifiedCount;

        internal override bool IsVerified => VerifiedCount >= 1;

        public IMockSetup Sdk
        {
            get
            {
                _ = Owner.Runtime;
                return setup!;
            }
        }

        internal bool Matches(string name, TArg value)
            => method.Name == name && EqualityComparer<TArg>.Default.Equals(argument, value);

        // A setup can occupy one slot in the ordered call list. Keep the actual
        // argument even when it compares equal to the configured value.
        internal MockSlim.Call RecordCall(TArg value)
        {
            if (Count++ != 0)
                return new SubsequentCall(this, value, Count);

            firstArgument = value;
            return this;
        }

        protected override IMockSetup IdentifyCall(IMockRuntime runtime) => Identify(runtime, firstArgument);

        sealed class SubsequentCall(UnarySetup<TArg, TResult> setup, TArg value, int callNumber) : MockSlim.Call(setup.Owner)
        {
            internal override bool IsVerified => setup.VerifiedCount >= callNumber;

            protected override IMockSetup IdentifyCall(IMockRuntime runtime) => setup.Identify(runtime, value);
        }

        public bool TrySet(TResult value, SetupLocation caller)
        {
            lock (Owner)
            {
                if (Owner.Materialized)
                    return false;

                if (location.Line == 0)
                    location = caller;
                result = value;
                configured = true;
                return true;
            }
        }

        internal bool TryReturn(out TResult value)
        {
            value = result;
            return configured;
        }

        // Identify intercepts before the pipeline runs. No callback or recorded
        // call is executed a second time when the SDK view is requested.
        MockSetup Identify(IMockRuntime runtime, TArg value) => SetupFactory.Identify(runtime, default(TResult),
            () => method.Invoke(runtime.Object, value), [new ValueMatcher(typeof(TArg), value)]);

        internal override void ResetCalls()
        {
            Count = 0;
            VerifiedCount = 0;
            NextCall = null;
            Sequence = 0;
            firstArgument = default!;
        }

        internal override void Register(IMockRuntime runtime)
        {
            setup = Identify(runtime, argument);
            setup.SetLocation(location);
            var pipeline = runtime.GetPipeline(setup);
            if (Count > 0 && pipeline is MockBehaviorPipeline mbp)
                mbp.AddInvokeCount(Count);
            if (configured)
                pipeline.Behaviors.Add(new ReturnsBehavior((object?)result));
        }
    }

    sealed class UnaryVerification<TArg, TResult>(
        Verification path, UnaryMethod<TArg, TResult> method, Arg<TArg> argument)
        : Verification<TResult>(path, method.Name, null)
    {
        internal override MockSetup Identify(IMockRuntime runtime, object target)
            => SetupFactory.Identify(runtime, default(TResult), () => method.Invoke(target, argument.GetValue()), [argument.ToMatcher()]);

        internal override bool TryCount(Times times, out int actual)
        {
            actual = 0;
            return !OrderedVerification.IsCollecting &&
                argument.IsExact && ExactArgument<TArg>.Supported &&
                Slim is { } state &&
                state.TryCount<TArg, TResult>(method.Contract, method.Name, argument.GetValue(), times, out actual);
        }
    }
}

namespace Moq.Sdk
{
    /// <summary>Shares one generated method invoker across setup and verification.</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public sealed class UnaryMethod<TArg, TResult>(Type contract, string name, Action<object, TArg> invoke)
    {
        internal Type Contract => contract;
        internal string Name => name;
        internal Action<object, TArg> Invoke => invoke;

        /// <summary>Captures a generated single-argument method without a per-setup closure.</summary>
        public IValueSetup<Func<TArg, TResult>, TResult> Capture(IMock mock, Arg<TArg> argument, SetupLocation location = default)
        {
            if (mock == null)
                throw new ArgumentNullException(nameof(mock));

            if (argument.IsExact && ExactArgument<TArg>.Supported &&
                mock.Object is IMockSlim { Slim: { } state } &&
                state.TrySetup(this, argument.GetValue(), location) is { } setup)
                return setup;

            return CaptureFull(mock, argument, location);
        }

        IValueSetup<Func<TArg, TResult>, TResult> CaptureFull(IMock mock, Arg<TArg> argument, SetupLocation location)
            => new SetupHandle<Func<TArg, TResult>, TResult>(SetupFactory.CaptureSetup(mock, default(TResult),
                () => invoke(mock.Object, argument.GetValue()), [argument.ToMatcher()], location));

        /// <summary>Selects a generated single-argument method for deferred verification.</summary>
        public Verification<TResult> Verify(Verification path, Arg<TArg> argument)
            => new UnaryVerification<TArg, TResult>(path, this, argument);
    }
}
