using System;
using Xunit;

namespace Moq.Sdk.Tests
{
    public class ParamsMatcherTests
    {
        [Fact]
        public void ThrowsIfNullMatchers()
            => Assert.Throws<ArgumentNullException>(() => new ParamsMatcher<int>(null!));

        [Fact]
        public void ThrowsIfAnyMatcherIsNull()
            => Assert.Throws<ArgumentNullException>(() => new ParamsMatcher<int>(new IArgumentMatcher[] { AnyMatcher<int>.Default, null! }));

        [Fact]
        public void ArgumentTypeIsArrayType()
            => Assert.Equal(typeof(int[]), new ParamsMatcher<int>(Array.Empty<IArgumentMatcher>()).ArgumentType);

        [Fact]
        public void MatchesOrderedElements()
        {
            var matcher = new ParamsMatcher<int>(new IArgumentMatcher[]
            {
                AnyMatcher<int>.Default,
                new ValueMatcher(typeof(int), 2),
            });

            Assert.True(matcher.Matches(new[] { 7, 2 }));
            Assert.True(matcher.Matches(new[] { 0, 2 }));
            Assert.False(matcher.Matches(new[] { 2, 7 }));
            Assert.False(matcher.Matches(new[] { 7 }));
            Assert.False(matcher.Matches(new[] { 7, 2, 3 }));
            Assert.False(matcher.Matches(null));
            Assert.False(matcher.Matches("not an array"));
        }

        [Fact]
        public void SnapshotsInputArray()
        {
            var input = new IArgumentMatcher[] { new ValueMatcher(typeof(int), 1) };
            var matcher = new ParamsMatcher<int>(input);

            input[0] = new ValueMatcher(typeof(int), 99);

            Assert.True(matcher.Matches(new[] { 1 }));
            Assert.False(matcher.Matches(new[] { 99 }));
        }

        [Fact]
        public void MatchesEmptyArray()
        {
            var matcher = new ParamsMatcher<int>(Array.Empty<IArgumentMatcher>());

            Assert.True(matcher.Matches(Array.Empty<int>()));
            Assert.False(matcher.Matches(new[] { 1 }));
            Assert.False(matcher.Matches(null));
        }

        [Fact]
        public void EqualsByElementMatchers()
        {
            var first = new ParamsMatcher<int>(new IArgumentMatcher[] { AnyMatcher<int>.Default, new ValueMatcher(typeof(int), 2) });
            var second = new ParamsMatcher<int>(new IArgumentMatcher[] { AnyMatcher<int>.Default, new ValueMatcher(typeof(int), 2) });
            var reordered = new ParamsMatcher<int>(new IArgumentMatcher[] { new ValueMatcher(typeof(int), 2), AnyMatcher<int>.Default });

            Assert.Equal(first, second);
            Assert.Equal(first.GetHashCode(), second.GetHashCode());
            Assert.NotEqual(first, reordered);
            Assert.False(first.Equals(null));
        }
    }
}
