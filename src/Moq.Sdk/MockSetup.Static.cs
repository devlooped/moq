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
        /// Freezes the argument matchers for the given method invocation, taking the collected 
        /// matchers so far in the <see cref="CallContext{T}"/> with the key <see cref="Queue{IArgumentMatcher}"/>.
        /// </summary>
        /// <remarks>
        /// A pushed matcher reaches the invocation as the default value of its type, so the queued
        /// matchers go, in order, to the arguments that have the default value of a type the matcher
        /// is assignable to. That is only certain when every such argument takes a matcher:
        /// <c>Add(0, Any&lt;int&gt;())</c> and <c>Add(Any&lt;int&gt;(), 0)</c> are the same invocation.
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
        {
            var queue = CallContext<Queue<IArgumentMatcher>>.GetData(() => new Queue<IArgumentMatcher>())
                ?? throw new InvalidOperationException(ThisAssembly.Strings.UnexpectedNullContextState(typeof(Queue<IArgumentMatcher>).FullName));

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
                    if (queue.Count != 0 && type.IsAssignableFrom(queue.Peek().ArgumentType))
                    {
                        matchers[i] = queue.Dequeue();
                        (candidates ??= new()).Add(parameter.Name);
                        continue;
                    }

                    if (!IsOmitted(parameter, argument))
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
                    invocation.MethodBase.Name + "(" + string.Join(", ", arguments.Select(x => Render(x.Parameter))) + ")",
                    string.Join(", ", candidates!.Select(name => "'" + name + "'"))));
            }

            return new MockSetup(invocation, matchers);
        }

        /// <summary>
        /// Whether the argument has the value that <see cref="Push{T}(IArgumentMatcher)"/> returns
        /// for a matcher that its type can take.
        /// </summary>
        static bool CanBeMatcher(IArgumentMatcher[] pushed, Type type, object? argument)
        {
            foreach (var matcher in pushed)
            {
                if (type.IsAssignableFrom(matcher.ArgumentType))
                    return argument == null || Equals(argument, defaults.GetDefault(type));
            }

            return false;
        }

        static string Render(ParameterInfo parameter)
            => (parameter.ParameterType.IsByRef && parameter.IsOut ?
                "out " + parameter.ParameterType.GetElementType()!.GetFormattedName() :
                parameter.ParameterType.GetFormattedName()) + " " + parameter.Name;

        /// <summary>
        /// Whether the argument can be the declared default value of an optional parameter
        /// that the call left out. The argument has the default value of its type.
        /// </summary>
        static bool IsOmitted(ParameterInfo parameter, object? argument)
            => parameter.IsOptional &&
               (!parameter.HasDefaultValue || parameter.DefaultValue == null || Equals(argument, parameter.DefaultValue));
    }
}
