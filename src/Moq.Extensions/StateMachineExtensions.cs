using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Moq.Sdk;
using Stunts;

namespace Moq
{
    /// <summary>
    /// Extensions for state-machine mocking: tracking mock state, scoping setups to a state,
    /// and transitioning state after matching invocations succeed.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class StateMachineExtensions
    {
        static readonly StateKey stateKey = new();

        /// <summary>
        /// Sets the current state-machine state of <paramref name="mock"/>.
        /// Passing <see langword="null"/> clears the current state.
        /// </summary>
        public static void SetState(this IMock mock, string? state)
        {
            if (mock == null)
                throw new ArgumentNullException(nameof(mock));

            if (state == null && mock.Object is IMockSlim { Slim: { Materialized: false } })
                return;

            SetState(mock.Sdk, state);
        }

        /// <summary>
        /// Gets the current state-machine state of <paramref name="mock"/>, or <see langword="null"/> if unset.
        /// </summary>
        public static string? GetState(this IMock mock)
        {
            if (mock == null)
                throw new ArgumentNullException(nameof(mock));

            if (mock.Object is IMockSlim { Slim: { Materialized: false } })
                return null;

            return GetState(mock.Sdk);
        }

        /// <summary>
        /// Configures setups on <paramref name="mock"/> that only apply while the mock is in <paramref name="state"/>.
        /// </summary>
        public static void InState<T>(this IMock<T> mock, string state, Action<IMock<T>> configure) where T : class
        {
            if (mock == null)
                throw new ArgumentNullException(nameof(mock));
            if (state == null)
                throw new ArgumentNullException(nameof(state));
            if (configure == null)
                throw new ArgumentNullException(nameof(configure));

            // Materialize before entering the condition scope so deferred slim setups
            // registered earlier remain unconditioned and new unary setups capture the condition.
            var runtime = mock.Sdk;
            using var _ = SetupFactory.BeginCondition(runtime, new StateCondition(state));
            configure(mock);
        }

        /// <summary>
        /// Restricts <paramref name="setup"/> so it only applies while the mock is in <paramref name="state"/>.
        /// </summary>
        public static ISetup<TDelegate, TResult> WhenState<TDelegate, TResult>(this ISetup<TDelegate, TResult> setup, string state)
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));
            if (state == null)
                throw new ArgumentNullException(nameof(state));

            return SetupFactory.WithCondition(setup, new StateCondition(state));
        }

        /// <summary>
        /// Restricts <paramref name="setup"/> so it only applies while the mock is in <paramref name="state"/>.
        /// </summary>
        public static ISetup<TDelegate> WhenState<TDelegate>(this ISetup<TDelegate> setup, string state)
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));
            if (state == null)
                throw new ArgumentNullException(nameof(state));

            return SetupFactory.WithCondition(setup, new StateCondition(state));
        }

        /// <summary>
        /// Restricts <paramref name="setup"/> so it only applies while the mock is in <paramref name="state"/>.
        /// </summary>
        [OverloadResolutionPriority(-1)]
        public static ISetup WhenState(this ISetup setup, string state)
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));
            if (state == null)
                throw new ArgumentNullException(nameof(state));

            return SetupFactory.WithCondition(setup, new StateCondition(state));
        }

        /// <summary>
        /// Transitions the mock to <paramref name="state"/> after the configured invocation succeeds.
        /// Passing <see langword="null"/> clears the current state.
        /// </summary>
        public static TSetup TransitionsTo<TSetup>(this TSetup setup, string? state) where TSetup : ISetup
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));

            SetupFactory.AddPostBehavior(setup, new TransitionStateBehavior(state));
            return setup;
        }

        static void SetState(IMockRuntime runtime, string? state)
            => runtime.State.Set<string>(stateKey, state);

        static string? GetState(IMockRuntime runtime)
            => runtime.State.TryGetValue<string>(stateKey, out var state) ? state : null;

        sealed class StateKey
        {
            public override string ToString() => "Moq.StateMachine.Current";
        }

        [DebuggerDisplay("State == {requiredState}", Name = "StateCondition", Type = nameof(StateCondition))]
        sealed class StateCondition(string requiredState) : ISetupCondition
        {
            readonly string requiredState = requiredState;

            public bool AppliesTo(IMockRuntime runtime, IMethodInvocation invocation)
                => runtime != null &&
                   string.Equals(GetState(runtime), requiredState, StringComparison.Ordinal);

            public bool Equals(ISetupCondition? other)
                => other is StateCondition state &&
                   string.Equals(requiredState, state.requiredState, StringComparison.Ordinal);

            public override bool Equals(object? obj)
                => obj is ISetupCondition condition && Equals(condition);

            public override int GetHashCode()
                => StringComparer.Ordinal.GetHashCode(requiredState);

            public override string ToString()
                => $"State == \"{requiredState}\"";
        }

        [DebuggerDisplay("TransitionsTo({targetState})", Name = "TransitionsTo", Type = nameof(TransitionStateBehavior))]
        sealed class TransitionStateBehavior(string? targetState) : IMockBehavior
        {
            public IMethodReturn Execute(IMockRuntime mock, IMethodInvocation invocation, GetNextMockBehavior next)
            {
                var result = next().Invoke(mock, invocation, next);
                if (result.Exception == null)
                    SetState(mock, targetState);

                return result;
            }
        }
    }
}
