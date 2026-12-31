using System;
using System.ComponentModel;
using System.Diagnostics;
using Moq.Sdk;
using Stunts;

namespace Moq
{
    /// <summary>
    /// A custom behavior for returning values (or throwing exceptions), so that 
    /// the actual outcome can be replaced on successive <see cref="ReturnsExtension"/> 
    /// and <see cref="ThrowsExtension"/> method calls.
    /// </summary>
    [DebuggerDisplay("{DebuggerValue}", Name = "Returns", Type = nameof(ReturnsBehavior))]
    [EditorBrowsable(EditorBrowsableState.Never)]
    class ReturnsBehavior : IMockBehavior
    {
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        Func<IArgumentCollection, object?>? getter;
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        object? value;
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        Exception? exception;
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        Func<IArgumentCollection, Exception>? exceptionGetter;
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        bool isNoOp;

        /// <summary>The mock created by navigating the setup. It is the value, or the result of the task that is the value.</summary>
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        internal object? Child { get; private set; }

        internal static ReturnsBehavior FromChild(object child, object value) => new(value) { Child = child };

        void EnsureReplaceable()
        {
            if (Child != null)
                throw new InvalidOperationException("Cannot replace a recursive mock after navigating its setup.");
        }

        public ReturnsBehavior() => isNoOp = true;

        public ReturnsBehavior(Func<IArgumentCollection, object?> valueGetter) => getter = valueGetter;

        public ReturnsBehavior(object? value)
        {
            Value = value;
            getter = _ => value;
        }

        public ReturnsBehavior(Exception exception)
        {
            Exception = exception;
        }

        public ReturnsBehavior(Func<IArgumentCollection, Exception> exceptionFactory)
        {
            ExceptionGetter = exceptionFactory;
        }

        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        public object? Value
        {
            get => value;
            set
            {
                EnsureReplaceable();
                this.value = value;
                exception = null;
                exceptionGetter = null;
                isNoOp = false;
                getter = _ => this.value;
            }
        }

        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        public Func<IArgumentCollection, object?> ValueGetter
        {
            get => getter!;
            set
            {
                // Clear previous constant value or exception, if any.
                EnsureReplaceable();
                this.value = null;
                exception = null;
                exceptionGetter = null;
                isNoOp = false;
                getter = value;
            }
        }

        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        public Exception? Exception
        {
            get => exception;
            set
            {
                EnsureReplaceable();
                this.value = null;
                getter = null;
                exceptionGetter = null;
                isNoOp = false;
                exception = value;
            }
        }

        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        public Func<IArgumentCollection, Exception>? ExceptionGetter
        {
            get => exceptionGetter;
            set
            {
                EnsureReplaceable();
                this.value = null;
                getter = null;
                exception = null;
                isNoOp = false;
                exceptionGetter = value;
            }
        }

        public void SetNoOp()
        {
            EnsureReplaceable();
            value = null;
            getter = null;
            exception = null;
            exceptionGetter = null;
            isNoOp = true;
        }

        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        object DebuggerValue => (object?)exception ?? (object?)exceptionGetter ?? value ?? (isNoOp ? "<void>" : "<function>");

        public IMethodReturn Execute(IMockRuntime mock, IMethodInvocation invocation, GetNextMockBehavior next)
        {
            if (exception != null)
                return invocation.CreateExceptionReturn(exception);

            if (exceptionGetter != null)
                return invocation.CreateExceptionReturn(exceptionGetter(invocation.Arguments) ?? throw new InvalidOperationException("Exception factory returned null."));

            if (isNoOp)
                return invocation.CreateValueReturn(null, invocation.Arguments);

            var returned = getter!(invocation.Arguments);
            if (returned is ValueTaskResult result)
                returned = result.Record(invocation);
            return invocation.CreateValueReturn(returned, invocation.Arguments);
        }
    }
}
