using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using TypeNameFormatter;

namespace Moq.Sdk
{
    /// <summary>
    /// Non-generic interface for deferred argument capture after a full setup match is confirmed.
    /// </summary>
    public interface ICapturingMatcher
    {
        /// <summary>
        /// Captures the actual argument value after all matchers in a setup have matched.
        /// </summary>
        void ApplyCapture(object? value);
    }

    /// <summary>
    /// Generic interface for capturing matched argument values.
    /// </summary>
    /// <typeparam name="T">The captured argument type.</typeparam>
    public interface ICapturingMatcher<out T> : ICapturingMatcher
    {
        /// <summary>
        /// Gets all captured values in the order they were recorded.
        /// </summary>
        IReadOnlyList<T> Values { get; }

        /// <summary>
        /// Gets the most recently captured value, or <see langword="default"/> if no value has been captured.
        /// </summary>
        T? Latest { get; }

        /// <summary>
        /// Gets whether at least one value has been captured.
        /// </summary>
        bool HasValue { get; }

        /// <summary>
        /// Gets the number of captured values.
        /// </summary>
        int Count { get; }

        /// <summary>
        /// Clears all captured values.
        /// </summary>
        void Clear();
    }

    /// <summary>
    /// A decorator matcher that delegates matching to an inner <see cref="IArgumentMatcher"/>
    /// and captures matched argument values once the full setup matches.
    /// </summary>
    /// <typeparam name="T">The argument type.</typeparam>
    public sealed class CapturingMatcher<T> : IArgumentMatcher, ICapturingMatcher<T>
    {
        readonly IArgumentMatcher inner;
        readonly List<T> values = new();

        /// <summary>
        /// Initializes a capturing matcher wrapping <paramref name="inner"/>.
        /// </summary>
        public CapturingMatcher(IArgumentMatcher inner)
            => this.inner = inner ?? throw new ArgumentNullException(nameof(inner));

        /// <inheritdoc />
        public Type ArgumentType => typeof(T);

        /// <inheritdoc />
        public IReadOnlyList<T> Values
        {
            get
            {
                lock (values)
                    return values.ToArray();
            }
        }

        /// <inheritdoc />
        public T? Latest
        {
            get
            {
                lock (values)
                    return values.Count > 0 ? values[values.Count - 1] : default;
            }
        }

        /// <inheritdoc />
        public bool HasValue
        {
            get
            {
                lock (values)
                    return values.Count > 0;
            }
        }

        /// <inheritdoc />
        public int Count
        {
            get
            {
                lock (values)
                    return values.Count;
            }
        }

        /// <inheritdoc />
        public void Clear()
        {
            lock (values)
                values.Clear();
        }

        /// <inheritdoc />
        public bool Matches(object? value) => inner.Matches(value);

        /// <inheritdoc />
        public void ApplyCapture(object? value)
        {
            lock (values)
                values.Add((T)value!);
        }

        /// <inheritdoc />
        [DebuggerNonUserCode]
        public override string ToString() => "Capture(" + inner + ")";
    }

    /// <summary>
    /// Matches only when the argument is <see langword="null"/>.
    /// </summary>
    public sealed class NullMatcher<T> : IArgumentMatcher, IEquatable<NullMatcher<T>>
    {
        /// <summary>Singleton instance.</summary>
        public static NullMatcher<T> Default { get; } = new();

        NullMatcher() { }

        /// <inheritdoc />
        public Type ArgumentType => typeof(T);

        /// <inheritdoc />
        public bool Matches(object? value) => value is null;

        /// <inheritdoc />
        [DebuggerNonUserCode]
        public override string ToString() => "null";

        /// <inheritdoc />
        public bool Equals(NullMatcher<T>? other) => other is not null;

        /// <inheritdoc />
        public override bool Equals(object? obj) => obj is NullMatcher<T>;

        /// <inheritdoc />
        public override int GetHashCode() => typeof(NullMatcher<T>).GetHashCode();
    }

    /// <summary>
    /// Matches only when the argument is not <see langword="null"/>.
    /// </summary>
    public sealed class NotNullMatcher<T> : IArgumentMatcher, IEquatable<NotNullMatcher<T>>
    {
        /// <summary>Singleton instance.</summary>
        public static NotNullMatcher<T> Default { get; } = new();

