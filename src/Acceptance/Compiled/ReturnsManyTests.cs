using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Moq;
using Moq.Sdk;
using Xunit;

public interface IReturnsManyLookup
{
    int Read(int key);
    Task<int> ReadAsync(int key);
    ValueTask<string> LabelAsync(string key);
}

public class ReturnsManyTests
{
    [Fact]
    public void MockSlimSingleArgValueMethodSupportsReturnsMany()
    {
        var mock = new Mock<IReturnsManyLookup>();
        Assert.NotNull(Assert.IsAssignableFrom<IMockSlim>(mock.Object).Slim);

        mock.Read(1).ReturnsMany(10, 20, 30);

        Assert.Equal(10, mock.Object.Read(1));
        Assert.Equal(20, mock.Object.Read(1));
        Assert.Equal(30, mock.Object.Read(1));
        Assert.Equal(30, mock.Object.Read(1));
        mock.Verify.Read(1).Exactly(4);
    }

    [Fact]
    public void MockSlimReturnsManyComposesWithThen()
    {
        var mock = new Mock<IReturnsManyLookup>();

        mock.Read(2)
            .ReturnsMany(1, 2)
            .Then()
            .Throws<InvalidOperationException>();

        Assert.Equal(1, mock.Object.Read(2));
        Assert.Equal(2, mock.Object.Read(2));
        Assert.Throws<InvalidOperationException>(() => mock.Object.Read(2));
    }

    [Fact]
    public async Task AsyncTaskAndValueTaskReturnsMany()
    {
        var mock = new Mock<IReturnsManyLookup>();
        IEnumerable<string> labels = new List<string> { "alpha", "beta" };

        mock.ReadAsync(1).ReturnsMany(100, 200);
        mock.ReadAsync(2).ReturnsMany(Enumerable.Range(5, 2));
        mock.LabelAsync("k").ReturnsMany("first", "second");
        mock.LabelAsync("m").ReturnsMany(labels);

        Assert.Equal(100, await mock.Object.ReadAsync(1));
        Assert.Equal(200, await mock.Object.ReadAsync(1));
        Assert.Equal(200, await mock.Object.ReadAsync(1));

        Assert.Equal(5, await mock.Object.ReadAsync(2));
        Assert.Equal(6, await mock.Object.ReadAsync(2));
        Assert.Equal(6, await mock.Object.ReadAsync(2));

        Assert.Equal("first", await mock.Object.LabelAsync("k"));
        Assert.Equal("second", await mock.Object.LabelAsync("k"));
        Assert.Equal("second", await mock.Object.LabelAsync("k"));

        Assert.Equal("alpha", await mock.Object.LabelAsync("m"));
        Assert.Equal("beta", await mock.Object.LabelAsync("m"));
        Assert.Equal("beta", await mock.Object.LabelAsync("m"));
    }
}
