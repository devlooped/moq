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
    public static class MockResetExtensions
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

            if (what == Moq.Reset.Calls &&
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
            }

            if (what == Moq.Reset.All)
            {
                var behavior = runtime.Behavior;
                var defaultValue = runtime.DefaultValue;
                var callBase = runtime.CallBase;
                var name = runtime.Name;

                var state = new StateBag();
                runtime.State.TryCopy<object[]>(".ctor", state);
                runtime.State = state;

                runtime.Behavior = behavior;
                runtime.DefaultValue = defaultValue;
                runtime.CallBase = callBase;
                if (name != null)
                    runtime.Name = name;
            }
        }
    }
}
