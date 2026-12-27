using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Moq.Sdk;
using Stunts;

namespace Moq
{
    /// <summary>
    /// Diagnostic extensions for <see cref="IMockRuntime"/>.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class MockDiagnosticsExtensions
    {
        /// <summary>
        /// Returns a diagnostic report of setup coverage, unmatched calls, and unverified invocations
        /// for <paramref name="runtime"/>.
        /// </summary>
        public static MockDiagnostics GetDiagnostics(this IMockRuntime runtime)
        {
            if (runtime == null)
                throw new ArgumentNullException(nameof(runtime));

            var pipelines = runtime.Setups.ToList();
            var unused = new List<IMockSetup>();
            var exercised = 0;

            for (var i = 0; i < pipelines.Count; i++)
            {
                var pipeline = pipelines[i];
                var count = pipeline is MockBehaviorPipeline mbp
                    ? mbp.InvokeCount
                    : runtime.Invocations.Count(pipeline.AppliesTo);

                if (count > 0)
                    exercised++;
                else
                    unused.Add(pipeline.Setup);
            }

            IReadOnlyList<IMethodInvocation> unmatched;
            IReadOnlyList<IMethodInvocation> unverified;

            if (MockRecordingBehavior.TracksReturns(runtime))
            {
                unmatched = MockRecordingBehavior.GetUnmatchedInvocations(runtime);
                unverified = MockRecordingBehavior.GetUnverifiedInvocations(runtime);
            }
            else
            {
                var invocations = runtime.Invocations.ToArray();
                var unmatchedList = new List<IMethodInvocation>();

                for (var i = 0; i < invocations.Length; i++)
                {
                    var invocation = invocations[i];
                    var matched = false;

                    for (var j = 0; j < pipelines.Count; j++)
                    {
                        if (pipelines[j].AppliesTo(invocation))
                        {
                            matched = true;
                            break;
                        }
                    }

                    if (!matched)
                        unmatchedList.Add(invocation);
                }

                unmatched = unmatchedList;
                unverified = invocations;
            }

            return new MockDiagnostics(unused, unmatched, unverified, pipelines.Count, exercised);
        }
    }
}
