using System;
using Moq;
using Moq.Sdk;
using Sample;
using Xunit;

public class CompiledCtorService
{
    public CompiledCtorService(string tag, int level)
    {
        Tag = tag;
        Level = level;
    }

    public string Tag { get; }

    public int Level { get; }

    public virtual string Format() => $"{Tag}-{Level}";
}

public class TypeMockExtensionTests
{
    [Fact]
    public void TypeMockUsesCompiledProxyAndSupportsSetups()
    {
        var calc = ICalculator.Mock();

        Assert.StartsWith(MockNaming.DefaultRootNamespace, calc.Object.GetType().Namespace, StringComparison.Ordinal);
        calc.Add(2, 3).Returns(5);

        Assert.Equal(5, calc.Object.Add(2, 3));
        calc.Verify.Add(2, 3).Once();
    }

    [Fact]
    public void TypeMockSupportsStrictBehaviorWithCompiledProxy()
    {
        var strict = ICalculator.Mock(MockBehavior.Strict);

        Assert.Equal(MockBehavior.Strict, strict.Behavior);
        strict.Add(1, 2).Returns(3);

        Assert.Equal(3, strict.Object.Add(1, 2));
        Assert.Throws<StrictMockException>(() => strict.Object.TurnOn());
    }

    [Fact]
    public void TypeMockPassesClassConstructorArgumentsWithCompiledProxy()
    {
        var service = CompiledCtorService.Mock("prod", 3);

        Assert.StartsWith(MockNaming.DefaultRootNamespace, service.Object.GetType().Namespace, StringComparison.Ordinal);
        Assert.Equal("prod", service.Object.Tag);
        Assert.Equal(3, service.Object.Level);

        service.Format().Returns("custom");
        Assert.Equal("custom", service.Object.Format());
        service.Verify.Format().Once();
    }

    [Fact]
    public void TypeMockSupportsRecursiveChainsWithCompiledProxies()
    {
        var calc = ICalculator.Mock();
        calc.Memory.Recall().Returns(42);

        Assert.Equal(42, calc.Object.Memory.Recall());
        calc.Verify.Memory.Recall().Once();

        var inline = ICalculator.Mock().Memory.Recall().Returns(7);
        Assert.NotNull(inline);
    }
}
