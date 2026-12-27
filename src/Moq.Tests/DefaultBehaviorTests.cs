using System;
using Moq.Sdk;
using Sample;
using Xunit;

namespace Moq.Tests
{
    [CollectionDefinition(nameof(DefaultBehaviorTests), DisableParallelization = true)]
    public class DefaultBehaviorTestCollection
    {
    }

    [Collection(nameof(DefaultBehaviorTests))]
    public class DefaultBehaviorTests
    {
        [Fact]
        public void DefaultBehaviorIsInitiallyLoose()
        {
            Assert.Equal(MockBehavior.Loose, Mock.DefaultBehavior);
            Assert.Equal(MockBehavior.Loose, MockInitializer.DefaultBehavior);
        }

        [Fact]
        public void StrictDefaultBehaviorAppliesToAllParameterlessCreationEntryPoints()
        {
            var original = Mock.DefaultBehavior;
            try
            {
                Mock.DefaultBehavior = MockBehavior.Strict;

                var mock = new Mock<ICalculator>();
                Assert.Equal(MockBehavior.Strict, mock.Behavior);
                mock.Add(1, 2).Returns(3);
                Assert.Equal(3, mock.Object.Add(1, 2));
                Assert.Throws<StrictMockException>(() => mock.Object.TurnOn());

                var multiMock = new Mock<ICalculator, IDisposable>();
                Assert.Equal(MockBehavior.Strict, multiMock.Behavior);
                Assert.IsAssignableFrom<IDisposable>(multiMock.Object);
                Assert.Throws<StrictMockException>(() => multiMock.Object.TurnOn());

                var direct = Mock.Of<ICalculator>();
                Assert.Equal(MockBehavior.Strict, Mock.Get(direct).Behavior);
                Mock.Get(direct).Add(2, 3).Returns(5);
                Assert.Equal(5, direct.Add(2, 3));
                Assert.Throws<StrictMockException>(() => direct.TurnOn());

                var configured = Mock.Of<ICalculator>(m => m.Add(2, 3).Returns(5));
                Assert.Equal(5, configured.Add(2, 3));
                Assert.Throws<StrictMockException>(() => configured.TurnOn());

                var multiDirect = Mock.Of<ICalculator, IDisposable>();
                Assert.Equal(MockBehavior.Strict, Mock.Get(multiDirect).Behavior);
                Assert.IsAssignableFrom<IDisposable>(multiDirect);
                Assert.Throws<StrictMockException>(() => multiDirect.TurnOn());

                var staticExtension = ICalculator.Mock();
                Assert.Equal(MockBehavior.Strict, staticExtension.Behavior);
                staticExtension.Add(3, 4).Returns(7);
                Assert.Equal(7, staticExtension.Object.Add(3, 4));
                Assert.Throws<StrictMockException>(() => staticExtension.Object.TurnOn());

                var wrapped = Mock.Wrap<ICalculator>(new Calculator());
                Assert.Equal(MockBehavior.Strict, wrapped.Behavior);
                wrapped.Add(2, 2).Returns(5);
                Assert.Equal(5, wrapped.Object.Add(2, 2));
                Assert.Throws<StrictMockException>(() => wrapped.Object.Add(3, 4));

                var repo = new MockRepository();
                Assert.Equal(MockBehavior.Strict, repo.Behavior);
                var repoMock = repo.Of<ICalculator>();
                Assert.Equal(MockBehavior.Strict, repoMock.Behavior);
                repoMock.Add(4, 5).Returns(9);
                Assert.Equal(9, repoMock.Object.Add(4, 5));
                Assert.Throws<StrictMockException>(() => repoMock.Object.TurnOn());
            }
            finally
            {
                Mock.DefaultBehavior = original;
            }
        }

        [Fact]
        public void ExplicitLooseBehaviorOverridesStrictDefaultBehavior()
        {
            var original = Mock.DefaultBehavior;
            try
            {
                Mock.DefaultBehavior = MockBehavior.Strict;

                var mock = new Mock<ICalculator>(MockBehavior.Loose);
                Assert.Equal(MockBehavior.Loose, mock.Behavior);
                Assert.Equal(0, mock.Object.Add(1, 2));

                var multiMock = new Mock<ICalculator, IDisposable>(MockBehavior.Loose);
                Assert.Equal(MockBehavior.Loose, multiMock.Behavior);
                Assert.Equal(0, multiMock.Object.Add(1, 2));

                var direct = Mock.Of<ICalculator>(MockBehavior.Loose);
                Assert.Equal(MockBehavior.Loose, Mock.Get(direct).Behavior);
                Assert.Equal(0, direct.Add(1, 2));

                var configured = Mock.Of<ICalculator>(m => m.IsOn = true, MockBehavior.Loose);
                Assert.True(configured.IsOn);
                Assert.Equal(0, configured.Add(1, 2));

                var multiDirect = Mock.Of<ICalculator, IDisposable>(MockBehavior.Loose);
                Assert.Equal(MockBehavior.Loose, Mock.Get(multiDirect).Behavior);
                Assert.Equal(0, multiDirect.Add(1, 2));

                var staticExtension = ICalculator.Mock(MockBehavior.Loose);
                Assert.Equal(MockBehavior.Loose, staticExtension.Behavior);
                Assert.Equal(0, staticExtension.Object.Add(1, 2));

                var wrapped = Mock.Wrap<ICalculator>(MockBehavior.Loose, new Calculator());
                Assert.Equal(MockBehavior.Loose, wrapped.Behavior);
                Assert.Equal(7, wrapped.Object.Add(3, 4));

                var repo = new MockRepository(MockBehavior.Loose);
                Assert.Equal(MockBehavior.Loose, repo.Behavior);
                var repoMock = repo.Of<ICalculator>();
                Assert.Equal(MockBehavior.Loose, repoMock.Behavior);
                Assert.Equal(0, repoMock.Object.Add(1, 2));
            }
            finally
            {
                Mock.DefaultBehavior = original;
            }
        }

