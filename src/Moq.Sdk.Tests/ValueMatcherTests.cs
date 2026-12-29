using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Moq.Sdk.Tests
{
    public class ValueMatcherTests
    {
        [Fact]
        public void ComparesElementsInOrderIncludingDuplicatesAndNulls()
        {
            var matcher = new ValueMatcher(typeof(object), new ArrayList { 1, null, 1 });

            Assert.True(matcher.Matches(new object?[] { 1, null, 1 }));
            Assert.False(matcher.Matches(new object?[] { 1, 1, null }));
            Assert.False(matcher.Matches(new object?[] { 1, null }));
            Assert.False(matcher.Matches(new object?[] { 1, null, 1, 1 }));
            Assert.False(matcher.Matches(1));
        }

        [Fact]
        public void NullAndEmptyAreDistinct()
        {
            var empty = new ValueMatcher(typeof(object), Array.Empty<int>());
            var missing = new ValueMatcher(typeof(object), null);

            Assert.True(empty.Matches(new List<int>()));
            Assert.False(empty.Matches(null));
            Assert.False(missing.Matches(Array.Empty<int>()));
            Assert.True(missing.Matches(null));
        }

        [Fact]
        public void StringsAreScalarEvenInsideCollections()
        {
            var matcher = new ValueMatcher(typeof(object), "abc");
            Assert.True(matcher.Matches(new string("abc".ToCharArray())));
            Assert.False(matcher.Matches("abc".ToCharArray()));
            Assert.False(new ValueMatcher(typeof(object), "abc".ToCharArray()).Matches("abc"));
            Assert.False(new ValueMatcher(typeof(object), new[] { "abc" }).Matches(new[] { "abc".ToCharArray() }));
        }

        [Fact]
        public void NeverExecutesQueries()
        {
            var query = new ThrowingEnumerable().Cast<int>().AsQueryable();
            var matcher = new ValueMatcher(typeof(object), query);

            Assert.True(matcher.Matches(query));
            Assert.False(matcher.Matches(Array.Empty<int>()));
            Assert.False(new ValueMatcher(typeof(object), Array.Empty<int>()).Matches(query));
        }

        [Fact]
        public void ObjectEqualityTakesPrecedenceOverEnumeration()
        {
            var matcher = new ValueMatcher(typeof(object), new ThrowingEnumerable());
            Assert.True(matcher.Matches(new ThrowingEnumerable()));
        }

        sealed class ThrowingEnumerable : IEnumerable
        {
            public IEnumerator GetEnumerator() => throw new InvalidOperationException();
            public override bool Equals(object? obj) => obj is ThrowingEnumerable;
            public override int GetHashCode() => 0;
        }

        [Fact]
        public void StopsAtFirstMismatchAndDisposesBothEnumerators()
        {
            var disposed = 0;
            var matcher = new ValueMatcher(typeof(object), Items(1));

            Assert.False(matcher.Matches(Items(2)));
            Assert.Equal(2, disposed);

            IEnumerable<int> Items(int first)
            {
                try
                {
                    yield return first;
                    throw new InvalidOperationException();
                }
                finally
                {
                    disposed++;
                }
            }
        }

        [Fact]
        public void SharedChildrenAreComparedAtEachPosition()
        {
            var expected = new List<int> { 1, 2 };
            var actual = new[] { 1, 2 };
            var matcher = new ValueMatcher(typeof(object), new[] { expected, expected });

            Assert.True(matcher.Matches(new[] { actual, actual }));
            Assert.False(matcher.Matches(new[] { actual, new[] { 2, 1 } }));
        }

        [Fact]
        public void CyclesOnlyMatchByIdentity()
        {
            var first = new ArrayList();
            first.Add(first);
            var second = new ArrayList();
            second.Add(second);
            var matcher = new ValueMatcher(typeof(object), first);

            Assert.True(matcher.Matches(first));
            Assert.False(matcher.Matches(second));
        }

        [Fact]
        public void ExcessiveNestingFailsSafely()
        {
            object first = 1;
            object second = 1;
            for (var i = 0; i < 1000; i++)
            {
                first = new[] { first };
                second = new[] { second };
            }

            Assert.False(new ValueMatcher(typeof(object), first).Matches(second));
        }
    }
}
