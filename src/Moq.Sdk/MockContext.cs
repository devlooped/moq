using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading;
using Stunts;

namespace Moq.Sdk
{
    /// <summary>
    /// Provides information about the current mock call 
    /// context.
    /// </summary>
    /// <remarks>
    /// The last call made in a <see cref="SetupScope"/> is kept until the scope ends, since it can be 
    /// set up until then. Any other call is available for as long as the mock keeps it, typically in 
    /// <see cref="IMockRuntime.Invocations"/>: the context does not keep the mock alive.
    /// </remarks>
    public static class MockContext
    {
        // An invocation references its mock, and so everything the mock returns. The execution 
        // context can outlive them all, so only a call that can still be set up is held in it.
        static readonly AsyncLocal<CurrentCall?> current = new();

        // The setups of calls that are not held. A setup references its invocation, 
        // which does not keep an entry of this table alive.
        static readonly ConditionalWeakTable<IMethodInvocation, IMockSetup> setups = new();

        /// <summary>
        /// The most recent invocation performed on the mock, tracked 
        /// by the <see cref="MockContextBehavior"/>.
        /// </summary>
        public static IMethodInvocation? CurrentInvocation
        {
            get => current.Value?.Invocation;
            set => current.Value = new HeldCall(value, CurrentSetup);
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
            get => current.Value?.Setup;
            set => current.Value = new HeldCall(CurrentInvocation, value);
        }

        /// <summary>
        /// Clears the <see cref="CurrentInvocation"/> and the <see cref="CurrentSetup"/>.
        /// </summary>
        public static void Clear() => current.Value = null;

        /// <summary>
        /// Makes current a call that <paramref name="mock"/> records with the given <paramref name="sequence"/>
        /// number once its <see cref="IMocked.Runtime"/> is created, which happens when the call is read.
        /// </summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static void Track(WeakReference<IMocked> mock, long sequence)
            => current.Value = new DeferredCall(mock, sequence);

        /// <summary>
        /// Makes <paramref name="invocation"/> current, taking the argument matchers pushed for it.
        /// </summary>
        internal static void Track(IMethodInvocation invocation)
        {
            if (SetupScope.IsActive)
            {
                current.Value = new HeldCall(invocation, MockSetup.Freeze(invocation));
                return;
            }

            // Without matchers, the setup can be created from the invocation when it is read.
            if (MockSetup.HasMatchers)
            {
                var setup = MockSetup.Freeze(invocation);
                setups.Remove(invocation);
                setups.Add(invocation, setup);
            }

            current.Value = new InvokedCall(invocation);
        }

        /// <summary>
        /// Releases the call held for a setup, when the outermost <see cref="SetupScope"/> ends.
        /// </summary>
        internal static void EndSetup()
        {
            if (current.Value is HeldCall)
                current.Value = null;
        }

        abstract class CurrentCall
        {
            public abstract IMethodInvocation? Invocation { get; }

            public virtual IMockSetup? Setup
                => Invocation is { } invocation ? setups.GetValue(invocation, MockSetup.FromValues) : null;
        }

        sealed class HeldCall(IMethodInvocation? invocation, IMockSetup? setup) : CurrentCall
        {
            public override IMethodInvocation? Invocation => invocation;

            public override IMockSetup? Setup => setup;
        }

        sealed class InvokedCall(IMethodInvocation invocation) : CurrentCall
        {
            readonly WeakReference<IMethodInvocation> invocation = new(invocation);

            public override IMethodInvocation? Invocation
                => invocation.TryGetTarget(out var target) ? target : null;
        }

        sealed class DeferredCall(WeakReference<IMocked> mock, long sequence) : CurrentCall
        {
            public override IMethodInvocation? Invocation
                => mock.TryGetTarget(out var target) && target.Runtime.Invocations is MockRecordingBehavior.History history ?
                    history.Find(sequence) : null;
        }
    }
}
