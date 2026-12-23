using System;
using System.Collections.Generic;
using System.Linq;
using Moq.Sdk;
using Stunts;

namespace Moq
{
    /// <summary>
    /// Verifies calls to mocks.
    /// </summary>
    public static class Verify
    {
        static readonly object verifyModeKey = StateBag.CreateConfigKey(nameof(Verify) + "." + nameof(VerifyMode));
        static readonly object originalRuntimeKey = StateBag.CreateConfigKey(nameof(Verify) + ".OriginalRuntime");

        internal enum VerifyMode : byte
        {
            None = 0,
            Calls = 1,
            Called = 2,
            NotCalled = 3,
        }

        /// <summary>
        /// Gets whether the given mock is being verified.
        /// </summary>
        internal static bool IsVerifying(IMockRuntime mock)
            => mock.State.TryGetValue<VerifyMode>(verifyModeKey, out var mode) && mode != VerifyMode.None;

        /// <summary>
        /// Resolves the original runtime behind a verifier clone, or returns <paramref name="mock"/> itself.
        /// </summary>
        internal static IMockRuntime GetOriginalRuntime(IMockRuntime mock)
            => mock.State.TryGetValue<IMockRuntime>(originalRuntimeKey, out var original) && original != null
                ? original
                : mock;

        /// <summary>
        /// Verifies that at least one recorded invocation on <paramref name="mock"/> matches <paramref name="setup"/>.
        /// </summary>
        internal static void VerifyCalled(IMockRuntime mock, IMockSetup setup)
        {
            var target = GetOriginalRuntime(mock);
            var calls = target.Invocations.Where(setup.AppliesTo).ToArray();
            if (OrderedVerification.IsCollecting)
            {
                var matches = new List<OrderedVerification.Match>(calls.Length);
                for (var i = 0; i < calls.Length; i++)
                    matches.Add(new OrderedVerification.Match(target, calls[i], MockRecordingBehavior.GetSequenceNumber(target, calls[i])));
                OrderedVerification.Record(target, setup.Invocation.MethodBase.Name, Times.AtLeastOnce, null, matches);
                return;
            }

            if (calls.Length == 0)
                throw new VerifyException(mock, setup);

            for (var i = 0; i < calls.Length; i++)
                MockRecordingBehavior.MarkVerified(target, calls[i]);
        }

        /// <summary>
        /// Verifies that no recorded invocation on <paramref name="mock"/> matches <paramref name="setup"/>.
        /// </summary>
        internal static void VerifyNotCalled(IMockRuntime mock, IMockSetup setup)
        {
            var target = GetOriginalRuntime(mock);
            var calls = target.Invocations.Where(setup.AppliesTo).ToArray();
            if (OrderedVerification.IsCollecting)
            {
                var matches = new List<OrderedVerification.Match>(calls.Length);
                for (var i = 0; i < calls.Length; i++)
                    matches.Add(new OrderedVerification.Match(target, calls[i], MockRecordingBehavior.GetSequenceNumber(target, calls[i])));
                OrderedVerification.Record(target, setup.Invocation.MethodBase.Name, Times.Never, null, matches);
                return;
            }

            if (calls.Length > 0)
                throw new VerifyException(mock, setup);
        }

        /// <summary>
        /// Applies the verifier clone's immediate verification check, if any, for a typed setup.
        /// </summary>
        internal static void VerifyTyped(IMockRuntime mock, IMockSetup setup)
        {
            if (!mock.State.TryGetValue<VerifyMode>(verifyModeKey, out var mode))
                return;

            switch (mode)
            {
                case VerifyMode.Called:
                    VerifyCalled(mock, setup);
                    break;
                case VerifyMode.NotCalled:
                    VerifyNotCalled(mock, setup);
                    break;
            }
        }

        /// <summary>
        /// Verifies all setups that had an occurrence constraint applied, 
        /// and returns a verifier mock where each member invocation verifies 
        /// the member was called at least once.
        /// </summary>
        /// <returns>A mock that can be used to perform additional call verifications.</returns>
        public static IMock<T> Called<T>(IMock<T> mock) where T : class => GetVerifier(mock, VerifyMode.Called, new CalledBehavior());

        /// <summary>
        /// Verifies a method invocation matching the <paramref name="function"/> was executed 
        /// the specified number of <paramref name="times"/>.
        /// </summary>
        /// <param name="function">The method invocation to match against actual calls.</param>
        /// <param name="times">Number of times the method should have been called.</param>
        public static void Called<T>(Func<T> function, int times) => CalledImpl(function, times);

