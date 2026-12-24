using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Threading;
using Stunts;

namespace Moq.Sdk
{
    /// <summary>
    /// Default implementation of <see cref="IMockBehaviorPipeline"/>, which 
    /// provides a sub-pipeline of behaviors within the <see cref="IStunt"/>'s 
    /// <see cref="BehaviorPipeline"/>, which is only run if the current invocation 
    /// matches the <see cref="Setup"/>.
    /// </summary>
    [DebuggerDisplay("{Setup}")]
    public class MockBehaviorPipeline : IMockBehaviorPipeline
    {
        int invokeCount;

        /// <inheritdoc />
        public MockBehaviorPipeline(IMockSetup setup) => Setup = setup;

        /// <inheritdoc />
        [DebuggerBrowsable(DebuggerBrowsableState.Collapsed)]
        public ObservableCollection<IMockBehavior> Behaviors { get; } = new ObservableCollection<IMockBehavior>();

        /// <inheritdoc />
        public IMockSetup Setup { get; }

        /// <summary>
        /// Gets the number of times this setup pipeline has been matched and executed.
        /// </summary>
        public int InvokeCount => Volatile.Read(ref invokeCount);

        /// <summary>
        /// Resets <see cref="InvokeCount"/> to zero.
        /// </summary>
        public void ResetInvokeCount() => Interlocked.Exchange(ref invokeCount, 0);

        /// <summary>
        /// Adds <paramref name="delta"/> to <see cref="InvokeCount"/> (used when materializing deferred mocks).
        /// </summary>
        public void AddInvokeCount(int delta)
        {
            if (delta > 0)
                Interlocked.Add(ref invokeCount, delta);
        }

        /// <summary>
        /// Delegates to any attached <see cref="ISetupCondition"/> and <see cref="IMockSetup.AppliesTo(IMethodInvocation)"/>
        /// to determine if the current behavior applies to the given invocation.
        /// </summary>
        public bool AppliesTo(IMethodInvocation invocation)
        {
            if (invocation == null)
                throw new ArgumentNullException(nameof(invocation));

            if (Setup.State.TryGetValue<ISetupCondition>(out var condition) && condition != null)
            {
                if ((invocation.Target as IMocked)?.Runtime is not { } runtime ||
                    !condition.AppliesTo(runtime, invocation))
                {
                    return false;
                }
            }

            return Setup.AppliesTo(invocation);
        }

        /// <summary>
        /// Executes the effective sub-pipeline that a <see cref="IMockBehavior"/> provides, 
        /// where all sub-pipeline behaviors automatically apply to the invocation, since they 
        /// are filtered as a whole according to the <see cref="Setup"/>.
        /// </summary>
        public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
        {
            var mock = (invocation.Target as IMocked)?.Runtime ?? throw new ArgumentException(ThisAssembly.Strings.TargetNotMock);

            // NOTE: the mock behavior is like a sub-pipeline within the overall stunt 
            // behavior pipeline, where all the behaviors added automatically apply 
            // since they all share the same AppliesTo implementation, which is the setup 
            // itself.

            // Regardless of the configured mock behaviors or subsequent pipeline behaviors, 
            // we have matched a call, meaning the strict mode behavior, if configured at all, 
            // should always be skipped, since we consider this a successfull match.
            invocation.SkipBehavior<StrictMockBehavior>();

            Interlocked.Increment(ref invokeCount);
            MockRecordingBehavior.MarkMatched(mock, invocation);

            // Apply deferred captures now that the full setup match is confirmed.
            var matchers = Setup.Matchers;
            var argCount = Math.Min(matchers.Length, invocation.Arguments.Count);
            for (var i = 0; i < argCount; i++)
            {
                if (matchers[i] is ICapturingMatcher capturing)
                    capturing.ApplyCapture(invocation.Arguments.GetValue(i));
            }

            if (Behaviors.Count == 0)
                return next(invocation);

            var index = 0;
            var result = Behaviors[0].Execute(mock, invocation, () =>
            {
                ++index;
                return (index < Behaviors.Count) ?
                    Behaviors[index].Execute :
                    // Adapt the GetNextBehavior to our mock version
                    new ExecuteMockDelegate((m, i, n) => next(i));
            });

            return result;
        }
    }
}
