using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using Stunts;

namespace Moq.Sdk
{
    /// <summary>
    /// Records invocations performed on the mock, as long as 
    /// <see cref="SetupScope.IsActive"/> is <see langword="false" />.
    /// </summary>
    public class MockRecordingBehavior : IStuntBehavior
    {
        static long globalSequence;

        /// <summary>Allocates the next globally monotonic call sequence number.</summary>
        public static long NextSequence() => Interlocked.Increment(ref globalSequence);

        internal sealed class CallEntry
        {
            public long Sequence;
            public object? ReturnedMock;
            public bool Matched;
            public bool Verified;
        }

        // Invocation equality is structural. Two identical calls may return different children.
        internal sealed class History : ICollection<IMethodInvocation>, IEqualityComparer<IMethodInvocation>
        {
            readonly List<IMethodInvocation> calls = new();
            readonly Dictionary<IMethodInvocation, CallEntry> entries;

            internal History() => entries = new(this);

            bool IEqualityComparer<IMethodInvocation>.Equals(IMethodInvocation? x, IMethodInvocation? y) => ReferenceEquals(x, y);
            int IEqualityComparer<IMethodInvocation>.GetHashCode(IMethodInvocation obj) => RuntimeHelpers.GetHashCode(obj);

            internal void Record(IMethodInvocation invocation) => Record(invocation, NextSequence(), matched: false, verified: false);

            internal void Record(IMethodInvocation invocation, long sequence, bool matched, bool verified)
            {
                lock (calls)
                {
                    entries[invocation] = new CallEntry
                    {
                        Sequence = sequence,
                        Matched = matched,
                        Verified = verified,
                    };
                    calls.Add(invocation);
                }
            }

            internal void Complete(IMethodInvocation invocation, object child)
            {
                // A callback may have cleared history while the call was in progress.
                lock (calls)
                    if (entries.TryGetValue(invocation, out var entry))
                        entry.ReturnedMock = child;
            }

            internal object? ReturnedMock(IMethodInvocation invocation)
            {
                lock (calls)
                    return entries.TryGetValue(invocation, out var entry) ? entry.ReturnedMock :
                        throw new InvalidOperationException("Return history is unavailable for this invocation.");
            }

            internal long GetSequence(IMethodInvocation invocation)
            {
                lock (calls)
                    return entries.TryGetValue(invocation, out var entry) ? entry.Sequence : 0;
            }

            internal IMethodInvocation? Find(long sequence)
            {
                lock (calls)
                {
                    // Typically the last one.
                    for (var i = calls.Count - 1; i >= 0; i--)
                    {
                        if (entries.TryGetValue(calls[i], out var entry) && entry.Sequence == sequence)
                            return calls[i];
                    }

                    return null;
                }
            }

            internal void MarkMatched(IMethodInvocation invocation)
            {
                lock (calls)
                    if (entries.TryGetValue(invocation, out var entry))
                        entry.Matched = true;
            }

            internal void MarkVerified(IMethodInvocation invocation)
            {
                lock (calls)
                    if (entries.TryGetValue(invocation, out var entry))
                        entry.Verified = true;
            }

            internal bool IsMatched(IMethodInvocation invocation)
            {
                lock (calls)
                    return entries.TryGetValue(invocation, out var entry) && entry.Matched;
            }

            internal bool IsVerified(IMethodInvocation invocation)
            {
                lock (calls)
                    return entries.TryGetValue(invocation, out var entry) && entry.Verified;
            }

            internal IReadOnlyList<IMethodInvocation> GetUnmatched()
            {
                lock (calls)
                {
                    var result = new List<IMethodInvocation>();
                    for (var i = 0; i < calls.Count; i++)
                    {
                        var call = calls[i];
                        if (!entries.TryGetValue(call, out var entry) || !entry.Matched)
                            result.Add(call);
                    }
                    return result;
                }
            }

            internal IReadOnlyList<IMethodInvocation> GetUnverified()
            {
                lock (calls)
                {
                    var result = new List<IMethodInvocation>();
                    for (var i = 0; i < calls.Count; i++)
                    {
                        var call = calls[i];
                        if (!entries.TryGetValue(call, out var entry) || !entry.Verified)
                            result.Add(call);
                    }
                    return result;
                }
            }

            public int Count { get { lock (calls) return calls.Count; } }
            public bool IsReadOnly => false;

            // SDK callers can supply invocations without a known return association.
            public void Add(IMethodInvocation item)
            {
                lock (calls)
                    calls.Add(item);
            }

