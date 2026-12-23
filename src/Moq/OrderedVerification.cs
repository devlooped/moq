using System;
using System.Collections.Generic;
using System.Linq;
using Moq.Sdk;
using Stunts;

namespace Moq
{
    /// <summary>
    /// Captures verification expectations inside <see cref="Verify.InOrder(Action)"/> and validates
    /// that matching invocations across one or more mocks occurred in chronological sequence.
    /// </summary>
    static class OrderedVerification
    {
        [ThreadStatic]
        static List<Expectation>? expectations;

        internal static bool IsCollecting => expectations != null;

        internal sealed class Match(
            IMockRuntime runtime,
            IMethodInvocation invocation,
            long sequence,
            List<(IMockRuntime Runtime, IMethodInvocation Invocation)>? intermediates = null)
        {
            public IMockRuntime Runtime { get; } = runtime;
            public IMethodInvocation Invocation { get; } = invocation;
            public long Sequence { get; } = sequence;

            public void MarkVerified()
            {
                if (intermediates != null)
                {
                    for (var i = 0; i < intermediates.Count; i++)
                        MockRecordingBehavior.MarkVerified(intermediates[i].Runtime, intermediates[i].Invocation);
                }

                MockRecordingBehavior.MarkVerified(Runtime, Invocation);
            }
        }

        sealed class Expectation(IMockRuntime runtime, string path, Times times, string? message, List<Match> matches)
        {
            public IMockRuntime Runtime { get; } = runtime;
            public string Path { get; } = path;
            public Times Times { get; } = times;
            public string? Message { get; } = message;
            public List<Match> Matches { get; } = matches;
        }

        internal static void Record(IMockRuntime runtime, string path, Times times, string? message, List<Match> matches)
        {
            expectations!.Add(new Expectation(runtime, path, times, message, matches));
        }

        internal static void Verify(Action assertions)
        {
            if (assertions == null)
                throw new ArgumentNullException(nameof(assertions));

            if (expectations != null)
                throw new InvalidOperationException("Nested ordered verification blocks are not supported.");

            var collected = new List<Expectation>();
            expectations = collected;
            try
            {
                assertions();
            }
            finally
            {
                expectations = null;
            }

            long lastSequence = 0;
            var stepNumber = 0;
            var verifiedMatches = new List<Match>();

            foreach (var expectation in collected)
            {
                stepNumber++;
                var (from, to) = expectation.Times;

                if (to == 0)
                {
                    // Never: no matching calls may exist at all.
                    if (expectation.Matches.Count > 0)
                    {
                        throw new VerifyException(
                            expectation.Runtime,
                            Array.Empty<IMockSetup>(),
                            expectation.Message ??
                            $"Ordered verification failed at step {stepNumber}: expected {expectation.Path} to never be called, but found {expectation.Matches.Count} call(s).");
                    }

                    continue;
                }

                var available = expectation.Matches
                    .Where(m => m.Sequence > lastSequence)
                    .OrderBy(m => m.Sequence)
                    .ToList();

                if (available.Count < from)
                {
                    var detail = expectation.Matches.Count >= from
                        ? $"matching call(s) occurred out of order (before sequence #{lastSequence})"
                        : $"found only {available.Count} matching call(s) after sequence #{lastSequence}";

                    throw new VerifyException(
                        expectation.Runtime,
                        Array.Empty<IMockSetup>(),
                        expectation.Message ??
                        $"Ordered verification failed at step {stepNumber}: expected {expectation.Path} ({expectation.Times}) in order, but {detail}.");
                }

                if (from == 0)
                {
                    // AtMost(n) / Between(0, n)
                    if (available.Count > to)
                    {
                        throw new VerifyException(
                            expectation.Runtime,
                            Array.Empty<IMockSetup>(),
                            expectation.Message ??
                            $"Ordered verification failed at step {stepNumber}: expected {expectation.Path} ({expectation.Times}) in order, but found {available.Count} call(s).");
                    }

                    for (var i = 0; i < available.Count; i++)
                    {
                        verifiedMatches.Add(available[i]);
                        lastSequence = available[i].Sequence;
                    }
                    continue;
                }

                // Consume the required number of in-order calls and advance the watermark.
                for (var i = 0; i < from; i++)
                {
                    verifiedMatches.Add(available[i]);
                    lastSequence = available[i].Sequence;
                }
            }

            for (var i = 0; i < verifiedMatches.Count; i++)
                verifiedMatches[i].MarkVerified();
        }
    }
}
