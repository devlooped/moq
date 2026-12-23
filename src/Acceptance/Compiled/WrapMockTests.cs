using System;
using Moq;
using Moq.Sdk;
using Sample;
using Xunit;

/// <summary>
/// Exercises <see cref="Mock.Wrap{T}(T, object[])"/> and <see cref="MockTargetExtensions.SetTarget{T}"/>
/// with compile-time generated proxies.
/// </summary>
public class WrapMockTests
{
    [Fact]
    public void WrapCompiledProxyForwardsAndOverrides()
    {
        var real = new OffsetCalculator(10);
        var wrapped = Mock.Wrap<ICalculator>(real);

        Assert.StartsWith(MockNaming.DefaultRootNamespace, wrapped.Object.GetType().Namespace, StringComparison.Ordinal);
        Assert.Same(real, wrapped.GetTarget());

        wrapped.Add(2, 2).Returns(5);

        Assert.Equal(5, wrapped.Object.Add(2, 2));
        Assert.Equal(17, wrapped.Object.Add(3, 4));

        wrapped.Object.Mode = CalculatorMode.Scientific;
        Assert.Equal(CalculatorMode.Scientific, real.Mode);
        Assert.Equal(CalculatorMode.Scientific, wrapped.Object.Mode);

        wrapped.Verify.Add(2, 2).Once();
        wrapped.Verify.Add(3, 4).Once();

        var other = new OffsetCalculator(100);
        wrapped.SetTarget(other);
        Assert.Same(other, wrapped.GetTarget());
        Assert.Equal(107, wrapped.Object.Add(3, 4));

        wrapped.SetTarget(null);
        Assert.Null(wrapped.GetTarget());
        Assert.Equal(0, wrapped.Object.Add(3, 4));
    }

    [Fact]
    public void SetTargetAttachesToCompactCompiledMock()
    {
        var real = new OffsetCalculator(20);
        var mock = new Mock<ICalculator>();

        Assert.Null(mock.GetTarget());

        mock.Add(1, 2).Returns(99);
        Assert.Equal(99, mock.Object.Add(1, 2));
        Assert.Equal(0, mock.Object.Add(3, 4));

        mock.SetTarget(real);
        Assert.Same(real, mock.GetTarget());
        Assert.Equal(99, mock.Object.Add(1, 2));
        Assert.Equal(27, mock.Object.Add(3, 4));

        Mock.SetTarget(mock, null);
        Assert.Null(Mock.GetTarget(mock));
        Assert.Equal(0, mock.Object.Add(3, 4));
    }

    [Fact]
    public void StrictCompiledWrapThrowsOnUnconfiguredCalls()
    {
        var real = new Calculator();
        var strict = Mock.Wrap<ICalculator>(MockBehavior.Strict, real);
        strict.Add(1, 1).Returns(2);

        Assert.Equal(2, strict.Object.Add(1, 1));
        Assert.Throws<StrictMockException>(() => strict.Object.Add(2, 3));
    }

    sealed class OffsetCalculator(int offset) : Calculator
    {
        public override int Add(int x, int y) => x + y + offset;
    }
}
