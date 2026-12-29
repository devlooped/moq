using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Stunts;
using TypeNameFormatter;

namespace Moq.Sdk
{
    public partial class MockSetup
    {
        // The default values of the language, not the ones a mock returns (an empty array, a completed task).
        static readonly DefaultValueProvider defaults = new DefaultValueProvider(false);

        /// <summary>
        /// Pushes an argument matcher in the current <see cref="CallContext{T}"/> with a 
        /// key of <see cref="Queue{IArgumentMatcher}"/>.
        /// </summary>
        public static void Push(IArgumentMatcher matcher) => Push<object>(matcher);

        /// <summary>
        /// Pushes an argument matcher in the current <see cref="CallContext{T}"/> with a 
        /// key of <see cref="Queue{IArgumentMatcher}"/> and returns a default value for <typeparamref name="T"/>.
        /// </summary>
        public static T Push<T>(IArgumentMatcher matcher)
        {
            CallContext<Queue<IArgumentMatcher>>.GetData(() => new Queue<IArgumentMatcher>())
               ?.Enqueue(matcher);

            return default!;
        }

        /// <summary>
        /// Removes and returns the argument matchers pushed so far in the current <see cref="CallContext{T}"/>, 
        /// so they can be pushed again (see <see cref="Push(IArgumentMatcher)"/>) for a deferred invocation.
        /// </summary>
        public static IArgumentMatcher[] TakeMatchers()
        {
            var matchers = CallContext<Queue<IArgumentMatcher>>.GetData(() => new Queue<IArgumentMatcher>());
            if (matchers == null || matchers.Count == 0)
                return Array.Empty<IArgumentMatcher>();

            var result = matchers.ToArray();
            matchers.Clear();
            return result;
        }

        /// <summary>
        /// Fails when a setup or a verification ends with argument matchers still pushed in the 
        /// current <see cref="CallContext{T}"/>: no argument of the invocations it made took them. 
        /// The matchers are removed, so that the next setup does not take them.
        /// </summary>
        /// <remarks>
        /// <see cref="Freeze"/> cannot tell on its own: a matcher it does not take can be meant
        /// for a later invocation of the same setup, as in <c>mock.Child.TryParse(ref input)</c>
        /// after <c>string input = Any&lt;string&gt;()</c>.
        /// </remarks>
        /// <param name="setup">The setup of the last member invoked, named in the message.</param>
        /// <exception cref="UnusedMatcherException">Matchers were still pushed.</exception>
        public static void ThrowIfUnusedMatchers(IMockSetup setup)
        {
            var unused = TakeMatchers();
            if (unused.Length != 0)
                throw new UnusedMatcherException(ThisAssembly.Strings.UnusedMatchers(
                    Render(setup.Invocation), string.Join(", ", unused.Select(x => x.ToString()))));
        }

        /// <summary>
        /// Freezes the argument matchers for the given method invocation, taking the collected 
        /// matchers so far in the <see cref="CallContext{T}"/> with the key <see cref="Queue{IArgumentMatcher}"/>.
        /// </summary>
        /// <remarks>
        /// A pushed matcher reaches the invocation as the default value of its type, so the queued
        /// matchers go, in order, to the arguments that have that value and a type the matcher
        /// is assignable to. That is only certain when every such argument takes a matcher:
        /// <c>Add(0, Any&lt;int&gt;())</c> and <c>Add(Any&lt;int&gt;(), 0)</c> are the same invocation.
        /// A matcher that no argument takes stays pushed, see <see cref="ThrowIfUnusedMatchers"/>.
        /// Two kinds of argument are never taken for a matcher:
        /// <list type="bullet">
        /// <item>An <see langword="out"/> argument, which is not an input and matches any value.</item>
        /// <item>An optional parameter that has its declared default value and gets no matcher,
        /// which is taken as left out of the call.</item>
        /// </list>
        /// </remarks>
        /// <param name="invocation">The invocation to freeze.</param>
        /// <returns>An <see cref="IMockSetup"/> that can be used to filter invocations in a behavior pipeline.</returns>
        /// <exception cref="AmbiguousMatcherException">An argument with a default value could be
        /// one of the matchers too, and none is left for it.</exception>
        internal static IMockSetup Freeze(IMethodInvocation invocation)
            => Create(invocation, CallContext<Queue<IArgumentMatcher>>.GetData(() => new Queue<IArgumentMatcher>())
                ?? throw new InvalidOperationException(ThisAssembly.Strings.UnexpectedNullContextState(typeof(Queue<IArgumentMatcher>).FullName)));

        /// <summary>
        /// Creates the setup that matches the argument values of the given method invocation,
        /// leaving the matchers pushed so far in the <see cref="CallContext{T}"/> alone.
        /// </summary>
        internal static IMockSetup FromValues(IMethodInvocation invocation)
            => Create(invocation, new Queue<IArgumentMatcher>());

