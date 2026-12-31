using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Moq.Sdk;
using Stunts;

namespace Moq
{
    /// <summary>
    /// Marker interface for post-execution behaviors (such as event raising and state transitions)
    /// that belong to a setup or a <see cref="SequenceStep"/>.
    /// </summary>
    interface IPostExecutionBehavior : IMockBehavior
    {
    }

    /// <summary>
    /// Helpers for applying behaviors to setups.
    /// </summary>
    static class SetupExtensions
    {
        // Only fill missing locations (properties and expanded params). A generated
        // method captures the start of the setup, even across a multiline chain.
        internal static TSetup At<TSetup>(this TSetup setup, string? file, int line) where TSetup : ISetup
        {
            if (line > 0 && setup is not ITypedSetup { IsTyped: false })
            {
                var sdk = setup.Sdk;
                if (!sdk.State.Contains<SetupLocation>())
                    sdk.SetLocation(new(file, line));
            }
            return setup;
        }

        internal static void SetLocation(this IMockSetup setup, SetupLocation location)
        {
            if (location.Line > 0 && !string.IsNullOrEmpty(location.File))
                setup.State.TryAdd(location);
        }

        internal static IMockRuntime GetRuntime(this ISetup setup) => MockRuntime.Get(setup.Sdk.Invocation.Target);

        internal static IMockBehaviorPipeline GetPipeline(this ISetup setup) => setup.GetRuntime().GetPipeline(setup.Sdk);

        internal static (SequenceBehavior Sequence, SequenceStep NextStep) AdvanceSequence(this ISetup setup)
        {
            var sequence = setup.GetSequence();
            return (sequence, sequence.AddStep());
        }

