using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Moq.Sdk;

namespace Moq
{
    /// <summary>A setup of a member that returns a task whose result can be configured as a child mock.</summary>
    /// <typeparam name="TDelegate">The signature of the member.</typeparam>
    /// <typeparam name="TTask">The <see cref="Task{TResult}"/> or <see cref="ValueTask{TResult}"/> the member returns.</typeparam>
    /// <typeparam name="TResult">The result of the task.</typeparam>
    public interface IRecursiveTaskSetup<TDelegate, TTask, TResult> : ISetup<TDelegate, TTask> where TResult : class
    {
        /// <summary>
        /// Gets the mock that is the result of the completed task the member returns. It is created when a member of it is set up.
        /// </summary>
        IMock<TResult> Result { get; }
    }

    /// <summary>A getter setup with lazy child navigation through the result of its task.</summary>
    public interface IRecursiveTaskPropertySetup<TGetter, TTask, TResult> : IPropertySetup<TGetter, TTask>, IRecursiveTaskSetup<TGetter, TTask, TResult> where TResult : class { }

    /// <summary>A writable property setup with lazy child navigation through the result of its task.</summary>
    public interface IRecursiveTaskPropertySetup<TGetter, TSetter, TTask, TResult> : IPropertySetup<TGetter, TSetter, TTask>, IRecursiveTaskPropertySetup<TGetter, TTask, TResult> where TResult : class { }

    class RecursiveTaskSetup<TDelegate, TTask, TResult>(Assembly assembly, Func<IMockSetup> capture)
        : IRecursiveTaskSetup<TDelegate, TTask, TResult>, ITypedSetup where TResult : class
    {
        readonly Lazy<IMockSetup> setup = new(capture);

        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        public IMockSetup Sdk => setup.Value;
        public bool IsTyped => true;

        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        public IMock<TResult> Result => new ResultHandle(this, assembly);

        // Every call returns the same completed task, as it returns the same mock.
        static object Wrap(TResult child)
            => typeof(TTask) == typeof(Task<TResult>) ? Task.FromResult(child) : ValueTaskResult.Create(child);

        sealed class ResultHandle(ISetup setup, Assembly assembly) : RecursiveHandle<TResult>
        {
            protected override TResult Child() => GetChild(setup, assembly, Wrap);
        }
    }

    sealed class RecursiveTaskProperty<TGetter, TSetter, TTask, TResult>(Assembly assembly, IPropertySetup<TGetter, TSetter, TTask> property)
        : RecursiveTaskSetup<TGetter, TTask, TResult>(assembly, () => property.Sdk), IRecursiveTaskPropertySetup<TGetter, TSetter, TTask, TResult> where TResult : class
    {
        public ISetup<TGetter, TTask> Get(SetupLocation source, string? file, int line) => property.Get(source, file, line);
        public ISetup<TSetter> Set(Arg<TTask> value, SetupLocation source, string? file, int line) => property.Set(value, source, file, line);
    }

    /// <summary>
    /// A live property setup on read, with navigation through the result of its task, or a constant getter value on assignment.
    /// </summary>
    public readonly struct TaskPropertyValue<TGetter, TTask, TResult> : IRecursiveTaskPropertySetup<TGetter, TTask, TResult> where TResult : class
    {
        readonly IRecursiveTaskPropertySetup<TGetter, TTask, TResult>? property;
        readonly TTask value;

        /// <summary>Use default for the default value or supply an explicit property value.</summary>
        [Obsolete("Assign an explicit task. Target-typed new() creates the setup instead.", error: true)]
        public TaskPropertyValue() => throw new NotSupportedException();

        /// <summary>Wraps the generated property setup.</summary>
        public TaskPropertyValue(IRecursiveTaskPropertySetup<TGetter, TTask, TResult> property)
        {
            this.property = property ?? throw new ArgumentNullException(nameof(property));
            value = default!;
        }

        TaskPropertyValue(TTask value)
        {
            this.value = value;
            property = null;
        }

        /// <summary>Creates a constant getter value.</summary>
        public static implicit operator TaskPropertyValue<TGetter, TTask, TResult>(TTask value) => new(value);

        /// <summary>Gets the constant for assignment.</summary>
        public TTask Value => property == null ? value : throw new InvalidOperationException("Cannot assign a live property setup. Supply a constant value.");

        IRecursiveTaskPropertySetup<TGetter, TTask, TResult> Setup => property ?? throw new InvalidOperationException("A constant has no live property setup.");

        /// <inheritdoc/>
        public IMockSetup Sdk => Setup.Sdk;

        /// <inheritdoc/>
        public IMock<TResult> Result => Setup.Result;

        /// <inheritdoc/>
        public ISetup<TGetter, TTask> Get(SetupLocation source = default, [CallerFilePath] string? file = null, [CallerLineNumber] int line = 0)
            => Setup.Get(source, file, line);
    }

