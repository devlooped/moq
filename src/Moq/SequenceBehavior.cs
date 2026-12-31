using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using Moq.Sdk;
using Stunts;

namespace Moq
{
    /// <summary>
    /// Represents a single step in a sequential behavior chain created by <c>.Then()</c>.
    /// </summary>
    sealed class SequenceStep
    {
        public List<CallbackBehavior> Callbacks { get; } = new();

        public ReturnsBehavior? Outcome { get; set; }

        public List<IMockBehavior> PostBehaviors { get; } = new();

        public bool IsEmpty => Outcome == null && Callbacks.Count == 0 && PostBehaviors.Count == 0;
    }

    /// <summary>
    /// Internal marker for setups whose fluent calls configure a specific <see cref="SequenceStep"/>.
    /// </summary>
    interface ISequencedSetup : ISetup
    {
        SequenceBehavior Sequence { get; }

        SequenceStep Step { get; }
    }

    /// <summary>
    /// Executes a sequence of configured <see cref="SequenceStep"/> instances on successive matching calls,
    /// returning the member's language default after the last step unless configured otherwise.
    /// </summary>
    [DebuggerDisplay("Steps = {Steps.Count}, Index = {index}", Name = "Sequence", Type = nameof(SequenceBehavior))]
    [EditorBrowsable(EditorBrowsableState.Never)]
    sealed class SequenceBehavior : IMockBehavior
    {
        readonly List<SequenceStep> steps = new();
        int index;
        bool loop;
        SequenceStep? failure;

        public SequenceBehavior(SequenceStep initialStep) => steps.Add(initialStep);

        public IReadOnlyList<SequenceStep> Steps => steps;

        public SequenceStep AddStep()
        {
            var step = new SequenceStep();
            lock (steps)
                steps.Add(step);
            return step;
        }

        public void SetEnd(SequenceStep? failure)
        {
            lock (steps)
            {
                // A trailing Then() before Loop() or Throws() hasn't configured another call.
                if (steps.Count > 1 && steps[steps.Count - 1].IsEmpty)
                    steps.RemoveAt(steps.Count - 1);

                this.failure = failure;
                loop = failure == null;
            }
        }

        public IMethodReturn Execute(IMockRuntime mock, IMethodInvocation invocation, GetNextMockBehavior next)
        {
            SequenceStep? step;
            lock (steps)
            {
                if (index >= steps.Count && loop)
                    index = 0;
                step = index < steps.Count ? steps[index++] : failure;
            }

            if (step == null || step.IsEmpty)
                return SetupFactory.CreateDefaultReturn(invocation);

            // Build the execution chain for this step: callbacks -> outcome -> post behaviors (e.g. event raise, state transition).
            var count = step.Callbacks.Count + (step.Outcome != null ? 1 : 0);
            IMethodReturn result;

            if (count == 0)
            {
                result = next().Invoke(mock, invocation, next);
            }
            else
            {
                var behaviors = new IMockBehavior[count];
                for (var i = 0; i < step.Callbacks.Count; i++)
                    behaviors[i] = step.Callbacks[i];
                if (step.Outcome != null)
                    behaviors[step.Callbacks.Count] = step.Outcome;

                var pos = 0;
                result = behaviors[0].Execute(mock, invocation, () =>
                {
                    ++pos;
                    return pos < behaviors.Length
                        ? behaviors[pos].Execute
                        : next();
                });
            }

            if (result.Exception == null && step.PostBehaviors.Count > 0)
            {
                for (var i = 0; i < step.PostBehaviors.Count; i++)
                    step.PostBehaviors[i].Execute(mock, invocation, () => (_, inv, _) => result);
            }

            return result;
        }
    }

    /// <summary>
    /// Wraps a setup so subsequent fluent calls target a specific <see cref="SequenceStep"/>.
    /// </summary>
    sealed class SequencedSetupHandle(ISetup inner, SequenceBehavior sequence, SequenceStep step)
        : ISequencedSetup, ITypedSetup
    {
        public IMockSetup Sdk => inner.Sdk;
        public SequenceBehavior Sequence => sequence;
        public SequenceStep Step => step;
        public bool IsTyped => inner is not ITypedSetup typed || typed.IsTyped;
    }

    sealed class SequencedSetupHandle<TDelegate>(ISetup inner, SequenceBehavior sequence, SequenceStep step)
        : ISetupRef<TDelegate>, ISequencedSetup, ITypedSetup
    {
        public IMockSetup Sdk => inner.Sdk;
        public SequenceBehavior Sequence => sequence;
        public SequenceStep Step => step;
        public bool IsTyped => inner is not ITypedSetup typed || typed.IsTyped;
    }

    sealed class SequencedSetupHandle<TDelegate, TResult>(ISetup inner, SequenceBehavior sequence, SequenceStep step)
        : ISetup<TDelegate, TResult>, ISequencedSetup, ITypedSetup
    {
        public IMockSetup Sdk => inner.Sdk;
        public SequenceBehavior Sequence => sequence;
        public SequenceStep Step => step;
        public bool IsTyped => inner is not ITypedSetup typed || typed.IsTyped;
    }
}
