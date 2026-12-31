using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Moq.Sdk;
using Stunts;

namespace Moq
{
    /// <summary>A deferred assertion over recorded calls.</summary>
    public class Verification
    {
        readonly Verification? parent;
        readonly string name;
        readonly Func<IMockRuntime, object, MockSetup>? identify;
        // A path uses the same target throughout. Resolve the proxy's slim
        // storage once, even when the caller verifies several different members.
        readonly object root;

        internal Verification(object root)
        {
            this.root = (root as IMockSlim)?.Slim ?? root;
            name = string.Empty;
        }

        internal Verification(Verification parent, string name, Func<IMockRuntime, object, MockSetup>? identify)
        {
            this.parent = parent;
            root = parent.root;
            this.name = name;
            this.identify = identify;
        }

        // Selects the same calls as the source, under another name.
        internal Verification(Verification source, string suffix)
            : this(source.parent ?? throw new InvalidOperationException("Select a member to verify."), source.name + suffix, source.identify) { }

        internal MockSlim? Slim => root as MockSlim;
        object Target => Slim?.Target ?? root;

        internal virtual MockSetup Identify(IMockRuntime runtime, object target) => identify!(runtime, target);

        /// <summary>
        /// Gets the value whose members the next step verifies, from the one a recorded call returned.
        /// </summary>
        internal virtual object? FollowReturn(IMethodInvocation call, object? returned) => returned;

        internal virtual bool TryCount(Times times, out int actual)
        {
            actual = 0;
            return false;
        }

        /// <summary>Requires one or more matching calls.</summary>
        public void AtLeastOnce() => Occurs(Times.AtLeastOnce);

        /// <summary>Requires one or more matching calls, using a custom failure message.</summary>
        public void AtLeastOnce(string? message) => Occurs(Times.AtLeastOnce, message);

        /// <summary>Requires one matching call.</summary>
        public void Once() => Occurs(Times.Once);

        /// <summary>Requires one matching call, using a custom failure message.</summary>
        public void Once(string? message) => Occurs(Times.Once, message);

        /// <summary>Requires no matching calls.</summary>
        public void Never() => Occurs(Times.Never);

        /// <summary>Requires no matching calls, using a custom failure message.</summary>
        public void Never(string? message) => Occurs(Times.Never, message);

        /// <summary>Requires zero or one matching call.</summary>
        public void AtMostOnce() => Occurs(Times.AtMostOnce);

        /// <summary>Requires zero or one matching call, using a custom failure message.</summary>
        public void AtMostOnce(string? message) => Occurs(Times.AtMostOnce, message);

        /// <summary>Counts matching calls on each distinct reachable mock once.</summary>
        public void Exactly(int callCount) => Occurs(Times.Exactly(callCount));

        /// <summary>Counts matching calls on each distinct reachable mock once, using a custom failure message.</summary>
        public void Exactly(int callCount, string? message) => Occurs(Times.Exactly(callCount), message);

        /// <summary>Requires at least <paramref name="callCount"/> matching calls.</summary>
        public void AtLeast(int callCount) => Occurs(Times.AtLeast(callCount));

        /// <summary>Requires at least <paramref name="callCount"/> matching calls, using a custom failure message.</summary>
        public void AtLeast(int callCount, string? message) => Occurs(Times.AtLeast(callCount), message);

        /// <summary>Requires at most <paramref name="callCount"/> matching calls.</summary>
        public void AtMost(int callCount) => Occurs(Times.AtMost(callCount));

        /// <summary>Requires at most <paramref name="callCount"/> matching calls, using a custom failure message.</summary>
        public void AtMost(int callCount, string? message) => Occurs(Times.AtMost(callCount), message);

        /// <summary>Requires between <paramref name="min"/> and <paramref name="max"/> matching calls (inclusive).</summary>
        public void Between(int min, int max) => Occurs(Times.Between(min, max));

        /// <summary>Requires between <paramref name="min"/> and <paramref name="max"/> matching calls (inclusive), using a custom failure message.</summary>
        public void Between(int min, int max, string? message) => Occurs(Times.Between(min, max), message);

