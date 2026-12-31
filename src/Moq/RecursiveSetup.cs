using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using Moq.Sdk;
using Stunts;

namespace Moq
{
    /// <summary>A method setup whose result can be configured as a child mock.</summary>
    public interface IRecursiveSetup<TDelegate, TResult> : ISetup<TDelegate, TResult>, IMock<TResult> where TResult : class { }

    /// <summary>A getter setup with lazy child navigation.</summary>
    public interface IRecursivePropertySetup<TGetter, TValue> : IPropertySetup<TGetter, TValue>, IRecursiveSetup<TGetter, TValue> where TValue : class { }

    /// <summary>A writable property setup with lazy child navigation.</summary>
    public interface IRecursivePropertySetup<TGetter, TSetter, TValue> : IPropertySetup<TGetter, TSetter, TValue>, IRecursivePropertySetup<TGetter, TValue> where TValue : class { }

    /// <summary>Prevents starting verification from a child setup.</summary>
    public static class RecursiveSetupExtensions
    {
        extension<TDelegate, TResult>(IRecursiveSetup<TDelegate, TResult> mock) where TResult : class
        {
            /// <summary>Verification starts at the root mock.</summary>
            [Obsolete("Verify starts at the root mock.", true)]
            public Verification<TResult> Verify => throw new NotSupportedException();
        }
    }

    interface IRecursiveHandle { }

    /// <summary>The mock a setup returns, created when a member of it is set up.</summary>
    abstract class RecursiveHandle<TResult> : IMock<TResult>, IRecursiveHandle where TResult : class
    {
        protected abstract TResult Child();

        /// <summary>
        /// Gets the mock that <paramref name="setup"/> already returns, or creates it and
        /// returns the value <paramref name="wrap"/> gets for it.
        /// </summary>
        protected static TResult GetChild(ISetup setup, Assembly assembly, Func<TResult, object> wrap)
        {
            var pipeline = setup.GetPipeline();
            lock (pipeline)
            {
                if (pipeline.Behaviors.OfType<ReturnsBehavior>().FirstOrDefault() is { } existing)
                    return (TResult?)existing.Child ??
                        throw new InvalidOperationException("Cannot navigate a setup with an explicit return or exception.");

                var child = (TResult)RecursiveMockBehavior.CreateChild(setup.GetRuntime(), typeof(TResult), assembly);
                pipeline.Behaviors.Add(ReturnsBehavior.FromChild(child, wrap(child)));
                return child;
            }
        }

        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        TResult IMock<TResult>.Object => Child();
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        object IMock.Object => Child();
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        MockBehavior IMock.Behavior { get => MockRuntime.Get(Child()).Behavior; set => MockRuntime.Get(Child()).Behavior = value; }
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        DefaultValueProvider IMock.DefaultValue { get => MockRuntime.Get(Child()).DefaultValue; set => MockRuntime.Get(Child()).DefaultValue = value; }
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        bool IMock.CallBase { get => MockRuntime.Get(Child()).CallBase; set => MockRuntime.Get(Child()).CallBase = value; }
    }

    class RecursiveSetup<TDelegate, TResult>(Assembly assembly, Func<IMockSetup> capture)
        : RecursiveHandle<TResult>, IRecursiveSetup<TDelegate, TResult>, ITypedSetup where TResult : class
    {
        readonly Lazy<IMockSetup> setup = new(capture);

        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        public IMockSetup Sdk => setup.Value;
        public bool IsTyped => true;

        protected override TResult Child() => GetChild(this, assembly, static child => child);
    }

    sealed class RecursiveProperty<TGetter, TSetter, TValue>(Assembly assembly, IPropertySetup<TGetter, TSetter, TValue> property)
        : RecursiveSetup<TGetter, TValue>(assembly, () => property.Sdk), IRecursivePropertySetup<TGetter, TSetter, TValue> where TValue : class
    {
        public ISetup<TGetter, TValue> Get(SetupLocation source, string? file, int line) => property.Get(source, file, line);
        public ISetup<TSetter> Set(Arg<TValue> value, SetupLocation source, string? file, int line) => property.Set(value, source, file, line);
    }
}