            public bool Remove(IMethodInvocation item)
            {
                lock (calls)
                {
                    var index = calls.IndexOf(item);
                    if (index < 0)
                        return false;
                    entries.Remove(calls[index]);
                    calls.RemoveAt(index);
                    return true;
                }
            }

            public void Clear()
            {
                lock (calls)
                {
                    entries.Clear();
                    calls.Clear();
                }
            }

            public bool Contains(IMethodInvocation item)
            {
                lock (calls)
                    return calls.Contains(item);
            }

            public void CopyTo(IMethodInvocation[] array, int arrayIndex)
            {
                lock (calls)
                    calls.CopyTo(array, arrayIndex);
            }

            // Never run matchers or user callbacks while holding the history lock.
            public IEnumerator<IMethodInvocation> GetEnumerator()
            {
                lock (calls)
                    return ((IEnumerable<IMethodInvocation>)calls.ToArray()).GetEnumerator();
            }

            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }

        /// <summary>Whether the invocation collection records returned mock identities.</summary>
        public static bool TracksReturns(IMockRuntime runtime) => runtime.Invocations is History;

        /// <summary>Gets the mock returned by a recorded invocation, if any.</summary>
        public static object? ReturnedMock(IMockRuntime runtime, IMethodInvocation invocation)
            => runtime.Invocations is History history ? history.ReturnedMock(invocation) :
                throw new InvalidOperationException("The runtime does not track returned mocks.");

        /// <summary>Records an invocation with explicit sequence and status metadata.</summary>
        public static void RecordInvocation(IMockRuntime runtime, IMethodInvocation invocation, long sequence, bool matched, bool verified)
        {
            if (runtime.Invocations is History history)
                history.Record(invocation, sequence, matched, verified);
            else
                runtime.Invocations.Add(invocation);
        }

        /// <summary>Gets the global chronological sequence number for a recorded invocation.</summary>
        public static long GetSequenceNumber(IMockRuntime runtime, IMethodInvocation invocation)
            => runtime.Invocations is History history ? history.GetSequence(invocation) : 0;

        /// <summary>Marks a recorded invocation as matched by a setup.</summary>
        public static void MarkMatched(IMockRuntime runtime, IMethodInvocation invocation)
        {
            if (runtime.Invocations is History history)
                history.MarkMatched(invocation);
        }

        /// <summary>Marks a recorded invocation as matched by a verification.</summary>
        public static void MarkVerified(IMockRuntime runtime, IMethodInvocation invocation)
        {
            if (runtime.Invocations is History history)
                history.MarkVerified(invocation);
        }

        /// <summary>Gets whether a recorded invocation was matched by a setup.</summary>
        public static bool IsMatched(IMockRuntime runtime, IMethodInvocation invocation)
            => runtime.Invocations is History history && history.IsMatched(invocation);

        /// <summary>Gets whether a recorded invocation was matched by a verification.</summary>
        public static bool IsVerified(IMockRuntime runtime, IMethodInvocation invocation)
            => runtime.Invocations is History history && history.IsVerified(invocation);

        /// <summary>Gets all recorded invocations that did not match any setup.</summary>
        public static IReadOnlyList<IMethodInvocation> GetUnmatchedInvocations(IMockRuntime runtime)
            => runtime.Invocations is History history ? history.GetUnmatched() : Array.Empty<IMethodInvocation>();

        /// <summary>Gets all recorded invocations that have not been verified.</summary>
        public static IReadOnlyList<IMethodInvocation> GetUnverifiedInvocations(IMockRuntime runtime)
            => runtime.Invocations is History history ? history.GetUnverified() : Array.Empty<IMethodInvocation>();

        /// <summary>
        /// Returns <see langword="true"/> if <see cref="SetupScope.IsActive"/> is <see langword="false" />, 
        /// since it records all invocations in that case.
        /// </summary>
        public bool AppliesTo(IMethodInvocation invocation) => !SetupScope.IsActive;

        /// <summary>
        /// Implements the tracking of invocations for the executed invocations.
        /// </summary>
        public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
        {
            var calls = MockRuntime.Get(invocation.Target).Invocations;
            if (calls is not History history)
            {
                calls.Add(invocation);
                return next(invocation);
            }

            history.Record(invocation);
            var result = next(invocation);
            if (result.Exception == null && MockRuntime.TryGet(result.ReturnValue, out _))
                history.Complete(invocation, result.ReturnValue!);
            return result;
        }
    }
}
