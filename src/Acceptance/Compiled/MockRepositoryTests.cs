using System;
using Moq;
using Moq.Sdk;
using Stunts;
using Xunit;

public interface IRepoOnlyService
{
    int Compute(int input);
    string Label { get; set; }
}

public interface IRepoWrapService
{
    int Double(int value);
    int Triple(int value);
}

public interface IRepoParent
{
    IRepoChild Child { get; }
}

public interface IRepoChild
{
    int Ping();
}

public class MockRepositoryTests
{
    public interface IInlineService
    {
        int Compute(int input);
    }

    [Fact]
    public void RepositoryConfiguresCompiledMockInline()
    {
        var repo = new MockRepository(MockBehavior.Strict);
        IInlineService service = repo.Of<IInlineService>(m => m.Compute(21).Returns(42));

        Assert.Equal(42, service.Compute(21));
        Assert.Throws<StrictMockException>(() => service.Compute(0));
        Assert.Single(repo.Mocks);
        repo.VerifyAll();
    }

    [Fact]
    public void CompiledMocksKeepCreationDefaultsUntilThePipelineIsNeeded()
    {
        var repo = new MockRepository();
        var provider = repo.DefaultValue;
        provider.Register(() => 42);
        var first = repo.Of<IRepoOnlyService>();

        repo.DefaultValue = new DefaultValueProvider();
        repo.CallBase = true;
        var second = repo.Of<IRepoOnlyService>(m => m.Compute(1).Returns(10));
        repo.CallBase = false;

        var firstSlim = Assert.IsAssignableFrom<IMockSlim>(first.Object).Slim;
        var secondSlim = Assert.IsAssignableFrom<IMockSlim>(second).Slim;
        Assert.False(firstSlim!.Materialized);
        Assert.False(secondSlim!.Materialized);
        Assert.Equal(42, first.Object.Compute(0));
        Assert.Same(provider, first.DefaultValue);
        Assert.False(first.CallBase);
        Assert.Equal(10, second.Compute(1));
        Assert.True(Mock.Get(second).CallBase);
        Assert.Same(repo.DefaultValue, Mock.Get(second).DefaultValue);
    }

    [Fact]
    public void RepositoryCreatesCompiledProxiesAndTypedSetupsForRepoOnlyContracts()
    {
        var repo = new MockRepository();

        var service = repo.Of<IRepoOnlyService>();
        Assert.StartsWith(MockNaming.DefaultRootNamespace, service.Object.GetType().Namespace, StringComparison.Ordinal);
        service.Compute(21).Returns(42);
        Assert.Equal(42, service.Object.Compute(21));
        service.Verify.Compute(21).Once();

        var disposable = repo.Of<IRepoOnlyService, IDisposable>();
        Assert.StartsWith(MockNaming.DefaultRootNamespace, disposable.Object.GetType().Namespace, StringComparison.Ordinal);
        Assert.IsAssignableFrom<IDisposable>(disposable.Object);
        disposable.Compute(2).Returns(4);
        Assert.Equal(4, disposable.Object.Compute(2));

        var wrapped = repo.Wrap<IRepoWrapService>(new RealRepoWrapService());
        Assert.StartsWith(MockNaming.DefaultRootNamespace, wrapped.Object.GetType().Namespace, StringComparison.Ordinal);
        wrapped.Double(5).Returns(99);
        Assert.Equal(99, wrapped.Object.Double(5));
        Assert.Equal(15, wrapped.Object.Triple(5));

        var parent = repo.Of<IRepoParent>();
        Assert.StartsWith(MockNaming.DefaultRootNamespace, parent.Object.GetType().Namespace, StringComparison.Ordinal);
        parent.Child.Ping().Returns(7);
        Assert.StartsWith(MockNaming.DefaultRootNamespace, parent.Object.Child.GetType().Namespace, StringComparison.Ordinal);
        Assert.Equal(7, parent.Object.Child.Ping());

        Assert.Equal(4, repo.Mocks.Count);
    }

    [Fact]
    public void BatchVerifyAllVerifyNoOtherCallsAndResetWorkWithCompiledMockSlimMocks()
    {
        var repo = new MockRepository();
        var first = repo.Of<IRepoOnlyService>();
        var second = repo.Of<IRepoOnlyService>();

        var firstSlim = Assert.IsAssignableFrom<IMockSlim>(first.Object).Slim;
        var secondSlim = Assert.IsAssignableFrom<IMockSlim>(second.Object).Slim;
        Assert.NotNull(firstSlim);
        Assert.NotNull(secondSlim);

        first.Compute(1).Returns(10);
        second.Compute(2).Returns(20);
        Assert.False(firstSlim!.Materialized);
        Assert.False(secondSlim!.Materialized);

        var verifyAllEx = Assert.Throws<AggregateException>(() => repo.VerifyAll());
        Assert.Equal(2, verifyAllEx.InnerExceptions.Count);

        Assert.Equal(10, first.Object.Compute(1));
        Assert.Equal(20, second.Object.Compute(2));
        repo.VerifyAll();

        // Reset calls only: setups remain active, calls cleared.
        repo.Reset(Reset.Calls);
        first.Verify.Compute(1).Never();
        second.Verify.Compute(2).Never();
        Assert.Equal(10, first.Object.Compute(1));
        Assert.Equal(20, second.Object.Compute(2));

        // Both have unverified calls -> VerifyNoOtherCalls aggregates both failures.
        var noOtherEx = Assert.Throws<AggregateException>(() => repo.VerifyNoOtherCalls());
        Assert.Equal(2, noOtherEx.InnerExceptions.Count);

        first.Verify.Compute(1).Once();
        second.Verify.Compute(2).Once();
        repo.VerifyNoOtherCalls();

        // Reset.All clears calls and setups.
        repo.Reset(Reset.All);
        first.Verify.Compute(1).Never();
        second.Verify.Compute(2).Never();
        Assert.Equal(0, first.Object.Compute(1));
        Assert.Equal(0, second.Object.Compute(2));
    }

    sealed class RealRepoWrapService : IRepoWrapService
    {
        public int Double(int value) => value * 2;
        public int Triple(int value) => value * 3;
    }
}
