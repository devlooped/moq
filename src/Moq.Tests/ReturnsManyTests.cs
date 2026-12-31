using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Sample;
using Xunit;
using static Moq.Syntax;

namespace Moq.Tests
{
    public interface IReturnsManyService
    {
        int Next(int key);
        string Label();
        Task<int> ComputeAsync(int value);
        ValueTask<string> FetchAsync(string key);
        Task<object> FindAsync(int key);
        ValueTask<object> LookupAsync(int key);
    }

    public class ReturnsManyTests
    {
        [Fact]
        public void SyncParamsReturnsSequentiallyAndRepeatsLast()
        {
            var mock = new Mock<IReturnsManyService>();

            mock.Next(1).ReturnsMany(10, 20, 30);

            Assert.Equal(10, mock.Object.Next(1));
            Assert.Equal(20, mock.Object.Next(1));
            Assert.Equal(30, mock.Object.Next(1));
            Assert.Equal(30, mock.Object.Next(1));
        }

        [Fact]
        public void SyncEnumerableReturnsSequentiallyAndRepeatsLast()
        {
            var mock = new Mock<IReturnsManyService>();
            IEnumerable<string> values = new List<string> { "first", "second" };

            mock.Label().ReturnsMany(values);

            Assert.Equal("first", mock.Object.Label());
            Assert.Equal("second", mock.Object.Label());
            Assert.Equal("second", mock.Object.Label());
        }

        [Fact]
        public void SingleElementArrayAndSequenceRepeatValue()
        {
            var mock = new Mock<IReturnsManyService>();

            mock.Next(1).ReturnsMany(42);
            mock.Label().ReturnsMany(Enumerable.Repeat("only", 1));

            Assert.Equal(42, mock.Object.Next(1));
            Assert.Equal(42, mock.Object.Next(1));
            Assert.Equal("only", mock.Object.Label());
            Assert.Equal("only", mock.Object.Label());
        }

        [Fact]
        public async Task AsyncTaskParamsAndEnumerableRepeatLast()
        {
            var mock = new Mock<IReturnsManyService>();

            mock.ComputeAsync(1).ReturnsMany(1, 2);
            mock.ComputeAsync(2).ReturnsMany(Enumerable.Range(10, 2));

            Assert.Equal(1, await mock.Object.ComputeAsync(1));
            Assert.Equal(2, await mock.Object.ComputeAsync(1));
            Assert.Equal(2, await mock.Object.ComputeAsync(1));

            Assert.Equal(10, await mock.Object.ComputeAsync(2));
            Assert.Equal(11, await mock.Object.ComputeAsync(2));
            Assert.Equal(11, await mock.Object.ComputeAsync(2));
        }

        [Fact]
        public async Task AsyncValueTaskParamsAndEnumerableRepeatLast()
        {
            var mock = new Mock<IReturnsManyService>();
            IEnumerable<string> sequence = new[] { "x", "y" }.AsEnumerable();

            mock.FetchAsync("a").ReturnsMany("one", "two");
            mock.FetchAsync("b").ReturnsMany(sequence);

            Assert.Equal("one", await mock.Object.FetchAsync("a"));
            Assert.Equal("two", await mock.Object.FetchAsync("a"));
            Assert.Equal("two", await mock.Object.FetchAsync("a"));

            Assert.Equal("x", await mock.Object.FetchAsync("b"));
            Assert.Equal("y", await mock.Object.FetchAsync("b"));
            Assert.Equal("y", await mock.Object.FetchAsync("b"));
        }

        [Fact]
        public void ExplicitTasksKeepTheirIdentityAndRepeatLast()
        {
            var mock = new Mock<IReturnsManyService>();
            var first = Task.FromResult(new object());
            var last = Task.FromResult(new object());

            var tasks = new[] { first, last };
            mock.FindAsync(1).ReturnsMany(first, last);
            mock.FindAsync(2).ReturnsMany(tasks);
            mock.FindAsync(3).ReturnsMany(tasks.AsEnumerable());

            foreach (var key in new[] { 1, 2, 3 })
            {
                Assert.Same(first, mock.Object.FindAsync(key));
                Assert.Same(last, mock.Object.FindAsync(key));
                Assert.Same(last, mock.Object.FindAsync(key));
            }
        }

        [Fact]
        public async Task ExplicitValueTasksYieldTheirResults()
        {
            var mock = new Mock<IReturnsManyService>();
            var first = new object();
            var last = new object();

            mock.LookupAsync(1).ReturnsMany(new ValueTask<object>(first), new ValueTask<object>(last));

            Assert.Same(first, await mock.Object.LookupAsync(1));
            Assert.Same(last, await mock.Object.LookupAsync(1));
        }