        NotNullMatcher() { }

        /// <inheritdoc />
        public Type ArgumentType => typeof(T);

        /// <inheritdoc />
        public bool Matches(object? value) => value is not null;

        /// <inheritdoc />
        [DebuggerNonUserCode]
        public override string ToString() => "IsNotNull<" + typeof(T).GetFormattedName() + ">()";

        /// <inheritdoc />
        public bool Equals(NotNullMatcher<T>? other) => other is not null;

        /// <inheritdoc />
        public override bool Equals(object? obj) => obj is NotNullMatcher<T>;

        /// <inheritdoc />
        public override int GetHashCode() => typeof(NotNullMatcher<T>).GetHashCode();
    }

    /// <summary>
    /// Matches an argument that is an instance of <see cref="TargetType"/> (or a derived type).
    /// Null never matches.
    /// </summary>
    public sealed class TypeMatcher<T> : IArgumentMatcher, IEquatable<TypeMatcher<T>>
    {
        /// <summary>
        /// Initializes a matcher checking whether arguments are assignable to <paramref name="targetType"/>.
        /// </summary>
        public TypeMatcher(Type targetType)
        {
            TargetType = targetType ?? throw new ArgumentNullException(nameof(targetType));
            if (!CanOverlap(typeof(T), targetType))
            {
                throw new ArgumentException(
                    $"Type '{targetType.GetFormattedName()}' cannot match parameter type '{typeof(T).GetFormattedName()}'.",
                    nameof(targetType));
            }
        }

        /// <summary>Gets the expected runtime type.</summary>
        public Type TargetType { get; }

        /// <inheritdoc />
        public Type ArgumentType => typeof(T);

        /// <inheritdoc />
        public bool Matches(object? value) => value is not null && TargetType.IsInstanceOfType(value);

        /// <summary>
        /// Determines whether a runtime value could be an instance of both <paramref name="a"/> and <paramref name="b"/>.
        /// </summary>
        public static bool CanOverlap(Type a, Type b)
        {
            a = Nullable.GetUnderlyingType(a) ?? a;
            b = Nullable.GetUnderlyingType(b) ?? b;

            if (a == b || a.IsAssignableFrom(b) || b.IsAssignableFrom(a))
                return true;

            if (a.IsInterface && b.IsInterface)
                return true;

            if (a.IsInterface)
                return !b.IsSealed || CanOverlapThroughArrayCovariance(b, a);

            if (b.IsInterface)
                return !a.IsSealed || CanOverlapThroughArrayCovariance(a, b);

            return false;
        }

        static bool CanOverlapThroughArrayCovariance(Type sealedType, Type iface)
        {
            if (!sealedType.IsArray || sealedType.GetArrayRank() != 1)
                return false;

            var element = sealedType.GetElementType();
            if (element == null || element.IsValueType)
                return false;

            if (!iface.IsGenericType)
                return false;

            var genericArgs = iface.GetGenericArguments();
            if (genericArgs.Length != 1)
                return false;

            var def = iface.GetGenericTypeDefinition();
            if (def != typeof(IEnumerable<>) &&
                def != typeof(ICollection<>) &&
                def != typeof(IList<>) &&
                def != typeof(IReadOnlyCollection<>) &&
                def != typeof(IReadOnlyList<>))
                return false;

            return CanOverlap(element, genericArgs[0]);
        }

        /// <inheritdoc />
        [DebuggerNonUserCode]
        public override string ToString() => "IsOfType<" + TargetType.GetFormattedName() + ">()";

        /// <inheritdoc />
        public bool Equals(TypeMatcher<T>? other) => other is not null && TargetType == other.TargetType;

        /// <inheritdoc />
        public override bool Equals(object? obj) => obj is TypeMatcher<T> other && Equals(other);

        /// <inheritdoc />
        public override int GetHashCode() => HashCode.Combine(typeof(T), TargetType);
    }

    /// <summary>
    /// Matches only the exact same object instance using reference equality.
    /// Value types fall back to default value equality.
    /// </summary>
    public sealed class ReferenceEqualsMatcher<T> : IArgumentMatcher, IEquatable<ReferenceEqualsMatcher<T>>
    {
        readonly object? expected;

