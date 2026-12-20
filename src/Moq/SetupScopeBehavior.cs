using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Moq.Sdk;
using Stunts;

namespace Moq
{
    /// <summary>
    /// A behavior that intercepts isolated typed setup captures and skips all behaviors
    /// that do not apply during a <see cref="SetupScope"/>.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    class SetupScopeBehavior : IStuntBehavior
    {
        static readonly HashSet<Type> setupScopeBehaviors = new HashSet<Type>
        {
            typeof(DefaultValueBehavior),
            typeof(MockContextBehavior),
            typeof(RecursiveMockBehavior),
            typeof(ConfigurePipelineBehavior),
            typeof(Verify.CalledBehavior),
            typeof(Verify.NotCalledBehavior)
        };

        /// <summary>
        /// Applies when an isolated typed setup capture targets this invocation or
        /// <see cref="SetupScope.IsActive"/> is <see langword="true"/>.
        /// </summary>
        public bool AppliesTo(IMethodInvocation invocation)
            => SetupFactory.CanCapture(invocation) || SetupScope.IsActive;

        /// <summary>
        /// Captures an isolated typed setup invocation immediately without running further behaviors,
        /// or skips all non-setup behaviors during a <see cref="SetupScope"/>.
        /// </summary>
        public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
        {
            if (SetupFactory.TryCapture(invocation, out var result))
                return result!;

            foreach (var behavior in MockRuntime.Get(invocation.Target).Behaviors.Where(x => !setupScopeBehaviors.Contains(x.GetType())))
            {
                invocation.SkipBehaviors.Add(behavior.GetType());
            }

            return next(invocation);
        }
    }
}
