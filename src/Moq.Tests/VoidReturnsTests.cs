using System;
using System.Collections.Generic;
using Moq.Sdk;
using Sample;
using Xunit;
using static Moq.Syntax;

namespace Moq.Tests
{
    public interface IVoidReturnsService
    {
        void Notify();
        void Log(string message);
    }

    public class VoidReturnsTests
    {
        [Fact]
        public void StrictMockVoidConfiguredWithReturnsSucceedsWhileUnconfiguredThrows()
        {
            var mock = new Mock<IVoidReturnsService>(MockBehavior.Strict);

            mock.Notify().Returns();

            mock.Object.Notify();
            Assert.Throws<StrictMockException>(() => mock.Object.Log("unconfigured"));
        }

        [Fact]
        public void VoidCallbackReturnsThenThrowsInStrictMode()
        {
            var mock = new Mock<IVoidReturnsService>(MockBehavior.Strict);
            var log = new List<string>();

            mock.Notify()
                .Callback(() => log.Add("step1"))
                .Returns()
                .Then()
                .Throws<InvalidOperationException>();

            mock.Object.Notify();
            Assert.Equal(new[] { "step1" }, log);

            Assert.Throws<InvalidOperationException>(() => mock.Object.Notify());
            Assert.Throws<InvalidOperationException>(() => mock.Object.Notify());
            Assert.Equal(new[] { "step1" }, log);
        }

        [Fact]
        public void VoidThrowsThenReturnsInStrictMode()
        {
            var mock = new Mock<IVoidReturnsService>(MockBehavior.Strict);
            var calls = 0;

            mock.Notify()
                .Throws(new InvalidOperationException("first fails"))
                .Then()
                .Callback(() => calls++)
                .Returns();

            var ex = Assert.Throws<InvalidOperationException>(() => mock.Object.Notify());
            Assert.Equal("first fails", ex.Message);
            Assert.Equal(0, calls);

            mock.Object.Notify();
            mock.Object.Notify();
            Assert.Equal(2, calls);
        }

        [Fact]
        public void ReplacingThrowsWithReturnsRestoresNoOpCompletion()
        {
            var mock = new Mock<IVoidReturnsService>(MockBehavior.Strict);

            var setup = mock.Notify();
            setup.Throws<InvalidOperationException>();
            setup.Returns();

            mock.Object.Notify();

            mock.Log("x")
                .Throws(new InvalidOperationException())
                .Returns();

            mock.Object.Log("x");

            // Sequenced step replacement: Throws -> Returns and Returns -> Throws.
            mock.Log("seq")
                .Returns()
                .Throws(new InvalidOperationException("replaced"))
                .Then()
                .Throws(new InvalidOperationException("replaced-step"))
                .Returns();

            Assert.Throws<InvalidOperationException>(() => mock.Object.Log("seq"));
            mock.Object.Log("seq");
            mock.Object.Log("seq");
        }

        [Fact]
        public void LambdaSyntaxSetupWithVoidReturns()
        {
            var mock = new Mock<ICalculator>(MockBehavior.Strict);

            Setup(() => mock.Object.TurnOn()).Returns();

            mock.Object.TurnOn();
            Assert.Throws<StrictMockException>(() => mock.Object.Clear("a"));
        }

        [Fact]
        public void ThrowsArgumentNullExceptionWhenSetupIsNull()
        {
            ISetup<Action> setup = null!;

            Assert.Throws<ArgumentNullException>("setup", () => setup.Returns());
        }
    }
}