        /// <summary>
        /// Verifies a method invocation matching the <paramref name="function"/> was called at 
        /// least once.
        /// </summary>
        /// <param name="function">The method invocation to match against actual calls.</param>
        /// <param name="message">User message to show.</param>
        public static void Called<T>(Func<T> function, string message) => CalledImpl(function, default, message: message);

        /// <summary>
        /// Verifies a method invocation matching the <paramref name="function"/> was executed at 
        /// least once. If <paramref name="times"/> is provided, the number of calls is verified too.
        /// </summary>
        /// <param name="function">The method invocation to match against actual calls.</param>
        /// <param name="times">Optional number of times the method should have been called. Defaults to <see cref="Times.AtLeastOnce"/>.
        /// An integer value can also be specificed since there is built-in conversion support from integer to <see cref="Times"/>.</param>
        /// <param name="message">Optional user message to show.</param>
        public static void Called<T>(Func<T> function, int times = -1, string? message = null) => CalledImpl(function, times, message);

        /// <summary>
        /// Verifies a method invocation matching the <paramref name="function"/> was executed at 
        /// least once. If <paramref name="times"/> is provided, the number of calls is verified too.
        /// </summary>
        /// <param name="function">The method invocation to match against actual calls.</param>
        /// <param name="times">Optional number of times the method should have been called. Defaults to <see cref="Times.AtLeastOnce"/>.
        /// An integer value can also be specificed since there is built-in conversion support from integer to <see cref="Times"/>.</param>
        /// <param name="message">Optional user message to show.</param>
        internal static void CalledImpl<T>(Func<T> function, Sdk.Times times = default, string? message = null)
        {
            using (SetupFactory.Begin(verifying: true))
            {
                function();
                var setup = SetupFactory.Current();
                var mock = MockRuntime.Get((MockContext.CurrentInvocation ?? CallContext.ThrowUnexpectedNull<IMethodInvocation>()).Target);
                var calls = mock.Invocations.Where(x => setup.AppliesTo(x)).ToArray();

                if (OrderedVerification.IsCollecting)
                {
                    var matches = new List<OrderedVerification.Match>(calls.Length);
                    for (var i = 0; i < calls.Length; i++)
                        matches.Add(new OrderedVerification.Match(mock, calls[i], MockRecordingBehavior.GetSequenceNumber(mock, calls[i])));
                    OrderedVerification.Record(mock, setup.Invocation.MethodBase.Name, times, message, matches);
                    return;
                }

                if (!times.Validate(calls.Length))
                    throw new VerifyException(mock, setup, message);

                for (var i = 0; i < calls.Length; i++)
                    MockRecordingBehavior.MarkVerified(mock, calls[i]);
            }
        }

        /// <summary>
        /// Verifies a method invocation matching the <paramref name="action"/> was executed the 
        /// given number of times.
        /// </summary>
        /// <param name="action">The method invocation to match against actual calls.</param>
        /// <param name="times">Number of times the method should have been called.</param>
        public static void Called(Action action, int times) => CalledImpl(action, times);

        /// <summary>
        /// Verifies a method invocation matching the <paramref name="action"/> was executed at 
        /// least once.
        /// </summary>
        /// <param name="action">The method invocation to match against actual calls.</param>
        /// <param name="message">Optional user message to show.</param>
        public static void Called(Action action, string message) => CalledImpl(action, default, message: message);

        /// <summary>
        /// Verifies a method invocation matching the <paramref name="action"/> was executed at 
        /// least once. If <paramref name="times"/> is provided, the number of calls is verified too.
        /// </summary>
        /// <param name="action">The method invocation to match against actual calls.</param>
        /// <param name="times">Optional number of times the method should have been called. Defaults to <see cref="Times.AtLeastOnce"/>. 
        /// An integer value can also be specificed since there is built-in conversion support from integer to <see cref="Times"/>.</param>
        /// <param name="message">Optional user message to show.</param>
        public static void Called(Action action, int times = -1, string? message = null) => CalledImpl(action, times, message);