    /// <summary>
    /// A live property setup on read, with navigation through the result of its task, or a constant getter value on assignment.
    /// </summary>
    public readonly struct TaskPropertyValue<TGetter, TSetter, TTask, TResult> : IRecursiveTaskPropertySetup<TGetter, TSetter, TTask, TResult> where TResult : class
    {
        readonly IRecursiveTaskPropertySetup<TGetter, TSetter, TTask, TResult>? property;
        readonly TTask value;

        /// <summary>Use default for the default value or supply an explicit property value.</summary>
        [Obsolete("Assign an explicit task. Target-typed new() creates the setup instead.", error: true)]
        public TaskPropertyValue() => throw new NotSupportedException();

        /// <summary>Wraps the generated property setup.</summary>
        public TaskPropertyValue(IRecursiveTaskPropertySetup<TGetter, TSetter, TTask, TResult> property)
        {
            this.property = property ?? throw new ArgumentNullException(nameof(property));
            value = default!;
        }

        TaskPropertyValue(TTask value)
        {
            this.value = value;
            property = null;
        }

        /// <summary>Creates a constant getter value.</summary>
        public static implicit operator TaskPropertyValue<TGetter, TSetter, TTask, TResult>(TTask value) => new(value);

        /// <summary>Gets the constant for assignment.</summary>
        public TTask Value => property == null ? value : throw new InvalidOperationException("Cannot assign a live property setup. Supply a constant value.");

        IRecursiveTaskPropertySetup<TGetter, TSetter, TTask, TResult> Setup => property ?? throw new InvalidOperationException("A constant has no live property setup.");

        /// <inheritdoc/>
        public IMockSetup Sdk => Setup.Sdk;

        /// <inheritdoc/>
        public IMock<TResult> Result => Setup.Result;

        /// <inheritdoc/>
        public ISetup<TGetter, TTask> Get(SetupLocation source = default, [CallerFilePath] string? file = null, [CallerLineNumber] int line = 0)
            => Setup.Get(source, file, line);

        /// <inheritdoc/>
        public ISetup<TSetter> Set(Arg<TTask> value, SetupLocation source = default, [CallerFilePath] string? file = null, [CallerLineNumber] int line = 0)
            => Setup.Set(value, source, file, line);
    }
}

namespace Moq.Sdk
{
    public static partial class SetupFactory
    {
        /// <summary>Registers a setup of a method that returns a task, deferring creation of the mock in its result until navigation.</summary>
        public static IRecursiveTaskSetup<TDelegate, TTask, TResult> RecursiveTaskCapture<TDelegate, TTask, TResult>(IMock mock, Action invoke, params IArgumentMatcher[] matchers) where TResult : class
            => RecursiveTaskCapture<TDelegate, TTask, TResult>(mock, default, invoke, matchers);

        /// <summary>Captures a generated setup with its source location.</summary>
        public static IRecursiveTaskSetup<TDelegate, TTask, TResult> RecursiveTaskCapture<TDelegate, TTask, TResult>(IMock mock, SetupLocation location, Action invoke, params IArgumentMatcher[] matchers) where TResult : class
        {
            var setup = CaptureSetup(mock, default(TTask), invoke, Snapshot(matchers), location);
            return new RecursiveTaskSetup<TDelegate, TTask, TResult>(invoke.Method.Module.Assembly, () => setup);
        }

        /// <summary>Creates a lazy setup of a property that returns a task.</summary>
        public static IRecursiveTaskPropertySetup<TGetter, TTask, TResult> RecursiveTaskProperty<T, TGetter, TTask, TResult>(IMock<T> mock, string name, Action<T> getter)
            where T : class where TResult : class
            => RecursiveTaskIndexer<T, TGetter, TTask, TResult>(mock, default, name, getter);

        /// <summary>Creates a lazy setup of a property that returns a task.</summary>
        public static IRecursiveTaskPropertySetup<TGetter, TSetter, TTask, TResult> RecursiveTaskProperty<T, TGetter, TSetter, TTask, TResult>(IMock<T> mock, string name, Action<T> getter, Action<T, TTask> setter)
            where T : class where TResult : class
            => RecursiveTaskIndexer<T, TGetter, TSetter, TTask, TResult>(mock, default, name, getter, setter);

        /// <summary>Creates a lazy setup of an indexer that returns a task.</summary>
        public static IRecursiveTaskPropertySetup<TGetter, TTask, TResult> RecursiveTaskIndexer<T, TGetter, TTask, TResult>(IMock<T> mock, SetupLocation location, string name, Action<T> getter, params IArgumentMatcher[] matchers)
            where T : class where TResult : class
            => new RecursiveTaskProperty<TGetter, Action<TTask>, TTask, TResult>(getter.Method.Module.Assembly,
                new PropertySetupHandle<T, TGetter, Action<TTask>, TTask>(mock, name, getter, null, Snapshot(matchers), location));

        /// <summary>Creates a lazy setup of an indexer that returns a task.</summary>
        public static IRecursiveTaskPropertySetup<TGetter, TSetter, TTask, TResult> RecursiveTaskIndexer<T, TGetter, TSetter, TTask, TResult>(IMock<T> mock, SetupLocation location, string name, Action<T> getter, Action<T, TTask> setter, params IArgumentMatcher[] matchers)
            where T : class where TResult : class
            => new RecursiveTaskProperty<TGetter, TSetter, TTask, TResult>(getter.Method.Module.Assembly,
                new PropertySetupHandle<T, TGetter, TSetter, TTask>(mock, name, getter, setter, Snapshot(matchers), location));
    }
}