        /// <summary>Verifies that the matching call count satisfies <paramref name="times"/>.</summary>
        public void Occurs(Times times, string? message = null)
        {
            if (parent == null)
                throw new InvalidOperationException("Select a member to verify.");

            if (OrderedVerification.IsCollecting)
            {
                var matches = CollectHistory();
                OrderedVerification.Record(MockRuntime.Get(Target), BuildPath(), times, message, matches);
                return;
            }

            int actual;
            List<OrderedVerification.Match>? collected = null;
            if (parent.parent == null && TryCount(times, out actual))
            {
                // Fast path for unmaterialized slim mocks (marks verified in MockSlim.TryCount only when times.Validate succeeds).
            }
            else
            {
                collected = CollectHistory();
                actual = collected.Count;
            }

            if (!times.Validate(actual))
            {
                var path = BuildPath();
                var (from, to) = times;
                var expected = from == to
                    ? $"{from}"
                    : to == int.MaxValue
                        ? $"at least {from}"
                        : from == 0
                            ? $"at most {to}"
                            : $"between {from} and {to}";

                throw new VerifyException(
                    MockRuntime.Get(Target),
                    Array.Empty<IMockSetup>(),
                    message ?? $"Expected {expected} calls to {path}, found {actual}.");
            }

            if (collected != null)
            {
                for (var i = 0; i < collected.Count; i++)
                    collected[i].MarkVerified();
            }
        }

        string BuildPath()
        {
            var path = name;
            for (var step = parent!; step.parent != null; step = step.parent)
                path = step.name + "." + path;
            return path;
        }

        List<OrderedVerification.Match> CollectHistory()
        {
            var steps = new Stack<Verification>();
            for (var step = this; step.parent != null; step = step.parent)
                steps.Push(step);

            var rootTarget = Target;
            var targets = new Dictionary<IMockRuntime, (object Target, List<(IMockRuntime Runtime, IMethodInvocation Invocation)>? Intermediates)>(RuntimeComparer.Instance)
            {
                [MockRuntime.Get(rootTarget)] = (rootTarget, null),
            };
            var matches = new List<OrderedVerification.Match>();

            foreach (var step in steps)
            {
                if (targets.Count == 0)
                    break;
                var children = new Dictionary<IMockRuntime, (object Target, List<(IMockRuntime Runtime, IMethodInvocation Invocation)>? Intermediates)>(RuntimeComparer.Instance);
                foreach (var target in targets)
                {
                    var runtime = target.Key;
                    if (!runtime.Behaviors.TakeWhile(behavior => behavior is not IMockBehaviorPipeline).OfType<MockRecordingBehavior>().Any())
                        throw new InvalidOperationException("Mock recording is unavailable for " + step.name);

                    if (!ReferenceEquals(step, this) && !MockRecordingBehavior.TracksReturns(runtime))
                        throw new InvalidOperationException("Return history is unavailable for " + step.name);

                    var setup = step.Identify(runtime, target.Value.Target);
                    foreach (var call in runtime.Invocations)
                    {
                        if (!setup.AppliesTo(call))
                            continue;
                        if (ReferenceEquals(step, this))
                        {
                            matches.Add(new OrderedVerification.Match(
                                runtime,
                                call,
                                MockRecordingBehavior.GetSequenceNumber(runtime, call),
                                target.Value.Intermediates));
                        }
                        else if (step.FollowReturn(call, MockRecordingBehavior.ReturnedValue(runtime, call)) is { } child &&
                            MockRuntime.TryGet(child, out var childRuntime))
                        {
                            if (!children.TryGetValue(childRuntime, out var entry))
                            {
                                entry = (child, new List<(IMockRuntime, IMethodInvocation)>());
                                children[childRuntime] = entry;
                            }
                            if (target.Value.Intermediates != null)
                                entry.Intermediates!.AddRange(target.Value.Intermediates);
                            entry.Intermediates!.Add((runtime, call));
                        }
                    }
                }
                targets = children;
            }

            return matches;
        }

        sealed class RuntimeComparer : IEqualityComparer<IMockRuntime>
        {
            public static readonly RuntimeComparer Instance = new();
            public bool Equals(IMockRuntime? x, IMockRuntime? y) => ReferenceEquals(x, y);
            public int GetHashCode(IMockRuntime obj) => RuntimeHelpers.GetHashCode(obj);
        }
    }

    /// <summary>Receiver for verification of members of recorded returns.</summary>
    public class Verification<T> : Verification
    {
        internal Verification(object root) : base(root) { }
        internal Verification(Verification parent, string name, Func<IMockRuntime, object, MockSetup>? identify)
            : base(parent, name, identify) { }
        internal Verification(Verification source, string suffix) : base(source, suffix) { }
    }

    /// <summary>Selects calls to the add or remove accessor of an event.</summary>
    public sealed class VerificationEvent<THandler> where THandler : Delegate?
    {
        readonly Func<bool, Arg<THandler>, Verification> select;

