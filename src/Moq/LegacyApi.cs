using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Stunts;

#pragma warning disable CS1591 // Binding surface for migration only.
#nullable enable

namespace Moq
{
    // ObsoleteAttribute on netstandard2.0 cannot carry DiagnosticId. LegacyApiAnalyzer
    // owns the error so callers see one fixable MOQ100 instead of a compiler error too.
    [EditorBrowsable(EditorBrowsableState.Never)]
    public sealed class LegacyApiAttribute : Attribute
    {
        public static NotSupportedException Error() => new(
            "This Moq v4 API is obsolete in Moq v5. Apply the Moq code fixes or run 'dnx dotnet-moq migrate'.");
    }

    [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
    public static class It
    {
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static T IsAny<T>() => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static T Is<T>(Expression<Func<T, bool>> match) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static T Is<T>(Expression<Func<object, Type, bool>> match) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static T Is<T>(T value, IEqualityComparer<T> comparer) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static T IsNotNull<T>() => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static T IsIn<T>(params T[] items) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static T IsIn<T>(IEnumerable<T> items) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static T IsIn<T>(IEnumerable<T> items, IEqualityComparer<T> comparer) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static T IsNotIn<T>(params T[] items) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static T IsNotIn<T>(IEnumerable<T> items) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static T IsNotIn<T>(IEnumerable<T> items, IEqualityComparer<T> comparer) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static T IsInRange<T>(T from, T to, Range rangeKind) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static string IsRegex(string pattern) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static string IsRegex(string pattern, RegexOptions options) => throw LegacyApiAttribute.Error();

        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static class Ref<T>
        {
            // Expression trees require a field here (ref-returning properties cause CS8153).
            [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
            public static T IsAny = default!;
        }

        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public sealed class IsAnyType { }
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public sealed class IsSubtype<T> { }
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public readonly struct IsValueType { }
    }

    [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
    public enum Range { Inclusive, Exclusive }

    [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
    public enum DefaultValue { Empty, Mock, Custom }

    [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
    public static class Match
    {
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static T Create<T>(Predicate<T> condition) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static T Create<T>(Predicate<T> condition, Expression<Func<T>> renderExpression) => throw LegacyApiAttribute.Error();
    }

    [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
    public static class Capture
    {
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static T In<T>(ICollection<T> collection) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static T In<T>(ICollection<T> collection, Expression<Func<T, bool>> predicate) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static T With<T>(CaptureMatch<T> match) => throw LegacyApiAttribute.Error();
    }

    [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
    public sealed class CaptureMatch<T>
    {
        public CaptureMatch(Action<T> captureCallback, Expression<Func<T, bool>>? predicate = null)
            => throw LegacyApiAttribute.Error();
    }

    [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
    public sealed class MockSequence
    {
        public MockSequence() => throw LegacyApiAttribute.Error();
        public bool Cyclic
        {
            get => throw LegacyApiAttribute.Error();
            set => throw LegacyApiAttribute.Error();
        }
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class LegacyMockExtensions
    {
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static LegacySetup Setup<T>(this IMock<T> mock, Expression<Action<T>> expression) where T : class => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static LegacySetup<TResult> Setup<T, TResult>(this IMock<T> mock, Expression<Func<T, TResult>> expression) where T : class => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static LegacySetup<TResult> SetupGet<T, TResult>(this IMock<T> mock, Expression<Func<T, TResult>> expression) where T : class => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static LegacySetup SetupSet<T>(this IMock<T> mock, Action<T> setterExpression) where T : class => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static LegacySetup SetupAdd<T>(this IMock<T> mock, Action<T> addExpression) where T : class => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static LegacySetup SetupRemove<T>(this IMock<T> mock, Action<T> removeExpression) where T : class => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static IMock<T> SetupProperty<T, TResult>(this IMock<T> mock, Expression<Func<T, TResult>> property, TResult initialValue = default!) where T : class => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static IMock<T> SetupAllProperties<T>(this IMock<T> mock) where T : class => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static LegacySequence SetupSequence<T>(this IMock<T> mock, Expression<Action<T>> expression) where T : class => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static LegacySequence SetupSequence<T, TResult>(this IMock<T> mock, Expression<Func<T, TResult>> expression) where T : class => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static IMock<T> InSequence<T>(this IMock<T> mock, MockSequence sequence) where T : class => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static IMock<T> When<T>(this IMock<T> mock, Func<bool> condition) where T : class => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static void Raise<T>(this IMock<T> mock, Action<T> eventExpression, params object?[] args) where T : class => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static Task RaiseAsync<T>(this IMock<T> mock, Action<T> eventExpression, params object?[] args) where T : class => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static void VerifyGet<T, TResult>(this IMock<T> mock, Expression<Func<T, TResult>> expression, string? failMessage = null) where T : class => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static void VerifyGet<T, TResult>(this IMock<T> mock, Expression<Func<T, TResult>> expression, Sdk.Times times, string? failMessage = null) where T : class => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static void VerifyGet<T, TResult>(this IMock<T> mock, Expression<Func<T, TResult>> expression, Func<Sdk.Times> times, string? failMessage = null) where T : class => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static void VerifySet<T>(this IMock<T> mock, Action<T> expression, string? failMessage = null) where T : class => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static void VerifySet<T>(this IMock<T> mock, Action<T> expression, Sdk.Times times, string? failMessage = null) where T : class => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static void VerifySet<T>(this IMock<T> mock, Action<T> expression, Func<Sdk.Times> times, string? failMessage = null) where T : class => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static void VerifyAdd<T>(this IMock<T> mock, Action<T> expression, string? failMessage = null) where T : class => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static void VerifyAdd<T>(this IMock<T> mock, Action<T> expression, Sdk.Times times, string? failMessage = null) where T : class => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static void VerifyAdd<T>(this IMock<T> mock, Action<T> expression, Func<Sdk.Times> times, string? failMessage = null) where T : class => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static void VerifyRemove<T>(this IMock<T> mock, Action<T> expression, string? failMessage = null) where T : class => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static void VerifyRemove<T>(this IMock<T> mock, Action<T> expression, Sdk.Times times, string? failMessage = null) where T : class => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static void VerifyRemove<T>(this IMock<T> mock, Action<T> expression, Func<Sdk.Times> times, string? failMessage = null) where T : class => throw LegacyApiAttribute.Error();

        extension(IMock mock)
        {
            [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
            public ICollection<IMethodInvocation> Invocations => throw LegacyApiAttribute.Error();

            [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
            public void SetReturnsDefault<TResult>(TResult value) => throw LegacyApiAttribute.Error();
        }

        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static ISetup ThrowsAsync(this ISetup setup, Exception exception) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static ISetup ThrowsAsync<TException>(this ISetup setup) where TException : Exception, new() => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static ISetup ReturnsAsync<TResult>(this ISetup setup, TResult value) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static ISetup ReturnsAsync<TResult>(this ISetup setup, Func<TResult> valueFunction) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static ISetup ReturnsAsync<TResult>(this ISetup setup, TResult value, TimeSpan delay) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static ISetup ReturnsAsync<TDelegate, TResult>(this ISetup<TDelegate, Task<TResult>> setup, TResult value) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static ISetup ReturnsAsync<TDelegate, TResult>(this ISetup<TDelegate, ValueTask<TResult>> setup, TResult value) => throw LegacyApiAttribute.Error();
    }

    [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
    public class LegacySetup : ISetup
    {
        internal LegacySetup() => throw LegacyApiAttribute.Error();
        Sdk.IMockSetup ISetup.Sdk => throw LegacyApiAttribute.Error();

        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySetup Callback(Action action) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySetup Callback(Delegate callback) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySetup Callback<T1>(Action<T1> action) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySetup Callback<T1, T2>(Action<T1, T2> action) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySetup Callback<T1, T2, T3>(Action<T1, T2, T3> action) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySetup Callback<T1, T2, T3, T4>(Action<T1, T2, T3, T4> action) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySetup Callback<T1, T2, T3, T4, T5>(Action<T1, T2, T3, T4, T5> action) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySetup Callback<T1, T2, T3, T4, T5, T6>(Action<T1, T2, T3, T4, T5, T6> action) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySetup Callback<T1, T2, T3, T4, T5, T6, T7>(Action<T1, T2, T3, T4, T5, T6, T7> action) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySetup Callback<T1, T2, T3, T4, T5, T6, T7, T8>(Action<T1, T2, T3, T4, T5, T6, T7, T8> action) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySetup Throws(Exception exception) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySetup Throws<TException>() where TException : Exception, new() => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySetup ThrowsAsync(Exception exception) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySetup ThrowsAsync<TException>() where TException : Exception, new() => throw LegacyApiAttribute.Error();
        [EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySetup Verifiable(string? failMessage = null) => throw LegacyApiAttribute.Error();
    }

    [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
    public sealed class LegacySetup<TResult> : LegacySetup
    {
        internal LegacySetup() => throw LegacyApiAttribute.Error();

        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public new LegacySetup<TResult> Callback(Action action) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public new LegacySetup<TResult> Callback(Delegate callback) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public new LegacySetup<TResult> Callback<T1>(Action<T1> action) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public new LegacySetup<TResult> Callback<T1, T2>(Action<T1, T2> action) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public new LegacySetup<TResult> Callback<T1, T2, T3>(Action<T1, T2, T3> action) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public new LegacySetup<TResult> Callback<T1, T2, T3, T4>(Action<T1, T2, T3, T4> action) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public new LegacySetup<TResult> Callback<T1, T2, T3, T4, T5>(Action<T1, T2, T3, T4, T5> action) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public new LegacySetup<TResult> Callback<T1, T2, T3, T4, T5, T6>(Action<T1, T2, T3, T4, T5, T6> action) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public new LegacySetup<TResult> Callback<T1, T2, T3, T4, T5, T6, T7>(Action<T1, T2, T3, T4, T5, T6, T7> action) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public new LegacySetup<TResult> Callback<T1, T2, T3, T4, T5, T6, T7, T8>(Action<T1, T2, T3, T4, T5, T6, T7, T8> action) => throw LegacyApiAttribute.Error();

        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never), OverloadResolutionPriority(1)]
        public LegacySetup<TResult> Returns(TResult value) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySetup<TResult> Returns(Delegate valueFunction) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySetup<TResult> Returns(Func<TResult> valueFunction) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySetup<TResult> Returns<T1>(Func<T1, TResult>? valueFunction) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySetup<TResult> Returns<T1, T2>(Func<T1, T2, TResult> valueFunction) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySetup<TResult> Returns<T1, T2, T3>(Func<T1, T2, T3, TResult> valueFunction) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySetup<TResult> Returns<T1, T2, T3, T4>(Func<T1, T2, T3, T4, TResult> valueFunction) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySetup<TResult> Returns<T1, T2, T3, T4, T5>(Func<T1, T2, T3, T4, T5, TResult> valueFunction) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySetup<TResult> Returns<T1, T2, T3, T4, T5, T6>(Func<T1, T2, T3, T4, T5, T6, TResult> valueFunction) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySetup<TResult> Returns<T1, T2, T3, T4, T5, T6, T7>(Func<T1, T2, T3, T4, T5, T6, T7, TResult> valueFunction) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySetup<TResult> Returns<T1, T2, T3, T4, T5, T6, T7, T8>(Func<T1, T2, T3, T4, T5, T6, T7, T8, TResult> valueFunction) => throw LegacyApiAttribute.Error();

        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never), OverloadResolutionPriority(1)]
        public LegacySetup<TResult> ReturnsAsync<TValue>(TValue value) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySetup<TResult> ReturnsAsync<TValue>(Func<TValue> valueFunction) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySetup<TResult> ReturnsAsync<T1, TValue>(Func<T1, TValue> valueFunction) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySetup<TResult> ReturnsAsync<T1, T2, TValue>(Func<T1, T2, TValue> valueFunction) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySetup<TResult> ReturnsAsync<T1, T2, T3, TValue>(Func<T1, T2, T3, TValue> valueFunction) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySetup<TResult> ReturnsAsync<T1, T2, T3, T4, TValue>(Func<T1, T2, T3, T4, TValue> valueFunction) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySetup<TResult> ReturnsAsync<TValue>(TValue value, TimeSpan delay) => throw LegacyApiAttribute.Error();

        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public new LegacySetup<TResult> Throws(Exception exception) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public new LegacySetup<TResult> Throws<TException>() where TException : Exception, new() => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public new LegacySetup<TResult> ThrowsAsync(Exception exception) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public new LegacySetup<TResult> ThrowsAsync<TException>() where TException : Exception, new() => throw LegacyApiAttribute.Error();
        [EditorBrowsable(EditorBrowsableState.Never)]
        public new LegacySetup<TResult> Verifiable(string? failMessage = null) => throw LegacyApiAttribute.Error();
    }

    [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
    public sealed class LegacySequence
    {
        internal LegacySequence() => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySequence Returns<T>(T value) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySequence Returns<T>(Func<T> value) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySequence Returns(object? value) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySequence ReturnsAsync<T>(T value) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySequence ReturnsAsync<T>(Func<T> value) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySequence Throws(Exception exception) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySequence Throws<T>() where T : Exception, new() => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySequence ThrowsAsync(Exception exception) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySequence ThrowsAsync<TException>() where TException : Exception, new() => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public LegacySequence Pass() => throw LegacyApiAttribute.Error();
    }
}
