using System;
using Moq;
using Moq.Sdk;
using Xunit;

public interface ICompiledVoidService
{
    void Ping();
    void Reset();
}

public class VoidReturnsTests
{
    [Fact]
    public void CompiledStrictMockVoidReturnsSucceeds()
    {
        var mock = new Mock<ICompiledVoidService>(MockBehavior.Strict);

        mock.Ping().Returns();

        mock.Object.Ping();
        Assert.Throws<StrictMockException>(() => mock.Object.Reset());
        mock.Verify.Ping().Once();
    }

    [Fact]
    public void CompiledStrictMockVoidReturnsThenThrows()
    {
        var mock = new Mock<ICompiledVoidService>(MockBehavior.Strict);

        mock.Ping()
            .Returns()
            .Then()
            .Throws<InvalidOperationException>();

        mock.Object.Ping();
        Assert.Throws<InvalidOperationException>(() => mock.Object.Ping());
        Assert.Throws<InvalidOperationException>(() => mock.Object.Ping());
        mock.Verify.Ping().Exactly(3);
    }
}
