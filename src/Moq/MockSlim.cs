using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using Moq.Sdk;
using Stunts;

namespace Moq
{
    /// <summary>Storage provided by compiled interface mocks before the behavior pipeline is needed.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public interface IMockSlim
    {
        /// <summary>Gets the typed setup and call history for this mock.</summary>
        MockSlim? Slim { get; }
    }

    /// <summary>Stores exact constant setups and ordered calls until a mock needs its full SDK runtime.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public sealed class MockSlim
    {
        readonly Type contract;
        readonly MockBehavior behavior;
        bool callBase;
        DefaultValueProvider? defaultValue;
        BehaviorPipeline? pipeline;
        volatile IMockRuntime? runtime;
        UnarySetup? firstSetup;
        UnarySetup? lastSetup;
        Call? firstCall;
        Call? lastCall;

        /// <summary>Initializes storage for a compiled interface mock.</summary>
        internal MockSlim(object target, Type contract, MockBehavior behavior)
        {
            Target = target;
            this.contract = contract;
            this.behavior = behavior;
        }

        internal object Target { get; }

        /// <summary>Gets whether the full SDK runtime and behavior pipeline have been materialized.</summary>
        public bool Materialized => pipeline != null;

        internal bool TrySetDefaults(bool callBase, DefaultValueProvider defaultValue)
        {
            lock (this)
            {
                if (Materialized)
                    return false;

                this.callBase = callBase;
                this.defaultValue = defaultValue;
                return true;
            }
        }

        /// <summary>Gets the SDK view, publishing it after all earlier calls have been recorded.</summary>
        public IMockRuntime Runtime => runtime ?? Initialize();

        /// <summary>Gets the behavior pipeline, including during isolated capture while initializing.</summary>
        public BehaviorPipeline Pipeline
        {
            get
            {
                if (runtime == null)
                {
                    lock (this)
                        if (pipeline == null)
                            Initialize();
                }
                return pipeline!;
            }
        }

        internal UnarySetup<TArg, TResult>? TrySetup<TArg, TResult>(UnaryMethod<TArg, TResult> method, TArg argument, SetupLocation location)
        {
            lock (this)
            {
                if (Materialized || contract != method.Contract)
                    return null;

                // Distinct handles for equal setups have their own SDK state,
                // while their return behaviors share the same pipeline.
                if (Find<TArg, TResult>(method.Name, argument) != null)
                    return null;

                var setup = new UnarySetup<TArg, TResult>(this, method, argument, location);
                if (lastSetup == null)
                    firstSetup = setup;
                else
                    lastSetup.Next = setup;
                lastSetup = setup;
                return setup;
            }
        }

        UnarySetup<TArg, TResult>? Find<TArg, TResult>(string name, TArg argument)
        {
            for (var entry = firstSetup; entry != null; entry = entry.Next)
                if (entry is UnarySetup<TArg, TResult> setup && setup.Matches(name, argument))
                    return setup;
            return null;
        }

        /// <summary>Handles a configured interface call when no ambient capture or matcher needs the pipeline.</summary>
        public bool TryInvoke<TArg, TResult>(string name, TArg argument, out TResult value)
        {
            value = default!;
            if (SetupScope.IsActive || Debugger.IsAttached || CallContext<Queue<IArgumentMatcher>>.GetData() is { Count: > 0 })
                return false;

            lock (this)
            {
                if (Materialized || Find<TArg, TResult>(name, argument) is not { } setup || !setup.TryReturn(out value))
                    return false;

                var call = setup.RecordCall(argument);
                call.Sequence = MockRecordingBehavior.NextSequence();
                if (lastCall == null)
                    firstCall = call;
                else
                    lastCall.NextCall = call;
                lastCall = call;
                call.MakeCurrent();
                return true;
            }
        }

        internal bool TryResetCalls()
        {
            lock (this)
            {
                if (Materialized)
                    return false;

                firstCall = null;
                lastCall = null;
                for (var entry = firstSetup; entry != null; entry = entry.Next)
                    entry.ResetCalls();
                Call.ClearPending(this);
                return true;
            }
        }

        internal bool TryCount<TArg, TResult>(Type declaringType, string name, TArg argument, Times times, out int actual)
        {
            lock (this)
            {
                actual = 0;
                if (Materialized || contract != declaringType)
                    return false;

                if (Find<TArg, TResult>(name, argument) is { } setup)
                {
                    actual = setup.Count;
                    if (times.Validate(actual))
                        setup.VerifiedCount = actual;
                }
                return true;
            }
        }

        /// <summary>Moves setups and history into the SDK before exposing or executing the full pipeline.</summary>
        IMockRuntime Initialize()
        {
            lock (this)
            {
                if (runtime != null)
                    return runtime;

                // DefaultMockRuntime reads IStunt.Behaviors. Isolated capture also
                // re-enters the proxy while the setup list is being transferred.
                var defaults = defaultValue ?? new DefaultValueProvider();
                defaultValue = null;
                pipeline = new BehaviorPipeline(MockInitializer.CreateBehaviors(defaults));
                var initialized = new DefaultMockRuntime((IStunt)Target);
                MockInitializer.Configure(initialized, behavior, defaults);
                if (callBase)
                    initialized.CallBase = true;
                while (firstSetup is { } setup)
                {
                    setup.Register(initialized);
                    firstSetup = setup.Next;
                    setup.Next = null;
                }
                while (firstCall is { } call)
                {
                    call.Record(initialized);
                    firstCall = call.NextCall;
                    call.NextCall = null;
                }
                lastSetup = null;
                lastCall = null;
                return runtime = initialized;
            }
        }

        internal abstract class Call(MockSlim owner) : MockContext.DeferredCall
        {
            internal readonly MockSlim Owner = owner;
            internal Call? NextCall;
            internal long Sequence;
            IMockSetup? captured;

            internal virtual bool IsVerified => false;

            internal void MakeCurrent() => Publish();

            internal static void ClearPending(MockSlim owner)
                => Unpublish(call => call is Call slimCall && slimCall.Owner == owner);

            protected abstract IMockSetup IdentifyCall(IMockRuntime runtime);

            internal void Record(IMockRuntime runtime)
            {
                captured = IdentifyCall(runtime);
                MockRecordingBehavior.RecordInvocation(runtime, captured.Invocation, Sequence, matched: true, verified: IsVerified);
            }

            protected override IMockSetup Materialize()
            {
                var runtime = Owner.Runtime;
                return captured ?? IdentifyCall(runtime);
            }
        }
    }
}
