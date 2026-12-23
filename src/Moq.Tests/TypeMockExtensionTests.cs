using Moq.Sdk;
using Sample;
using Xunit;

namespace Moq.Tests
{
    public class ConstructorArgService
    {
        public ConstructorArgService(string name, int count)
        {
            Name = name;
            Count = count;
        }

        public string Name { get; }

        public int Count { get; }

        public virtual string Describe() => $"{Name}:{Count}";
    }

    public class TypeMockExtensionTests
    {
        [Fact]
        public void TypeMockCreatesLooseMock()
        {
            var calc = ICalculator.Mock();

            Assert.Equal(MockBehavior.Loose, calc.Behavior);
            calc.Add(Arg<int>.Any, Arg<int>.Any).Returns((x, y) => x + y);

            Assert.Equal(9, calc.Object.Add(4, 5));
            Assert.Equal(0, calc.Object.Add(1, 2, 3));
            calc.Verify.Add(4, 5).Once();
        }

        [Fact]
        public void TypeMockSupportsMockBehavior()
        {
            var strict = ICalculator.Mock(MockBehavior.Strict);

            Assert.Equal(MockBehavior.Strict, strict.Behavior);
            strict.Add(2, 3).Returns(5);

            Assert.Equal(5, strict.Object.Add(2, 3));
            Assert.Throws<StrictMockException>(() => strict.Object.TurnOn());
            strict.Verify.Add(2, 3).Once();
        }

        [Fact]
        public void TypeMockPassesClassConstructorArguments()
        {
            var service = ConstructorArgService.Mock("alpha", 42);
            service.Describe().Returns("mocked");

            Assert.Equal("alpha", service.Object.Name);
            Assert.Equal(42, service.Object.Count);
            Assert.Equal("mocked", service.Object.Describe());
            service.Verify.Describe().Once();

            var strict = ConstructorArgService.Mock(MockBehavior.Strict, "beta", 7);
            Assert.Equal(MockBehavior.Strict, strict.Behavior);
            Assert.Equal("beta", strict.Object.Name);
            Assert.Equal(7, strict.Object.Count);
            Assert.Throws<StrictMockException>(() => strict.Object.Describe());
        }

        [Fact]
        public void TypeMockSupportsRecursiveChains()
        {
            var calc = ICalculator.Mock();
            calc.Memory.Recall().Returns(42);

            Assert.Equal(42, calc.Object.Memory.Recall());
            calc.Verify.Memory.Recall().Once();

            var inline = ICalculator.Mock().Memory.Recall().Returns(99);
            Assert.NotNull(inline);
        }
    }
}
