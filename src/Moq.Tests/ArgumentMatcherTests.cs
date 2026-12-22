using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Moq.Sdk;
using Sample;
using Xunit;
using static Moq.Syntax;

namespace Moq.Tests
{
    public interface IMatcherService
    {
        string? Format(string? input);
        string Describe(object? value);
        int Sum(IEnumerable<int> numbers);
        int Score(int value);
        int ScoreNullable(int? value);
        void Record(string tag, int value);
        void RecordParams(params string[] items);
        string Combine(string a, int b, bool c);
    }

    public class ArgumentMatcherTests
    {
        [Fact]
        public void UntypedArgAnyAndNullMatchers()
        {
            var svc = new Mock<IMatcherService>();
            svc.Format(Arg.Any()).Returns("any");
            svc.Format(Arg.IsNull()).Returns("was-null");
            svc.Format(Arg.StartsWith("hi", StringComparison.OrdinalIgnoreCase)).Returns("greeting");

            Assert.Equal("was-null", svc.Object.Format(null));
            Assert.Equal("greeting", svc.Object.Format("HI there"));
            Assert.Equal("any", svc.Object.Format("other"));

            svc.Verify.Format(Arg.IsNotNull()).Exactly(2);
            svc.Verify.Format(Arg.IsNull()).Once();
            svc.Verify.Format(Arg.IsNotNull<string?>()).Exactly(2);
            svc.Verify.Format(Arg.IsNull<string?>()).Once();
            svc.Verify.Format(Arg<string?>.IsNotNull).Exactly(2);
            svc.Verify.Format(Arg<string?>.IsNull).Once();
        }

        [Fact]
        public void ArgIsExactAndPredicateFactories()
        {
            var svc = new Mock<IMatcherService>();
            svc.Score(Arg.Is(42)).Returns(420);
            svc.Score(Arg.Is<int>(n => n < 0)).Returns(-1);

            Assert.Equal(420, svc.Object.Score(42));
            Assert.Equal(-1, svc.Object.Score(-7));
            Assert.Equal(0, svc.Object.Score(10));

            svc.Verify.Score(Arg.Is(42)).Once();
            svc.Verify.Score(Arg.Is<int>(n => n < 0)).Once();
        }

        [Fact]
        public void StringMatchersRegexStartsWithEndsWithContains()
        {
            var svc = new Mock<IMatcherService>();
            svc.Format(Arg.Matches(@"^\d{3}-\d{4}$")).Returns("phone");
            svc.Format(Arg.Matches(new Regex("^ERR", RegexOptions.IgnoreCase))).Returns("error");
            svc.Format(Arg.StartsWith("pre-")).Returns("prefix");
            svc.Format(Arg.EndsWith(".json", StringComparison.OrdinalIgnoreCase)).Returns("json");
            svc.Format(Arg.Contains("secret")).Returns("redacted");
            svc.Format(Arg.Contains("TOKEN", StringComparison.OrdinalIgnoreCase)).Returns("token");

            Assert.Equal("phone", svc.Object.Format("555-1234"));
            Assert.Equal("error", svc.Object.Format("err: failed"));
            Assert.Equal("prefix", svc.Object.Format("pre-fix"));
            Assert.Equal("json", svc.Object.Format("DATA.JSON"));
            Assert.Equal("redacted", svc.Object.Format("my secret key"));
            Assert.Equal("token", svc.Object.Format("bearer token value"));
            Assert.Null(svc.Object.Format("plain"));
            Assert.Null(svc.Object.Format(null));
        }

        [Fact]
        public void TypeAndReferenceEqualityMatchers()
        {
            var svc = new Mock<IMatcherService>();
            var a = new string("same".ToCharArray());
            var b = new string("same".ToCharArray());

            svc.Describe(Arg.IsOfType<int>()).Returns("integer");
            svc.Describe(Arg<object?>.IsOfType<Guid>()).Returns("guid");
            svc.Describe(Arg.IsSameAs(a)).Returns("exact-instance");

            Assert.Equal("integer", svc.Object.Describe(42));
            Assert.Equal("guid", svc.Object.Describe(Guid.Empty));
            Assert.Equal("exact-instance", svc.Object.Describe(a));
            Assert.Null(svc.Object.Describe(b));
            Assert.Null(svc.Object.Describe(null));

            // Null matches null with IsSameAs / SameAs.
            svc.Describe(Arg<object?>.SameAs(null)).Returns("is-null");
            Assert.Equal("is-null", svc.Object.Describe(null));

            // Value types fall back to value equality.
            svc.Score(Arg.IsSameAs(7)).Returns(77);
            Assert.Equal(77, svc.Object.Score(7));
            Assert.Equal(0, svc.Object.Score(8));
        }

