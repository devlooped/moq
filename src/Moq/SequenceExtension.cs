using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Moq
{
    /// <summary>
    /// Extensions for chaining sequential behaviors on a mock setup.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class SequenceExtension
    {
        /// <summary>
        /// Restarts the sequence at its first step after each pass.
        /// </summary>
        public static ISetup Loop(this ISetup setup)
        {
            setup.GetSequence().SetEnd(null);
            return setup;
        }

        /// <summary>
        /// Throws <see cref="InvalidOperationException"/> on every call past the last step.
        /// Async members return a faulted task instead.
        /// </summary>
        public static ISetup Throws(this ISetup setup)
        {
            ThrowsExtension.ThrowOnExhaustion(setup, _ => new InvalidOperationException("The mock sequence is exhausted."));
            return setup;
        }

        /// <summary>
        /// Advances a non-void setup to configure the behavior for the next matching invocation.
        /// After the last step, calls return the member's default unless Loop() or Throws() is specified.
        /// </summary>
        public static ISetup<TDelegate, TResult> Then<TDelegate, TResult>(this ISetup<TDelegate, TResult> setup)
        {
            var (sequence, step) = setup.AdvanceSequence();
            return new SequencedSetupHandle<TDelegate, TResult>(setup, sequence, step);
        }

        /// <summary>
        /// Advances a custom-delegate setup to configure the behavior for the next matching invocation.
        /// After the last step, calls return the member's default unless Loop() or Throws() is specified.
        /// </summary>
        public static ISetupRef<TDelegate> Then<TDelegate>(this ISetupRef<TDelegate> setup)
        {
            var (sequence, step) = setup.AdvanceSequence();
            return new SequencedSetupHandle<TDelegate>(setup, sequence, step);
        }

        /// <summary>
        /// Advances a void setup to configure the behavior for the next matching invocation.
        /// After the last step, calls return the member's default unless Loop() or Throws() is specified.
        /// </summary>
        public static ISetup<TDelegate> Then<TDelegate>(this ISetup<TDelegate> setup)
        {
            var (sequence, step) = setup.AdvanceSequence();
            return new SequencedSetupHandle<TDelegate>(setup, sequence, step);
        }

        /// <summary>
        /// Advances a setup to configure the behavior for the next matching invocation.
        /// </summary>
        [OverloadResolutionPriority(-1)]
        public static ISetup Then(this ISetup setup)
        {
            var (sequence, step) = setup.AdvanceSequence();
            return new SequencedSetupHandle(setup, sequence, step);
        }
    }
}