        [Fact]
        public void ExplicitStrictBehaviorOverridesLooseDefaultBehavior()
        {
            var original = Mock.DefaultBehavior;
            try
            {
                Mock.DefaultBehavior = MockBehavior.Loose;

                var mock = new Mock<ICalculator>(MockBehavior.Strict);
                Assert.Equal(MockBehavior.Strict, mock.Behavior);
                Assert.Throws<StrictMockException>(() => mock.Object.TurnOn());

                var direct = Mock.Of<ICalculator>(MockBehavior.Strict);
                Assert.Equal(MockBehavior.Strict, Mock.Get(direct).Behavior);
                Assert.Throws<StrictMockException>(() => direct.TurnOn());

                var staticExtension = ICalculator.Mock(MockBehavior.Strict);
                Assert.Equal(MockBehavior.Strict, staticExtension.Behavior);
                Assert.Throws<StrictMockException>(() => staticExtension.Object.TurnOn());

                var wrapped = Mock.Wrap<ICalculator>(MockBehavior.Strict, new Calculator());
                Assert.Equal(MockBehavior.Strict, wrapped.Behavior);
                Assert.Throws<StrictMockException>(() => wrapped.Object.Add(1, 2));

                var repo = new MockRepository(MockBehavior.Strict);
                Assert.Equal(MockBehavior.Strict, repo.Behavior);
                var repoMock = repo.Of<ICalculator>();
                Assert.Equal(MockBehavior.Strict, repoMock.Behavior);
                Assert.Throws<StrictMockException>(() => repoMock.Object.TurnOn());
            }
            finally
            {
                Mock.DefaultBehavior = original;
            }
        }

        [Fact]
        public void ExistingMocksKeepOriginalBehaviorWhenDefaultBehaviorChanges()
        {
            var original = Mock.DefaultBehavior;
            try
            {
                Mock.DefaultBehavior = MockBehavior.Loose;
                var looseBefore = new Mock<ICalculator>();
                var looseRepoBefore = new MockRepository();

                Mock.DefaultBehavior = MockBehavior.Strict;
                Assert.Equal(MockBehavior.Loose, looseBefore.Behavior);
                Assert.Equal(0, looseBefore.Object.Add(1, 2));
                Assert.Equal(MockBehavior.Loose, looseRepoBefore.Behavior);
                Assert.Equal(MockBehavior.Loose, looseRepoBefore.Of<ICalculator>().Behavior);

                var strictBefore = new Mock<ICalculator>();
                var strictRepoBefore = new MockRepository();

                Mock.DefaultBehavior = MockBehavior.Loose;
                Assert.Equal(MockBehavior.Strict, strictBefore.Behavior);
                Assert.Throws<StrictMockException>(() => strictBefore.Object.TurnOn());
                Assert.Equal(MockBehavior.Strict, strictRepoBefore.Behavior);
                Assert.Equal(MockBehavior.Strict, strictRepoBefore.Of<ICalculator>().Behavior);
            }
            finally
            {
                Mock.DefaultBehavior = original;
            }
        }

        [Fact]
        public void InvalidDefaultBehaviorThrowsAndPreservesCurrentValue()
        {
            var original = Mock.DefaultBehavior;
            try
            {
                Mock.DefaultBehavior = MockBehavior.Default;
                Assert.Equal(MockBehavior.Loose, Mock.DefaultBehavior);

                Assert.Throws<ArgumentOutOfRangeException>(() => Mock.DefaultBehavior = (MockBehavior)99);
                Assert.Equal(MockBehavior.Loose, Mock.DefaultBehavior);

                Mock.DefaultBehavior = MockBehavior.Strict;
                Assert.Throws<ArgumentOutOfRangeException>(() => Mock.DefaultBehavior = (MockBehavior)(-1));
                Assert.Equal(MockBehavior.Strict, Mock.DefaultBehavior);
            }
            finally
            {
                Mock.DefaultBehavior = original;
            }
        }
    }
}