        /// <summary>
        /// Verifies a method invocation matching the <paramref name="action"/> was executed at 
        /// least once. If <paramref name="times"/> is provided, the number of calls is verified too.
        /// </summary>
        /// <param name="action">The method invocation to match against actual calls.</param>
        /// <param name="times">Optional number of times the method should have been called. Defaults to <see cref="Times.AtLeastOnce"/>. 
        /// An integer value can also be specificed since there is built-in conversion support from integer to <see cref="Times"/>.</param>
        /// <param name="message">Optional user message to show.</param>
        internal static void CalledImpl(Action action, Sdk.Times times = default, string? message = null)
        {
            using (SetupFactory.Begin(verifying: true))
            {
                action();
                var setup = SetupFactory.Current();
                var mock = MockRuntime.Get((MockContext.CurrentInvocation ?? CallContext.ThrowUnexpectedNull<IMethodInvocation>()).Target);
                var calls = mock.Invocations.Where(x => setup.AppliesTo(x)).ToArray();

                if (OrderedVerification.IsCollecting)
                {
                    var matches = new List<OrderedVerification.Match>(calls.Length);
                    for (var i = 0; i < calls.Length; i++)
                        matches.Add(new OrderedVerification.Match(mock, calls[i], MockRecordingBehavior.GetSequenceNumber(mock, calls[i])));
                    OrderedVerification.Record(mock, setup.Invocation.MethodBase.Name, times, message, matches);
                    return;
                }

                if (!times.Validate(calls.Length))
                    throw new VerifyException(mock, setup, message);

                for (var i = 0; i < calls.Length; i++)
                    MockRecordingBehavior.MarkVerified(mock, calls[i]);
            }
        }

        /// <summary>
        /// Verifies all setups that had an occurrence constraint applied, 
        /// and returns a verifier mock where each member invocation verifies 
        /// the member was never called.
        /// </summary>
        /// <returns>A mock that can be used to perform additional call verifications.</returns>
        public static IMock<T> NotCalled<T>(IMock<T> mock) where T : class => GetVerifier(mock, VerifyMode.NotCalled, new NotCalledBehavior());

        /// <summary>
        /// Verifies a method invocation matching the <paramref name="function"/> was never called.
        /// </summary>
        /// <param name="function">The method invocation to match against actual calls.</param>
        /// <param name="message">Optional user message to show.</param>
        public static void NotCalled<T>(Func<T> function, string? message = null) => CalledImpl(function, Sdk.Times.Never, message);

        /// <summary>
        /// Verifies a method invocation matching the <paramref name="action"/> was never called.
        /// </summary>
        /// <param name="action">The method invocation to match against actual calls.</param>
        /// <param name="message">Optional user message to show.</param>
        public static void NotCalled(Action action, string? message = null) => CalledImpl(action, Sdk.Times.Never, message);

        /// <summary>
        /// Verifies all setups that had an occurrence constraint applied, 
        /// and returns a verifier mock where member invocations can be 
        /// verified with occurrence constraints, like <c>.Exactly(2)</c>.
        /// </summary>
        /// <returns>A mock that can be used to perform additional call verifications.</returns>
        public static IMock<T> Calls<T>(IMock<T> mock) where T : class => GetVerifier(mock, VerifyMode.Calls, null);

        /// <summary>
        /// Allows performing custom verification against all actual calls that match the 
        /// method invocation in <paramref name="function"/>.
        /// </summary>
        /// <param name="function">The method invocation to match against actual calls.</param>
        /// <param name="calls">Actual calls that match the given <paramref name="function"/>.</param>
        public static void Calls(Func<object> function, Action<IEnumerable<IMethodInvocation>> calls)
        {
            using (SetupFactory.Begin(verifying: true))
            {
                function();
                var setup = SetupFactory.Current();
                var mock = MockRuntime.Get((MockContext.CurrentInvocation ?? CallContext.ThrowUnexpectedNull<IMethodInvocation>()).Target);
                var matching = mock.Invocations.Where(x => setup.AppliesTo(x)).ToArray();
                calls.Invoke(matching);
                for (var i = 0; i < matching.Length; i++)
                    MockRecordingBehavior.MarkVerified(mock, matching[i]);
            }
        }

        /// <summary>
        /// Allows performing custom verification against all actual calls that match the 
        /// method invocation in <paramref name="action"/>.
        /// </summary>
        /// <param name="action">The method invocation to match against actual calls.</param>
        /// <param name="calls">Actual calls that match the given <paramref name="action"/>.</param>
        public static void Calls(Action action, Action<IEnumerable<IMethodInvocation>> calls)
        {
            using (SetupFactory.Begin(verifying: true))
            {
                action();
                var setup = SetupFactory.Current();
                var mock = MockRuntime.Get((MockContext.CurrentInvocation ?? CallContext.ThrowUnexpectedNull<IMethodInvocation>()).Target);
                var matching = mock.Invocations.Where(x => setup.AppliesTo(x)).ToArray();
                calls.Invoke(matching);
                for (var i = 0; i < matching.Length; i++)
                    MockRecordingBehavior.MarkVerified(mock, matching[i]);
            }
        }

