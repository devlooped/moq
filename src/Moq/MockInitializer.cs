using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Threading;
using Moq.Sdk;
using Stunts;

namespace Moq
{
    /// <summary>
    /// Provides the <see cref="Initialize"/> method for configuring the initial 
    /// set of behaviors for a given <see cref="MockBehavior"/>, and the
    /// <see cref="Create"/> method that creates a mock with them.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class MockInitializer
    {
        static int defaultBehavior = (int)MockBehavior.Loose;

        /// <summary>
        /// Gets or sets the default <see cref="MockBehavior"/> used when creating mocks
        /// without specifying an explicit behavior. Defaults to <see cref="MockBehavior.Loose"/>.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">
        /// The value is not a valid <see cref="MockBehavior"/> value.
        /// </exception>
        public static MockBehavior DefaultBehavior
        {
            get => (MockBehavior)Volatile.Read(ref defaultBehavior);
            set
            {
                if (value != MockBehavior.Loose && value != MockBehavior.Strict)
                    throw new ArgumentOutOfRangeException(nameof(value));

                Volatile.Write(ref defaultBehavior, (int)value);
            }
        }

        // The compiled interface constructor runs synchronously, with no base
        // constructor callbacks. Bypass the ambient factory only after observing
        // a constructor that creates MockSlim for this contract in the requesting assembly.
        static class Compiled<T>
        {
            internal static volatile WeakReference<Assembly>? Assembly;
        }

        [ThreadStatic]
        static Type? constructing;

        [ThreadStatic]
        static MockBehavior constructingBehavior;

        /// <summary>Creates a mock registered by the calling assembly.</summary>
        public static T CreateRegistered<T>(Assembly assembly, MockBehavior behavior, Type[] interfaces, object[] arguments) where T : class
        {
            if (interfaces is not { Length: 0 } || arguments is not { Length: 0 } ||
                MockFactory.Default is not StaticMockFactory factory || !typeof(T).IsInterface)
                return CreateWithPipeline<T>(assembly, behavior, interfaces, arguments);

            if (Compiled<T>.Assembly is not { } cached || !cached.TryGetTarget(out var known) || known != assembly)
            {
                var instance = CreateWithPipeline<T>(assembly, behavior, interfaces, arguments);
                if (instance is IMockSlim { Slim: not null })
                    Compiled<T>.Assembly = new WeakReference<Assembly>(assembly);
                return instance;
            }

            var previous = constructing;
            var previousBehavior = constructingBehavior;
            constructing = typeof(T);
            constructingBehavior = behavior;
            try
            {
                return (T)factory.CreateMock(assembly, typeof(T), interfaces, arguments);
            }
            finally
            {
                constructing = previous;
                constructingBehavior = previousBehavior;
            }
        }

        static T CreateWithPipeline<T>(Assembly assembly, MockBehavior behavior, Type[] interfaces, object[] arguments) where T : class
            => (T)Create(() => MockFactory.Default.CreateMock(assembly, typeof(T), interfaces, arguments), behavior);

        /// <summary>
        /// Creates a wrap mock forwarding unconfigured loose-mode calls to <paramref name="target"/>.
        /// </summary>
        public static T Wrap<T>(Assembly assembly, MockBehavior behavior, T target, object[] arguments) where T : class
        {
            if (target == null)
                throw new ArgumentNullException(nameof(target));

            var proxy = CreateWithPipeline<T>(assembly, behavior, Array.Empty<Type>(), arguments);
            SetTarget(MockRuntime.Get(proxy), target);
            return proxy;
        }

        internal static void SetTarget(IMockRuntime runtime, object? target)
        {
            if (runtime == null)
                throw new ArgumentNullException(nameof(runtime));

            if (runtime.Behaviors.OfType<WrapTargetBehavior>().FirstOrDefault() is { } existing)
            {
                existing.SetTarget(target);
                return;
            }

            if (target == null)
                return;

            // Insert right after EventBehavior (and before PropertyBehavior/DefaultEqualityBehavior/
            // RecursiveMockBehavior/CallBaseBehavior/StrictMockBehavior/DefaultValueBehavior)
            // so explicit setups override the target, calls are recorded, and unmatched loose calls forward to target.
            var insertIndex = runtime.Behaviors.OfType<EventBehavior>().FirstOrDefault() is { } ev
                ? runtime.Behaviors.IndexOf(ev) + 1
                : runtime.Behaviors.Count;
            runtime.Behaviors.Insert(insertIndex, new WrapTargetBehavior(target));
        }

        internal static object? GetTarget(IMockRuntime runtime)
        {
            if (runtime == null)
                throw new ArgumentNullException(nameof(runtime));

            return runtime.Behaviors.OfType<WrapTargetBehavior>().FirstOrDefault()?.Target;
        }

        sealed class WrapTargetBehavior : IStuntBehavior
        {
            volatile object? target;
            volatile TargetBehavior? inner;

            public WrapTargetBehavior(object target) => SetTarget(target);

            public object? Target => target;

            public void SetTarget(object? target)
            {
                if (target == null)
                {
                    inner = null;
                    this.target = null;
                }
                else
                {
                    this.target = target;
                    inner = new TargetBehavior(target);
                }
            }

            public bool AppliesTo(IMethodInvocation invocation)
                => !SetupScope.IsActive && inner is { } current && current.AppliesTo(invocation);

            public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
            {
                var runtime = MockRuntime.Get(invocation.Target);
                if (runtime.Behavior == MockBehavior.Strict)
                    return next(invocation);

                if (inner is not { } current)
                    return next(invocation);

                return current.Execute(invocation, next);
            }
        }

        /// <summary>
        /// Clears any existing behavior (including any setups) and 
        /// adds the necessary behaviors to the <paramref name="mocked"/> so 
        /// that it behaves as specified by the <paramref name="behavior"/> 
        /// enumeration.
        /// </summary>
        /// <remarks>
        /// This method can be used by custom mocks to ensure they have the 
        /// same default behaviors as a mock created using <c>Mock.Of{T}</c>.
        /// </remarks>
        public static void Initialize(this IMocked mocked, MockBehavior behavior = MockBehavior.Loose)
        {
            var mock = mocked.Runtime;
            var behaviors = mock.Behaviors;
            (behaviors as ISupportInitialize)?.BeginInit();

            try
            {
                behaviors.Clear();

                var defaultValue = mock.State.GetOrAdd(() => new DefaultValueProvider());
                foreach (var item in CreateBehaviors(defaultValue))
                    behaviors.Add(item);

                Configure(mock, behavior, defaultValue);
            }
            finally
            {
                (behaviors as ISupportInitialize)?.EndInit();
            }
        }

        /// <summary>
        /// Creates a mock with <paramref name="create"/> that behaves as specified by the
        /// <paramref name="behavior"/> enumeration from the start of its construction,
        /// including the members a base class constructor invokes.
        /// </summary>
        /// <param name="create">Creates the mock, typically with <see cref="MockFactory.Default"/>.</param>
        /// <param name="behavior">Whether the mock is loose or strict.</param>
        /// <returns>The object <paramref name="create"/> returned.</returns>
        public static object Create(Func<object> create, MockBehavior behavior = MockBehavior.Loose)
        {
            // Captured before the scope below hides it: a stunt that is not a mock keeps its pipeline.
            var fallback = BehaviorPipelineFactory.Default;

            using (BehaviorPipelineFactory.UseAmbient(new PipelineFactory(behavior, fallback)))
            {
                var mock = create();
                if (mock is IMockSlim { Slim: not null })
                    return mock;

                // Run-time proxies do not send their constructor through the pipeline, so nothing
                // ended the construction yet.
                var runtime = MockRuntime.Get(mock);
                runtime.Behaviors.OfType<ConstructionBehavior>().FirstOrDefault()?.Complete(runtime);

                return mock;
            }
        }

        /// <summary>Applies repository defaults without forcing a compiled interface mock to create its pipeline.</summary>
        public static void ApplyDefaults(IMock mock, bool callBase, DefaultValueProvider defaultValue)
        {
            if (mock == null)
                throw new ArgumentNullException(nameof(mock));
            if (defaultValue == null)
                throw new ArgumentNullException(nameof(defaultValue));

            if (mock.Object is IMockSlim { Slim: { } slim } && slim.TrySetDefaults(callBase, defaultValue))
                return;

            mock.CallBase = callBase;
            mock.DefaultValue = defaultValue;
        }

        /// <summary>Defers the standard pipeline only for generated interface mocks.</summary>
        public static BehaviorPipeline? CreatePipeline<TProxy>(Type contract)
        {
            if (constructing == contract)
                return null;
            var factory = BehaviorPipelineFactory.Default;
            return contract.IsInterface && factory is PipelineFactory ? null : factory.CreatePipeline<TProxy>();
        }

        /// <summary>Creates the storage used by an interface proxy in the current construction scope.</summary>
        public static MockSlim CreateSlim(object target, Type contract)
            => new(target, contract, constructing == contract ? constructingBehavior : ((PipelineFactory)BehaviorPipelineFactory.Default).Behavior);

        internal static IEnumerable<IStuntBehavior> CreateBehaviors(DefaultValueProvider defaultValue)
        {
            yield return new SetupScopeBehavior();
            yield return new MockContextBehavior();
            yield return new ConfigurePipelineBehavior();
            yield return new MockRecordingBehavior();
            yield return new EventBehavior();
            yield return new PropertyBehavior();
            yield return new DefaultEqualityBehavior();
            yield return new RecursiveMockBehavior();
            yield return new CallBaseBehavior();

            // Dynamically configured by the ConfigurePipelineBehavior.
            yield return new StrictMockBehavior();
            yield return new DefaultValueBehavior(defaultValue);
        }

        internal static void Configure(IMockRuntime runtime, MockBehavior behavior, DefaultValueProvider defaultValue)
        {
            runtime.Behavior = behavior;
            runtime.State.Set(defaultValue);
        }

        class PipelineFactory : IBehaviorPipelineFactory
        {
            readonly MockBehavior behavior;
            internal MockBehavior Behavior => behavior;
            readonly IBehaviorPipelineFactory fallback;

            public PipelineFactory(MockBehavior behavior, IBehaviorPipelineFactory fallback)
            {
                this.behavior = behavior;
                this.fallback = fallback;
            }

            public BehaviorPipeline CreatePipeline<TStunt>()
            {
                if (!typeof(IMocked).IsAssignableFrom(typeof(TStunt)))
                    return fallback.CreatePipeline<TStunt>();

                var defaultValue = new DefaultValueProvider();
                var behaviors = new List<IStuntBehavior> { new ConstructionBehavior(behavior, defaultValue) };
                behaviors.AddRange(CreateBehaviors(defaultValue));

                return new BehaviorPipeline(behaviors);
            }
        }

        /// <summary>
        /// The pipeline factory does not get the instance, so the first invocation of the mock
        /// sets the state of the runtime that the other behaviors read. The constructor invocation
        /// ends here: it is not a call to record, and a strict mock would reject it.
        /// </summary>
        class ConstructionBehavior : IStuntBehavior
        {
            readonly MockBehavior behavior;
            readonly DefaultValueProvider defaultValue;
            bool configured;

            public ConstructionBehavior(MockBehavior behavior, DefaultValueProvider defaultValue)
            {
                this.behavior = behavior;
                this.defaultValue = defaultValue;
            }

            public bool AppliesTo(IMethodInvocation invocation) => true;

            public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
            {
                var runtime = MockRuntime.Get(invocation.Target);
                Configure(runtime);

                if (invocation.MethodBase is not ConstructorInfo)
                    return next(invocation);

                runtime.Behaviors.Remove(this);
                return invocation.HasImplementation
                    ? invocation.CreateInvokeReturn()
                    : invocation.CreateValueReturn(null, invocation.Arguments);
            }

            /// <summary>
            /// Ends the construction of a mock whose constructor did not go through the pipeline.
            /// </summary>
            public void Complete(IMockRuntime runtime)
            {
                Configure(runtime);
                runtime.Behaviors.Remove(this);
            }

            void Configure(IMockRuntime runtime)
            {
                if (configured)
                    return;

                configured = true;
                MockInitializer.Configure(runtime, behavior, defaultValue);
            }
        }
    }
}
