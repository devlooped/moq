using System;
using System.Diagnostics;
using System.Linq;

namespace Moq.Sdk
{
    /// <summary>
    /// Matches an array argument of element type <typeparamref name="T"/> when its length
    /// matches and each element satisfies the corresponding positional matcher.
    /// </summary>
    /// <typeparam name="T">The element type of the array argument.</typeparam>
    public class ParamsMatcher<T> : IArgumentMatcher, IClosedArgumentMatcher, ICapturingMatcher, IEquatable<ParamsMatcher<T>>
    {
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        readonly IArgumentMatcher[] matchers;

        /// <summary>
        /// Initializes the matcher with a snapshot of the positional element matchers.
        /// </summary>
        public ParamsMatcher(IArgumentMatcher[] matchers)
        {
            if (matchers == null)
                throw new ArgumentNullException(nameof(matchers));

            if (matchers.Length == 0)
            {
                this.matchers = Array.Empty<IArgumentMatcher>();
                return;
            }

            var copy = new IArgumentMatcher[matchers.Length];
            for (var i = 0; i < matchers.Length; i++)
                copy[i] = matchers[i] ?? throw new ArgumentNullException(nameof(matchers));

            this.matchers = copy;
        }

        /// <summary>
        /// Gets the type of the argument this matcher supports.
        /// </summary>
        public Type ArgumentType => typeof(T[]);

        /// <summary>
        /// Gets a copy of the positional element matchers.
        /// </summary>
        public IArgumentMatcher[] Matchers => matchers.Length == 0 ? Array.Empty<IArgumentMatcher>() : (IArgumentMatcher[])matchers.Clone();

        /// <summary>
        /// Evaluates whether the given array matches all positional matchers in order.
        /// </summary>
        public bool Matches(object? value)
        {
            if (value is not T[] array || array.Length != matchers.Length)
                return false;

            for (var i = 0; i < matchers.Length; i++)
            {
                if (!matchers[i].Matches(array[i]))
                    return false;
            }

            return true;
        }

        bool IClosedArgumentMatcher.Matches(object? value, Type parameterType)
        {
            if (value is not Array array || array.Length != matchers.Length ||
                !TypeWildcards.Matches(typeof(T[]), parameterType))
                return false;

            var element = parameterType.GetElementType()!;
            for (var i = 0; i < matchers.Length; i++)
                if (!TypeWildcards.Matches(matchers[i], array.GetValue(i), element))
                    return false;

            return true;
        }

        /// <inheritdoc />
        void ICapturingMatcher.ApplyCapture(object? value)
        {
            if (value is not T[] array || array.Length != matchers.Length)
                return;

            for (var i = 0; i < matchers.Length; i++)
            {
                if (matchers[i] is ICapturingMatcher capturing)
                    capturing.ApplyCapture(array[i]);
            }
        }

        /// <summary>
        /// Gets a friendly representation of the object.
        /// </summary>
        [DebuggerNonUserCode]
        public override string ToString()
            => "[" + string.Join(", ", matchers.Select(x => x.ToString())) + "]";

        #region Equality

        /// <inheritdoc />
        public bool Equals(ParamsMatcher<T>? other)
            => other != null && matchers.SequenceEqual(other.matchers);

        /// <inheritdoc />
        public override bool Equals(object? obj)
            => obj is ParamsMatcher<T> matcher && Equals(matcher);

        /// <inheritdoc />
        public override int GetHashCode()
        {
            var hash = new HashCode();
            hash.Add(typeof(T[]));
            for (var i = 0; i < matchers.Length; i++)
                hash.Add(matchers[i]);

            return hash.ToHashCode();
        }

        #endregion
    }
}
