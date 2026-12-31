using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Reflection;
using System.Threading;
using Stunts;

namespace Moq.Sdk
{
    /// <summary>
    /// What the members invoked within a <see cref="SetupFactory.Begin"/> scope are to its setup.
    /// </summary>
    enum CaptureMode
    {
        /// <summary>
        /// Every member invoked returns a recursive mock, the last one included, as in a verification.
        /// </summary>
        None,
        /// <summary>
        /// The members of a syntax setup, as <c>Child</c> and <c>Value</c> in
        /// <c>Setup(() => mock.Object.Child.Value)</c>. The last one is the member set up, and
        /// the ones before it are steps towards it, so a member keeps the recursive mock it
        /// returns only once a member is invoked on that mock.
        /// </summary>
        Chain,
    }

    /// <summary>
    /// Creates the typed setups returned by the generated <see cref="IMock{T}"/>
    /// extensions. Not intended to be used directly.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static partial class SetupFactory
    {
        // Language defaults (0, null, default(T)), never the mock's DefaultValueProvider.
        static readonly DefaultValueProvider languageDefaults = new(false);

        static readonly AsyncLocal<Scope?> current = new();

        [ThreadStatic]
        static CaptureFrame? activeCapture;

        [ThreadStatic]
        static ConditionScope? activeCondition;

        /// <summary>
        /// The mode of the <see cref="Begin"/> scope in the running execution context.
        /// </summary>
        internal static CaptureMode Mode => current.Value?.Mode ?? CaptureMode.None;

        /// <summary>
        /// Extracts the exact constant value from <paramref name="arg"/>, or <see langword="default"/> for matchers.
        /// </summary>
        public static T Value<T>(Arg<T> arg) => arg.GetValue();

        /// <summary>
        /// Extracts the exact constant value from <paramref name="arg"/>, using <paramref name="defaultValue"/>
        /// when <paramref name="arg"/> is <see langword="default"/>, or <see langword="default"/> for matchers.
        /// </summary>
        public static T Value<T>(Arg<T> arg, T defaultValue) => arg.GetValue(defaultValue);

        /// <summary>
        /// Converts <paramref name="arg"/> to an <see cref="IArgumentMatcher"/>.
        /// </summary>
        public static IArgumentMatcher Matcher<T>(Arg<T> arg) => arg.ToMatcher();

        /// <summary>
        /// Converts <paramref name="arg"/> to an <see cref="IArgumentMatcher"/>, using <paramref name="defaultValue"/>
        /// when <paramref name="arg"/> is <see langword="default"/>.
        /// </summary>
        public static IArgumentMatcher Matcher<T>(Arg<T> arg, T defaultValue) => arg.ToMatcher(defaultValue);

        /// <summary>
        /// Returns an unconditional matcher for an <see langword="out"/> parameter.
        /// </summary>
        public static IArgumentMatcher Out<T>() => AnyMatcher<T>.Default;

        /// <summary>
        /// Extracts an array of proxy-call values from a <see langword="params"/> argument descriptor array.
        /// </summary>
        public static T[] ParamsValue<T>(Arg<T>[]? args)
        {
            if (args == null)
                return null!;
            if (args.Length == 0)
                return Array.Empty<T>();

            var values = new T[args.Length];
            for (var i = 0; i < args.Length; i++)
                values[i] = args[i].GetValue();

            return values;
        }

        /// <summary>
        /// Snapshots a <see langword="params"/> argument descriptor array into one ordered element matcher,
        /// or a <see langword="null"/> array matcher when <paramref name="args"/> is <see langword="null"/>.
        /// </summary>
        public static IArgumentMatcher ParamsMatcher<T>(Arg<T>[]? args)
        {
            if (args == null)
                return new ValueMatcher(typeof(T[]), null);
            if (args.Length == 0)
                return new ParamsMatcher<T>(Array.Empty<IArgumentMatcher>());

            var matchers = new IArgumentMatcher[args.Length];
            for (var i = 0; i < args.Length; i++)
                matchers[i] = args[i].ToMatcher();

            return new ParamsMatcher<T>(matchers);
        }

        /// <summary>
        /// Captures a typed setup member invocation on <paramref name="mock"/> in isolation and returns the setup.
        /// </summary>
        public static ISetup<TDelegate, TResult> Capture<TDelegate, TResult>(IMock mock, Action invoke, params IArgumentMatcher[] matchers)
            => Capture<TDelegate, TResult>(mock, default, invoke, matchers);

        /// <summary>Captures a generated setup with its source location.</summary>
        public static ISetup<TDelegate, TResult> Capture<TDelegate, TResult>(IMock mock, SetupLocation location, Action invoke, params IArgumentMatcher[] matchers)
            => new SetupHandle<TDelegate, TResult>(CaptureSetup(mock, default(TResult), invoke, Snapshot(matchers), location));

        /// <summary>
        /// Captures a void typed setup member invocation on <paramref name="mock"/> in isolation and returns the setup.
        /// </summary>
        public static ISetup<TDelegate> Capture<TDelegate>(IMock mock, Action invoke, params IArgumentMatcher[] matchers)
            => Capture<TDelegate>(mock, default, invoke, matchers);

        /// <summary>Captures a generated setup with its source location.</summary>
        public static ISetup<TDelegate> Capture<TDelegate>(IMock mock, SetupLocation location, Action invoke, params IArgumentMatcher[] matchers)
            => new SetupHandle<TDelegate>(CaptureSetup(mock, null, invoke, Snapshot(matchers), location));

        /// <summary>
        /// Creates a lazy setup for a read-only property.
        /// </summary>
        public static IPropertySetup<TGetter, TValue> Property<T, TGetter, TValue>(IMock<T> mock, string name, Action<T> getter) where T : class
            => new PropertySetupHandle<T, TGetter, Action<TValue>, TValue>(mock, name, getter, null, Array.Empty<IArgumentMatcher>());

        /// <summary>
        /// Creates a lazy setup for a read-write property.
        /// </summary>
        public static IPropertySetup<TGetter, TSetter, TValue> Property<T, TGetter, TSetter, TValue>(IMock<T> mock, string name, Action<T> getter, Action<T, TValue> setter) where T : class
            => new PropertySetupHandle<T, TGetter, TSetter, TValue>(mock, name, getter, setter, Array.Empty<IArgumentMatcher>());

        /// <summary>
        /// Creates a lazy setup for a read-only indexer, retaining its key matchers.
        /// </summary>
        public static IPropertySetup<TGetter, TValue> Indexer<T, TGetter, TValue>(IMock<T> mock, string name, Action<T> getter, params IArgumentMatcher[] matchers) where T : class
            => Indexer<T, TGetter, TValue>(mock, default, name, getter, matchers);

        /// <summary>Captures a generated setup with its source location.</summary>
        public static IPropertySetup<TGetter, TValue> Indexer<T, TGetter, TValue>(IMock<T> mock, SetupLocation location, string name, Action<T> getter, params IArgumentMatcher[] matchers) where T : class
            => new PropertySetupHandle<T, TGetter, Action<TValue>, TValue>(mock, name, getter, null, Snapshot(matchers), location);

        /// <summary>
        /// Creates a lazy setup for a read-write indexer, retaining its key matchers.
        /// </summary>
        public static IPropertySetup<TGetter, TSetter, TValue> Indexer<T, TGetter, TSetter, TValue>(IMock<T> mock, string name, Action<T> getter, Action<T, TValue> setter, params IArgumentMatcher[] matchers) where T : class
            => Indexer<T, TGetter, TSetter, TValue>(mock, default, name, getter, setter, matchers);

        /// <summary>Captures a generated setup with its source location.</summary>
        public static IPropertySetup<TGetter, TSetter, TValue> Indexer<T, TGetter, TSetter, TValue>(IMock<T> mock, SetupLocation location, string name, Action<T> getter, Action<T, TValue> setter, params IArgumentMatcher[] matchers) where T : class
            => new PropertySetupHandle<T, TGetter, TSetter, TValue>(mock, name, getter, setter, Snapshot(matchers), location);

        /// <summary>
        /// Gets the handlers currently subscribed to the given event on the mock, if any.
        /// </summary>
        public static TDelegate? GetEventHandler<TDelegate>(IMock mock, string name) where TDelegate : Delegate
            => MockRuntime.Get(mock.Object).State.TryGetValue<Delegate>(name, out var handler) ? handler as TDelegate : null;

        /// <summary>
        /// Begins a thread-local scope that attaches <paramref name="condition"/> to setups
        /// registered on <paramref name="runtime"/> until the returned handle is disposed.
        /// </summary>
        public static IDisposable BeginCondition(IMockRuntime runtime, ISetupCondition condition)
        {
            if (runtime == null)
                throw new ArgumentNullException(nameof(runtime));
            if (condition == null)
                throw new ArgumentNullException(nameof(condition));

            return new ConditionScope(runtime, condition);
        }

        /// <summary>
        /// Attaches a post-execution behavior to <paramref name="setup"/> so it runs after the setup
        /// produces a result (both standalone and within <c>.Then()</c> chains).
        /// </summary>
        public static void AddPostBehavior(ISetup setup, IMockBehavior behavior)
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));
            if (behavior == null)
                throw new ArgumentNullException(nameof(behavior));

            var post = behavior is IPostExecutionBehavior postBehavior
                ? postBehavior
                : new PostExecutionBehaviorAdapter(behavior);
            setup.AddPostBehavior(post);
        }

        /// <summary>
        /// Attaches <paramref name="condition"/> to <paramref name="setup"/>, rekeying its pipeline
        /// so multiple setups for the same member and arguments can coexist under distinct conditions.
        /// </summary>
        public static ISetup<TDelegate, TResult> WithCondition<TDelegate, TResult>(ISetup<TDelegate, TResult> setup, ISetupCondition condition)
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));
            if (condition == null)
                throw new ArgumentNullException(nameof(condition));

            var (newSetup, isTyped) = RekeyWithCondition(setup, condition);
            var handle = new SetupHandle<TDelegate, TResult>(newSetup, isTyped);
            if (setup is ISequencedSetup sequenced)
                return new SequencedSetupHandle<TDelegate, TResult>(handle, sequenced.Sequence, sequenced.Step);

            return handle;
        }

        /// <summary>
        /// Attaches <paramref name="condition"/> to <paramref name="setup"/>, rekeying its pipeline
        /// so multiple setups for the same member and arguments can coexist under distinct conditions.
        /// </summary>
        public static ISetup<TDelegate> WithCondition<TDelegate>(ISetup<TDelegate> setup, ISetupCondition condition)
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));
            if (condition == null)
                throw new ArgumentNullException(nameof(condition));

            var (newSetup, isTyped) = RekeyWithCondition(setup, condition);
            var handle = new SetupHandle<TDelegate>(newSetup, isTyped);
            if (setup is ISequencedSetup sequenced)
                return new SequencedSetupHandle<TDelegate>(handle, sequenced.Sequence, sequenced.Step);

            return handle;
        }

        /// <summary>
        /// Attaches <paramref name="condition"/> to <paramref name="setup"/>, rekeying its pipeline
        /// so multiple setups for the same member and arguments can coexist under distinct conditions.
        /// </summary>
        public static ISetup WithCondition(ISetup setup, ISetupCondition condition)
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));
            if (condition == null)
                throw new ArgumentNullException(nameof(condition));

            var (newSetup, isTyped) = RekeyWithCondition(setup, condition);
            var handle = new UntypedSetupHandle(newSetup, isTyped);
            if (setup is ISequencedSetup sequenced)
                return new SequencedSetupHandle(handle, sequenced.Sequence, sequenced.Step);

            return handle;
        }

        internal static ISetupCondition? GetActiveCondition(IMockRuntime runtime)
        {
            for (var scope = activeCondition; scope != null; scope = scope.Previous)
            {
                if (ReferenceEquals(scope.Runtime, runtime))
                    return scope.Condition;
            }

            if (runtime.State.TryGetValue<ISetupCondition>(out var stateCondition))
                return stateCondition;

            return null;
        }

        static (IMockSetup Setup, bool IsTyped) RekeyWithCondition(ISetup setup, ISetupCondition condition)
        {
            var oldSetup = setup.Sdk;
            var isTyped = setup is not ITypedSetup typed || typed.IsTyped;
            var runtime = MockRuntime.Get(oldSetup.Invocation.Target);

            lock (runtime)
            {
                if (oldSetup.State.TryGetValue<ISetupCondition>(out var existingCondition) &&
                    existingCondition != null &&
                    existingCondition.Equals(condition))
                {
                    return (oldSetup, isTyped);
                }

                IMockBehaviorPipeline? oldPipeline = null;
                foreach (var candidate in runtime.Setups)
                {
                    if (candidate.Setup.Equals(oldSetup))
                    {
                        oldPipeline = candidate;
                        break;
                    }
                }

                var newSetup = new MockSetup(oldSetup.Invocation, oldSetup.Matchers)
                {
                    Occurrence = oldSetup.Occurrence,
                };
                newSetup.State.Set(condition);
                if (oldSetup.State.TryGetValue<SetupLocation>(out var location))
                    newSetup.State.TryAdd(location);

                var ownedOldPipeline = oldPipeline != null && ReferenceEquals(oldPipeline.Setup, oldSetup);

                if (ownedOldPipeline)
                    runtime.Behaviors.Remove(oldPipeline!);

                var newPipeline = runtime.GetPipeline(newSetup);

                if (ownedOldPipeline)
                {
                    if (oldPipeline is MockBehaviorPipeline oldMbp &&
                        oldMbp.InvokeCount > 0 &&
                        newPipeline is MockBehaviorPipeline newMbp)
                    {
                        newMbp.AddInvokeCount(oldMbp.InvokeCount);
                    }

                    foreach (var behavior in oldPipeline!.Behaviors)
                    {
                        if (behavior is ReturnsBehavior)
                        {
                            for (var i = newPipeline.Behaviors.Count - 1; i >= 0; i--)
                            {
                                if (newPipeline.Behaviors[i] is ReturnsBehavior)
                                    newPipeline.Behaviors.RemoveAt(i);
                            }
                        }

                        newPipeline.Behaviors.Add(behavior);
                    }
                }

                return (newSetup, isTyped);
            }
        }

        /// <summary>
        /// Whether an isolated typed setup capture on the current thread targets <paramref name="invocation"/>.
        /// </summary>
        internal static bool CanCapture(IMethodInvocation invocation)
            => activeCapture is { Consumed: false } frame && ReferenceEquals(invocation.Target, frame.Target);

        /// <summary>
        /// Intercepts an isolated typed setup invocation, recording it once and returning the language default immediately.
        /// </summary>
        internal static bool TryCapture(IMethodInvocation invocation, out IMethodReturn? result)
        {
            if (activeCapture is not { Consumed: false } frame || !ReferenceEquals(invocation.Target, frame.Target))
            {
                result = null;
                return false;
            }

            frame.Consumed = true;
            frame.Invocation = invocation;
            result = CreateDefaultReturn(invocation, frame.DefaultResult);
            return true;
        }

        // Capture and exhausted sequences both bypass the mock's configured defaults.
        internal static IMethodReturn CreateDefaultReturn(IMethodInvocation invocation, object? returnValue = null)
        {
            var arguments = invocation.Arguments;
            for (var i = 0; i < arguments.Count; i++)
            {
                var parameter = arguments[i].Parameter;
                if (parameter.IsOut)
                {
                    var type = parameter.ParameterType.IsByRef
                        ? parameter.ParameterType.GetElementType()!
                        : parameter.ParameterType;
                    arguments.SetValue(i, languageDefaults.GetDefault(type));
                }
            }

            if (returnValue == null &&
                invocation.MethodBase is MethodInfo { ReturnType: var returnType } &&
                returnType != typeof(void) &&
                returnType.IsValueType)
            {
                returnValue = languageDefaults.GetDefault(returnType);
            }

            return invocation.CreateValueReturn(returnValue, arguments);
        }

        /// <summary>
        /// Captures an invocation on <paramref name="mock"/> in an isolated thread-local frame,
        /// builds the setup after restoring the previous frame, and either registers it or runs
        /// the typed verifier check.
        /// </summary>
        internal static IMockSetup CaptureSetup(IMock mock, object? defaultResult, Action invoke, IArgumentMatcher[] matchers, SetupLocation location = default)
        {
            if (mock == null)
                throw new ArgumentNullException(nameof(mock));
            if (invoke == null)
                throw new ArgumentNullException(nameof(invoke));

            var runtime = mock.Sdk;
            var setup = Identify(runtime, defaultResult, invoke, matchers);
            setup.SetLocation(location);
            if (Moq.Verify.IsVerifying(runtime))
            {
                Moq.Verify.VerifyTyped(runtime, setup);
            }
            else
            {
                if (GetActiveCondition(runtime) is { } condition)
                    setup.State.Set(condition);

                lock (runtime)
                    runtime.GetPipeline(setup);
            }

            return setup;
        }

        internal static MockSetup Identify(IMockRuntime runtime, object? defaultResult, Action invoke, IArgumentMatcher[] matchers)
        {
            if (runtime.Behaviors.Count == 0 || runtime.Behaviors[0] is not SetupScopeBehavior)
                throw new InvalidOperationException(ThisAssembly.Strings.SetupScopeBehaviorRequired);

            var frame = new CaptureFrame(runtime.Object, defaultResult);
            var previous = activeCapture;
            activeCapture = frame;
            try
            {
                invoke();
            }
            finally
            {
                activeCapture = previous;
            }

            if (frame.Invocation is not { } invocation)
                throw new InvalidOperationException(ThisAssembly.Strings.SetupNotFound);

            if (matchers.Length != invocation.Arguments.Count)
            {
                throw new ArgumentException(
                    ThisAssembly.Strings.MatcherCountMismatch(invocation.Arguments.Count, invocation.MethodBase.Name, matchers.Length),
                    nameof(matchers));
            }

            return new MockSetup(invocation, matchers);
        }

        /// <summary>
        /// Begins the scope of a setup or a verification, whose setup <see cref="Current"/>
        /// gets once its member was invoked on a mock.
        /// </summary>
        /// <param name="mode">What the members invoked in the scope are to its setup.</param>
        /// <param name="verifying">Whether the scope verifies calls: see <see cref="SetupScope.IsVerifying"/>.</param>
        internal static IDisposable Begin(CaptureMode mode = CaptureMode.None, bool verifying = false)
        {
            MockContext.Clear();
            return new Scope(mode, verifying);
        }

        /// <summary>
        /// Defers <paramref name="keep"/>, which keeps a recursive mock created in a
        /// <see cref="CaptureMode.Chain"/> scope, until a member is invoked on the mock: only then
        /// was it a step. Returns <see langword="false"/> outside such a scope, where the mock is kept at once.
        /// </summary>
        internal static bool Defer(object mock, Action keep)
        {
            if (current.Value is not { Mode: CaptureMode.Chain } scope)
                return false;

            scope.Deferred.Add((mock, keep));
            return true;
        }

        /// <summary>
        /// Keeps the recursive mocks deferred for <paramref name="target"/>, which a member is invoked on.
        /// </summary>
        internal static void Keep(object target)
        {
            if (current.Value is not { } scope)
                return;

            for (var i = scope.Deferred.Count - 1; i >= 0; i--)
            {
                if (scope.Deferred[i].Mock == target)
                {
                    var keep = scope.Deferred[i].Keep;
                    scope.Deferred.RemoveAt(i);
                    keep();
                }
            }
        }

        /// <summary>
        /// Gets the setup of the last member invoked on a mock within a <see cref="Begin"/> scope.
        /// </summary>
        /// <exception cref="InvalidOperationException">No member of a mock was invoked.</exception>
        /// <exception cref="UnusedMatcherException">No argument took an argument matcher pushed for the setup.</exception>
        internal static IMockSetup Current()
        {
            var setup = MockContext.CurrentSetup ?? throw new InvalidOperationException(ThisAssembly.Strings.SetupNotFound);
            MockSetup.ThrowIfUnusedMatchers(setup);
            return setup;
        }

        internal static IArgumentMatcher[] Snapshot(IArgumentMatcher[]? matchers)
        {
            if (matchers == null || matchers.Length == 0)
                return Array.Empty<IArgumentMatcher>();

            var copy = new IArgumentMatcher[matchers.Length];
            for (var i = 0; i < matchers.Length; i++)
                copy[i] = matchers[i] ?? throw new ArgumentNullException(nameof(matchers));

            return copy;
        }

        sealed class CaptureFrame
        {
            public CaptureFrame(object target, object? defaultResult)
            {
                Target = target;
                DefaultResult = defaultResult;
            }

            public object Target { get; }

            public object? DefaultResult { get; }

            public IMethodInvocation? Invocation { get; set; }

            public bool Consumed { get; set; }
        }

        /// <summary>
        /// A setup scope with a <see cref="CaptureMode"/> and the recursive mocks it deferred, restored
        /// to the enclosing scope when it is disposed. It also removes the argument matchers a failed
        /// setup leaves pushed, so that the next setup does not take them.
        /// </summary>
        sealed class Scope : IDisposable
        {
            readonly SetupScope scope;
            readonly Scope? previous = current.Value;

            public Scope(CaptureMode mode, bool verifying)
            {
                scope = new SetupScope(verifying);
                Mode = mode;
                current.Value = this;
            }

            public CaptureMode Mode { get; }

            public List<(object Mock, Action Keep)> Deferred { get; } = new();

            public void Dispose()
            {
                current.Value = previous;
                scope.Dispose();
                MockSetup.TakeMatchers();
            }
        }

        sealed class ConditionScope : IDisposable
        {
            bool disposed;

            public ConditionScope(IMockRuntime runtime, ISetupCondition condition)
            {
                Runtime = runtime;
                Condition = condition;
                Previous = activeCondition;
                activeCondition = this;
            }

            public IMockRuntime Runtime { get; }

            public ISetupCondition Condition { get; }

            public ConditionScope? Previous { get; }

            public void Dispose()
            {
                if (disposed)
                    return;

                disposed = true;
                activeCondition = Previous;
            }
        }

        sealed class PostExecutionBehaviorAdapter(IMockBehavior inner) : IPostExecutionBehavior
        {
            public IMethodReturn Execute(IMockRuntime mock, IMethodInvocation invocation, GetNextMockBehavior next)
                => inner.Execute(mock, invocation, next);
        }
    }
}
