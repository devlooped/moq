using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Moq.Sdk;

namespace Moq
{
    /// <summary>A deferred assertion over recorded calls.</summary>
    public class Verification
    {
        readonly Verification? parent;
        readonly string name;
        readonly Func<IMockRuntime, object, MockSetup>? identify;
        // A path uses the same target throughout. Resolve the proxy's compact
        // storage once, even when the caller verifies several different members.
        readonly object root;

        internal Verification(object root)
        {
            this.root = (root as ICompactMock)?.Compact ?? root;
            name = string.Empty;
        }

        internal Verification(Verification parent, string name, Func<IMockRuntime, object, MockSetup>? identify)
        {
            this.parent = parent;
            root = parent.root;
            this.name = name;
            this.identify = identify;
        }

        internal CompactMock? Compact => root as CompactMock;
        object Target => Compact?.Target ?? root;

        internal virtual MockSetup Identify(IMockRuntime runtime, object target) => identify!(runtime, target);

        internal virtual bool TryCount(out int actual)
        {
            actual = 0;
            return false;
        }

        /// <summary>Requires one or more matching calls.</summary>
        public void AtLeastOnce() => Check(1, true);

        /// <summary>Requires one matching call.</summary>
        public void Once() => Exactly(1);

        /// <summary>Requires no matching calls.</summary>
        public void Never() => Exactly(0);

        /// <summary>Counts matching calls on each distinct reachable mock once.</summary>
        public void Exactly(int callCount) => Check(callCount, false);

        void Check(int count, bool minimum)
        {
            if (count < 0)
                throw new ArgumentOutOfRangeException(nameof(count));
            if (parent == null)
                throw new InvalidOperationException("Select a member to verify.");

            if (parent.parent != null || !TryCount(out var actual))
                actual = CountHistory();

            if (minimum ? actual < count : actual != count)
            {
                var path = name;
                for (var step = parent; step.parent != null; step = step.parent)
                    path = step.name + "." + path;
                throw new VerifyException(MockRuntime.Get(Target), Array.Empty<IMockSetup>(), $"Expected {(minimum ? "at least " : "")}{count} calls to {path}, found {actual}.");
            }
        }

        int CountHistory()
        {
            var steps = new Stack<Verification>();
            for (var step = this; step.parent != null; step = step.parent)
                steps.Push(step);

            var rootTarget = Target;
            var targets = new Dictionary<IMockRuntime, object>(RuntimeComparer.Instance) { [MockRuntime.Get(rootTarget)] = rootTarget };
            var actual = 0;
            foreach (var step in steps)
            {
                if (targets.Count == 0)
                    break;
                var children = new Dictionary<IMockRuntime, object>(RuntimeComparer.Instance);
                foreach (var target in targets)
                {
                    var runtime = target.Key;
                    if (!runtime.Behaviors.TakeWhile(behavior => behavior is not IMockBehaviorPipeline).OfType<MockRecordingBehavior>().Any())
                        throw new InvalidOperationException("Mock recording is unavailable for " + step.name);

                    if (!ReferenceEquals(step, this) && !MockRecordingBehavior.TracksReturns(runtime))
                        throw new InvalidOperationException("Return history is unavailable for " + step.name);

                    var setup = step.Identify(runtime, target.Value);
                    foreach (var call in runtime.Invocations)
                    {
                        if (!setup.AppliesTo(call))
                            continue;
                        if (ReferenceEquals(step, this))
                            actual++;
                        else if (MockRecordingBehavior.ReturnedMock(runtime, call) is { } child)
                            children[MockRuntime.Get(child)] = child;
                    }
                }
                targets = children;
            }

            return actual;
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
