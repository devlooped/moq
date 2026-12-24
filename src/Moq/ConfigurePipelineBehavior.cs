using System;
using System.ComponentModel;
using Moq.Sdk;
using Stunts;

namespace Moq
{
    /// <summary>
    /// Configures the current invocation depending on the <see cref="MockBehavior"/> 
    /// specified for the mock.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    class ConfigurePipelineBehavior : IStuntBehavior
    {
        /// <summary>
        /// Always applies to all invocations.
        /// </summary>
        public bool AppliesTo(IMethodInvocation invocation) => true;

        /// <summary>
        /// Configures the current invocation depending on the <see cref="MockBehavior"/> 
        /// specified for the mock.
        /// </summary>
        public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
        {
            var moq = MockRuntime.Get(invocation.Target);
            if (moq.Behavior != MockBehavior.Strict)
            {
                invocation.SkipBehaviors.Add(typeof(StrictMockBehavior));
            }
            else if (!SetupScope.IsActive &&
                invocation.MethodBase.IsSpecialName &&
                invocation.MethodBase.Name.StartsWith("set_", StringComparison.Ordinal))
            {
                // A strict mock accepts a property set only in a setup. The rule is applied
                // here, from the behavior the mock has now: it can change after the mock is
                // created, and its recursive mocks and clones share the PropertyBehavior.
                invocation.SkipBehaviors.Add(typeof(PropertyBehavior));
            }

            // Ensure the Mock pipeline is always created for the matching setup
            // We need this to skip the StrictBehavior in the CallBaseBehavior
            if (SetupScope.IsActive)
            {
                var setup = MockContext.CurrentSetup ?? CallContext.ThrowUnexpectedNull<IMockSetup>();
                if (SetupFactory.GetActiveCondition(moq) is { } condition &&
                    !setup.State.Contains<ISetupCondition>())
                {
                    setup.State.Set(condition);
                }

                moq.GetPipeline(setup);
            }

            return next(invocation);
        }
    }
}
