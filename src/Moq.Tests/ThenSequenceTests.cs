using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Sample;
using Stunts;
using Xunit;
using static Moq.Syntax;

namespace Moq.Tests
{
    public interface IThenService
    {
        int Score(int value);
        void Notify();
        Task<int> ComputeAsync(int value);
        ValueTask<string> FetchAsync(string key);
        bool TryCompute(ref int x, out string? label);
    }

    public class ThenSequenceTests
    {
        delegate bool TryComputeDelegate(ref int x, out string? label);

        [Fact]
        public void SyncReturnsAndThrowsExhaustAfterFinalStep()
        {
            var mock = new Mock<IThenService>();
            mock.DefaultValue.Register(() => 99);

            mock.Score(1)
                .Returns(10)
                .Then()
                .Returns(20)
                .Then()
                .Throws<InvalidOperationException>();

            Assert.Equal(10, mock.Object.Score(1));
            Assert.Equal(20, mock.Object.Score(1));
            Assert.Throws<InvalidOperationException>(() => mock.Object.Score(1));
            Assert.Equal(0, mock.Object.Score(1));
            Assert.Equal(0, mock.Object.Score(1));
            Assert.Equal(99, mock.Object.Score(2));
        }

        [Fact]
        public void LoopRestartsTheWholeSequenceIncludingCallbacksAndThrows()
        {
            var mock = new Mock<IThenService>();
            var calls = 0;
            mock.Score(1).Returns(() => ++calls).Then().Throws<FormatException>().Loop();
            mock.Notify().Returns().Then().Callback(() => calls++).Then().Loop();

            for (var i = 0; i < 3; i++)
            {
                Assert.Equal(2 * i + 1, mock.Object.Score(1));
                Assert.Throws<FormatException>(() => mock.Object.Score(1));
                mock.Object.Notify();
                Assert.Equal(2 * i + 1, calls);
                mock.Object.Notify();
                Assert.Equal(2 * i + 2, calls);
            }
        }

        [Fact]
        public async Task ThrowsPastTheLastValueOnEverySubsequentCall()
        {
            var mock = new Mock<IThenService>();
            mock.Score(1).Returns(1).Then().Returns(2).Throws();
            mock.ComputeAsync(1).Returns(42).Then().Throws();
            mock.Notify().Returns().Throws();

            Assert.Equal(1, mock.Object.Score(1));
            Assert.Equal(2, mock.Object.Score(1));
            Assert.Equal(42, await mock.Object.ComputeAsync(1));
            mock.Object.Notify();
            for (var i = 0; i < 2; i++)
            {
                Assert.Throws<InvalidOperationException>(() => mock.Object.Score(1));
                var task = mock.Object.ComputeAsync(1);
                await Assert.ThrowsAsync<InvalidOperationException>(() => task);
                Assert.Throws<InvalidOperationException>(() => mock.Object.Notify());
            }
        }

        [Fact]
        public void ExhaustionPreservesTheExceptionInstanceOrCreatesTheRequestedType()
        {
            var mock = new Mock<IThenService>();
            var error = new FormatException("no more scores");
            mock.Score(1).Returns(10).Then().Returns(20).Throws(error);
            mock.Notify().Returns().Then().Returns().Throws<NotSupportedException>();

            Assert.Equal(10, mock.Object.Score(1));
            Assert.Equal(20, mock.Object.Score(1));
            Assert.Same(error, Assert.Throws<FormatException>(() => mock.Object.Score(1)));
            Assert.Same(error, Assert.Throws<FormatException>(() => mock.Object.Score(1)));
            mock.Object.Notify();
            mock.Object.Notify();
            var first = Assert.Throws<NotSupportedException>(() => mock.Object.Notify());
            Assert.NotSame(first, Assert.Throws<NotSupportedException>(() => mock.Object.Notify()));
        }

        [Fact]
        public void ExhaustionFactoriesRunOnlyForExtraCallsAndReceiveTheirArguments()
        {
            var mock = new Mock<IThenService>();
            var count = 0;
            mock.Notify().Returns().Then().Returns().Throws(() => new FormatException($"extra {++count}"));
            mock.Score(Arg<int>.Any).ReturnsMany(1, 2).Throws(value => new FormatException($"score {value}"));

            mock.Object.Notify();
            mock.Object.Notify();
            Assert.Equal(0, count);
            Assert.Equal("extra 1", Assert.Throws<FormatException>(() => mock.Object.Notify()).Message);
            Assert.Equal("extra 2", Assert.Throws<FormatException>(() => mock.Object.Notify()).Message);
            Assert.Equal(1, mock.Object.Score(3));
            Assert.Equal(2, mock.Object.Score(4));
            Assert.Equal("score 5", Assert.Throws<FormatException>(() => mock.Object.Score(5)).Message);
            Assert.Equal("score 6", Assert.Throws<FormatException>(() => mock.Object.Score(6)).Message);
        }

        [Fact]
        public async Task ExhaustionFaultsTasksWithTheConfiguredException()
        {
            var mock = new Mock<IThenService>();
            var error = new FormatException();
            mock.ComputeAsync(1).ReturnsMany(42).Throws(error);
            mock.FetchAsync(Arg<string>.Any).Returns("a").Then().Returns("b").Throws(key => new FormatException(key));

            Assert.Equal(42, await mock.Object.ComputeAsync(1));
            var task = mock.Object.ComputeAsync(1);
            Assert.Same(error, await Assert.ThrowsAsync<FormatException>(() => task));
            Assert.Equal("a", await mock.Object.FetchAsync("first"));
            Assert.Equal("b", await mock.Object.FetchAsync("second"));
            var extra = mock.Object.FetchAsync("missing");
            Assert.Equal("missing", (await Assert.ThrowsAsync<FormatException>(() => extra.AsTask())).Message);
        }

