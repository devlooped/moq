using System;
using Moq;
using Moq.Sdk;
using Xunit;

public interface ISequenceLookup
{
    int Read(int key);
}

public class ThenSequenceTests
{
    [Fact]
    public void MockSlimSingleArgValueMethodMaterializesOnThenChain()
    {
        var mock = new Mock<ISequenceLookup>();
        Assert.NotNull(Assert.IsAssignableFrom<IMockSlim>(mock.Object).Slim);

        mock.Read(1)
            .Returns(10)
            .Then()
            .Returns(20)
            .Then()
            .Throws<InvalidOperationException>();

        Assert.Equal(10, mock.Object.Read(1));
        Assert.Equal(20, mock.Object.Read(1));
        Assert.Throws<InvalidOperationException>(() => mock.Object.Read(1));
        Assert.Throws<InvalidOperationException>(() => mock.Object.Read(1));
        mock.Verify.Read(1).Exactly(4);
    }
}