        /// <summary>Initializes the matcher with the expected instance.</summary>
        public ReferenceEqualsMatcher(object? expected) => this.expected = expected;

        /// <inheritdoc />
        public Type ArgumentType => typeof(T);

        /// <inheritdoc />
        public bool Matches(object? value)
        {
            if (expected is null)
                return value is null;

            if (expected.GetType().IsValueType)
                return Equals(expected, value);

            return ReferenceEquals(expected, value);
        }

        /// <inheritdoc />
        [DebuggerNonUserCode]
        public override string ToString() => "IsSameAs(" + (expected?.ToString() ?? "null") + ")";

        /// <inheritdoc />
        public bool Equals(ReferenceEqualsMatcher<T>? other)
            => other is not null && ReferenceEquals(expected, other.expected);

        /// <inheritdoc />
        public override bool Equals(object? obj) => obj is ReferenceEqualsMatcher<T> other && Equals(other);

        /// <inheritdoc />
        public override int GetHashCode()
            => HashCode.Combine(typeof(T), expected == null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(expected));
    }

    /// <summary>
    /// Matches string arguments against a regular expression.
    /// </summary>
    public sealed class RegexMatcher : IArgumentMatcher, IEquatable<RegexMatcher>
    {
        readonly Regex regex;

        /// <summary>Initializes the matcher with a pattern string.</summary>
        public RegexMatcher(string pattern)
            : this(new Regex(pattern ?? throw new ArgumentNullException(nameof(pattern))))
        {
        }

        /// <summary>Initializes the matcher with a compiled or configured <see cref="Regex"/>.</summary>
        public RegexMatcher(Regex regex)
            => this.regex = regex ?? throw new ArgumentNullException(nameof(regex));

        /// <inheritdoc />
        public Type ArgumentType => typeof(string);

        /// <inheritdoc />
        public bool Matches(object? value) => value is string s && regex.IsMatch(s);

        /// <inheritdoc />
        [DebuggerNonUserCode]
        public override string ToString() => "Matches(\"" + regex + "\")";

        /// <inheritdoc />
        public bool Equals(RegexMatcher? other)
            => other is not null && regex.ToString() == other.regex.ToString() && regex.Options == other.regex.Options;

        /// <inheritdoc />
        public override bool Equals(object? obj) => obj is RegexMatcher other && Equals(other);

        /// <inheritdoc />
        public override int GetHashCode() => HashCode.Combine(regex.ToString(), regex.Options);
    }

    /// <summary>
    /// The comparison mode for <see cref="StringMatcher"/>.
    /// </summary>
    public enum StringMatchKind
    {
        /// <summary>Matches strings starting with the value.</summary>
        StartsWith,
        /// <summary>Matches strings ending with the value.</summary>
        EndsWith,
        /// <summary>Matches strings containing the value.</summary>
        Contains,
    }

    /// <summary>
    /// Matches non-null string arguments by prefix, suffix, or substring.
    /// </summary>
    public sealed class StringMatcher : IArgumentMatcher, IEquatable<StringMatcher>
    {
        readonly StringMatchKind kind;
        readonly string expected;
        readonly StringComparison comparison;

        /// <summary>Initializes the string matcher.</summary>
        public StringMatcher(StringMatchKind kind, string expected, StringComparison comparison = StringComparison.Ordinal)
        {
            this.kind = kind;
            this.expected = expected ?? throw new ArgumentNullException(nameof(expected));
            this.comparison = comparison;
        }

        /// <inheritdoc />
        public Type ArgumentType => typeof(string);

        /// <inheritdoc />
        public bool Matches(object? value)
        {
            if (value is not string s)
                return false;

            return kind switch
            {
                StringMatchKind.StartsWith => s.StartsWith(expected, comparison),
                StringMatchKind.EndsWith => s.EndsWith(expected, comparison),
                StringMatchKind.Contains => s.IndexOf(expected, comparison) >= 0,
                _ => false,
            };
        }

        /// <inheritdoc />
        [DebuggerNonUserCode]
        public override string ToString() => $"{kind}(\"{expected}\")";

        /// <inheritdoc />
        public bool Equals(StringMatcher? other)
            => other is not null && kind == other.kind && comparison == other.comparison &&
               string.Equals(expected, other.expected, StringComparison.Ordinal);

