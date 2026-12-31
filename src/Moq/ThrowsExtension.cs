using System;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Stunts;

namespace Moq
{
    /// <summary>
    /// Extensions for throwing exceptions from mock invocations.
    /// </summary>
    /// <remarks>
    /// Immediately after <c>Then()</c>, an exception configures one step.
    /// After a value in a <c>Then()</c> chain or after <c>ReturnsMany(...)</c>,
    /// it applies to every call past the last step. Factories run for each such call.
    /// </remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class ThrowsExtension
    {
        static readonly MethodInfo fromException = typeof(Task).GetMethods()
            .First(x => x.Name == nameof(Task.FromException) && x.IsGenericMethodDefinition);

        /// <summary>
        /// Specifies the type of exception to throw when the member is invoked.
        /// Async members return a faulted task instead.
        /// </summary>
        public static ISetup Throws<TException>(this ISetup setup) where TException : Exception, new()
            => setup.Throws(() => new TException());

        /// <summary>
        /// Specifies the exception to throw when the member is invoked.
        /// Async members return a faulted task instead.
        /// </summary>
        public static TSetup Throws<TSetup>(this TSetup setup, Exception exception) where TSetup : ISetup
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));
            if (exception == null)
                throw new ArgumentNullException(nameof(exception));

            ApplyException(setup, _ => exception, fixedException: exception);
            return setup;
        }

        /// <summary>
        /// Specifies a factory that produces the exception to throw when the member is invoked.
        /// Async members return a faulted task instead.
        /// </summary>
        public static TSetup Throws<TSetup>(this TSetup setup, Func<Exception> exceptionFactory) where TSetup : ISetup
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));
            if (exceptionFactory == null)
                throw new ArgumentNullException(nameof(exceptionFactory));

            ApplyException(setup, _ => exceptionFactory() ?? throw new InvalidOperationException("Exception factory returned null."));
            return setup;
        }

        /// <summary>
        /// Specifies a factory receiving the invocation arguments that produces the exception to throw.
        /// Async members return a faulted task instead.
        /// </summary>
        [OverloadResolutionPriority(-1)]
        public static TSetup Throws<TSetup>(this TSetup setup, Func<IArgumentCollection, Exception> exceptionFactory) where TSetup : ISetup
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));
            if (exceptionFactory == null)
                throw new ArgumentNullException(nameof(exceptionFactory));

            ApplyException(setup, args => exceptionFactory(args) ?? throw new InvalidOperationException("Exception factory returned null."));
            return setup;
        }

        /// <summary>
        /// Specifies a factory receiving the first argument that produces the exception to throw.
        /// </summary>
        public static ISetup<Func<T1, TResult>, TResult> Throws<T1, TResult>(this ISetup<Func<T1, TResult>, TResult> setup, Func<T1, Exception> exceptionFactory)
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));
            if (exceptionFactory == null)
                throw new ArgumentNullException(nameof(exceptionFactory));

            if (setup is ITypedSetup { IsTyped: false } && exceptionFactory is Func<IArgumentCollection, Exception> syntax)
                ApplyException(setup, args => syntax(args) ?? throw new InvalidOperationException("Exception factory returned null."));
            else
                ApplyException(setup, args => exceptionFactory((T1)args.GetValue(0)!) ?? throw new InvalidOperationException("Exception factory returned null."));

            return setup;
        }

        /// <summary>
        /// Specifies a factory receiving the first two arguments that produces the exception to throw.
        /// </summary>
        public static ISetup<Func<T1, T2, TResult>, TResult> Throws<T1, T2, TResult>(this ISetup<Func<T1, T2, TResult>, TResult> setup, Func<T1, T2, Exception> exceptionFactory)
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));
            if (exceptionFactory == null)
                throw new ArgumentNullException(nameof(exceptionFactory));

            ApplyException(setup, args => exceptionFactory((T1)args.GetValue(0)!, (T2)args.GetValue(1)!) ?? throw new InvalidOperationException("Exception factory returned null."));
            return setup;
        }

        /// <summary>
        /// Specifies a factory receiving the first three arguments that produces the exception to throw.
        /// </summary>
        public static ISetup<Func<T1, T2, T3, TResult>, TResult> Throws<T1, T2, T3, TResult>(this ISetup<Func<T1, T2, T3, TResult>, TResult> setup, Func<T1, T2, T3, Exception> exceptionFactory)
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));
            if (exceptionFactory == null)
                throw new ArgumentNullException(nameof(exceptionFactory));

            ApplyException(setup, args => exceptionFactory((T1)args.GetValue(0)!, (T2)args.GetValue(1)!, (T3)args.GetValue(2)!) ?? throw new InvalidOperationException("Exception factory returned null."));
            return setup;
        }

        /// <summary>
        /// Specifies a factory receiving the first four arguments that produces the exception to throw.
        /// </summary>
        public static ISetup<Func<T1, T2, T3, T4, TResult>, TResult> Throws<T1, T2, T3, T4, TResult>(this ISetup<Func<T1, T2, T3, T4, TResult>, TResult> setup, Func<T1, T2, T3, T4, Exception> exceptionFactory)
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));
            if (exceptionFactory == null)
                throw new ArgumentNullException(nameof(exceptionFactory));

            ApplyException(setup, args => exceptionFactory((T1)args.GetValue(0)!, (T2)args.GetValue(1)!, (T3)args.GetValue(2)!, (T4)args.GetValue(3)!) ?? throw new InvalidOperationException("Exception factory returned null."));
            return setup;
        }

        /// <summary>
        /// Specifies a factory receiving the first argument that produces the exception to throw from a void member.
        /// </summary>
        public static ISetup<Action<T1>> Throws<T1>(this ISetup<Action<T1>> setup, Func<T1, Exception> exceptionFactory)
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));
            if (exceptionFactory == null)
                throw new ArgumentNullException(nameof(exceptionFactory));

            if (setup is ITypedSetup { IsTyped: false } && exceptionFactory is Func<IArgumentCollection, Exception> syntax)
                ApplyException(setup, args => syntax(args) ?? throw new InvalidOperationException("Exception factory returned null."));
            else
                ApplyException(setup, args => exceptionFactory((T1)args.GetValue(0)!) ?? throw new InvalidOperationException("Exception factory returned null."));

            return setup;
        }

        /// <summary>
        /// Specifies a factory receiving the first two arguments that produces the exception to throw from a void member.
        /// </summary>
        public static ISetup<Action<T1, T2>> Throws<T1, T2>(this ISetup<Action<T1, T2>> setup, Func<T1, T2, Exception> exceptionFactory)
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));
            if (exceptionFactory == null)
                throw new ArgumentNullException(nameof(exceptionFactory));

            ApplyException(setup, args => exceptionFactory((T1)args.GetValue(0)!, (T2)args.GetValue(1)!) ?? throw new InvalidOperationException("Exception factory returned null."));
            return setup;
        }

        /// <summary>
        /// Specifies a factory receiving the first three arguments that produces the exception to throw from a void member.
        /// </summary>
        public static ISetup<Action<T1, T2, T3>> Throws<T1, T2, T3>(this ISetup<Action<T1, T2, T3>> setup, Func<T1, T2, T3, Exception> exceptionFactory)
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));
            if (exceptionFactory == null)
                throw new ArgumentNullException(nameof(exceptionFactory));

            ApplyException(setup, args => exceptionFactory((T1)args.GetValue(0)!, (T2)args.GetValue(1)!, (T3)args.GetValue(2)!) ?? throw new InvalidOperationException("Exception factory returned null."));
            return setup;
        }

        /// <summary>
        /// Specifies a factory receiving the first four arguments that produces the exception to throw from a void member.
        /// </summary>
        public static ISetup<Action<T1, T2, T3, T4>> Throws<T1, T2, T3, T4>(this ISetup<Action<T1, T2, T3, T4>> setup, Func<T1, T2, T3, T4, Exception> exceptionFactory)
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));
            if (exceptionFactory == null)
                throw new ArgumentNullException(nameof(exceptionFactory));

            ApplyException(setup, args => exceptionFactory((T1)args.GetValue(0)!, (T2)args.GetValue(1)!, (T3)args.GetValue(2)!, (T4)args.GetValue(3)!) ?? throw new InvalidOperationException("Exception factory returned null."));
            return setup;
        }

        static void ApplyException(ISetup setup, Func<IArgumentCollection, Exception> factory, Exception? fixedException = null)
        {
            // Then().Throws(...) fills the new step. After a configured sequence
            // outcome, Throws(...) specifies what happens on every extra call.
            if (setup is ISequencedSetup { Step.Outcome: not null })
                ThrowOnExhaustion(setup, factory, fixedException);
            else
                SetExceptionOutcome(setup, factory, fixedException);
        }

        internal static void ThrowOnExhaustion(ISetup setup, Func<IArgumentCollection, Exception> factory, Exception? fixedException = null)
        {
            var sequence = setup.GetSequence();
            var failure = new SequenceStep();
            SetExceptionOutcome(new SequencedSetupHandle(setup, sequence, failure), factory, fixedException);
            sequence.SetEnd(failure);
        }

        static void SetExceptionOutcome(ISetup setup, Func<IArgumentCollection, Exception> factory, Exception? fixedException)
        {
            var returnType = (setup.Sdk.Invocation.MethodBase as MethodInfo)?.ReturnType;
            if (returnType == typeof(Task))
                setup.SetReturnValue(args => Task.FromException(factory(args)));
            else if (returnType == typeof(ValueTask))
                setup.SetReturnValue(args => new ValueTask(Task.FromException(factory(args))));
            else if (returnType?.IsGenericType == true && returnType.GetGenericTypeDefinition() == typeof(Task<>))
            {
                var closed = fromException.MakeGenericMethod(returnType.GetGenericArguments());
                setup.SetReturnValue(args => closed.Invoke(null, new object[] { factory(args) }));
            }
            else if (returnType?.IsGenericType == true && returnType.GetGenericTypeDefinition() == typeof(ValueTask<>))
            {
                var closed = fromException.MakeGenericMethod(returnType.GetGenericArguments());
                setup.SetReturnValue(args => ValueTaskResult.Failed(Activator.CreateInstance(returnType, closed.Invoke(null, new object[] { factory(args) }))!));
            }
            else if (fixedException != null)
            {
                setup.SetException(fixedException);
            }
            else
            {
                setup.SetExceptionFactory(factory);
            }
        }
    }
}
