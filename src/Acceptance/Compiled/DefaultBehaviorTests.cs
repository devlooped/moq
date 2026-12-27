using System;
using Moq;
using Moq.Sdk;
using Sample;
using Xunit;

[CollectionDefinition(nameof(DefaultBehaviorTests), DisableParallelization = true)]
public class DefaultBehaviorTestCollection
{
}

[Collection(nameof(DefaultBehaviorTests))]
public class DefaultBehaviorTests
{
    [Fact]
    public void CompiledProxiesAndMockSlimFastPathRespectStrictDefaultBehavior()
    {
        var original = Mock.DefaultBehavior;
        try
        {
            // Warm up Compiled<ICalculator> cache so subsequent interface creations exercise the MockSlim fast path.
            _ = new Mock<ICalculator>();

            Mock.DefaultBehavior = MockBehavior.Strict;

            var mock = new Mock<ICalculator>();
            Assert.StartsWith(MockNaming.DefaultRootNamespace, mock.Object.GetType().Namespace, StringComparison.Ordinal);
            var slim = Assert.IsAssignableFrom<IMockSlim>(mock.Object).Slim;
            Assert.NotNull(slim);
            Assert.False(slim!.Materialized);
            mock.Add(2, 3).Returns(5);
            Assert.Equal(5, mock.Object.Add(2, 3));
            Assert.Throws<StrictMockException>(() => mock.Object.TurnOn());

            var staticExtension = ICalculator.Mock();
            Assert.StartsWith(MockNaming.DefaultRootNamespace, staticExtension.Object.GetType().Namespace, StringComparison.Ordinal);
            staticExtension.Add(3, 4).Returns(7);
            Assert.Equal(7, staticExtension.Object.Add(3, 4));
            Assert.Throws<StrictMockException>(() => staticExtension.Object.TurnOn());

            var direct = Mock.Of<ICalculator>();
            Assert.StartsWith(MockNaming.DefaultRootNamespace, direct.GetType().Namespace, StringComparison.Ordinal);
            Mock.Get(direct).Add(4, 5).Returns(9);
            Assert.Equal(9, direct.Add(4, 5));
            Assert.Throws<StrictMockException>(() => direct.TurnOn());

            var wrapped = Mock.Wrap<ICalculator>(new Calculator());
            Assert.StartsWith(MockNaming.DefaultRootNamespace, wrapped.Object.GetType().Namespace, StringComparison.Ordinal);
            wrapped.Add(2, 2).Returns(5);
            Assert.Equal(5, wrapped.Object.Add(2, 2));
            Assert.Throws<StrictMockException>(() => wrapped.Object.Add(3, 4));

            var repo = new MockRepository();
            Assert.Equal(MockBehavior.Strict, repo.Behavior);
            var repoMock = repo.Of<ICalculator>();
            Assert.StartsWith(MockNaming.DefaultRootNamespace, repoMock.Object.GetType().Namespace, StringComparison.Ordinal);
            repoMock.Add(5, 6).Returns(11);
            Assert.Equal(11, repoMock.Object.Add(5, 6));
            Assert.Throws<StrictMockException>(() => repoMock.Object.TurnOn());
        }
        finally
        {
            Mock.DefaultBehavior = original;
        }
    }

    [Fact]
    public void ExplicitLooseOverridesStrictDefaultBehaviorOnCompiledProxies()
    {
        var original = Mock.DefaultBehavior;
        try
        {
            _ = new Mock<ICalculator>();

            Mock.DefaultBehavior = MockBehavior.Strict;

            var mock = new Mock<ICalculator>(MockBehavior.Loose);
            Assert.Equal(0, mock.Object.Add(1, 2));

            var staticExtension = ICalculator.Mock(MockBehavior.Loose);
            Assert.Equal(0, staticExtension.Object.Add(1, 2));

            var direct = Mock.Of<ICalculator>(MockBehavior.Loose);
            Assert.Equal(0, direct.Add(1, 2));

            var wrapped = Mock.Wrap<ICalculator>(MockBehavior.Loose, new Calculator());
            Assert.Equal(7, wrapped.Object.Add(3, 4));

            var repo = new MockRepository(MockBehavior.Loose);
            Assert.Equal(MockBehavior.Loose, repo.Behavior);
            var repoMock = repo.Of<ICalculator>();
            Assert.Equal(0, repoMock.Object.Add(1, 2));
        }
        finally
        {
            Mock.DefaultBehavior = original;
        }
    }
}
