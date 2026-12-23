using System;

namespace Moq
{
    /// <summary>
    /// Specifies which parts of a mock to reset.
    /// </summary>
    [Flags]
    public enum Reset
    {
        /// <summary>
        /// Clears recorded invocations and setup invocation counts while preserving setups, state, and configuration.
        /// </summary>
        Calls = 1 << 0,

        /// <summary>
        /// Removes configured setups while preserving recorded invocations and configuration.
        /// </summary>
        Setups = 1 << 1,

        /// <summary>
        /// Clears recorded invocations, configured setups, auto-tracked property values, event subscriptions,
        /// and custom state while preserving configuration (<see cref="IMock.Behavior"/>,
        /// <see cref="IMock.DefaultValue"/>, <see cref="IMock.CallBase"/>, mock name, and attached target).
        /// </summary>
        All = ~0,
    }
}
