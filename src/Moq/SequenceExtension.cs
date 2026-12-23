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
        /// Advances a non-void setup to configure the behavior for the next matching invocation.
        /// Once the last configured step is reached, subsequent calls repeat it.
        /// </summary>
        public static ISetup<TDelegate, TResult> Then<TDelegate, TResult>(this ISetup<TDelegate, TResult> setup)
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));

            var (sequence, step) = setup.AdvanceSequence();
            return new SequencedSetupHandle<TDelegate, TResult>(setup, sequence, step);
        }

        /// <summary>
        /// Advances a custom-delegate setup to configure the behavior for the next matching invocation.
        /// Once the last configured step is reached, subsequent calls repeat it.
        /// </summary>
        public static ISetupRef<TDelegate> Then<TDelegate>(this ISetupRef<TDelegate> setup)
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));

            var (sequence, step) = setup.AdvanceSequence();
            return new SequencedSetupHandle<TDelegate>(setup, sequence, step);
        }

        /// <summary>
        /// Advances a void setup to configure the behavior for the next matching invocation.
        /// Once the last configured step is reached, subsequent calls repeat it.
        /// </summary>
        public static ISetup<TDelegate> Then<TDelegate>(this ISetup<TDelegate> setup)
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));

            var (sequence, step) = setup.AdvanceSequence();
            return new SequencedSetupHandle<TDelegate>(setup, sequence, step);
        }

        /// <summary>
        /// Advances a setup to configure the behavior for the next matching invocation.
        /// </summary>
        [OverloadResolutionPriority(-1)]
        public static ISetup Then(this ISetup setup)
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));

            var (sequence, step) = setup.AdvanceSequence();
            return new SequencedSetupHandle(setup, sequence, step);
        }
    }
}
