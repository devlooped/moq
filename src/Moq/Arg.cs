using System;
using System.Collections;
using System.Collections.Generic;
using System.Text.RegularExpressions;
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
    /// Sentinel type returned by <see cref="Arg.Any()"/> that implicitly converts to <see cref="Arg{T}"/>
    /// so the parameter type is inferred from context.
    /// </summary>
    public readonly struct AnyArg
    {
    }

    /// <summary>
    /// Sentinel type returned by <see cref="Arg.AnyArgs()"/> that matches every parameter of a
    /// non-generic, non-overloaded method with <see cref="Arg{T}.Any"/>.
    /// </summary>
    public readonly struct AnyArgs
    {
    }

    /// <summary>
    /// Sentinel type returned by <see cref="Arg.IsNull()"/> that implicitly converts to <see cref="Arg{T}"/>.
    /// </summary>
    public readonly struct NullArg
    {
    }

    /// <summary>
    /// Sentinel type returned by <see cref="Arg.IsNotNull()"/> that implicitly converts to <see cref="Arg{T}"/>.
    /// </summary>
    public readonly struct NotNullArg
    {
    }

    /// <summary>
    /// Sentinel type returned by <see cref="Arg.IsOfType{TDerived}()"/> that implicitly converts to <see cref="Arg{T}"/>.
    /// </summary>
    public readonly struct OfTypeArg
    {
        internal OfTypeArg(Type targetType) => TargetType = targetType;

        internal Type TargetType { get; }
    }

    /// <summary>
    /// Sentinel type returned by <see cref="Arg.IsSameAs(object?)"/> that implicitly converts to <see cref="Arg{T}"/>.
    /// </summary>
    public readonly struct SameAsArg
    {
        internal SameAsArg(object? expected) => Expected = expected;

        internal object? Expected { get; }
    }

    /// <summary>
    /// Sentinel type returned by <see cref="Arg.IsEmpty()"/> that implicitly converts to <see cref="Arg{T}"/>.
    /// </summary>
    public readonly struct EmptyArg
    {
    }

    /// <summary>
    /// Sentinel type returned by <see cref="Arg.HasCount(int)"/> that implicitly converts to <see cref="Arg{T}"/>.
    /// </summary>
    public readonly struct HasCountArg
    {
        internal HasCountArg(int count) => Count = count;

        internal int Count { get; }
    }

    /// <summary>
    /// Sentinel type returned by <see cref="Arg.SequenceEquals{TElement}(IEnumerable{TElement})"/>
    /// that implicitly converts to <see cref="Arg{T}"/> for any compatible collection type.
    /// </summary>
    public readonly struct SequenceEqualsArg
    {
        internal SequenceEqualsArg(IEnumerable expected) => Expected = expected;

        internal IEnumerable Expected { get; }
    }

    /// <summary>
    /// Captures argument values matched during mock invocations. Implicitly converts to <see cref="Arg{T}"/>.
    /// </summary>
    /// <typeparam name="T">The captured argument type.</typeparam>
    public sealed class ArgCapture<T>
    {
        readonly CapturingMatcher<T> matcher;

        internal ArgCapture(IArgumentMatcher inner)
            => matcher = new CapturingMatcher<T>(inner);

        /// <summary>Gets all captured values in chronological order.</summary>
        public IReadOnlyList<T> Values => matcher.Values;

        /// <summary>Gets the most recently captured value, or <see langword="default"/> if none was captured.</summary>
        public T? Latest => matcher.Latest;

        /// <summary>Gets whether at least one value has been captured.</summary>
        public bool HasValue => matcher.HasValue;

        /// <summary>Gets the number of captured values.</summary>
        public int Count => matcher.Count;

        /// <summary>Clears all captured values.</summary>
        public void Clear() => matcher.Clear();

        /// <summary>Converts this capture handle into a typed argument matcher.</summary>
        public Arg<T> AsArg() => Arg<T>.From(matcher);

        /// <summary>Implicitly converts this capture handle to <see cref="Arg{T}"/>.</summary>
        public static implicit operator Arg<T>(ArgCapture<T> capture)
        {
            if (capture == null)
                throw new ArgumentNullException(nameof(capture));

            return capture.AsArg();
        }
    }

    /// <summary>
    /// Allows matching arguments in mock setups and verifications.
    /// </summary>
    public static class Arg
    {
        /// <summary>
        /// Matches any value of the given type (queue-based matcher for lambda setups).
        /// </summary>
        /// <typeparam name="T">The type of the argument.</typeparam>
        public static T Any<T>() => MockSetup.Push<T>(AnyMatcher<T>.Default);

        /// <summary>
        /// Matches a value of the given type if it satisfies the specified condition (queue-based matcher for lambda setups).
        /// </summary>
        /// <typeparam name="T">The type of the argument.</typeparam>
        /// <param name="condition">The condition to check against actual invocation values.</param>
        public static T Any<T>(Func<T?, bool> condition) => MockSetup.Push<T>(new ConditionalMatcher<T>(condition));

        /// <summary>Matches a value and its closed parameter type in a lambda setup or verification.</summary>
        public static T AnyWithType<T>(Func<object?, Type, bool> condition) => MockSetup.Push<T>(new TypedPredicateMatcher<T>(condition));

        /// <summary>
        /// Matches any value that is not equal to the provided constant value (queue-based matcher for lambda setups).
        /// </summary>
        /// <typeparam name="T">The type of the argument.</typeparam>
        public static T Not<T>(T? value) => MockSetup.Push<T>(new NotMatcher<T>(value));

        /// <summary>
        /// Matches any value — the argument type is inferred from the parameter position.
        /// </summary>
        public static AnyArg Any() => default;

        /// <summary>
        /// Shortcut for setting up or verifying a non-generic, non-overloaded method when every argument should match <see cref="Any()"/>.
        /// </summary>
        public static AnyArgs AnyArgs() => default;

        /// <summary>
        /// Matches using exact equality.
        /// </summary>
        public static Arg<T> Is<T>(T? value) => Arg<T>.Equal(value);

        /// <summary>
        /// Matches when the predicate returns <see langword="true"/> for the actual argument.
        /// </summary>
        public static Arg<T> Is<T>(Predicate<T> condition) => Arg<T>.Is(condition);

        /// <summary>Matches a value and its closed parameter type, including when T contains a type wildcard.</summary>
        public static Arg<T> IsWithType<T>(Func<object?, Type, bool> condition) => Arg<T>.IsWithType(condition);

        /// <summary>
        /// Negates the inner matcher — matches when <paramref name="matcher"/> does not match.
        /// </summary>
        public static Arg<T> Not<T>(Arg<T> matcher) => Arg<T>.Not(matcher);

        /// <summary>
        /// Matches only when the argument is <see langword="null"/>; the type is inferred from context.
        /// </summary>
        public static NullArg IsNull() => default;

        /// <summary>
        /// Matches only when the argument is <see langword="null"/>.
        /// </summary>
        public static Arg<T> IsNull<T>() => Arg<T>.IsNull;

        /// <summary>
        /// Matches only when the argument is not <see langword="null"/>; the type is inferred from context.
        /// </summary>
        public static NotNullArg IsNotNull() => default;

        /// <summary>
        /// Matches only when the argument is not <see langword="null"/>.
        /// </summary>
        public static Arg<T> IsNotNull<T>() => Arg<T>.IsNotNull;

        /// <summary>
        /// Matches an argument that is an instance of <typeparamref name="TDerived"/> (or a derived type).
        /// Null never matches.
        /// </summary>
        public static OfTypeArg IsOfType<TDerived>() => new(typeof(TDerived));

        /// <summary>
        /// Matches only the exact same object instance as <paramref name="expected"/> (reference equality).
        /// Value types fall back to value equality.
        /// </summary>
        public static SameAsArg IsSameAs(object? expected) => new(expected);

        /// <summary>
        /// Matches a string against a regular expression pattern.
        /// </summary>
        public static Arg<string> Matches(string pattern) => Arg<string>.From(new RegexMatcher(pattern));

        /// <summary>
        /// Matches a string against a configured <see cref="Regex"/>.
        /// </summary>
        public static Arg<string> Matches(Regex regex) => Arg<string>.From(new RegexMatcher(regex));

        /// <summary>
        /// Matches using a custom <see cref="IArgumentMatcher"/> compatible with <typeparamref name="T"/>.
        /// </summary>
        public static Arg<T> Matches<T>(IArgumentMatcher matcher) => Arg<T>.From(matcher);

        /// <summary>
        /// Matches a non-null string that starts with <paramref name="prefix"/>.
        /// </summary>
        public static Arg<string> StartsWith(string prefix, StringComparison comparison = StringComparison.Ordinal)
            => Arg<string>.From(new StringMatcher(StringMatchKind.StartsWith, prefix, comparison));

        /// <summary>
        /// Matches a non-null string that ends with <paramref name="suffix"/>.
        /// </summary>
        public static Arg<string> EndsWith(string suffix, StringComparison comparison = StringComparison.Ordinal)
            => Arg<string>.From(new StringMatcher(StringMatchKind.EndsWith, suffix, comparison));

        /// <summary>
        /// Matches a non-null string that contains <paramref name="substring"/>.
        /// </summary>
        public static Arg<string> Contains(string substring, StringComparison comparison = StringComparison.Ordinal)
            => Arg<string>.From(new StringMatcher(StringMatchKind.Contains, substring, comparison));

        /// <summary>
        /// Matches a collection containing the specified <paramref name="item"/>.
        /// </summary>
        public static Arg<TCollection> Contains<TCollection, TElement>(TElement item)
            where TCollection : IEnumerable<TElement>
            => Arg<TCollection>.From(new ContainsMatcher<TCollection, TElement>(item));

        /// <summary>
        /// Matches a collection with the specified element count; the collection type is inferred from context.
        /// </summary>
        public static HasCountArg HasCount(int count)
        {
            if (count < 0)
                throw new ArgumentOutOfRangeException(nameof(count));
            return new HasCountArg(count);
        }

        /// <summary>
        /// Matches a collection with the specified element count.
        /// </summary>
        public static Arg<TCollection> HasCount<TCollection>(int count)
            where TCollection : IEnumerable
            => Arg<TCollection>.From(new CountMatcher<TCollection>(count));

        /// <summary>
        /// Matches an empty collection; the collection type is inferred from context.
        /// </summary>
        public static EmptyArg IsEmpty() => default;

        /// <summary>
        /// Matches an empty collection.
        /// </summary>
        public static Arg<TCollection> IsEmpty<TCollection>()
            where TCollection : IEnumerable
            => Arg<TCollection>.From(EmptyMatcher<TCollection>.Default);

        /// <summary>
        /// Matches a collection with element-by-element equality; the collection type is inferred from context.
        /// </summary>
        public static SequenceEqualsArg SequenceEquals<TElement>(IEnumerable<TElement> expected)
            => new(expected ?? throw new ArgumentNullException(nameof(expected)));

        /// <summary>
        /// Matches a collection with element-by-element equality.
        /// </summary>
        public static Arg<TCollection> SequenceEquals<TCollection, TElement>(IEnumerable<TElement> expected)
            where TCollection : IEnumerable<TElement>
            => Arg<TCollection>.From(new SequenceEqualsMatcher<TCollection>(expected));

        /// <summary>
        /// Matches values within the inclusive range [<paramref name="min"/>, <paramref name="max"/>].
        /// </summary>
        public static Arg<T> IsInRange<T>(T min, T max) where T : IComparable<T>
            => Arg<T>.From(new InRangeMatcher<T>(min, max));

        /// <summary>
        /// Matches values contained in <paramref name="values"/>.
        /// </summary>
        public static Arg<T> IsIn<T>(params T?[] values)
            => Arg<T>.From(new InSetMatcher<T>(values));

        /// <summary>
        /// Matches values not contained in <paramref name="values"/>.
        /// </summary>
        public static Arg<T> IsNotIn<T>(params T?[] values)
            => Arg<T>.From(new NotInSetMatcher<T>(values));

        /// <summary>
        /// Creates a capturing argument matcher that matches any value of type <typeparamref name="T"/>
        /// and records matched values after the full setup matches.
        /// </summary>
        public static ArgCapture<T> Capture<T>() => new(AnyMatcher<T>.Default);

        /// <summary>
        /// Creates a capturing argument matcher that matches values satisfying <paramref name="condition"/>
        /// and records matched values after the full setup matches.
        /// </summary>
        public static ArgCapture<T> Capture<T>(Predicate<T> condition)
            => new(Arg<T>.Is(condition).ToMatcher());

        /// <summary>
        /// Creates a capturing argument matcher wrapping <paramref name="matcher"/>
        /// and recording matched values after the full setup matches.
        /// </summary>
        public static ArgCapture<T> Capture<T>(Arg<T> matcher)
            => new(matcher.ToMatcher());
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
        /// Matches only when the argument is <see langword="null"/>.
        /// </summary>
        public static Arg<T> IsNull => new(NullMatcher<T>.Default);

        /// <summary>
        /// Matches only when the argument is not <see langword="null"/>.
        /// </summary>
        public static Arg<T> IsNotNull => new(NotNullMatcher<T>.Default);

        /// <summary>
        /// Matches an argument equal to the specified <paramref name="value"/>.
        /// </summary>
        public static Arg<T> Equal(T? value) => new(value);

        /// <summary>
        /// Matches any value that is not equal to the provided constant <paramref name="value"/>.
        /// </summary>
        public static Arg<T> Not(T? value) => new(new NotMatcher<T>(value));

        /// <summary>
        /// Negates <paramref name="matcher"/> — matches when the inner matcher does not match.
        /// </summary>
        public static Arg<T> Not(Arg<T> matcher) => new(new NegatedMatcher<T>(matcher.ToMatcher()));

        /// <summary>
        /// Matches an argument that is an instance of <typeparamref name="TDerived"/> (or a derived type).
        /// </summary>
        public static Arg<T> IsOfType<TDerived>() => new(new TypeMatcher<T>(typeof(TDerived)));

        /// <summary>
        /// Matches only the exact same object instance as <paramref name="expected"/> (reference equality).
        /// </summary>
        public static Arg<T> SameAs(T? expected) => new(new ReferenceEqualsMatcher<T>(expected));

        /// <summary>
        /// Matches values contained in <paramref name="values"/>.
        /// </summary>
        public static Arg<T> In(params T?[] values) => new(new InSetMatcher<T>(values));

        /// <summary>
        /// Matches values not contained in <paramref name="values"/>.
        /// </summary>
        public static Arg<T> NotIn(params T?[] values) => new(new NotInSetMatcher<T>(values));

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

        /// <summary>Matches a value and its closed parameter type, including when T contains a type wildcard.</summary>
        public static Arg<T> IsWithType(Func<object?, Type, bool> condition) => new(new TypedPredicateMatcher<T>(condition));

        /// <summary>
        /// Creates a capturing argument matcher for any value of type <typeparamref name="T"/>.
        /// </summary>
        public static ArgCapture<T> Capture() => Arg.Capture<T>();

        /// <summary>
        /// Creates a capturing argument matcher conditioned by <paramref name="condition"/>.
        /// </summary>
        public static ArgCapture<T> Capture(Predicate<T> condition) => Arg.Capture(condition);

        /// <summary>
        /// Creates a capturing argument matcher wrapping <paramref name="matcher"/>.
        /// </summary>
        public static ArgCapture<T> Capture(Arg<T> matcher) => Arg.Capture(matcher);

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
        /// Gets all captured values if this argument was created via <see cref="Capture()"/>; otherwise an empty list.
        /// </summary>
        public IReadOnlyList<T> Values => matcher is ICapturingMatcher<T> capturing ? capturing.Values : Array.Empty<T>();

        /// <summary>
        /// Gets the most recently captured value if this argument was created via <see cref="Capture()"/>; otherwise <see langword="default"/>.
        /// </summary>
        public T? Latest => matcher is ICapturingMatcher<T> capturing ? capturing.Latest : default;

        /// <summary>
        /// Implicitly wraps a constant value as an exact equality matcher.
        /// </summary>
        public static implicit operator Arg<T>(T value) => Equal(value);

        /// <summary>
        /// Implicitly converts <see cref="AnyArg"/> from <see cref="Arg.Any()"/> to <see cref="Any"/>.
        /// </summary>
        public static implicit operator Arg<T>(AnyArg _) => Any;

        /// <summary>
        /// Implicitly converts <see cref="NullArg"/> from <see cref="Arg.IsNull()"/> to <see cref="IsNull"/>.
        /// </summary>
        public static implicit operator Arg<T>(NullArg _) => IsNull;

        /// <summary>
        /// Implicitly converts <see cref="NotNullArg"/> from <see cref="Arg.IsNotNull()"/> to <see cref="IsNotNull"/>.
        /// </summary>
        public static implicit operator Arg<T>(NotNullArg _) => IsNotNull;

        /// <summary>
        /// Implicitly converts <see cref="OfTypeArg"/> from <see cref="Arg.IsOfType{TDerived}()"/> to a type matcher.
        /// </summary>
        public static implicit operator Arg<T>(OfTypeArg arg) => new(new TypeMatcher<T>(arg.TargetType));

        /// <summary>
        /// Implicitly converts <see cref="SameAsArg"/> from <see cref="Arg.IsSameAs(object?)"/> to a reference-equality matcher.
        /// </summary>
        public static implicit operator Arg<T>(SameAsArg arg) => new(new ReferenceEqualsMatcher<T>(arg.Expected));

        /// <summary>
        /// Implicitly converts <see cref="EmptyArg"/> from <see cref="Arg.IsEmpty()"/> to an empty-collection matcher.
        /// </summary>
        public static implicit operator Arg<T>(EmptyArg _) => new(EmptyMatcher<T>.Default);

        /// <summary>
        /// Implicitly converts <see cref="HasCountArg"/> from <see cref="Arg.HasCount(int)"/> to a collection-count matcher.
        /// </summary>
        public static implicit operator Arg<T>(HasCountArg arg) => new(new CountMatcher<T>(arg.Count));

        /// <summary>
        /// Implicitly converts <see cref="SequenceEqualsArg"/> from <see cref="Arg.SequenceEquals{TElement}(IEnumerable{TElement})"/>
        /// to a sequence-equality matcher.
        /// </summary>
        public static implicit operator Arg<T>(SequenceEqualsArg arg) => new(new SequenceEqualsMatcher<T>(arg.Expected));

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
