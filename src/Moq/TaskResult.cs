using System;
using System.Threading.Tasks;
using Moq.Sdk;
using Stunts;

namespace Moq
{
    /// <summary>
    /// Sets up and verifies the result of members that return a <see cref="Task{TResult}"/> or a <see cref="ValueTask{TResult}"/>.
    /// </summary>
    public static class TaskResultExtensions
    {
        extension<TDelegate, TResult>(ISetup<TDelegate, Task<TResult>> setup)
        {
            /// <summary>Sets the result of the completed task the member returns.</summary>
            public TResult Result { set => setup.Returns(value, null, 0); }
        }

        extension<TDelegate, TResult>(ISetup<TDelegate, ValueTask<TResult>> setup)
        {
            /// <summary>Sets the result of the completed task the member returns.</summary>
            public TResult Result { set => setup.Returns(value, null, 0); }
        }

        extension<TResult>(Verification<Task<TResult>> verification)
        {
            /// <summary>
            /// Selects the results of the recorded calls whose task ran to completion. Counting it counts the calls themselves.
            /// </summary>
            public Verification<TResult> Result => new ResultVerification<TResult>(verification, static (_, task) =>
                task is Task<TResult> { Status: TaskStatus.RanToCompletion } completed ? completed.Result : null);
        }

        extension<TResult>(Verification<ValueTask<TResult>> verification)
        {
            /// <summary>
            /// Selects the results of the recorded calls. Counting it counts the calls themselves.
            /// </summary>
            /// <remarks>
            /// The result can only be followed when a setup supplied it as a value, since the
            /// code under test owns any other <see cref="ValueTask{TResult}"/>, which can only be consumed once.
            /// </remarks>
            public Verification<TResult> Result => new ResultVerification<TResult>(verification, static (call, task) =>
                task is ValueTask<TResult> ? ValueTaskResult.Get(call) : null);
        }
    }

    /// <summary>Follows task results without adding another invocation to the verification path.</summary>
    sealed class ResultVerification<TResult> : Verification<TResult>
    {
        readonly Verification source;
        readonly Func<IMethodInvocation, object?, object?> unwrap;

        internal ResultVerification(Verification source, Func<IMethodInvocation, object?, object?> unwrap) : base(source, ".Result")
        {
            this.source = source;
            this.unwrap = unwrap;
        }

        internal override MockSetup Identify(IMockRuntime runtime, object target) => source.Identify(runtime, target);

        internal override bool TryCount(Times times, out int actual) => source.TryCount(times, out actual);

        internal override object? FollowReturn(IMethodInvocation call, object? returned) => unwrap(call, source.FollowReturn(call, returned));
    }

    /// <summary>
    /// Remembers the result of the value tasks that setups create, so that verification never has to consume one.
    /// </summary>
    sealed class ValueTaskResult(object task, object? result)
    {
        const string ContextKey = "Moq.ValueTaskResult";
        readonly object? result = result;

        /// <summary>Boxes a value task completed with <paramref name="result"/>.</summary>
        internal static object Create<TResult>(TResult result)
        {
            object task = new ValueTask<TResult>(result);
            return typeof(TResult).IsValueType ? task : new ValueTaskResult(task, result);
        }

        /// <summary>Boxes a value task that completes with an exception, so it has no result to follow.</summary>
        internal static object Failed(object task) => new ValueTaskResult(task, null);

        internal object Record(IMethodInvocation call)
        {
            // Compiled proxies can rebox the ValueTask. Keep the result (including null)
            // on this invocation, without comparing or consuming the task.
            call.Context[ContextKey] = this;
            return task;
        }

        internal static object? Get(IMethodInvocation call)
        {
            // Skipping an unknown call would let Never pass for calls that were made.
            if (!call.Context.TryGetValue(ContextKey, out var value) || value is not ValueTaskResult known)
                throw new InvalidOperationException("Cannot verify calls on the result of a ValueTask that Moq did not create. " +
                    "Set up the member with the result itself instead of a ValueTask.");
            return known.result;
        }
    }
}
