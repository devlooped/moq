using System;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using Moq.Sdk;
using Stunts;

namespace Moq
{
    /// <summary>
    /// Adds support for recursive mocks invoked during a setup, 
    /// so that types that can be intercepted (see <see cref="Extensions.CanBeIntercepted(Type)"/>)
    /// are turned into mocks automatically.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public class RecursiveMockBehavior : IStuntBehavior
    {
        /// <summary>
        /// Only applies if there is an active setup scope.
        /// </summary>
        public bool AppliesTo(IMethodInvocation invocation)
            => SetupScope.IsActive;

        /// <summary>
        /// Ensures that a recursive mock invocation during a setup returns a 
        /// new mock instead of null.
        /// </summary>
        public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
        {
            // A member invoked on a deferred recursive mock makes it a step of the setup.
            SetupFactory.Keep(invocation.Target);

            if (invocation.MethodBase is MethodInfo info &&
                info.ReturnType != typeof(void) &&
                info.ReturnType.CanBeIntercepted())
            {
                var result = next(invocation);
                if (result.ReturnValue == null)
                {
                    // Turn the null value into a mock for the current invocation setup
                    var currentMock = ((IMocked)invocation.Target).Runtime;
                    var setup = currentMock.GetPipeline(MockContext.CurrentSetup ?? CallContext.ThrowUnexpectedNull<IMockSetup>());
                    var returnBehavior = setup.Behaviors.OfType<ReturnsBehavior>().FirstOrDefault();

                    // Setup scopes bypass existing setups, so reuse the recursive mock from a previous setup.
                    if (returnBehavior?.Value is IMocked existing && info.ReturnType.IsInstanceOfType(existing))
                        return invocation.CreateValueReturn(existing, WithOutputs(invocation, result));

                    var recursiveMock = MockRuntime.Get(CreateChild(currentMock, info.ReturnType));

                    void Keep()
                    {
                        if (setup.Behaviors.OfType<ReturnsBehavior>().FirstOrDefault() is { } returns)
                            returns.Value = recursiveMock.Object;
                        else
                            setup.Behaviors.Add(new ReturnsBehavior(recursiveMock.Object));
                    }

                    if (!SetupScope.IsVerifying && !SetupFactory.Defer(recursiveMock.Object, Keep))
                        Keep();

                    return invocation.CreateValueReturn(recursiveMock.Object, WithOutputs(invocation, result));
                }

                return result;
            }

            return next(invocation);
        }

        internal static object CreateChild(IMockRuntime currentMock, Type type, Assembly? assembly = null)
        {
            var child = MockInitializer.Create(() => MockFactory.Default.CreateMock(
                assembly ?? currentMock.Object.GetType().Assembly, type, Array.Empty<Type>(), Array.Empty<object>()), currentMock.Behavior);
            var recursiveMock = MockRuntime.Get(child);
            // The recursive mock is configured as the mock it comes from.
            recursiveMock.Behavior = currentMock.Behavior;
            recursiveMock.DefaultValue = currentMock.DefaultValue;
            // An interface has no base members, and CallBase throws for a member without
            // one instead of returning its default value.
            if (!type.IsInterface)
                recursiveMock.CallBase = currentMock.CallBase;

            // Clone the current mock's behaviors in order, except for its setups, so that
            // SetupScopeBehavior stays first in the pipeline for isolated typed captures.
            var behaviors = recursiveMock.Behaviors;
            (behaviors as ISupportInitialize)?.BeginInit();
            try
            {
                behaviors.Clear();
                foreach (var behavior in currentMock.Behaviors)
                {
                    if (behavior is not IMockBehaviorPipeline)
                        behaviors.Add(behavior);
                }
            }
            finally
            {
                (behaviors as ISupportInitialize)?.EndInit();
            }

            return child;
        }

        static IArgumentCollection WithOutputs(IMethodInvocation invocation, IMethodReturn result)
        {
            var arguments = invocation.Arguments;
            for (var i = 0; i < arguments.Count; i++)
            {
                var parameter = arguments[i].Parameter;
                if (parameter.IsOut)
                    arguments.SetValue(i, result.Outputs.GetValue(parameter.Name));
            }

            return arguments;
        }
    }
}