        [Fact]
        public void TypeMatcherOverlapValidation()
        {
            var svc = new Mock<IMatcherService>();

            // Incompatible sealed/unrelated types fail eagerly at setup time.
            Assert.Throws<ArgumentException>(() => svc.Score(Arg.IsOfType<string>()));
            Assert.Throws<ArgumentException>(() => svc.Format(Arg.IsOfType<int>()));

            // Compatible overlap cases succeed.
            Assert.True(TypeMatcher<object>.CanOverlap(typeof(object), typeof(string)));
            Assert.True(TypeMatcher<int?>.CanOverlap(typeof(int?), typeof(int)));
            Assert.True(TypeMatcher<IEnumerable<object>>.CanOverlap(typeof(string[]), typeof(IEnumerable<object>)));
            Assert.True(TypeMatcher<IDisposable>.CanOverlap(typeof(IDisposable), typeof(IComparable)));
            Assert.False(TypeMatcher<int>.CanOverlap(typeof(int), typeof(string)));
            Assert.False(TypeMatcher<int[]>.CanOverlap(typeof(int[]), typeof(IEnumerable<object>)));
        }

        [Fact]
        public void RangeSetAndNegationMatchers()
        {
            var svc = new Mock<IMatcherService>();
            svc.Score(Arg.IsInRange(1, 10)).Returns(100);
            svc.Score(Arg.IsIn(20, 30, 40)).Returns(200);
            svc.Score(Arg.Not(Arg.IsInRange(1, 50))).Returns(-1);

            Assert.Equal(100, svc.Object.Score(1));
            Assert.Equal(100, svc.Object.Score(10));
            Assert.Equal(200, svc.Object.Score(30));
            Assert.Equal(-1, svc.Object.Score(99));
            Assert.Equal(0, svc.Object.Score(25));

            svc.Verify.Score(Arg.IsNotIn(1, 10, 30)).Exactly(2);
            svc.Verify.Score(Arg<int>.In(1, 10, 30)).Exactly(3);
            svc.Verify.Score(Arg<int>.NotIn(1, 10, 30)).Exactly(2);
            svc.Verify.Score(Arg<int>.Not(Arg.IsInRange(1, 50))).Once();

            // Nullable set matching handles null entries.
            svc.ScoreNullable(Arg.IsIn<int?>(null, 5)).Returns(1);
            Assert.Equal(1, svc.Object.ScoreNullable(null));
            Assert.Equal(1, svc.Object.ScoreNullable(5));
            Assert.Equal(0, svc.Object.ScoreNullable(6));

            // Invalid range throws eagerly.
            Assert.Throws<ArgumentOutOfRangeException>(() => Arg.IsInRange(10, 1));
        }

        [Fact]
        public void CollectionMatchers()
        {
            var svc = new Mock<IMatcherService>();
            svc.Sum(Arg.IsEmpty()).Returns(0);
            svc.Sum(Arg.HasCount(2)).Returns(22);
            svc.Sum(Arg.Contains<IEnumerable<int>, int>(99)).Returns(999);
            svc.Sum(Arg.SequenceEquals(new[] { 1, 2, 3 })).Returns(6);

            Assert.Equal(0, svc.Object.Sum(Array.Empty<int>()));
            Assert.Equal(0, svc.Object.Sum(Yield()));
            Assert.Equal(22, svc.Object.Sum(new[] { 4, 5 }));
            Assert.Equal(22, svc.Object.Sum(Yield(4, 5)));
            Assert.Equal(999, svc.Object.Sum(new[] { 10, 99, 30 }));
            Assert.Equal(6, svc.Object.Sum(new List<int> { 1, 2, 3 }));
            Assert.Equal(6, svc.Object.Sum(Yield(1, 2, 3)));

            svc.Verify.Sum(Arg.IsEmpty<IEnumerable<int>>()).Exactly(2);
            svc.Verify.Sum(Arg.HasCount<IEnumerable<int>>(2)).Exactly(2);
            svc.Verify.Sum(Arg.SequenceEquals<IEnumerable<int>, int>(new[] { 1, 2, 3 })).Exactly(2);

            Assert.Throws<ArgumentOutOfRangeException>(() => Arg.HasCount(-1));

            static IEnumerable<int> Yield(params int[] values)
            {
                foreach (var value in values)
                    yield return value;
            }
        }

