using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Moq.Sdk;

namespace Moq
{
    /// <summary>
    /// Audit verification extensions for mocks. Defined on <see cref="IMock"/> so generated
    /// <see cref="IMock{T}"/> contract members always take precedence during overload resolution.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class MockVerificationExtensions
    {
        /// <summary>
        /// Verifies that every setup registered on <paramref name="mock"/> was invoked at least once,
        /// and that any setup with an explicit occurrence constraint satisfies it.
        /// </summary>
        public static void VerifyAll(this IMock mock)
        {
            if (mock == null)
                throw new ArgumentNullException(nameof(mock));

            var runtime = mock.Sdk;
            var failures = new List<IMockSetup>();

            foreach (var pipeline in runtime.Setups)
            {
                var setup = pipeline.Setup;
                var expected = setup.Occurrence ?? Times.AtLeastOnce;
                var count = pipeline is MockBehaviorPipeline mbp
                    ? mbp.InvokeCount
                    : runtime.Invocations.Count(pipeline.AppliesTo);

                if (!expected.Validate(count))
                    failures.Add(setup);
            }

            if (failures.Count > 0)
            {
                var descriptions = string.Join(", ", failures.Select(s => s.ToString()));
                throw new VerifyException(
                    runtime,
                    failures.ToArray(),
                    $"VerifyAll failed: {failures.Count} setup(s) did not satisfy expectations ({descriptions}).");
            }
        }

        /// <summary>
        /// Fails if any recorded invocation on <paramref name="mock"/> was not matched by a prior verification.
        /// </summary>
        public static void VerifyNoOtherCalls(this IMock mock)
        {
            if (mock == null)
                throw new ArgumentNullException(nameof(mock));

            var runtime = mock.Sdk;
            var unverified = MockRecordingBehavior.GetUnverifiedInvocations(runtime);
            if (unverified.Count > 0)
            {
                var descriptions = string.Join(", ", unverified.Select(i => i.MethodBase.Name));
                throw new VerifyException(
                    runtime,
                    Array.Empty<IMockSetup>(),
                    $"VerifyNoOtherCalls failed: {unverified.Count} unverified call(s) found ({descriptions}).");
            }
        }
    }
}
