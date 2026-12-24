using System;
using Stunts;

namespace Moq.Sdk
{
    /// <summary>
    /// An optional runtime condition attached to an <see cref="IMockSetup"/> that participates
    /// in setup identity and filters whether a setup pipeline applies to an invocation.
    /// </summary>
    public interface ISetupCondition : IEquatable<ISetupCondition>
    {
        /// <summary>
        /// Determines whether the condition is satisfied for the given <paramref name="invocation"/> on <paramref name="runtime"/>.
        /// </summary>
        bool AppliesTo(IMockRuntime runtime, IMethodInvocation invocation);
    }
}
