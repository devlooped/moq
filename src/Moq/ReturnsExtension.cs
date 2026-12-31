using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Stunts;

namespace Moq
{
    /// <summary>
    /// Extensions for configuring return values from mock invocations.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static partial class ReturnsExtension
    {
        /// <summary>
        /// Explicitly configures a void member to complete normally (no-op).
        /// Useful in strict mode or before chaining <see cref="SequenceExtension.Then{TDelegate}(ISetup{TDelegate})"/>.
        /// </summary>
        public static ISetup<TDelegate> Returns<TDelegate>(this ISetup<TDelegate> setup, [CallerFilePath] string? file = null, [CallerLineNumber] int line = 0)
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));

            setup.SetNoOpReturn();
            return setup.At(file, line);
        }

        // Keep the direct and async value overloads at the same priority so an
        // explicit Task<object> or ValueTask<object> wins over conversion to object.
        /// <summary>
        /// Sets the return value for a property or non-void method.
        /// </summary>
        [OverloadResolutionPriority(1)]
        public static ISetup<TDelegate, TResult> Returns<TDelegate, TResult>(this ISetup<TDelegate, TResult> setup, TResult value, [CallerFilePath] string? file = null, [CallerLineNumber] int line = 0)
        {
            if (setup is IConstantSetup<TResult> constant && constant.TrySet(value, new(file, line)))
                return setup;

            setup.SetReturnValue(value);
            return setup.At(file, line);
        }

        // ISetup is invariant. Accept both object and object? receivers.
#nullable disable annotations
        /// <summary>
        /// Evaluates the factory on each call to an object-returning member.
        /// </summary>
        // A lambda with a natural delegate type also converts to object. Match
        // the constant overload's priority and infer TValue from the factory
        // alone so a bare null or default still selects the constant.
        [OverloadResolutionPriority(1)]
        public static ISetup<TDelegate, object> Returns<TDelegate, TValue>(this ISetup<TDelegate, object> setup, Func<TValue> value, [CallerFilePath] string file = null, [CallerLineNumber] int line = 0)