        /// <inheritdoc />
        public override bool Equals(object? obj) => obj is StringMatcher other && Equals(other);

        /// <inheritdoc />
        public override int GetHashCode() => HashCode.Combine(kind, expected, comparison);
    }

    /// <summary>
    /// Matches values within an inclusive range [<c>min</c>, <c>max</c>].
    /// </summary>
    public sealed class InRangeMatcher<T> : IArgumentMatcher, IEquatable<InRangeMatcher<T>>
        where T : IComparable<T>
    {
        readonly T min;
        readonly T max;

        /// <summary>Initializes the inclusive range matcher.</summary>
        public InRangeMatcher(T min, T max)
        {
            if (min == null) throw new ArgumentNullException(nameof(min));
            if (max == null) throw new ArgumentNullException(nameof(max));
            if (min.CompareTo(max) > 0)
                throw new ArgumentOutOfRangeException(nameof(min), $"Minimum '{min}' cannot exceed maximum '{max}'.");

            this.min = min;
            this.max = max;
        }

        /// <inheritdoc />
        public Type ArgumentType => typeof(T);

        /// <inheritdoc />
        public bool Matches(object? value)
            => value is T typed && typed.CompareTo(min) >= 0 && typed.CompareTo(max) <= 0;

        /// <inheritdoc />
        [DebuggerNonUserCode]
        public override string ToString() => $"IsInRange({min}, {max})";

        /// <inheritdoc />
        public bool Equals(InRangeMatcher<T>? other)
            => other is not null && EqualityComparer<T>.Default.Equals(min, other.min) &&
               EqualityComparer<T>.Default.Equals(max, other.max);

        /// <inheritdoc />
        public override bool Equals(object? obj) => obj is InRangeMatcher<T> other && Equals(other);

        /// <inheritdoc />
        public override int GetHashCode() => HashCode.Combine(typeof(T), min, max);
    }

    /// <summary>
    /// Matches values contained in a specified set.
    /// </summary>
    public sealed class InSetMatcher<T> : IArgumentMatcher, IEquatable<InSetMatcher<T>>
    {
        readonly HashSet<T?> set;
        readonly T?[] items;

        /// <summary>Initializes the set matcher.</summary>
        public InSetMatcher(T?[] values)
        {
            if (values == null) throw new ArgumentNullException(nameof(values));
            items = (T?[])values.Clone();
            set = new HashSet<T?>(items);
        }

        /// <inheritdoc />
        public Type ArgumentType => typeof(T);

        /// <inheritdoc />
        public bool Matches(object? value)
        {
            if (value is null)
                return (!typeof(T).IsValueType || Nullable.GetUnderlyingType(typeof(T)) != null) && set.Contains(default);

            return value is T typed && set.Contains(typed);
        }

        /// <inheritdoc />
        [DebuggerNonUserCode]
        public override string ToString() => "IsIn(" + string.Join(", ", items.Select(x => x?.ToString() ?? "null")) + ")";

        /// <inheritdoc />
        public bool Equals(InSetMatcher<T>? other) => other is not null && set.SetEquals(other.set);

        /// <inheritdoc />
        public override bool Equals(object? obj) => obj is InSetMatcher<T> other && Equals(other);

        /// <inheritdoc />
        public override int GetHashCode() => HashCode.Combine(typeof(T), set.Count);
    }

    /// <summary>
    /// Matches values not contained in a specified set.
    /// </summary>
    public sealed class NotInSetMatcher<T> : IArgumentMatcher, IEquatable<NotInSetMatcher<T>>
    {
        readonly HashSet<T?> set;
        readonly T?[] items;

        /// <summary>Initializes the exclusion set matcher.</summary>
        public NotInSetMatcher(T?[] values)
        {
            if (values == null) throw new ArgumentNullException(nameof(values));
            items = (T?[])values.Clone();
            set = new HashSet<T?>(items);
        }

        /// <inheritdoc />
        public Type ArgumentType => typeof(T);

        /// <inheritdoc />
        public bool Matches(object? value)
        {
            if (value is null)
                return (!typeof(T).IsValueType || Nullable.GetUnderlyingType(typeof(T)) != null) && !set.Contains(default);

            return value is T typed && !set.Contains(typed);
        }