        internal VerificationEvent(Func<bool, Arg<THandler>, Verification> select) => this.select = select;

        /// <summary>Selects all subscription attempts.</summary>
        public Verification Add() => Add(Arg<THandler>.Any);

        /// <summary>Selects subscription attempts with the specified delegate or method group.</summary>
        public Verification Add(THandler handler) => Add(Arg<THandler>.Equal(handler));

        /// <summary>Selects subscription attempts with a matching handler.</summary>
        public Verification Add(Arg<THandler> handler) => select(true, handler);

        /// <summary>Selects all unsubscription attempts.</summary>
        public Verification Remove() => Remove(Arg<THandler>.Any);

        /// <summary>Selects unsubscription attempts with the specified delegate or method group.</summary>
        public Verification Remove(THandler handler) => Remove(Arg<THandler>.Equal(handler));

        /// <summary>Selects unsubscription attempts with a matching handler.</summary>
        public Verification Remove(Arg<THandler> handler) => select(false, handler);
    }

    /// <summary>A deferred property getter assertion.</summary>
    public class VerificationProperty<T> : Verification<T>
    {
        internal VerificationProperty(Verification parent, string name, Func<IMockRuntime, object, MockSetup> identify)
            : base(parent, name, identify) { }

        /// <summary>Selects the getter.</summary>
        public Verification<T> Get() => this;
    }

    /// <summary>A deferred getter or setter assertion.</summary>
    public sealed class WritableVerificationProperty<T> : VerificationProperty<T>
    {
        readonly Func<Arg<T>, Verification> setter;

        internal WritableVerificationProperty(Verification parent, string name, Func<IMockRuntime, object, MockSetup> identify, Func<Arg<T>, Verification> setter)
            : base(parent, name, identify) => this.setter = setter;

        /// <summary>Selects setter calls with a matching value.</summary>
        public Verification Set(Arg<T> value) => setter(value);
    }
}

namespace Moq.Sdk
{
    public static partial class SetupFactory
    {
        /// <summary>Starts verification at a mock root.</summary>
        public static Verification<T> Verify<T>(IMock<T> mock) where T : class
        {
            if (mock is IRecursiveHandle)
                throw new InvalidOperationException("Verify starts at the root mock.");
            return new(mock.Object);
        }

        static Func<IMockRuntime, object, MockSetup> Segment<T>(Action<T> invoke, IArgumentMatcher[] matchers)
        {
            var snapshot = Snapshot(matchers);
            return (runtime, target) => Identify(runtime, null, () => invoke((T)target), snapshot);
        }

        /// <summary>Selects a void method.</summary>
        public static Verification Verify<T>(Verification<T> path, string name, Action<T> invoke, params IArgumentMatcher[] matchers)
            => new(path, name, Segment(invoke, matchers));

        /// <summary>Selects a method and exposes its recorded returns.</summary>
        public static Verification<TResult> Verify<T, TResult>(Verification<T> path, string name, Action<T> invoke, params IArgumentMatcher[] matchers)
            => new(path, name, Segment(invoke, matchers));

        /// <summary>Selects a getter and exposes its recorded returns.</summary>
        public static VerificationProperty<TResult> VerifyProperty<T, TResult>(Verification<T> path, string name, Action<T> getter, params IArgumentMatcher[] matchers)
            => new(path, name, Segment(getter, matchers));

        /// <summary>Selects an event on a recorded path.</summary>
        public static VerificationEvent<THandler> VerifyEvent<T, THandler>(Verification<T> path, string name,
            Action<T, THandler> add, Action<T, THandler> remove) where THandler : Delegate?
            => new((adding, handler) =>
            {
                var accessor = adding ? add : remove;
                var raw = handler.GetValue();
                return Verify(path, name + (adding ? ".Add" : ".Remove"), target => accessor(target, raw), handler.ToMatcher());
            });

        /// <summary>Selects a writable property.</summary>
        public static WritableVerificationProperty<TResult> VerifyProperty<T, TResult>(Verification<T> path, string name, Action<T> getter, Action<T, TResult> setter, params IArgumentMatcher[] matchers)
        {
            var keys = Snapshot(matchers);
            return new(path, name, Segment(getter, keys), value =>
            {
                var all = new IArgumentMatcher[keys.Length + 1];
                Array.Copy(keys, all, keys.Length);
                all[keys.Length] = value.ToMatcher();
                var raw = value.GetValue();
                return Verify(path, name, target => setter(target, raw), all);
            });
        }
    }
}