        /// <summary>
        /// Verifies that the verification assertions inside <paramref name="assertions"/>
        /// occurred in chronological order across one or more mocks.
        /// </summary>
        public static void InOrder(Action assertions) => OrderedVerification.Verify(assertions);

        /// <summary>
        /// Verifies that every setup registered on <paramref name="mock"/> was invoked at least once
        /// (and satisfies any explicit occurrence constraint).
        /// </summary>
        public static void All(IMock mock) => MockVerificationExtensions.VerifyAll(mock);

        /// <summary>
        /// Fails if any recorded invocation on <paramref name="mock"/> was not matched by a prior verification.
        /// </summary>
        public static void NoOtherCalls(IMock mock) => MockVerificationExtensions.VerifyNoOtherCalls(mock);

        /// <summary>
        /// Gets the mock runtime after verifying that all setups that specified occurrence 
        /// constraints have succeeded.
        /// </summary>
        static IMockRuntime GetVerified(IMockRuntime mock)
        {
            var failures = (from pipeline in mock.Setups
                            where pipeline.Setup.Occurrence != null
                            let times = pipeline.Setup.Occurrence!.Value
                            let calls = mock.Invocations.Where(x => pipeline.AppliesTo(x)).ToArray()
                            where !times.Validate(calls.Length)
                            select pipeline.Setup
                           ).ToArray();

            if (failures.Length > 0)
                throw new VerifyException(mock, failures);

            return mock;
        }

        /// <summary>
        /// Gets a clone of the original mock for verification purposes, after 
        /// verifying all occurrence constraints on the original.
        /// </summary>
        /// <param name="mock">The mock to be cloned.</param>
        /// <param name="mode">The verification mode applied to typed setups on the clone.</param>
        /// <param name="verifier">Optional behavior that verifies the invocations performed on 
        /// the clone against the invocations performed on the original mock.
        /// </param>
        static IMock<T> GetVerifier<T>(IMock<T> mock, VerifyMode mode, IStuntBehavior? verifier) where T : class
        {
            var runtime = GetVerified(mock.Sdk);

            // If the mock is already being verified, we don't need to clone again.
            if (IsVerifying(runtime))
                return mock;

            // Otherwise, we create a verification copy that does not record invocations 
            // and has default behavior.
            var clone = MockRuntime.Clone(runtime);

            var recording = clone.Behaviors.OfType<MockRecordingBehavior>().FirstOrDefault();
            if (recording != null)
                clone.Behaviors.Remove(recording);

            if (verifier != null)
                clone.Behaviors.Insert(
                    clone.Behaviors.IndexOf(clone.Behaviors.OfType<MockContextBehavior>().First()) + 1,
                    verifier);

            // Sets up the right behaviors for a loose mock
            clone.Behavior = MockBehavior.Loose;

            clone.State.Set(verifyModeKey, mode);
            clone.State.Set(originalRuntimeKey, runtime);

            // Delegate mocks are delegates bound to the mocked instance.
            var instance = typeof(Delegate).IsAssignableFrom(typeof(T)) ?
                Delegate.CreateDelegate(typeof(T), clone.Object, clone.Object.GetType().GetMethod(nameof(Action.Invoke))!) :
                clone.Object;

            return new MockView<T>((T)instance);
        }

        /// <summary>
        /// Verifies that invocations performed on a verifier were performed at 
        /// least once on the original mock.
        /// </summary>
        internal class CalledBehavior : IStuntBehavior
        {
            public bool AppliesTo(IMethodInvocation invocation) => true;

            public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
            {
                var mock = MockRuntime.Get(invocation.Target);
                var setup = SetupFactory.Current();
                VerifyCalled(mock, setup);

                return next(invocation);
            }
        }

        /// <summary>
        /// Verifies that invocations performed on a verifier were never 
        /// performed on the original mock.
        /// </summary>
        internal class NotCalledBehavior : IStuntBehavior
        {
            public bool AppliesTo(IMethodInvocation invocation) => true;

            public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
            {
                var mock = MockRuntime.Get(invocation.Target);
                var setup = SetupFactory.Current();
                VerifyNotCalled(mock, setup);

                return next(invocation);
            }
        }
    }
}