        [Fact]
        public void CustomMatcherViaArgMatches()
        {
            var svc = new Mock<IMatcherService>();
            svc.Score(Arg.Matches<int>(new InRangeMatcher<int>(5, 7))).Returns(55);

            Assert.Equal(55, svc.Object.Score(6));
            Assert.Equal(0, svc.Object.Score(4));
        }

        [Fact]
        public void DeferredArgumentCaptureOnlyRecordsFullMatches()
        {
            var svc = new Mock<IMatcherService>();
            var capturedTag = Arg.Capture<string>();
            var capturedValue = Arg.Capture<int>(n => n > 0);

            svc.Record(capturedTag, capturedValue);

            // Second argument fails matcher -> first argument must NOT be captured.
            svc.Object.Record("ignored", -5);
            Assert.False(capturedTag.HasValue);
            Assert.Equal(0, capturedTag.Count);
            Assert.Empty(capturedTag.Values);
            Assert.Null(capturedTag.Latest);

            svc.Object.Record("first", 10);
            svc.Object.Record("second", 20);

            Assert.True(capturedTag.HasValue);
            Assert.Equal(2, capturedTag.Count);
            Assert.Equal(new[] { "first", "second" }, capturedTag.Values);
            Assert.Equal("second", capturedTag.Latest);
            Assert.Equal(new[] { 10, 20 }, capturedValue.Values);
            Assert.Equal(20, capturedValue.Latest);

            // Works through Arg<T>.Values / Latest too.
            Arg<string> argView = capturedTag;
            Assert.Equal("second", argView.Latest);
            Assert.Equal(new[] { "first", "second" }, argView.Values);

            // Capturing with a wrapped matcher via Arg<T>.Capture.
            var ranged = Arg<int>.Capture(Arg.IsInRange(1, 10));
            svc.Score(ranged).Returns(1);
            svc.Object.Score(50);
            Assert.False(ranged.HasValue);
            svc.Object.Score(5);
            Assert.Equal(5, ranged.Latest);

            capturedTag.Clear();
            Assert.False(capturedTag.HasValue);
            Assert.Equal(0, capturedTag.Count);
        }

        [Fact]
        public void DeferredArgumentCaptureForParamsElements()
        {
            var svc = new Mock<IMatcherService>();
            var firstItem = Arg.Capture<string>();
            var secondItem = Arg.Capture(Arg.StartsWith("b"));

            svc.RecordParams(firstItem, secondItem);

            // Second params element fails -> first must NOT be captured.
            svc.Object.RecordParams("ignored", "nope");
            Assert.False(firstItem.HasValue);
            Assert.False(secondItem.HasValue);

            // Wrong arity fails -> nothing captured.
            svc.Object.RecordParams("only-one");
            Assert.False(firstItem.HasValue);

            // Full match captures both elements.
            svc.Object.RecordParams("alpha", "beta");
            Assert.Equal(new[] { "alpha" }, firstItem.Values);
            Assert.Equal(new[] { "beta" }, secondItem.Values);
        }

        [Fact]
        public void AnyArgsShortcutWorksForSetupAndVerification()
        {
            var calc = new Mock<ICalculator>();
            var calls = 0;
            calc.Store(Arg.AnyArgs()).Callback(() => calls++);

            calc.Object.Store("a", 1);
            calc.Object.Store("b", 2);

            Assert.Equal(2, calls);
            calc.Verify.Store(Arg.AnyArgs()).Exactly(2);

            var svc = new Mock<IMatcherService>();
            svc.Combine(Arg.AnyArgs()).Returns("combined");

            Assert.Equal("combined", svc.Object.Combine("x", 1, true));
            Assert.Equal("combined", svc.Object.Combine("y", 2, false));
            svc.Verify.Combine(Arg.AnyArgs()).Exactly(2);
        }

        [Fact]
        public void QueueBasedArgMatchersRemainFunctionalInLambdaSetups()
        {
            var svc = new Mock<IMatcherService>();
            Setup(() => svc.Object.Score(Arg.Any<int>())).Returns(1);
            Setup(() => svc.Object.Score(Arg.Any<int>(x => x > 10))).Returns(2);
            Setup(() => svc.Object.Format(Arg.Not<string?>("skip"))).Returns("matched");

            Assert.Equal(1, svc.Object.Score(5));
            Assert.Equal(2, svc.Object.Score(20));
            Assert.Equal("matched", svc.Object.Format("ok"));
            Assert.Null(svc.Object.Format("skip"));
        }
    }
}
