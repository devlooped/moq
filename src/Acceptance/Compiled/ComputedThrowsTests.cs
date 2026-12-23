using System;
using System.Threading.Tasks;
using Moq;
using Moq.Sdk;
using Xunit;

public interface ICompiledComputedThrows
{
    int Compute(int key);
    Task<string> LoadAsync(int key);
    ValueTask SaveAsync(int key);
}

public class ComputedThrowsTests
{
    [Fact]
    public void MockSlimSingleArgValueMethodMaterializesOnComputedThrows()
    {
        var mock = new Mock<ICompiledComputedThrows>();
        Assert.NotNull(Assert.IsAssignableFrom<IMockSlim>(mock.Object).Slim);

        mock.Compute(7)
            .Throws(x => new InvalidOperationException($"bad:{x}"));

        var first = Assert.Throws<InvalidOperationException>(() => mock.Object.Compute(7));
        var second = Assert.Throws<InvalidOperationException>(() => mock.Object.Compute(7));

        Assert.Equal("bad:7", first.Message);
        Assert.Equal("bad:7", second.Message);
        Assert.NotSame(first, second);
        mock.Verify.Compute(7).Exactly(2);
    }

    [Fact]
    public async Task CompiledAsyncComputedThrowsProducesFreshFaultedTasks()
    {
        var mock = new Mock<ICompiledComputedThrows>();

        mock.LoadAsync(Arg<int>.Any)
            .Throws(k => new InvalidOperationException($"load:{k}"));
        mock.SaveAsync(Arg<int>.Any)
            .Throws(k => new InvalidOperationException($"save:{k}"));

        var t1 = mock.Object.LoadAsync(1);
        var t2 = mock.Object.LoadAsync(2);
        Assert.NotSame(t1, t2);
        Assert.Equal("load:1", (await Assert.ThrowsAsync<InvalidOperationException>(() => t1)).Message);
        Assert.Equal("load:2", (await Assert.ThrowsAsync<InvalidOperationException>(() => t2)).Message);

        var ex1 = await Assert.ThrowsAsync<InvalidOperationException>(() => mock.Object.SaveAsync(3).AsTask());
        var ex2 = await Assert.ThrowsAsync<InvalidOperationException>(() => mock.Object.SaveAsync(4).AsTask());
        Assert.Equal("save:3", ex1.Message);
        Assert.Equal("save:4", ex2.Message);
        Assert.NotSame(ex1, ex2);
    }
}