        [Fact]
        public void StepScopedCallbacksRunOnlyOnTheirOwnStep()
        {
            var mock = new Mock<IThenService>();
            var log = new List<string>();

            mock.Score(1)
                .Callback(() => log.Add("step1"))
                .Returns(10)
                .Then()
                .Callback(() => log.Add("step2"))
                .Returns(20)
                .Then()
                .Callback(v => log.Add($"step3:{v}"))
                .Returns(30);

            Assert.Equal(10, mock.Object.Score(1));
            Assert.Equal(new[] { "step1" }, log);

            Assert.Equal(20, mock.Object.Score(1));
            Assert.Equal(new[] { "step1", "step2" }, log);

            Assert.Equal(30, mock.Object.Score(1));
            Assert.Equal(new[] { "step1", "step2", "step3:1" }, log);

            Assert.Equal(0, mock.Object.Score(1));
            Assert.Equal(new[] { "step1", "step2", "step3:1" }, log);
        }

        [Fact]
        public async Task AsyncTaskAndValueTaskChains()
        {
            var mock = new Mock<IThenService>();

            mock.ComputeAsync(Arg<int>.Any)
                .Returns(1)
                .Then()
                .Returns(2)
                .Then()
                .Throws(new InvalidOperationException("task failed"));

            mock.FetchAsync(Arg<string>.Any)
                .Returns("first")
                .Then()
                .Returns("second")
                .Then()
                .Throws(new InvalidOperationException("valuetask failed"));

            Assert.Equal(1, await mock.Object.ComputeAsync(0));
            Assert.Equal(2, await mock.Object.ComputeAsync(0));
            var taskEx = await Assert.ThrowsAsync<InvalidOperationException>(() => mock.Object.ComputeAsync(0));
            Assert.Equal("task failed", taskEx.Message);
            Assert.Null(mock.Object.ComputeAsync(0));

            Assert.Equal("first", await mock.Object.FetchAsync("k"));
            Assert.Equal("second", await mock.Object.FetchAsync("k"));
            var vtEx = await Assert.ThrowsAsync<InvalidOperationException>(() => mock.Object.FetchAsync("k").AsTask());
            Assert.Equal("valuetask failed", vtEx.Message);
            Assert.Null(await mock.Object.FetchAsync("k"));
        }

        [Fact]
        public void VoidCallbackThenThrows()
        {
            var mock = new Mock<IThenService>(MockBehavior.Strict);
            var calls = 0;

            mock.Notify()
                .Callback(() => calls++)
                .Then()
                .Throws<InvalidOperationException>();

            mock.Object.Notify();
            Assert.Equal(1, calls);

            Assert.Throws<InvalidOperationException>(() => mock.Object.Notify());
            mock.Object.Notify();
            Assert.Equal(1, calls);
        }

        [Fact]
        public void SetupRefThenChainPropagatesRefOutPerStep()
        {
            var mock = new Mock<IThenService>();

            SetupRef<TryComputeDelegate>(mock.Object.TryCompute)
                .Returns((ref int x, out string? label) =>
                {
                    x += 1;
                    label = "first";
                    return true;
                })
                .Then()
                .Returns((ref int x, out string? label) =>
                {
                    x += 10;
                    label = "second";
                    return false;
                });

            var x1 = 5;
            Assert.True(mock.Object.TryCompute(ref x1, out var label1));
            Assert.Equal(6, x1);
            Assert.Equal("first", label1);

            var x2 = 5;
            Assert.False(mock.Object.TryCompute(ref x2, out var label2));
            Assert.Equal(15, x2);
            Assert.Equal("second", label2);

            var x3 = 5;
            Assert.False(mock.Object.TryCompute(ref x3, out var label3));
            Assert.Equal(5, x3);
            Assert.Null(label3);
        }

        [Fact]
        public void LambdaSyntaxSetupThenChain()
        {
            var calc = new Mock<ICalculator>();

            Setup(() => calc.Object.Add(2, 3))
                .Returns(1)
                .Then()
                .Returns(2)
                .Then()
                .Returns(args => args.Get<int>(0) + args.Get<int>(1));

            Assert.Equal(1, calc.Object.Add(2, 3));
            Assert.Equal(2, calc.Object.Add(2, 3));
            Assert.Equal(5, calc.Object.Add(2, 3));
            Assert.Equal(0, calc.Object.Add(2, 3));
        }

        [Fact]
        public void ThrowsArgumentNullExceptionWhenSetupIsNull()
        {
            ISetup<Func<int>, int> typedReturn = null!;
            ISetupRef<TryComputeDelegate> setupRef = null!;
            ISetup<Action> typedVoid = null!;
            ISetup untyped = null!;

            Assert.Throws<ArgumentNullException>("setup", () => typedReturn.Then());
            Assert.Throws<ArgumentNullException>("setup", () => setupRef.Then());
            Assert.Throws<ArgumentNullException>("setup", () => typedVoid.Then());
            Assert.Throws<ArgumentNullException>("setup", () => untyped.Then());
            Assert.Throws<ArgumentNullException>("setup", () => untyped.Throws());
            Assert.Throws<ArgumentNullException>("setup", () => untyped.Loop());
        }
    }
}
