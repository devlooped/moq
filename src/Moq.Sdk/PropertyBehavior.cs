using System;
using Stunts;

namespace Moq.Sdk
{
    /// <summary>
    /// An <see cref="IStuntBehavior"/> that keeps track of property 
    /// get/set invocations so that a stunt behaves like a stub.
    /// </summary>
    public class PropertyBehavior : IStuntBehavior
    {
        /// <summary>
        /// Determines whether the given invocation is a property 
        /// getter or setter.
        /// </summary>
        public bool AppliesTo(IMethodInvocation invocation)
            => invocation.MethodBase.IsSpecialName &&
              // Specifically excludes indexers which are better handled via Returns since they can contain matchers for the index.
              ((invocation.MethodBase.Name.StartsWith("get_", StringComparison.Ordinal) && invocation.MethodBase.GetParameters().Length == 0) ||
               (invocation.MethodBase.Name.StartsWith("set_", StringComparison.Ordinal) && invocation.MethodBase.GetParameters().Length == 1));

        /// <summary>
        /// Gets or sets the value of the given property as an entry in the mock <see cref="IMockRuntime.State"/>.
        /// </summary>
        public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
        {
            if (invocation == null) throw new ArgumentNullException(nameof(invocation));

            var state = (invocation.Target as IMocked ?? throw new ArgumentException(ThisAssembly.Strings.TargetNotMock, nameof(invocation)))
                .Runtime.State;

            if (invocation.MethodBase.Name.StartsWith("get_", StringComparison.Ordinal) &&
                state.TryGetValue<object>(new PropertyKey(invocation.MethodBase.Name.Substring(4)), out var value))
                return invocation.CreateValueReturn(value);

            if (invocation.MethodBase.Name.StartsWith("set_", StringComparison.Ordinal))
            {
                state.Set<object>(new PropertyKey(invocation.MethodBase.Name.Substring(4)), invocation.Arguments.GetValue(0));
                return invocation.CreateReturn();
            }

            return next(invocation);
        }

        /// <summary>
        /// Clears all auto-tracked property values stored by <see cref="PropertyBehavior"/> on <paramref name="runtime"/>.
        /// </summary>
        public static void Clear(IMockRuntime runtime)
        {
            if (runtime == null)
                throw new ArgumentNullException(nameof(runtime));

            runtime.State.RemoveWhere(IsPropertyKey);
        }

        internal static bool IsPropertyKey(object key) => key is PropertyKey;

        readonly struct PropertyKey : IEquatable<PropertyKey>
        {
            readonly string name;

            public PropertyKey(string name) => this.name = name;

            public bool Equals(PropertyKey other) => StringComparer.Ordinal.Equals(name, other.name);

            public override bool Equals(object? obj) => obj is PropertyKey other && Equals(other);

            public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(name);

            public override string ToString() => name;
        }
    }
}
