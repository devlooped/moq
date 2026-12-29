using System;
using TypeNameFormatter;

namespace Moq.Sdk
{
    /// <summary>Tests an argument and its closed parameter type without casting the value to a wildcard.</summary>
    public sealed class TypedPredicateMatcher<T> : IArgumentMatcher, IClosedArgumentMatcher, IEquatable<TypedPredicateMatcher<T>>
    {
        readonly Func<object?, Type, bool> condition;

        /// <summary>Creates a matcher that inspects the argument value and type.</summary>
        public TypedPredicateMatcher(Func<object?, Type, bool> condition)
            => this.condition = condition ?? throw new ArgumentNullException(nameof(condition));

        /// <inheritdoc />
        public Type ArgumentType => typeof(T);

        /// <inheritdoc />
        public bool Matches(object? value) => AnyMatcher<T>.Default.Matches(value) && condition(value, typeof(T));

        bool IClosedArgumentMatcher.Matches(object? value, Type parameterType)
            => (TypeWildcards.Matches(typeof(T), parameterType) || AnyMatcher<T>.Default.Matches(value)) &&
               condition(value, parameterType);

        /// <inheritdoc />
        public bool Equals(TypedPredicateMatcher<T>? other) => other != null && condition.Equals(other.condition);

        /// <inheritdoc />
        public override bool Equals(object? obj) => obj is TypedPredicateMatcher<T> other && Equals(other);

        /// <inheritdoc />
        public override int GetHashCode() => HashCode.Combine(typeof(T), condition);

        /// <inheritdoc />
        public override string ToString() => "Any<" + typeof(T).GetFormattedName() + ">((value, type) => ...)";
    }
}