        internal static SequenceBehavior GetSequence(this ISetup setup)
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));
            if (setup is ISequencedSetup sequenced)
                return sequenced.Sequence;

            var pipeline = setup.GetPipeline();
            var existingSequence = pipeline.Behaviors.OfType<SequenceBehavior>().FirstOrDefault();
            if (existingSequence != null)
                return existingSequence;

            // Move existing step behaviors into step 0 of the new sequence.
            var firstStep = new SequenceStep();
            var toRemove = new List<IMockBehavior>();
            for (var i = 0; i < pipeline.Behaviors.Count; i++)
            {
                var b = pipeline.Behaviors[i];
                if (b is CallbackBehavior cb)
                {
                    firstStep.Callbacks.Add(cb);
                    toRemove.Add(b);
                }
                else if (b is ReturnsBehavior rb)
                {
                    firstStep.Outcome = rb;
                    toRemove.Add(b);
                }
                else if (b is IPostExecutionBehavior)
                {
                    // Non-sequenced post-behaviors wrap next() in reverse insertion order so they unwind FIFO.
                    firstStep.PostBehaviors.Insert(0, b);
                    toRemove.Add(b);
                }
            }

            for (var i = 0; i < toRemove.Count; i++)
                pipeline.Behaviors.Remove(toRemove[i]);

            var sequence = new SequenceBehavior(firstStep);
            pipeline.Behaviors.Add(sequence);
            return sequence;
        }

        /// <summary>
        /// Applies a handler for the setup's capture path.
        /// A syntax setup passes the invocation's argument collection.
        /// A typed setup passes the member arguments.
        /// </summary>
        internal static void SetHandlerResult<TResult>(this ISetup setup, Delegate handler, Func<TResult, object?> adapt)
        {
            if (setup is ITypedSetup { IsTyped: false } && handler is Func<IArgumentCollection, TResult> syntax)
                setup.SetReturnValue(args => adapt(syntax(args)));
            else
                setup.SetReturnValue(args => adapt((TResult)handler.InvokeWith(args)!));
        }

        /// <summary>
        /// Applies a callback for the setup's capture path.
        /// A syntax setup passes the invocation's argument collection.
        /// A typed setup passes the member arguments.
        /// </summary>
        internal static void AddHandler(this ISetup setup, Delegate handler)
        {
            if (setup is ITypedSetup { IsTyped: false } && handler is Action<IArgumentCollection> syntax)
                setup.AddCallback(syntax);
            else
                setup.AddCallback(args => handler.InvokeWith(args), handler.HasRefOut());
        }

        internal static void SetNoOpReturn(this ISetup setup)
        {
            if (setup is ISequencedSetup sequenced)
            {
                if (sequenced.Step.Outcome != null)
                    sequenced.Step.Outcome.SetNoOp();
                else
                    sequenced.Step.Outcome = new ReturnsBehavior();
                return;
            }

            var pipeline = setup.GetPipeline();
            if (pipeline.Behaviors.OfType<ReturnsBehavior>().FirstOrDefault() is { } returns)
                returns.SetNoOp();
            else
                pipeline.Behaviors.Add(new ReturnsBehavior());
        }

        internal static void SetReturnValue(this ISetup setup, object? value)
        {
            if (setup is ISequencedSetup sequenced)
            {
                if (sequenced.Step.Outcome != null)
                    sequenced.Step.Outcome.Value = value;
                else
                    sequenced.Step.Outcome = new ReturnsBehavior(value);
                return;
            }

            var pipeline = setup.GetPipeline();
            if (pipeline.Behaviors.OfType<ReturnsBehavior>().FirstOrDefault() is { } returns)
                returns.Value = value;
            else
                pipeline.Behaviors.Add(new ReturnsBehavior(value));
        }

        internal static void SetReturnValue(this ISetup setup, Func<IArgumentCollection, object?> getter)
        {
            if (setup is ISequencedSetup sequenced)
            {
                if (sequenced.Step.Outcome != null)
                    sequenced.Step.Outcome.ValueGetter = getter;
                else
                    sequenced.Step.Outcome = new ReturnsBehavior(getter);
                return;
            }

            var pipeline = setup.GetPipeline();
            if (pipeline.Behaviors.OfType<ReturnsBehavior>().FirstOrDefault() is { } returns)
                returns.ValueGetter = getter;
            else
                pipeline.Behaviors.Add(new ReturnsBehavior(getter));
        }

        internal static void SetException(this ISetup setup, Exception exception)
        {
            if (setup is ISequencedSetup sequenced)
            {
                if (sequenced.Step.Outcome != null)
                    sequenced.Step.Outcome.Exception = exception;
                else
                    sequenced.Step.Outcome = new ReturnsBehavior(exception);
                return;
            }

            var pipeline = setup.GetPipeline();
            if (pipeline.Behaviors.OfType<ReturnsBehavior>().FirstOrDefault() is { } returns)
                returns.Exception = exception;
            else
                pipeline.Behaviors.Add(new ReturnsBehavior(exception));
        }

        internal static void SetExceptionFactory(this ISetup setup, Func<IArgumentCollection, Exception> exceptionFactory)
        {
            if (setup is ISequencedSetup sequenced)
            {
                if (sequenced.Step.Outcome != null)
                    sequenced.Step.Outcome.ExceptionGetter = exceptionFactory;
                else
                    sequenced.Step.Outcome = new ReturnsBehavior(exceptionFactory);
                return;
            }

            var pipeline = setup.GetPipeline();
            if (pipeline.Behaviors.OfType<ReturnsBehavior>().FirstOrDefault() is { } returns)
                returns.ExceptionGetter = exceptionFactory;
            else
                pipeline.Behaviors.Add(new ReturnsBehavior(exceptionFactory));
        }

        internal static void AddCallback(this ISetup setup, Action<IArgumentCollection> callback, bool setsOutputs = false)
        {
            if (setup is ISequencedSetup sequenced)
            {
                sequenced.Step.Callbacks.Add(new CallbackBehavior(callback, setsOutputs));
                return;
            }

            var pipeline = setup.GetPipeline();
            // Callbacks run in the order they were added, before any other behaviors.
            pipeline.Behaviors.Insert(pipeline.Behaviors.OfType<CallbackBehavior>().Count(), new CallbackBehavior(callback, setsOutputs));
        }

        internal static void AddPostBehavior(this ISetup setup, IPostExecutionBehavior behavior)
        {
            if (setup is ISequencedSetup sequenced)
            {
                sequenced.Step.PostBehaviors.Add(behavior);
                return;
            }

            var pipeline = setup.GetPipeline();
            // Post behaviors run before ReturnsBehavior short-circuits the pipeline, wrapping next()
            // so they observe the result and run after the return value is produced.
            // Inserting at CallbackBehavior count wraps earlier post-behaviors inside later ones,
            // so their post-actions unwind in FIFO registration order.
            var insertIndex = pipeline.Behaviors.OfType<CallbackBehavior>().Count();
            pipeline.Behaviors.Insert(insertIndex, behavior);
        }

        /// <summary>
        /// Invokes a delegate matching the member signature with the invocation arguments, 
        /// propagating back any ref/out values it sets.
        /// </summary>
        internal static object? InvokeWith(this Delegate handler, IArgumentCollection arguments)
        {
            var values = new object?[arguments.Count];
            for (var i = 0; i < values.Length; i++)
                values[i] = arguments.GetValue(i);

            var result = handler.InvokeUnwrapped(values);

            for (var i = 0; i < values.Length; i++)
            {
                if (arguments[i].Parameter.ParameterType.IsByRef)
                    arguments.SetValue(i, values[i]);
            }

            return result;
        }

        /// <summary>
        /// Invokes a delegate with the given values, which receive any ref/out values it sets,
        /// throwing what it throws rather than a <see cref="TargetInvocationException"/>.
        /// </summary>
        internal static object? InvokeUnwrapped(this Delegate target, object?[] values)
        {
            try
            {
                return target.DynamicInvoke(values);
            }
            catch (TargetInvocationException e) when (e.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                throw;
            }
        }

        /// <summary>
        /// Whether the delegate sets any ref/out values.
        /// </summary>
        internal static bool HasRefOut(this Delegate handler)
            => handler.GetMethodInfo().GetParameters().Any(x => x.ParameterType.IsByRef) ||
               handler.GetType().GetMethod("Invoke")?.GetParameters().Any(x => x.ParameterType.IsByRef) == true;
    }
}
