using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Stunts;

namespace Moq.Sdk
{
    /// <summary>
    /// Records invocations performed on the mock, as long as 
    /// <see cref="SetupScope.IsActive"/> is <see langword="false" />.
    /// </summary>
    public class MockRecordingBehavior : IStuntBehavior
    {
        // Invocation equality is structural. Two identical calls may return different children.
        internal sealed class History : ICollection<IMethodInvocation>, IEqualityComparer<IMethodInvocation>
        {
            readonly List<IMethodInvocation> calls = new();
            readonly Dictionary<IMethodInvocation, object?> returns;

            internal History() => returns = new(this);

            bool IEqualityComparer<IMethodInvocation>.Equals(IMethodInvocation? x, IMethodInvocation? y) => ReferenceEquals(x, y);
            int IEqualityComparer<IMethodInvocation>.GetHashCode(IMethodInvocation obj) => RuntimeHelpers.GetHashCode(obj);

            internal void Record(IMethodInvocation invocation)
            {
                lock (calls)
                {
                    returns.Add(invocation, null);
                    calls.Add(invocation);
                }
            }

            internal void Complete(IMethodInvocation invocation, object child)
            {
                // A callback may have cleared history while the call was in progress.
                lock (calls)
                    if (returns.ContainsKey(invocation))
                        returns[invocation] = child;
            }

            internal object? ReturnedMock(IMethodInvocation invocation)
            {
                lock (calls)
                    return returns.TryGetValue(invocation, out var child) ? child :
                        throw new InvalidOperationException("Return history is unavailable for this invocation.");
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
                    returns.Remove(calls[index]);
                    calls.RemoveAt(index);
                    return true;
                }
            }

            public void Clear()
            {
                lock (calls)
                {
                    returns.Clear();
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
