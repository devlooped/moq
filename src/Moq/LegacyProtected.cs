using System;
using System.ComponentModel;
using System.Linq.Expressions;
using System.Text.RegularExpressions;

#pragma warning disable CS1591
#nullable enable
namespace Moq.Protected
{
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class ProtectedExtensions
    {
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static IProtectedMock<T> Protected<T>(this IMock<T> mock) where T : class => throw LegacyApiAttribute.Error();
    }

    [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
    public interface IProtectedMock<T> where T : class
    {
        LegacySetup Setup(string methodName, params object[] args);
        LegacySetup Setup(string methodName, bool exactParameterMatch, params object[] args);
        LegacySetup<TResult> Setup<TResult>(string methodName, params object[] args);
        LegacySetup<TResult> Setup<TResult>(string methodName, bool exactParameterMatch, params object[] args);
        LegacySetup<TResult> SetupGet<TResult>(string propertyName);
        LegacySetup SetupSet<TProperty>(string propertyName, object value);
        LegacySequence SetupSequence(string methodName, params object[] args);
        LegacySequence SetupSequence(string methodName, bool exactParameterMatch, params object[] args);
        LegacySequence SetupSequence<TResult>(string methodName, params object[] args);
        LegacySequence SetupSequence<TResult>(string methodName, bool exactParameterMatch, params object[] args);
        void Verify(string methodName, Sdk.Times times, params object[] args);
        void Verify(string methodName, Sdk.Times times, bool exactParameterMatch, params object[] args);
        void Verify(string methodName, Func<Sdk.Times> times, params object[] args);
        void Verify(string methodName, Func<Sdk.Times> times, bool exactParameterMatch, params object[] args);
        void Verify<TResult>(string methodName, Sdk.Times times, params object[] args);
        void Verify<TResult>(string methodName, Sdk.Times times, bool exactParameterMatch, params object[] args);
        void Verify<TResult>(string methodName, Func<Sdk.Times> times, params object[] args);
        void Verify<TResult>(string methodName, Func<Sdk.Times> times, bool exactParameterMatch, params object[] args);
        void VerifyGet<TProperty>(string propertyName, Sdk.Times times, string? failMessage = null);
        void VerifyGet<TProperty>(string propertyName, Func<Sdk.Times> times, string? failMessage = null);
        void VerifySet<TProperty>(string propertyName, Sdk.Times times, object value, string? failMessage = null);
        void VerifySet<TProperty>(string propertyName, Func<Sdk.Times> times, object value, string? failMessage = null);
        IMock<TInterface> As<TInterface>() where TInterface : class;
    }

    [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
    public static class ItExpr
    {
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static Expression IsAny<T>() => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static Expression IsNull<T>() => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static Expression IsNotNull<T>() => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static Expression Is<T>(Expression<Func<T, bool>> match) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static Expression IsInRange<T>(T from, T to, Range rangeKind) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static Expression IsRegex(string pattern) => throw LegacyApiAttribute.Error();
        [LegacyApi, EditorBrowsable(EditorBrowsableState.Never)]
        public static Expression IsRegex(string pattern, RegexOptions options) => throw LegacyApiAttribute.Error();
    }
}
