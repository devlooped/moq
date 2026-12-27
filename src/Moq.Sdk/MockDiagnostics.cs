using System;
using System.Collections.Generic;
using System.Text;
using Stunts;

namespace Moq.Sdk
{
    /// <summary>
    /// Diagnostic snapshot of setup coverage, unmatched calls, and unverified invocations for a mock.
    /// </summary>
    public sealed class MockDiagnostics
    {
        /// <summary>
        /// Initializes a new instance of <see cref="MockDiagnostics"/>.
        /// </summary>
        /// <param name="unusedSetups">Registered setups that were never invoked.</param>
        /// <param name="unmatchedCalls">Recorded invocations that matched no setup.</param>
        /// <param name="unverifiedCalls">Recorded invocations that have not yet been verified.</param>
        /// <param name="totalSetups">Total number of registered setups on the mock.</param>
        /// <param name="exercisedSetups">Number of registered setups invoked at least once.</param>
        public MockDiagnostics(
            IReadOnlyList<IMockSetup> unusedSetups,
            IReadOnlyList<IMethodInvocation> unmatchedCalls,
            IReadOnlyList<IMethodInvocation> unverifiedCalls,
            int totalSetups,
            int exercisedSetups)
        {
            UnusedSetups = unusedSetups ?? throw new ArgumentNullException(nameof(unusedSetups));
            UnmatchedCalls = unmatchedCalls ?? throw new ArgumentNullException(nameof(unmatchedCalls));
            UnverifiedCalls = unverifiedCalls ?? throw new ArgumentNullException(nameof(unverifiedCalls));

            if (totalSetups < 0)
                throw new ArgumentOutOfRangeException(nameof(totalSetups));

            if (exercisedSetups < 0 || exercisedSetups > totalSetups)
                throw new ArgumentOutOfRangeException(nameof(exercisedSetups));

            TotalSetups = totalSetups;
            ExercisedSetups = exercisedSetups;
        }

        /// <summary>
        /// Gets the registered setups that were never invoked.
        /// </summary>
        public IReadOnlyList<IMockSetup> UnusedSetups { get; }

        /// <summary>
        /// Gets the recorded invocations that matched no setup.
        /// </summary>
        public IReadOnlyList<IMethodInvocation> UnmatchedCalls { get; }

        /// <summary>
        /// Gets the recorded invocations that have not yet been verified.
        /// </summary>
        public IReadOnlyList<IMethodInvocation> UnverifiedCalls { get; }

        /// <summary>
        /// Gets the total number of registered setups on the mock.
        /// </summary>
        public int TotalSetups { get; }

        /// <summary>
        /// Gets the number of registered setups invoked at least once.
        /// </summary>
        public int ExercisedSetups { get; }

        /// <summary>
        /// Formats a human-readable summary of setup coverage, unmatched calls, and unverified invocations.
        /// </summary>
        public override string ToString()
        {
            var sb = new StringBuilder();
            sb.Append("Setups: ")
                .Append(ExercisedSetups)
                .Append('/')
                .Append(TotalSetups)
                .Append(" exercised");

            if (UnusedSetups.Count > 0)
            {
                sb.Append(" (")
                    .Append(UnusedSetups.Count)
                    .Append(" unused)");
            }

            if (UnusedSetups.Count > 0)
            {
                sb.AppendLine();
                sb.Append("Unused setups:");
                for (var i = 0; i < UnusedSetups.Count; i++)
                {
                    sb.AppendLine();
                    sb.Append("  - ").Append(UnusedSetups[i]);
                }
            }

            if (UnmatchedCalls.Count > 0)
            {
                sb.AppendLine();
                sb.Append("Unmatched calls:");
                for (var i = 0; i < UnmatchedCalls.Count; i++)
                {
                    sb.AppendLine();
                    sb.Append("  - ").Append(UnmatchedCalls[i]);
                }
            }

            if (UnverifiedCalls.Count > 0)
            {
                sb.AppendLine();
                sb.Append("Unverified calls:");
                for (var i = 0; i < UnverifiedCalls.Count; i++)
                {
                    sb.AppendLine();
                    sb.Append("  - ").Append(UnverifiedCalls[i]);
                }
            }

            return sb.ToString();
        }
    }
}
