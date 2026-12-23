using System;
using System.ComponentModel;
using System.Linq;
using Moq.Sdk;

namespace Moq
{
    /// <summary>
    /// Extensions for resetting recorded invocations, setups, and transient state on a mock.
    /// Defined on <see cref="IMock"/> so generated <see cref="IMock{T}"/> contract members always take
    /// precedence during overload resolution.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class ResetExtensions
    {
        /// <summary>
        /// Resets the specified parts of <paramref name="mock"/>.
        /// Defaults to <see cref="Moq.Reset.Calls"/>.
        /// </summary>
        public static void Reset(this IMock mock, Reset what = Moq.Reset.Calls)
        {
            if (mock == null)
                throw new ArgumentNullException(nameof(mock));

            if (what == 0)
                return;

            if (what == Moq.Reset.State &&
                mock.Object is IMockSlim { Slim: { Materialized: false } })
                return;

            if ((what == Moq.Reset.Calls || what == (Moq.Reset.Calls | Moq.Reset.State)) &&
                mock.Object is IMockSlim { Slim: { } slim } &&
                slim.TryResetCalls())
                return;

            var runtime = mock.Sdk;

            if ((what & Moq.Reset.Calls) != 0)
            {
                runtime.Invocations.Clear();
                foreach (var pipeline in runtime.Setups)
                {
                    if (pipeline is MockBehaviorPipeline mbp)
                        mbp.ResetInvokeCount();
                }
            }

            if ((what & Moq.Reset.Setups) != 0)
            {
                var setups = runtime.Behaviors.OfType<IMockBehaviorPipeline>().ToArray();
                for (var i = 0; i < setups.Length; i++)
                    runtime.Behaviors.Remove(setups[i]);

                PropertyBehavior.Clear(runtime);
            }

            if ((what & Moq.Reset.State) != 0)
                runtime.State.ClearCustom();

            if (what == Moq.Reset.All)
                EventBehavior.Clear(runtime);
        }
    }
}
