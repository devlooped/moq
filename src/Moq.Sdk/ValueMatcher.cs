using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace Moq.Sdk
{
    /// <summary>
    /// Matches arguments against a fixed constant value.
    /// </summary>
    public class ValueMatcher : IArgumentMatcher, IEquatable<ValueMatcher>
    {
        readonly Tuple<Type, object?> value;

        /// <summary>
        /// Initializes a new instance of the <see cref="ValueMatcher"/> class.
        /// </summary>
        /// <param name="argumentType">Type of the argument to match.</param>
        /// <param name="matchValue">The value to match against.</param>
        public ValueMatcher(Type argumentType, object? matchValue) => value = Tuple.Create(argumentType, matchValue);

        /// <summary>
        /// Gets the type of the argument this matcher supports.
        /// </summary>
        public Type ArgumentType => value.Item1;

        /// <summary>
        /// The value to match against invocation arguments.
        /// </summary>
        public object? MatchValue => value.Item2;

        /// <summary>
        /// Checks object equality first, then compares enumerable arguments in order,
        /// including nested sequences. Strings, mocks and queries are never enumerated.
        /// </summary>
        public bool Matches(object? value) => MatchesValue(value, MatchValue);

        internal static bool MatchesValue(object? left, object? right) => MatchesValue(left, right, null);

        static bool MatchesValue(object? left, object? right, Stack<(IEnumerable Left, IEnumerable Right)>? path)
            => Equals(left, right) ||
               left is IEnumerable first && right is IEnumerable second &&
               MatchesSequence(first, second, path);

        static bool MatchesSequence(IEnumerable left, IEnumerable right, Stack<(IEnumerable Left, IEnumerable Right)>? path)
        {
            if (left is string or IMocked or IQueryable || right is string or IMocked or IQueryable)
                return false;

            // Only ancestors indicate a cycle. Siblings may share the same collection.
            // Iterators can also produce ever deeper sequences with fresh identities.
            const int maxDepth = 64;
            path ??= new();
            if (path.Count >= maxDepth)
                return false;

            foreach (var ancestor in path)
                if (ReferenceEquals(ancestor.Left, left) || ReferenceEquals(ancestor.Right, right))
                    return false;

            path.Push((left, right));
            var iterator = right.GetEnumerator();
            using var disposable = iterator as IDisposable;
            foreach (var item in left)
                if (!iterator.MoveNext() || !MatchesValue(item, iterator.Current, path))
                    return false;

            path.Pop();
            return !iterator.MoveNext();
        }

        /// <summary>
        /// Gets a friendly representation of the object.
        /// </summary>
        /// <devdoc>
        /// We don't want to optimize code coverage for this since it's a debugger aid only. 
        /// Annotating this method with DebuggerNonUserCode achieves that.
        /// No actual behavior depends on these strings.
        /// </devdoc>
        [DebuggerNonUserCode]
        public override string ToString()
            => (IsString(ArgumentType) && MatchValue != null)
                ? "\"" + MatchValue + "\""
                : (MatchValue?.ToString() ?? "null");

        static bool IsString(Type type) => type == typeof(string) ||
            (type.IsByRef && type.HasElementType && type.GetElementType() == typeof(string));

        #region Equality

        /// <inheritdoc />
        public bool Equals(ValueMatcher other) => Equals(value, other?.value);

        /// <inheritdoc />
        public override bool Equals(object obj) => obj is ValueMatcher matcher && Equals(matcher);

        /// <inheritdoc />
        public override int GetHashCode() => value.GetHashCode();

        #endregion
    }
}