        /// <inheritdoc />
        [DebuggerNonUserCode]
        public override string ToString() => "IsNotIn(" + string.Join(", ", items.Select(x => x?.ToString() ?? "null")) + ")";

        /// <inheritdoc />
        public bool Equals(NotInSetMatcher<T>? other) => other is not null && set.SetEquals(other.set);

        /// <inheritdoc />
        public override bool Equals(object? obj) => obj is NotInSetMatcher<T> other && Equals(other);

        /// <inheritdoc />
        public override int GetHashCode() => HashCode.Combine(typeof(T), set.Count, true);
    }

    /// <summary>
    /// Negates an inner <see cref="IArgumentMatcher"/>.
    /// </summary>
    public sealed class NegatedMatcher<T> : IArgumentMatcher, IClosedArgumentMatcher, IEquatable<NegatedMatcher<T>>
    {
        readonly IArgumentMatcher inner;

        /// <summary>Initializes a negated matcher wrapping <paramref name="inner"/>.</summary>
        public NegatedMatcher(IArgumentMatcher inner)
            => this.inner = inner ?? throw new ArgumentNullException(nameof(inner));

        /// <inheritdoc />
        public Type ArgumentType => typeof(T);

        /// <inheritdoc />
        public bool Matches(object? value) => !inner.Matches(value);

        bool IClosedArgumentMatcher.Matches(object? value, Type parameterType)
            => !TypeWildcards.Matches(inner, value, parameterType);

        /// <inheritdoc />
        [DebuggerNonUserCode]
        public override string ToString() => "Not(" + inner + ")";

        /// <inheritdoc />
        public bool Equals(NegatedMatcher<T>? other) => other is not null && Equals(inner, other.inner);

        /// <inheritdoc />
        public override bool Equals(object? obj) => obj is NegatedMatcher<T> other && Equals(other);

        /// <inheritdoc />
        public override int GetHashCode() => HashCode.Combine(typeof(NegatedMatcher<T>), inner);
    }

    /// <summary>
    /// Matches a collection containing a specific item.
    /// </summary>
    public sealed class ContainsMatcher<TCollection, TElement> : IArgumentMatcher, IEquatable<ContainsMatcher<TCollection, TElement>>
    {
        readonly TElement item;

        /// <summary>Initializes the collection-contains matcher.</summary>
        public ContainsMatcher(TElement item) => this.item = item;

        /// <inheritdoc />
        public Type ArgumentType => typeof(TCollection);

        /// <inheritdoc />
        public bool Matches(object? value)
        {
            if (value is IEnumerable<TElement> typed)
                return typed.Contains(item);

            if (value is IEnumerable untyped)
            {
                foreach (var entry in untyped)
                {
                    if (Equals(entry, item))
                        return true;
                }
            }

            return false;
        }

        /// <inheritdoc />
        [DebuggerNonUserCode]
        public override string ToString() => "Contains(" + (item?.ToString() ?? "null") + ")";

        /// <inheritdoc />
        public bool Equals(ContainsMatcher<TCollection, TElement>? other)
            => other is not null && EqualityComparer<TElement>.Default.Equals(item, other.item);

        /// <inheritdoc />
        public override bool Equals(object? obj) => obj is ContainsMatcher<TCollection, TElement> other && Equals(other);

        /// <inheritdoc />
        public override int GetHashCode() => HashCode.Combine(typeof(TCollection), typeof(TElement), item);
    }

    /// <summary>
    /// Matches a collection containing the specified number of elements.
    /// </summary>
    public sealed class CountMatcher<TCollection> : IArgumentMatcher, IEquatable<CountMatcher<TCollection>>
    {
        readonly int expectedCount;

        /// <summary>Initializes the collection count matcher.</summary>
        public CountMatcher(int expectedCount)
        {
            if (expectedCount < 0)
                throw new ArgumentOutOfRangeException(nameof(expectedCount));
            this.expectedCount = expectedCount;
        }

        /// <inheritdoc />
        public Type ArgumentType => typeof(TCollection);

