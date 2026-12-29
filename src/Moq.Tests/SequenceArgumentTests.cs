using System.Collections.Generic;
using Moq.Sdk;
using Xunit;
using static Moq.Syntax;

namespace Moq.Tests
{
    public interface ISequenceService
    {
        int Read(int[] values);
        int Sum(IEnumerable<int> values);
        int CountRows(int[][] rows);
    }

    public class SequenceArgumentTests
    {
        [Fact]
        public void TypedSetupsAndVerificationsMatchBySequence()
        {
            var mock = new Mock<ISequenceService>();
            mock.Read(new[] { 1, 2 }).Returns(3);
            mock.Sum(new List<int> { 1, 2 }).Returns(3);

            Assert.Equal(3, mock.Object.Read(new[] { 1, 2 }));
            Assert.Equal(0, mock.Object.Read(new[] { 2, 1 }));
            Assert.Equal(3, mock.Object.Sum(new[] { 1, 2 }));

            mock.Verify.Read(new[] { 1, 2 }).Once();
            mock.Verify.Read(Arg<int[]>.Not(new[] { 1, 2 })).Once();
            mock.Verify.Sum(Arg<IEnumerable<int>>.Equal(new List<int> { 1, 2 })).Once();
        }

        [Fact]
        public void LambdaSetupsAndVerificationsMatchNestedSequences()
        {
            var mock = new Mock<ISequenceService>();
            Setup(() => mock.Object.CountRows(new[] { new[] { 1, 2 } })).Returns(1);

            Assert.Equal(1, mock.Object.CountRows(new[] { new[] { 1, 2 } }));
            Assert.Equal(0, mock.Object.CountRows(new[] { new[] { 1 } }));

            Verify.Called(() => mock.Object.CountRows(new[] { new[] { 1, 2 } }), 1);
            Verify.NotCalled(() => mock.Object.CountRows(new[] { new[] { 2, 1 } }));
        }

        [Fact]
        public void SameAsStillRequiresTheOriginalArray()
        {
            var mock = new Mock<ISequenceService>();
            var original = new[] { 1, 2 };
            mock.Read(Arg.IsSameAs(original)).Returns(3);

            Assert.Equal(3, mock.Object.Read(original));
            Assert.Equal(0, mock.Object.Read(new[] { 1, 2 }));

            mock.Verify.Read(Arg<int[]>.SameAs(original)).Once();
            mock.Verify.Read(new[] { 1, 2 }).Exactly(2);
        }

        [Fact]
        public void EnumerableMocksAreNeverEnumerated()
        {
            var mock = new Mock<IEnumerable<int>>();
            var instance = mock.Object;
            var matcher = new ValueMatcher(typeof(IEnumerable<int>), instance);

            Assert.True(matcher.Matches(instance));
            Assert.False(matcher.Matches(new int[0]));
            Assert.False(new ValueMatcher(typeof(IEnumerable<int>), new int[0]).Matches(instance));
            Assert.DoesNotContain(mock.Sdk.Invocations, call => call.MethodBase.Name == "GetEnumerator");
        }
    }
}
