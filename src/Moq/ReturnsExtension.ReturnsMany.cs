using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Moq
{
    public static partial class ReturnsExtension
    {
        // Let overload resolution prefer a sequence of explicit tasks over
        // converting those tasks to object and wrapping each one again.

        /// <summary>
        /// Sets sequential return values for successive invocations. Once exhausted, the last value repeats.
        /// </summary>
        public static ISetup<TDelegate, TResult> ReturnsMany<TDelegate, TResult>(this ISetup<TDelegate, TResult> setup, params TResult[] values)
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));
            if (values == null)
                throw new ArgumentNullException(nameof(values));
            if (values.Length == 0)
                throw new ArgumentException("At least one sequential return value must be provided.", nameof(values));

            var current = setup.Returns(values[0], null, 0);
            for (var i = 1; i < values.Length; i++)
                current = current.Then().Returns(values[i], null, 0);

            return current;
        }

        /// <summary>
        /// Sets sequential return values for successive invocations. Once exhausted, the last value repeats.
        /// </summary>
        public static ISetup<TDelegate, TResult> ReturnsMany<TDelegate, TResult>(this ISetup<TDelegate, TResult> setup, IEnumerable<TResult> values)
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));
            if (values == null)
                throw new ArgumentNullException(nameof(values));

            return setup.ReturnsMany(values.ToArray());
        }

        /// <summary>
        /// Sets sequential result values for an async <see cref="Task{TResult}"/> member.
        /// Once exhausted, the last value repeats.
        /// </summary>
        public static ISetup<TDelegate, Task<TResult>> ReturnsMany<TDelegate, TResult>(this ISetup<TDelegate, Task<TResult>> setup, params TResult[] values)
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));
            if (values == null)
                throw new ArgumentNullException(nameof(values));
            if (values.Length == 0)
                throw new ArgumentException("At least one sequential return value must be provided.", nameof(values));

            var current = setup.Returns(values[0], null, 0);
            for (var i = 1; i < values.Length; i++)
                current = current.Then().Returns(values[i], null, 0);

            return current;
        }

        /// <summary>
        /// Sets sequential result values for an async <see cref="Task{TResult}"/> member.
        /// Once exhausted, the last value repeats.
        /// </summary>
        public static ISetup<TDelegate, Task<TResult>> ReturnsMany<TDelegate, TResult>(this ISetup<TDelegate, Task<TResult>> setup, IEnumerable<TResult> values)
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));
            if (values == null)
                throw new ArgumentNullException(nameof(values));

            return setup.ReturnsMany(values.ToArray());
        }

        /// <summary>
        /// Sets sequential result values for an async <see cref="ValueTask{TResult}"/> member.
        /// Once exhausted, the last value repeats.
        /// </summary>
        public static ISetup<TDelegate, ValueTask<TResult>> ReturnsMany<TDelegate, TResult>(this ISetup<TDelegate, ValueTask<TResult>> setup, params TResult[] values)
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));
            if (values == null)
                throw new ArgumentNullException(nameof(values));
            if (values.Length == 0)
                throw new ArgumentException("At least one sequential return value must be provided.", nameof(values));

            var current = setup.Returns(values[0], null, 0);
            for (var i = 1; i < values.Length; i++)
                current = current.Then().Returns(values[i], null, 0);

            return current;
        }

        /// <summary>
        /// Sets sequential result values for an async <see cref="ValueTask{TResult}"/> member.
        /// Once exhausted, the last value repeats.
        /// </summary>
        public static ISetup<TDelegate, ValueTask<TResult>> ReturnsMany<TDelegate, TResult>(this ISetup<TDelegate, ValueTask<TResult>> setup, IEnumerable<TResult> values)
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));
            if (values == null)
                throw new ArgumentNullException(nameof(values));

            return setup.ReturnsMany(values.ToArray());
        }
    }
}
