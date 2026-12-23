using System;
using Moq.Sdk;
using Sample;
using Xunit;

namespace Moq.Tests
{
    public class WrapMockTests
    {
        [Fact]
        public void WrapForwardsUnconfiguredCallsAndPropertiesAndOverridesConfiguredSetups()
        {
            var real = new Calculator { Mode = CalculatorMode.Scientific };
            var wrapped = Mock.Wrap<ICalculator>(real);
            wrapped.Add(2, 2).Returns(5);

            // Configured setup overrides the wrapped instance.
            Assert.Equal(5, wrapped.Object.Add(2, 2));
            // Unconfigured calls and properties forward to the wrapped instance.
            Assert.Equal(7, wrapped.Object.Add(3, 4));
            Assert.Equal(CalculatorMode.Scientific, wrapped.Object.Mode);

            wrapped.Object.Mode = CalculatorMode.Standard;
            Assert.Equal(CalculatorMode.Standard, real.Mode);
            Assert.Equal(CalculatorMode.Standard, wrapped.Object.Mode);

            wrapped.Object.Store("k", 99);
            Assert.Equal(99, real.Recall("k"));
            Assert.Equal(99, wrapped.Object.Recall("k"));
            Assert.Equal(99, wrapped.Object["k"]);

            // All calls (both overridden and forwarded) are recorded for verification.
            wrapped.Verify.Add(2, 2).Once();
            wrapped.Verify.Add(3, 4).Once();
            wrapped.Verify.Store("k", 99).Once();
            wrapped.Verify.Recall("k").Once();
        }

        [Fact]
        public void WrapRejectsNullTarget()
        {
            Assert.Throws<ArgumentNullException>(() => Mock.Wrap<ICalculator>(null!));
            Assert.Throws<ArgumentNullException>(() => Mock.Wrap<ICalculator>(MockBehavior.Strict, null!));
        }

        [Fact]
        public void SetTargetSwapsDetachesAndReattachesTarget()
        {
            var first = new OffsetCalculator(10);
            var second = new OffsetCalculator(100);
            var wrapped = Mock.Wrap<ICalculator>(first);

            Assert.Same(first, wrapped.GetTarget());
            Assert.Equal(15, wrapped.Object.Add(2, 3));

            wrapped.SetTarget(second);
            Assert.Same(second, wrapped.GetTarget());
            Assert.Equal(105, wrapped.Object.Add(2, 3));

            wrapped.SetTarget(null);
            Assert.Null(wrapped.GetTarget());
            Assert.Equal(0, wrapped.Object.Add(2, 3));

            wrapped.SetTarget(first);
            Assert.Same(first, wrapped.GetTarget());
            Assert.Equal(15, wrapped.Object.Add(2, 3));
        }

        [Fact]
        public void SetTargetAttachesTargetToPlainMock()
        {
            var real = new OffsetCalculator(50);
            var mock = new Mock<ICalculator>();
            mock.Add(1, 1).Returns(999);

            Assert.Null(mock.GetTarget());
            Assert.Equal(0, mock.Object.Add(2, 3));

            mock.SetTarget(real);
            Assert.Same(real, mock.GetTarget());
            Assert.Equal(999, mock.Object.Add(1, 1));
            Assert.Equal(55, mock.Object.Add(2, 3));

            mock.SetTarget(null);
            Assert.Null(mock.GetTarget());
            Assert.Equal(999, mock.Object.Add(1, 1));
            Assert.Equal(0, mock.Object.Add(2, 3));

            mock.Verify.Add(2, 3).Exactly(3);
        }

        [Fact]
        public void StrictWrapThrowsOnUnconfiguredCallsAndPermitsConfiguredSetups()
        {
            var real = new Calculator();
            var strict = Mock.Wrap<ICalculator>(MockBehavior.Strict, real);
            strict.Add(1, 1).Returns(2);

            Assert.Same(real, strict.GetTarget());
            Assert.Equal(2, strict.Object.Add(1, 1));
            Assert.Throws<StrictMockException>(() => strict.Object.Add(2, 3));
            Assert.Throws<StrictMockException>(() => strict.Object.TurnOn());
        }

        [Fact]
        public void StaticSetTargetAndGetTargetHelpersWorkAndDoNotShadowContractMembers()
        {
            var first = new TargetHolder("first");
            var second = new TargetHolder("second");
            var mock = new Mock<ITargetHolder>();

            Assert.Null(Mock.GetTarget(mock));

            // Concrete generated setup extension wins over generic IMock<T> extension method.
            mock.GetTarget().Returns("override");
            Assert.Equal("override", mock.Object.GetTarget());

            Mock.SetTarget(mock, first);
            Assert.Same(first, Mock.GetTarget(mock));
            Assert.Equal("first", mock.Object.Label);
            Assert.Equal("override", mock.Object.GetTarget());

            Mock.SetTarget(mock, second);
            Assert.Same(second, Mock.GetTarget(mock));
            Assert.Equal("second", mock.Object.Label);

            Mock.SetTarget(mock, null);
            Assert.Null(Mock.GetTarget(mock));
            Assert.Null(mock.Object.Label);
        }

        [Fact]
        public void WrapConcreteClassForwardsVirtualMembers()
        {
            var real = new Calculator();
            var wrapped = Mock.Wrap(real);
            wrapped.Add(1, 2).Returns(42);

            Assert.Equal(42, wrapped.Object.Add(1, 2));
            Assert.Equal(7, wrapped.Object.Add(3, 4));
            wrapped.Object.TurnOn();
            Assert.True(real.TurnOnCalled);
            wrapped.Verify.TurnOn().Once();
        }

        sealed class OffsetCalculator(int offset) : Calculator
        {
            public override int Add(int x, int y) => x + y + offset;
        }

        public interface ITargetHolder
        {
            string Label { get; }

            string GetTarget();

            void SetTarget(string value);
        }

        sealed class TargetHolder(string label) : ITargetHolder
        {
            public string Label { get; private set; } = label;

            public string GetTarget() => Label;

            public void SetTarget(string value) => Label = value;
        }
    }
}