#nullable restore annotations
        {
            setup.SetReturnValue(_ => value());
            return setup.At(file, line);
        }

        /// <summary>
        /// Sets the return value for a property or non-void method to 
        /// be evaluated dynamically using the given function on every call.
        /// </summary>
        public static ISetup<TDelegate, TResult> Returns<TDelegate, TResult>(this ISetup<TDelegate, TResult> setup, Func<TResult> value, [CallerFilePath] string? file = null, [CallerLineNumber] int line = 0)
        {
            setup.SetReturnValue(_ => value());
            return setup.At(file, line);
        }

        /// <summary>
        /// Sets the return value for a property or non-void method to be calculated 
        /// on every call by the given <paramref name="handler"/>, which receives the 
        /// invocation arguments and can set ref/out arguments.
        /// </summary>
        public static ISetup<TDelegate, TResult> Returns<TDelegate, TResult>(this ISetup<TDelegate, TResult> setup, TDelegate handler, [CallerFilePath] string? file = null, [CallerLineNumber] int line = 0)
            where TDelegate : Delegate
        {
            if (handler == null)
                throw new ArgumentNullException(nameof(handler));

            setup.SetHandlerResult<TResult>(handler, result => result);
            return setup.At(file, line);
        }

        /// <summary>
        /// Sets the return value for a member set up with a custom delegate to be calculated 
        /// on every call by the given <paramref name="handler"/>, which receives the 
        /// invocation arguments and can set ref/out arguments.
        /// </summary>
        public static ISetupRef<TDelegate> Returns<TDelegate>(this ISetupRef<TDelegate> setup, TDelegate handler)
            where TDelegate : Delegate
        {
            if (handler == null)
                throw new ArgumentNullException(nameof(handler));

            setup.SetHandlerResult<object?>(handler, result => result);
            return setup;
        }

        // Give both Task factories priority over the member delegate, which can
        // also be parameterless. Infer TTask from the factory alone so a bare
        // null or throw selects the TResult factory and a task keeps its identity.
        /// <summary>
        /// Sets the return task for an async property or method to be
        /// evaluated dynamically using the given function on every call.
        /// </summary>
        [OverloadResolutionPriority(3)]
        public static ISetup<TDelegate, Task<TResult>> Returns<TDelegate, TResult, TTask>(this ISetup<TDelegate, Task<TResult>> setup, Func<TTask> value, [CallerFilePath] string? file = null, [CallerLineNumber] int line = 0)
            where TTask : Task<TResult>?
        {
            setup.SetReturnValue(_ => value());
            return setup.At(file, line);
        }

        // Match the result handler priority so an exact task return wins over
        // conversion to TResult (e.g. Task<IDisposable> to IDisposable).
        /// <summary>
        /// Sets the return task for an async property or method to be calculated
        /// on every call by the given <paramref name="handler"/>, which receives the
        /// invocation arguments and can set ref/out arguments.
        /// </summary>
        [OverloadResolutionPriority(2)]
        public static ISetup<TDelegate, Task<TResult>> Returns<TDelegate, TResult>(this ISetup<TDelegate, Task<TResult>> setup, TDelegate handler, [CallerFilePath] string? file = null, [CallerLineNumber] int line = 0)
            where TDelegate : Delegate
        {
            if (handler == null)
                throw new ArgumentNullException(nameof(handler));

            setup.SetHandlerResult<Task<TResult>>(handler, result => result);
            return setup.At(file, line);
        }

        // ValueTask is a struct, so a null result cannot bind here. Prefer
        // this factory for a throw expression that fits both return types.
        /// <summary>
        /// Sets the return value task for an async property or method to be
        /// evaluated dynamically using the given function on every call.
        /// </summary>
        [OverloadResolutionPriority(3)]
        public static ISetup<TDelegate, ValueTask<TResult>> Returns<TDelegate, TResult>(this ISetup<TDelegate, ValueTask<TResult>> setup, Func<ValueTask<TResult>> value, [CallerFilePath] string? file = null, [CallerLineNumber] int line = 0)
        {
            setup.SetReturnValue(_ => value());
            return setup.At(file, line);
        }

        /// <summary>
        /// Sets the return value task for an async property or method to be calculated
        /// on every call by the given <paramref name="handler"/>, which receives the
        /// invocation arguments and can set ref/out arguments.
        /// </summary>
        [OverloadResolutionPriority(2)]
        public static ISetup<TDelegate, ValueTask<TResult>> Returns<TDelegate, TResult>(this ISetup<TDelegate, ValueTask<TResult>> setup, TDelegate handler, [CallerFilePath] string? file = null, [CallerLineNumber] int line = 0)
            where TDelegate : Delegate
        {
            if (handler == null)
                throw new ArgumentNullException(nameof(handler));

            setup.SetHandlerResult<ValueTask<TResult>>(handler, result => result);
            return setup.At(file, line);
        }

        /// <summary>
        /// Sets the result value for an async property or method.
        /// </summary>
        [OverloadResolutionPriority(1)]
        public static ISetup<TDelegate, Task<TResult>> Returns<TDelegate, TResult>(this ISetup<TDelegate, Task<TResult>> setup, TResult value, [CallerFilePath] string? file = null, [CallerLineNumber] int line = 0)
        {
            setup.SetReturnValue(_ => Task.FromResult(value));
            return setup.At(file, line);
        }

        /// <summary>
        /// Sets the result value for an async property or method to be 
        /// evaluated dynamically using the given function on every call.
        /// </summary>
        [OverloadResolutionPriority(3)]
        public static ISetup<TDelegate, Task<TResult>> Returns<TDelegate, TResult>(this ISetup<TDelegate, Task<TResult>> setup, Func<TResult> value, [CallerFilePath] string? file = null, [CallerLineNumber] int line = 0)
        {
            setup.SetReturnValue(_ => Task.FromResult(value()));
            return setup.At(file, line);
        }

        /// <summary>
        /// Sets the result value for an async method to be calculated on every call 
        /// by the given <paramref name="handler"/>, which receives the invocation arguments.
        /// </summary>
        [OverloadResolutionPriority(2)]
        public static ISetup<Func<IArgumentCollection, Task<TResult>>, Task<TResult>> Returns<TResult>(this ISetup<Func<IArgumentCollection, Task<TResult>>, Task<TResult>> setup, Func<IArgumentCollection, TResult> handler)
        {
            setup.SetHandlerResult<TResult>(handler, result => Task.FromResult(result));
            return setup;
        }

        /// <summary>
        /// Sets the result value for an async method to be calculated on every call 
        /// by the given <paramref name="handler"/>, which receives the invocation arguments.
        /// </summary>
        [OverloadResolutionPriority(2)]
        public static ISetup<Func<IArgumentCollection, ValueTask<TResult>>, ValueTask<TResult>> Returns<TResult>(this ISetup<Func<IArgumentCollection, ValueTask<TResult>>, ValueTask<TResult>> setup, Func<IArgumentCollection, TResult> handler)
        {
            setup.SetHandlerResult<TResult>(handler, result => ValueTaskResult.Create<TResult>(result));
            return setup;
        }

        /// <summary>
        /// Sets the result value for an async property or method.
        /// </summary>
        [OverloadResolutionPriority(1)]
        public static ISetup<TDelegate, ValueTask<TResult>> Returns<TDelegate, TResult>(this ISetup<TDelegate, ValueTask<TResult>> setup, TResult value, [CallerFilePath] string? file = null, [CallerLineNumber] int line = 0)
        {
            setup.SetReturnValue(_ => ValueTaskResult.Create<TResult>(value));
            return setup.At(file, line);
        }

        /// <summary>
        /// Sets the result value for an async property or method to be 
        /// evaluated dynamically using the given function on every call.
        /// </summary>
        [OverloadResolutionPriority(2)]
        public static ISetup<TDelegate, ValueTask<TResult>> Returns<TDelegate, TResult>(this ISetup<TDelegate, ValueTask<TResult>> setup, Func<TResult> value, [CallerFilePath] string? file = null, [CallerLineNumber] int line = 0)
        {
            setup.SetReturnValue(_ => ValueTaskResult.Create<TResult>(value()));
            return setup.At(file, line);
        }
    }
}
