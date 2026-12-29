using System;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Moq
{
    /// <summary>Matches any generic method type argument in a setup or verification.</summary>
    public sealed class AnyType { }

    /// <summary>Matches a generic method type argument assignable to <typeparamref name="T"/>.</summary>
    public sealed class Subtype<T> { }

    /// <summary>Matches any value type, including nullable value types, as a generic method type argument.</summary>
    public readonly struct AnyValueType { }
}

namespace Moq.Sdk
{
    // Only consulted for different constructions of the same generic method.
    interface IClosedArgumentMatcher
    {
        bool Matches(object? value, Type parameterType);
    }

    static class TypeWildcards
    {
        // Both GetGenericMethodDefinition and GetGenericArguments can allocate.
        // Weak keys let the runtime unload the declaring assembly.
        static readonly ConditionalWeakTable<MethodInfo, GenericMethod> methods = new();
        static readonly ConditionalWeakTable<Type, Type[]> arguments = new();

        sealed class GenericMethod
        {
            public GenericMethod(MethodInfo method)
            {
                Definition = method.GetGenericMethodDefinition();
                Types = method.GetGenericArguments();
                HasWildcard = Array.Exists(Types, ContainsWildcard);
            }

            public MethodInfo Definition { get; }
            public Type[] Types { get; }
            public bool HasWildcard { get; }
        }

        internal static bool Matches(MethodInfo pattern, MethodInfo actual)
        {
            var expected = methods.GetValue(pattern, static method => new GenericMethod(method));
            if (!expected.HasWildcard)
                return false;

            var candidate = methods.GetValue(actual, static method => new GenericMethod(method));
            return expected.Definition == candidate.Definition && Matches(expected.Types, candidate.Types);
        }

        static bool ContainsWildcard(Type type)
            => type == typeof(AnyType) || type == typeof(AnyValueType) ||
               type.IsArray && ContainsWildcard(type.GetElementType()!) ||
               type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(Subtype<>) ||
                   Array.Exists(Arguments(type), ContainsWildcard));

        static Type[] Arguments(Type type) => arguments.GetValue(type, static t => t.GetGenericArguments());

        static bool Matches(Type[] pattern, Type[] actual)
        {
            for (var i = 0; i < pattern.Length; i++)
                if (!Matches(pattern[i], actual[i]))
                    return false;

            return true;
        }

        internal static bool Matches(Type pattern, Type actual)
        {
            if (pattern == actual || pattern == typeof(AnyType))
                return true;
            if (pattern == typeof(AnyValueType))
                return actual.IsValueType;
            if (pattern.IsArray)
                return actual.IsArray && pattern.GetArrayRank() == actual.GetArrayRank() &&
                    Matches(pattern.GetElementType()!, actual.GetElementType()!);
            if (!pattern.IsGenericType)
                return false;

            var definition = pattern.GetGenericTypeDefinition();
            if (definition == typeof(Subtype<>))
                return Arguments(pattern)[0].IsAssignableFrom(actual);

            return actual.IsGenericType && definition == actual.GetGenericTypeDefinition() &&
                Matches(Arguments(pattern), Arguments(actual));
        }

        internal static bool Matches(IArgumentMatcher matcher, object? value, Type parameterType)
            => matcher is IClosedArgumentMatcher closed
                ? closed.Matches(value, parameterType.IsByRef ? parameterType.GetElementType()! : parameterType)
                : matcher.Matches(value);
    }
}