namespace Moq.Sdk
{
    public static partial class SetupFactory
    {
        /// <summary>Registers a method setup, deferring creation of its child until navigation.</summary>
        public static IRecursiveSetup<TDelegate, TResult> RecursiveCapture<TDelegate, TResult>(IMock mock, Action invoke, params IArgumentMatcher[] matchers) where TResult : class
            => RecursiveCapture<TDelegate, TResult>(mock, default, invoke, matchers);

        /// <summary>Captures a generated setup with its source location.</summary>
        public static IRecursiveSetup<TDelegate, TResult> RecursiveCapture<TDelegate, TResult>(IMock mock, SetupLocation location, Action invoke, params IArgumentMatcher[] matchers) where TResult : class
        {
            var setup = CaptureSetup(mock, default(TResult), invoke, Snapshot(matchers), location);
            return new RecursiveSetup<TDelegate, TResult>(invoke.Method.Module.Assembly, () => setup);
        }

        /// <summary>Creates a lazy recursive property setup.</summary>
        public static IRecursivePropertySetup<TGetter, TValue> RecursiveProperty<T, TGetter, TValue>(IMock<T> mock, string name, Action<T> getter)
            where T : class where TValue : class
            => new RecursiveProperty<TGetter, Action<TValue>, TValue>(getter.Method.Module.Assembly,
                new PropertySetupHandle<T, TGetter, Action<TValue>, TValue>(mock, name, getter, null, Array.Empty<IArgumentMatcher>()));

        /// <summary>Creates a lazy recursive property setup.</summary>
        public static IRecursivePropertySetup<TGetter, TSetter, TValue> RecursiveProperty<T, TGetter, TSetter, TValue>(IMock<T> mock, string name, Action<T> getter, Action<T, TValue> setter)
            where T : class where TValue : class
            => new RecursiveProperty<TGetter, TSetter, TValue>(getter.Method.Module.Assembly,
                new PropertySetupHandle<T, TGetter, TSetter, TValue>(mock, name, getter, setter, Array.Empty<IArgumentMatcher>()));

        /// <summary>Creates a lazy recursive indexer setup.</summary>
        public static IRecursivePropertySetup<TGetter, TValue> RecursiveIndexer<T, TGetter, TValue>(IMock<T> mock, string name, Action<T> getter, params IArgumentMatcher[] matchers)
            where T : class where TValue : class
            => RecursiveIndexer<T, TGetter, TValue>(mock, default, name, getter, matchers);

        /// <summary>Captures a generated setup with its source location.</summary>
        public static IRecursivePropertySetup<TGetter, TValue> RecursiveIndexer<T, TGetter, TValue>(IMock<T> mock, SetupLocation location, string name, Action<T> getter, params IArgumentMatcher[] matchers)
            where T : class where TValue : class
            => new RecursiveProperty<TGetter, Action<TValue>, TValue>(getter.Method.Module.Assembly,
                new PropertySetupHandle<T, TGetter, Action<TValue>, TValue>(mock, name, getter, null, Snapshot(matchers), location));

        /// <summary>Creates a lazy recursive indexer setup.</summary>
        public static IRecursivePropertySetup<TGetter, TSetter, TValue> RecursiveIndexer<T, TGetter, TSetter, TValue>(IMock<T> mock, string name, Action<T> getter, Action<T, TValue> setter, params IArgumentMatcher[] matchers)
            where T : class where TValue : class
            => RecursiveIndexer<T, TGetter, TSetter, TValue>(mock, default, name, getter, setter, matchers);

        /// <summary>Captures a generated setup with its source location.</summary>
        public static IRecursivePropertySetup<TGetter, TSetter, TValue> RecursiveIndexer<T, TGetter, TSetter, TValue>(IMock<T> mock, SetupLocation location, string name, Action<T> getter, Action<T, TValue> setter, params IArgumentMatcher[] matchers)
            where T : class where TValue : class
            => new RecursiveProperty<TGetter, TSetter, TValue>(getter.Method.Module.Assembly,
                new PropertySetupHandle<T, TGetter, TSetter, TValue>(mock, name, getter, setter, Snapshot(matchers), location));
    }
}
