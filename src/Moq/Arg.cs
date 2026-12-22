using System;
using System.Collections.Generic;
using Moq.Sdk;
using TypeNameFormatter;

namespace Moq
{
    enum ArgKind : byte
    {
        Default = 0,
        Value = 1,
        Matcher = 2,
    }

    /// <summary>
    /// Allows matching arguments in an invocation.
    /// </summary>
    public static class Arg
    {
        /// <summary>
        /// Matches any value of the given type.
        /// </summary>
        /// <typeparam name="T">The type of the argument.</typeparam>
        public static T Any<T>() => MockSetup.Push<T>(AnyMatcher<T>.Default);

        /// <summary>
        /// Matches a value of the given type if it satisfies the specified condition.
        /// </summary>
        /// <typeparam name="T">The type of the argument.</typeparam>
        /// <param name="condition">The condition to check against actual invocation values.</param>
        public static T Any<T>(Func<T?, bool> condition) => MockSetup.Push<T>(new ConditionalMatcher<T>(condition));

        /// <summary>
        /// Matches any value that is not equal to the provided constant value.
        /// </summary>
        /// <typeparam name="T">The type of the argument.</typeparam>
        public static T Not<T>(T? value) => MockSetup.Push<T>(new NotMatcher<T>(value));
    }

    /// <summary>
    /// Represents an explicit argument value or matcher for a typed mock setup or verification.
    /// </summary>
    /// <typeparam name="T">The type of the argument.</typeparam>
    public readonly struct Arg<T> : IEquatable<Arg<T>>
    {
        readonly ArgKind kind;
        readonly T? value;
        readonly IArgumentMatcher? matcher;

        Arg(T? value)
        {
            kind = ArgKind.Value;
            this.value = value;
            matcher = null;
        }

        Arg(IArgumentMatcher matcher)
        {
            kind = ArgKind.Matcher;
            value = default;
            this.matcher = matcher;
        }

        /// <summary>
        /// Matches any argument value of type <typeparamref name="T"/>.
        /// </summary>
        public static Arg<T> Any => new(AnyMatcher<T>.Default);

        /// <summary>
        /// Matches an argument equal to the specified <paramref name="value"/>.
        /// </summary>
        public static Arg<T> Equal(T? value) => new(value);

        /// <summary>
        /// Matches any value that is not equal to the provided constant <paramref name="value"/>.
        /// </summary>
        public static Arg<T> Not(T? value) => new(new NotMatcher<T>(value));

        /// <summary>
        /// Matches a value of type <typeparamref name="T"/> when <paramref name="condition"/> returns <see langword="true"/>.
        /// </summary>
        public static Arg<T> Is(Predicate<T> condition)
        {
            if (condition == null)
                throw new ArgumentNullException(nameof(condition));

#pragma warning disable CS8622 // Nullability of reference types in type of parameter doesn't match the target delegate.
            return new(new ConditionalMatcher<T>(condition.Invoke));
#pragma warning restore CS8622
        }

        /// <summary>
        /// Wraps an existing <see cref="IArgumentMatcher"/> compatible with <typeparamref name="T"/>.
        /// </summary>
        public static Arg<T> From(IArgumentMatcher matcher)
        {
            if (matcher == null)
                throw new ArgumentNullException(nameof(matcher));

            if (matcher.ArgumentType == null || !typeof(T).IsAssignableFrom(matcher.ArgumentType))
            {
                throw new ArgumentException(
                    ThisAssembly.Strings.IncompatibleMatcher(
                        matcher.ArgumentType?.GetFormattedName() ?? "null",
                        typeof(T).GetFormattedName()),
                    nameof(matcher));
            }

            return new(matcher);
        }

        /// <summary>
        /// Implicitly wraps a constant value as an exact equality matcher.
        /// </summary>
        public static implicit operator Arg<T>(T value) => Equal(value);

        internal T GetValue() => kind == ArgKind.Value ? value! : default!;

        internal bool IsExact => kind != ArgKind.Matcher;

        internal T GetValue(T defaultValue) => kind switch
        {
            ArgKind.Default => defaultValue,
            ArgKind.Value => value!,
            _ => default!,
        };

        internal IArgumentMatcher ToMatcher() => kind switch
        {
            ArgKind.Matcher => matcher!,
            ArgKind.Value => new ValueMatcher(typeof(T), value),
            _ => new ValueMatcher(typeof(T), default(T)),
        };

        internal IArgumentMatcher ToMatcher(T defaultValue) => kind switch
        {
            ArgKind.Default => new ValueMatcher(typeof(T), defaultValue),
            ArgKind.Matcher => matcher!,
            _ => new ValueMatcher(typeof(T), value),
        };

        /// <inheritdoc />
        public bool Equals(Arg<T> other) => kind == other.kind && kind switch
        {
            ArgKind.Default => true,
            ArgKind.Value => EqualityComparer<T?>.Default.Equals(value, other.value),
            ArgKind.Matcher => Equals(matcher, other.matcher),
            _ => false,
        };

        /// <inheritdoc />
        public override bool Equals(object? obj) => obj is Arg<T> other && Equals(other);

        /// <inheritdoc />
        public override int GetHashCode() => kind switch
        {
            ArgKind.Default => 0,
            ArgKind.Value => HashCode.Combine(kind, value),
            ArgKind.Matcher => HashCode.Combine(kind, matcher),
            _ => 0,
        };

        /// <inheritdoc />
        public override string ToString() => kind switch
        {
            ArgKind.Matcher => matcher!.ToString(),
            ArgKind.Value => new ValueMatcher(typeof(T), value).ToString(),
            _ => "default",
        };
    }
}