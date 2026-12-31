using System;
using System.Threading.Tasks;
using Moq;
using Moq.Sdk;
using Xunit;

public interface ISequenceLookup
{
    int Read(int key);
    Task<object> Load();
}

public class ThenSequenceTests
{
    [Fact]
    public async Task TrailingThenReturnsNullForTheTaskItself()
    {
        var mock = new Mock<ISequenceLookup>(MockBehavior.Strict);
        mock.Load().Returns(new object()).Then();

        Assert.NotNull(await mock.Object.Load());
        Assert.Null(mock.Object.Load());
        Assert.Null(mock.Object.Load());
    }

    [Fact]
    public void SequenceEndingsWorkAfterMaterializingMockSlim()
    {
        var mock = new Mock<ISequenceLookup>();
        mock.Read(1).Returns(10).Then().Returns(20).Loop();
        mock.Read(2).ReturnsMany(42).Throws<FormatException>();

        Assert.Equal(10, mock.Object.Read(1));
        Assert.Equal(20, mock.Object.Read(1));
        Assert.Equal(10, mock.Object.Read(1));
        Assert.Equal(42, mock.Object.Read(2));
        Assert.Throws<FormatException>(() => mock.Object.Read(2));
        Assert.Throws<FormatException>(() => mock.Object.Read(2));
        mock.Verify.Read(2).Exactly(3);
    }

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
        Assert.Equal(0, mock.Object.Read(1));
        mock.Verify.Read(1).Exactly(4);
    }
}
