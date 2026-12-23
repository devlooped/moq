using System;
using System.ComponentModel;

namespace Moq
{
    /// <summary>
    /// Extensions for attaching, swapping, inspecting, or detaching a forwarding target on a mock.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class MockTargetExtensions
    {
        /// <summary>
        /// Sets or clears the target instance that receives unconfigured loose-mode calls on <paramref name="mock"/>.
        /// Pass <see langword="null"/> to detach the current target and return to default loose behavior.
        /// </summary>
        public static void SetTarget<T>(this IMock<T> mock, T? target) where T : class
        {
            if (mock == null)
                throw new ArgumentNullException(nameof(mock));

            if (target == null && mock.Object is ICompactMock { Compact: { Materialized: false } })
                return;

            MockInitializer.SetTarget(mock.Sdk, target);
        }

        /// <summary>
        /// Gets the target instance currently receiving unconfigured loose-mode calls on <paramref name="mock"/>,
        /// or <see langword="null"/> if no target is attached.
        /// </summary>
        public static T? GetTarget<T>(this IMock<T> mock) where T : class
        {
            if (mock == null)
                throw new ArgumentNullException(nameof(mock));

            if (mock.Object is ICompactMock { Compact: { Materialized: false } })
                return null;

            return MockInitializer.GetTarget(mock.Sdk) as T;
        }
    }
}
