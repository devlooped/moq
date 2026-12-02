using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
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
                // Run-time proxies create their pipeline on the first intercepted call, which reading
                // the runtime is, and do not send their constructor through it.
                var runtime = MockRuntime.Get(mock);
                runtime.Behaviors.OfType<ConstructionBehavior>().FirstOrDefault()?.Complete(runtime);

                return mock;
            }
        }

        static IEnumerable<IStuntBehavior> CreateBehaviors(DefaultValueProvider defaultValue)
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

        static void Configure(IMockRuntime runtime, MockBehavior behavior, DefaultValueProvider defaultValue)
        {
            runtime.Behavior = behavior;
            runtime.State.Set(defaultValue);
        }

        class PipelineFactory : IBehaviorPipelineFactory
        {
            readonly MockBehavior behavior;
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

            public IMethodReturn Execute(IMethodInvocation invocation, ExecuteHandler next)
            {
                var runtime = MockRuntime.Get(invocation.Target);
                Configure(runtime);

                if (invocation.MethodBase is not ConstructorInfo)
                    return next.Invoke(invocation, next);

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