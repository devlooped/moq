using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text;
using Stunts;
using TypeNameFormatter;

namespace Moq.Sdk
{
    /// <summary>Compiler-supplied source location of a typed setup.</summary>
    public readonly struct SetupLocation(string? file, int line)
    {
        /// <summary>The source file supplied by the compiler.</summary>
        public string? File { get; } = file;

        /// <summary>The one-based line number in the source file.</summary>
        public int Line { get; } = line;
    }

    /// <summary>
    /// Default implementation of the configuration used to set up a <see cref="IMockBehaviorPipeline" />.
    /// </summary>
    public partial class MockSetup : IMockSetup, IEquatable<MockSetup>
    {
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        readonly IMethodInvocation invocation;
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        readonly IArgumentMatcher[] matchers;

        /// <summary>
        /// Initializes the class with the <paramref name="invocation"/> and 
        /// <paramref name="matchers"/> that determine this setup instance.
        /// </summary>
        public MockSetup(IMethodInvocation invocation, IArgumentMatcher[] matchers)
        {
            this.invocation = invocation ?? throw new ArgumentNullException(nameof(invocation));
            this.matchers = matchers ?? throw new ArgumentNullException(nameof(matchers));
        }

        /// <inheritdoc />
        public IMethodInvocation Invocation => invocation;

        /// <inheritdoc />
        public IArgumentMatcher[] Matchers => matchers;

        /// <inheritdoc />
        public Times? Occurrence { get; set; }

        /// <inheritdoc />
        public StateBag State { get; } = new StateBag();

        /// <inheritdoc />
        public bool AppliesTo(IMethodInvocation actualInvocation)
        {
            if (actualInvocation == null)
                throw new ArgumentNullException(nameof(actualInvocation));

            var expectedMethod = invocation.MethodBase;
            var actualMethod = actualInvocation.MethodBase;
            if (expectedMethod != actualMethod)
                return expectedMethod is MethodInfo { IsGenericMethod: true } pattern &&
                    actualMethod is MethodInfo { IsGenericMethod: true } actual &&
                    MatchesGeneric(pattern, actual, actualInvocation);

            if (actualInvocation.Arguments.Count != matchers.Length)
                return false;

            for (var i = 0; i < actualInvocation.Arguments.Count; i++)
            {
                if (!matchers[i].Matches(actualInvocation.Arguments.GetValue(i)))
                    return false;
            }

            return true;
        }

        bool MatchesGeneric(MethodInfo pattern, MethodInfo actual, IMethodInvocation call)
        {
            if (call.Arguments.Count != matchers.Length || !TypeWildcards.Matches(pattern, actual))
                return false;

            for (var i = 0; i < matchers.Length; i++)
            {
                if (!TypeWildcards.Matches(matchers[i], call.Arguments.GetValue(i), call.Arguments[i].Parameter.ParameterType))
                    return false;
            }

            return true;
        }

        /// <summary>
        /// Gets a friendly representation of the object.
        /// </summary>
        [DebuggerNonUserCode]
        public override string ToString()
        {
            var result = new StringBuilder();
            if (invocation.MethodBase is MethodInfo info)
            {
                if (info.ReturnType != typeof(void))
                    result.Append(info.ReturnType.GetFormattedName()).Append(" ");
                else
                    result.Append("void ");
            }

            if (invocation.MethodBase.IsSpecialName)
            {
                if (invocation.MethodBase.Name.StartsWith("get_", StringComparison.Ordinal) ||
                    invocation.MethodBase.Name.StartsWith("set_", StringComparison.Ordinal))
                {
                    result.Append(invocation.MethodBase.Name.Substring(4));
                }
                else if (invocation.MethodBase.Name.StartsWith("add_", StringComparison.Ordinal))
                {
                    result.Append(invocation.MethodBase.Name.Substring(4) + " += ");
                }
                else if (invocation.MethodBase.Name.StartsWith("remove_", StringComparison.Ordinal))
                {
                    result.Append(invocation.MethodBase.Name.Substring(7) + " -= ");
                }
            }
            else
            {
                result.Append(invocation.MethodBase.Name);
            }

            if (invocation.MethodBase.IsGenericMethod)
            {
                result
                    .Append("<")
                    .Append(string.Join(", ", invocation.MethodBase.GetGenericArguments().Select(t => t.GetFormattedName())))
                    .Append(">");
            }

            var parameters = invocation.MethodBase.GetParameters();
            // TODO: render indexer arguments?
            if (!invocation.MethodBase.IsSpecialName)
            {
                result.Append("(")
                    .Append(string.Join(", ", parameters.Select((p, i) =>
                        (p.IsOut ? "out " : (p.ParameterType.IsByRef ? "ref " : "")) +
                        p.ParameterType.GetFormattedName() + " " +
                        p.Name +
                        (p.IsOut ? "" : (" = " + matchers[i]))
                    )))
                    .Append(")");
            }

            if (State.TryGetValue<SetupLocation>(out var location))
                result.Append(" at ").Append(location.File).Append(':').Append(location.Line);

            return result.ToString();
        }

        #region Equality

        /// <inheritdoc />
        public bool Equals(IMockSetup? other)
        {
            if (other == null ||
                !ReferenceEquals(Invocation.Target, other.Invocation.Target) ||
                Invocation.MethodBase != other.Invocation.MethodBase ||
                !Matchers.SequenceEqual(other.Matchers))
            {
                return false;
            }

            State.TryGetValue<ISetupCondition>(out var condition);
            other.State.TryGetValue<ISetupCondition>(out var otherCondition);
            if (condition == null)
                return otherCondition == null;

            return otherCondition != null && condition.Equals(otherCondition);
        }

        /// <inheritdoc />
        public bool Equals(MockSetup other)
            => Equals((IMockSetup)other);

        /// <inheritdoc />
        public override bool Equals(object obj)
            => Equals(obj as IMockSetup);

        /// <inheritdoc />
        public override int GetHashCode()
        {
            var hash = new HashCode();
            hash.Add(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Invocation.Target));
            hash.Add(Invocation.MethodBase);
            foreach (var matcher in Matchers)
            {
                hash.Add(matcher);
            }

            if (State.TryGetValue<ISetupCondition>(out var condition) && condition != null)
            {
                hash.Add(condition);
            }

            return hash.ToHashCode();
        }

        #endregion
    }
}