        /// <summary>
        /// Whether there are argument matchers pushed in the current <see cref="CallContext{T}"/>.
        /// </summary>
        internal static bool HasMatchers => CallContext<Queue<IArgumentMatcher>>.GetData() is { Count: > 0 };

        static IMockSetup Create(IMethodInvocation invocation, Queue<IArgumentMatcher> queue)
        {
            var arguments = invocation.Arguments;
            var matchers = new IArgumentMatcher[arguments.Count];
            // Any matcher pushed so far can be meant for this invocation, in any position:
            // named arguments are evaluated in the order they are written.
            var pushed = queue.Count == 0 ? Array.Empty<IArgumentMatcher>() : queue.ToArray();
            // The arguments that can be a matcher, and whether one of them got none.
            List<string>? candidates = null;
            var ambiguous = false;

            for (var i = 0; i < matchers.Length; i++)
            {
                var argument = arguments.GetValue(i);
                var parameter = arguments[i].Parameter;
                var type = parameter.ParameterType.IsByRef ?
                    parameter.ParameterType.GetElementType()! : parameter.ParameterType;

                if (parameter.ParameterType.IsByRef && parameter.IsOut)
                {
                    matchers[i] = new AnyMatcher(type);
                    continue;
                }

                if (CanBeMatcher(pushed, type, argument))
                {
                    if (queue.Count != 0 && IsMatcher(queue.Peek(), type, argument))
                    {
                        matchers[i] = queue.Dequeue();
                        (candidates ??= new()).Add(parameter.Name);
                        continue;
                    }

                    if (!IsOmitted(parameter, type, argument))
                    {
                        (candidates ??= new()).Add(parameter.Name);
                        ambiguous = true;
                    }
                }

                matchers[i] = new ValueMatcher(parameter.ParameterType, argument);
            }

            if (ambiguous)
            {
                // None of the matchers can be trusted to belong to a later invocation either.
                queue.Clear();
                throw new AmbiguousMatcherException(ThisAssembly.Strings.AmbiguousMatchers(
                    Render(invocation), string.Join(", ", candidates!.Select(name => "'" + name + "'"))));
            }

            return new MockSetup(invocation, matchers);
        }

        /// <summary>
        /// Whether the argument can be one of the pushed matchers.
        /// </summary>
        static bool CanBeMatcher(IArgumentMatcher[] pushed, Type type, object? argument)
        {
            foreach (var matcher in pushed)
            {
                if (IsMatcher(matcher, type, argument))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Whether the argument is what <see cref="Push{T}(IArgumentMatcher)"/> returned for the
        /// matcher, as a parameter of the given type receives it: the default value of the type of
        /// the matcher. A parameter the matcher is assignable to takes that value unchanged, so
        /// <c>Any&lt;int&gt;()</c> is <c>0</c> for an <see cref="int"/>, a nullable <see cref="int"/> or
        /// an <see cref="object"/> parameter. The compiler accepts it for a <see cref="long"/> one
        /// too, but the matcher never matches the <see cref="long"/> values of the actual calls.
        /// </summary>
        static bool IsMatcher(IArgumentMatcher matcher, Type type, object? argument)
            => type.IsAssignableFrom(matcher.ArgumentType) && IsDefault(matcher.ArgumentType, argument);

        /// <summary>
        /// Whether the value is the default value of the type, as the mock receives it: boxed.
        /// </summary>
        static bool IsDefault(Type type, object? value)
            => value == null ?
                !type.IsValueType || Nullable.GetUnderlyingType(type) != null :
                value.GetType() == type && Equals(value, defaults.GetDefault(type));

        /// <summary>
        /// Whether the argument is the declared default value of an optional parameter,
        /// which is what the mock receives when the call leaves it out.
        /// </summary>
        static bool IsOmitted(ParameterInfo parameter, Type type, object? argument)
            => parameter.IsOptional &&
               (parameter.HasDefaultValue && parameter.DefaultValue != null ?
                   Equals(argument, parameter.DefaultValue) :
                   IsDefault(type, argument));

        static string Render(IMethodInvocation invocation)
            => invocation.MethodBase.Name + "(" + string.Join(", ", invocation.Arguments.Select(x => Render(x.Parameter))) + ")";

        static string Render(ParameterInfo parameter)
            => (parameter.ParameterType.IsByRef && parameter.IsOut ?
                "out " + parameter.ParameterType.GetElementType()!.GetFormattedName() :
                (parameter.IsDefined(typeof(ParamArrayAttribute), false) ? "params " : "") +
                parameter.ParameterType.GetFormattedName()) + " " + parameter.Name;
    }
}