        [Fact]
        public async Task AsyncSequencesWrapObjectResults()
        {
            var mock = new Mock<IReturnsManyService>();
            var first = new object();
            object last = Task.FromResult(first);

            mock.FindAsync(1).ReturnsMany(first, last);
            mock.LookupAsync(1).ReturnsMany(new[] { first, last }.AsEnumerable());

            Assert.Same(first, await mock.Object.FindAsync(1));
            Assert.Same(last, await mock.Object.FindAsync(1));
            Assert.Same(first, await mock.Object.LookupAsync(1));
            Assert.Same(last, await mock.Object.LookupAsync(1));
        }

        [Fact]
        public void ComposesWithThenChain()
        {
            var mock = new Mock<IReturnsManyService>();

            mock.Next(1)
                .ReturnsMany(1, 2)
                .Then()
                .Throws<InvalidOperationException>();

            Assert.Equal(1, mock.Object.Next(1));
            Assert.Equal(2, mock.Object.Next(1));
            Assert.Throws<InvalidOperationException>(() => mock.Object.Next(1));
            Assert.Throws<InvalidOperationException>(() => mock.Object.Next(1));
        }

        [Fact]
        public void LambdaSyntaxReturnsMany()
        {
            var calc = new Mock<ICalculator>();

            Setup(() => calc.Object.Add(1, 2)).ReturnsMany(10, 20);

            Assert.Equal(10, calc.Object.Add(1, 2));
            Assert.Equal(20, calc.Object.Add(1, 2));
            Assert.Equal(20, calc.Object.Add(1, 2));
        }

        [Fact]
        public void ValidatesNullSetupNullValuesAndEmptyValues()
        {
            var mock = new Mock<IReturnsManyService>();

            ISetup<Func<int, int>, int> nullSync = null!;
            ISetup<Func<int, Task<int>>, Task<int>> nullTask = null!;
            ISetup<Func<string, ValueTask<string>>, ValueTask<string>> nullValueTask = null!;

            Assert.Throws<ArgumentNullException>("setup", () => nullSync.ReturnsMany(1, 2));
            Assert.Throws<ArgumentNullException>("setup", () => nullSync.ReturnsMany(Enumerable.Range(1, 2)));
            Assert.Throws<ArgumentNullException>("setup", () => nullTask.ReturnsMany(1, 2));
            Assert.Throws<ArgumentNullException>("setup", () => nullTask.ReturnsMany(Enumerable.Range(1, 2)));
            Assert.Throws<ArgumentNullException>("setup", () => nullValueTask.ReturnsMany("a", "b"));
            Assert.Throws<ArgumentNullException>("setup", () => nullValueTask.ReturnsMany(new List<string> { "a" }));

            Assert.Throws<ArgumentNullException>("values", () => mock.Next(1).ReturnsMany((int[])null!));
            Assert.Throws<ArgumentNullException>("values", () => mock.Next(1).ReturnsMany((IEnumerable<int>)null!));
            Assert.Throws<ArgumentNullException>("values", () => mock.ComputeAsync(1).ReturnsMany((int[])null!));
            Assert.Throws<ArgumentNullException>("values", () => mock.ComputeAsync(1).ReturnsMany((IEnumerable<int>)null!));
            Assert.Throws<ArgumentNullException>("values", () => mock.FetchAsync("a").ReturnsMany((string[])null!));
            Assert.Throws<ArgumentNullException>("values", () => mock.FetchAsync("a").ReturnsMany((IEnumerable<string>)null!));

            Assert.Throws<ArgumentException>("values", () => mock.Next(1).ReturnsMany(Array.Empty<int>()));
            Assert.Throws<ArgumentException>("values", () => mock.Next(1).ReturnsMany(Enumerable.Empty<int>()));
            Assert.Throws<ArgumentException>("values", () => mock.ComputeAsync(1).ReturnsMany(Array.Empty<int>()));
            Assert.Throws<ArgumentException>("values", () => mock.ComputeAsync(1).ReturnsMany(Enumerable.Empty<int>()));
            Assert.Throws<ArgumentException>("values", () => mock.FetchAsync("a").ReturnsMany(Array.Empty<string>()));
            Assert.Throws<ArgumentException>("values", () => mock.FetchAsync("a").ReturnsMany(Enumerable.Empty<string>()));
        }
    }
}
