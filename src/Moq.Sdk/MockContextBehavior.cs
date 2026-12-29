using System;
using System.Diagnostics;
using Stunts;

namespace Moq.Sdk
{
    /// <summary>
    /// Core behavior that allows tracking invocations and building setups from them. 
    /// <para>
    /// Sets the <see cref="CallContext{IMethodInvocation}"/> 
    /// as well as the <see cref="CallContext{IMockSetup}"/>, used in 
    /// <see cref="MockContext.CurrentInvocation"/> and <see cref="MockContext.CurrentSetup"/> 
    /// respectively.
    /// </para>
    /// </summary>
    public class MockContextBehavior : IStuntBehavior
    {
        /// <summary>
        /// Returns <see langword="true"/> since it tracks all invocations.
        /// </summary>
        public bool AppliesTo(IMethodInvocation invocation) => true;

        /// <summary>
        /// Implements the tracking of invocations for the excuted invocations.
        /// </summary>
        public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
        {
            // Allows subsequent extension methods on the fluent API to retrieve the 
            // current invocation being performed via the MockContext, and the setup 
            // it makes with the matchers that may have been pushed to the MockSetup context.
            MockContext.Track(invocation);

            // While debugging, capture invocation stack traces for easier 
            // troubleshooting
            if (Debugger.IsAttached)
                invocation.Context[nameof(Environment.StackTrace)] = invocation.GetStackTrace();

            var result = next(invocation);
            // The context does not keep the invocation alive, and a behavior can read it from there.
            GC.KeepAlive(invocation);
            return result;
        }
    }
}