using System;
using System.Threading;
using Stunts;

namespace Moq.Sdk
{
    /// <summary>
    /// Provides information about the current mock call 
    /// context.
    /// </summary>
    public static class MockContext
    {
        // A deferred call flows with the execution context just like the two SDK
        // entries. Build their full representations only when a caller reads them.
        static readonly AsyncLocal<DeferredCall?> pending = new();

        internal static void Materialize()
        {
            if (pending.Value is not { } call)
                return;

            var setup = call.Materialize();
            pending.Value = null;
            CurrentInvocation = setup.Invocation;
            CurrentSetup = setup;
        }

        /// <summary>Defers creation of SDK objects for an intercepted call until they are observed.</summary>
        [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
        public abstract class DeferredCall
        {
            /// <summary>Publishes this call in the current execution context.</summary>
            protected void Publish() => pending.Value = this;

            /// <summary>Clears any pending deferred call in the current execution context matching <paramref name="predicate"/>.</summary>
            protected static void Unpublish(Predicate<DeferredCall> predicate)
            {
                if (pending.Value is { } call && predicate(call))
                    pending.Value = null;
            }

            /// <summary>Records the invocation of a value-returning member in its original position.</summary>
            protected static void RecordInvocation(IMockRuntime runtime, IMethodInvocation invocation)
            {
                if (runtime.Invocations is MockRecordingBehavior.History history)
                    history.Record(invocation);
                else
                    runtime.Invocations.Add(invocation);
            }

            /// <summary>Gets the setup and invocation for this call.</summary>
            protected internal abstract IMockSetup Materialize();
        }

        /// <summary>
        /// The most recent invocation performed on the mock, tracked 
        /// by the <see cref="MockContextBehavior"/>.
        /// </summary>
        public static IMethodInvocation? CurrentInvocation
        {
            get => CallContext<IMethodInvocation>.GetData();
            set => CallContext<IMethodInvocation>.SetData(value);
        }

        /// <summary>
        /// The last invocation on the mock, turned into an <see cref="IMockSetup"/> 
        /// ready for use together with the <see cref="IMockRuntime.GetPipeline(IMockSetup)"/> 
        /// method to locate the matching <see cref="IMockBehaviorPipeline"/> to add new behaviors
        /// when a matching invocation is performed.
        /// </summary>
        /// <remarks>
        /// This property is also tracked and populated by the 
        /// <see cref="MockContextBehavior"/>.
        /// </remarks>
        public static IMockSetup? CurrentSetup
        {
            get => CallContext<IMockSetup>.GetData();
            set => CallContext<IMockSetup>.SetData(value);
        }
    }
}