        /// <inheritdoc />
        public bool Matches(object? value)
        {
            if (value is null)
                return false;

            if (value is ICollection collection)
                return collection.Count == expectedCount;

            if (value is IEnumerable enumerable)
            {
                var count = 0;
                var enumerator = enumerable.GetEnumerator();
                try
                {
                    while (enumerator.MoveNext())
                    {
                        count++;
                        if (count > expectedCount)
                            return false;
                    }
                }
                finally
                {
                    (enumerator as IDisposable)?.Dispose();
                }

                return count == expectedCount;
            }

            return false;
        }

        /// <inheritdoc />
        [DebuggerNonUserCode]
        public override string ToString() => $"HasCount({expectedCount})";

        /// <inheritdoc />
        public bool Equals(CountMatcher<TCollection>? other)
            => other is not null && expectedCount == other.expectedCount;

        /// <inheritdoc />
        public override bool Equals(object? obj) => obj is CountMatcher<TCollection> other && Equals(other);

        /// <inheritdoc />
        public override int GetHashCode() => HashCode.Combine(typeof(TCollection), expectedCount);
    }

    /// <summary>
    /// Matches an empty collection.
    /// </summary>
    public sealed class EmptyMatcher<TCollection> : IArgumentMatcher, IEquatable<EmptyMatcher<TCollection>>
    {
        /// <summary>Singleton instance.</summary>
        public static EmptyMatcher<TCollection> Default { get; } = new();

        EmptyMatcher() { }

        /// <inheritdoc />
        public Type ArgumentType => typeof(TCollection);

        /// <inheritdoc />
        public bool Matches(object? value)
        {
            if (value is null)
                return false;

            if (value is ICollection collection)
                return collection.Count == 0;

            if (value is IEnumerable enumerable)
            {
                var enumerator = enumerable.GetEnumerator();
                try
                {
                    return !enumerator.MoveNext();
                }
                finally
                {
                    (enumerator as IDisposable)?.Dispose();
                }
            }

            return false;
        }

        /// <inheritdoc />
        [DebuggerNonUserCode]
        public override string ToString() => "IsEmpty()";

        /// <inheritdoc />
        public bool Equals(EmptyMatcher<TCollection>? other) => other is not null;

        /// <inheritdoc />
        public override bool Equals(object? obj) => obj is EmptyMatcher<TCollection>;

        /// <inheritdoc />
        public override int GetHashCode() => typeof(EmptyMatcher<TCollection>).GetHashCode();
    }

    /// <summary>
    /// Matches a collection with element-by-element sequence equality.
    /// </summary>
    public sealed class SequenceEqualsMatcher<TCollection> : IArgumentMatcher, IEquatable<SequenceEqualsMatcher<TCollection>>
    {
        readonly object?[] expected;

        /// <summary>Initializes the sequence equality matcher.</summary>
        public SequenceEqualsMatcher(IEnumerable expected)
        {
            if (expected == null) throw new ArgumentNullException(nameof(expected));
            var list = new List<object?>();
            foreach (var item in expected)
                list.Add(item);
            this.expected = list.ToArray();
        }

        /// <inheritdoc />
        public Type ArgumentType => typeof(TCollection);

        /// <inheritdoc />
        public bool Matches(object? value)
        {
            if (value is not IEnumerable enumerable)
                return false;

            var index = 0;
            var enumerator = enumerable.GetEnumerator();
            try
            {
                while (enumerator.MoveNext())
                {
                    if (index >= expected.Length || !Equals(enumerator.Current, expected[index]))
                        return false;
                    index++;
                }
            }
            finally
            {
                (enumerator as IDisposable)?.Dispose();
            }

            return index == expected.Length;
        }

        /// <inheritdoc />
        [DebuggerNonUserCode]
        public override string ToString() => "SequenceEquals([" + string.Join(", ", expected.Select(x => x?.ToString() ?? "null")) + "])";

        /// <inheritdoc />
        public bool Equals(SequenceEqualsMatcher<TCollection>? other)
            => other is not null && expected.SequenceEqual(other.expected);

        /// <inheritdoc />
        public override bool Equals(object? obj) => obj is SequenceEqualsMatcher<TCollection> other && Equals(other);

        /// <inheritdoc />
        public override int GetHashCode()
        {
            var hash = new HashCode();
            hash.Add(typeof(TCollection));
            for (var i = 0; i < expected.Length; i++)
                hash.Add(expected[i]);
            return hash.ToHashCode();
        }
    }
}
