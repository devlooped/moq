using Moq.Sdk;
using Stunts;
using Xunit;
using static Moq.Syntax;

namespace Moq.Tests.Recursive
{
    public class RecursiveMocksTests
    {
        [Fact]
        public void CanSetupRecursiveMockProperty()
        {
            var mock = new Mock<IRecursiveRoot>();

            Setup(() => mock.Object.Branch.Leaf.Name).Returns("foo");

            Assert.Equal("foo", mock.Object.Branch.Leaf.Name);
        }

        [Fact]
        public void CanSetupRecursiveMockMethod()
        {
            var mock = new Mock<IRecursiveRoot>();

            Setup(() => mock.Object.Branch.GetLeaf(1).Name).Returns("foo");

            Assert.Equal("foo", mock.Object.Branch.GetLeaf(1).Name);
            Assert.Null(mock.Object.Branch.GetLeaf(0));
        }

        [Fact]
        public void CanSetupRecursiveMockMethodInSetupScope()
        {
            var mock = new Mock<IRecursiveRoot>();
            IRecursiveLeaf leaf;

            using (Setup())
            {
                leaf = mock.Object.Branch.GetLeaf(1);
            }

            Mock.Get(leaf).Name.Returns("foo");

            Assert.Equal("foo", mock.Object.Branch.GetLeaf(1).Name);
            Assert.Null(mock.Object.Branch.GetLeaf(0));
        }

        [Fact]
        public void ReusesRecursiveMockAcrossSetups()
        {
            var mock = new Mock<IRecursiveRoot>();

            Setup(() => mock.Object.Branch.Leaf.Name).Returns("foo");
            var branch = mock.Object.Branch;

            Setup(() => mock.Object.Branch.GetLeaf(1).Name).Returns("bar");

            Assert.Same(branch, mock.Object.Branch);
            Assert.Equal("foo", mock.Object.Branch.Leaf.Name);
            Assert.Equal("bar", mock.Object.Branch.GetLeaf(1).Name);
        }

        [Fact]
        public void RecursiveMockOfStrictMockIsStrict()
        {
            var mock = new Mock<IRecursiveRoot>(MockBehavior.Strict);

            Setup(() => mock.Object.Branch.Leaf.Name).Returns("foo");

            var branch = mock.Object.Branch;

            Assert.Equal(MockBehavior.Strict, Mock.Get(branch).Behavior);
            Assert.Equal(MockBehavior.Strict, Mock.Get(branch.Leaf).Behavior);
            Assert.Equal("foo", branch.Leaf.Name);
            Assert.Throws<StrictMockException>(() => branch.Name);
            Assert.Throws<StrictMockException>(() => branch.GetLeaf(1));
            Assert.Throws<StrictMockException>(() => branch.Leaf.Name = "bar");
        }

        [Fact]
        public void RecursiveMockOfLooseMockIsLoose()
        {
            var mock = new Mock<IRecursiveRoot>();

            Setup(() => mock.Object.Branch.Leaf.Name).Returns("foo");

            var branch = mock.Object.Branch;

            Assert.Equal(MockBehavior.Loose, Mock.Get(branch).Behavior);
            Assert.False(Mock.Get(branch).CallBase);
            Assert.Null(branch.Name);
            Assert.Null(branch.GetLeaf(1));
        }

        [Fact]
        public void RecursiveMockOfCallBaseMockCallsBase()
        {
            var mock = new Mock<RecursiveOwner> { CallBase = true };

            Setup(() => mock.Object.Part.Count()).Returns(42);

            var part = mock.Object.Part;

            Assert.True(Mock.Get(part).CallBase);
            Assert.Equal(42, part.Count());
            Assert.Equal("base", part.Name);
        }

        [Fact]
        public void RecursiveMockOfInterfaceDoesNotCallBase()
        {
            var mock = new Mock<RecursiveOwner> { CallBase = true };

            Setup(() => mock.Object.Branch.Leaf.Name).Returns("foo");

            var branch = mock.Object.Branch;

            Assert.False(Mock.Get(branch).CallBase);
            Assert.Equal("foo", branch.Leaf.Name);
            Assert.Null(branch.Name);
            Assert.Null(branch.GetLeaf(1));
        }

        [Fact]
        public void RecursiveMockOfMockThatDoesNotCallBaseDoesNotCallBase()
        {
            var mock = new Mock<RecursiveOwner>();

            Setup(() => mock.Object.Part.Count()).Returns(42);

            var part = mock.Object.Part;

            Assert.False(Mock.Get(part).CallBase);
            Assert.Equal(42, part.Count());
            Assert.Null(part.Name);
        }

        [Fact]
        public void RecursiveMockGetsDefaultValueOfMock()
        {
            var mock = new Mock<IRecursiveRoot>();
            mock.DefaultValue.Register(() => "root");
            IRecursiveLeaf leaf;

            using (Setup())
            {
                leaf = mock.Object.Branch.Leaf;
            }

            Assert.Same(mock.DefaultValue, Mock.Get(leaf).DefaultValue);
            Assert.Equal("root", leaf.Name);
        }

        [Fact]
        public void ChangingDefaultValueOfRecursiveMockKeepsTheOneOfMock()
        {
            var mock = new Mock<IRecursiveRoot>();
            mock.DefaultValue.Register(() => "root");
            IRecursiveBranch branch;
            IRecursiveLeaf leaf;

            using (Setup())
            {
                branch = mock.Object.Branch;
                leaf = branch.Leaf;
            }

            var defaults = new DefaultValueProvider();
            defaults.Register(() => "leaf");
            Mock.Get(leaf).DefaultValue = defaults;

            Assert.Equal("leaf", leaf.Name);
            Assert.Equal("root", branch.Name);
        }

        [Fact]
        public void SyntaxSetupDoesNotMockLastMember()
        {
            var mock = new Mock<IRecursiveRoot>();

            Setup(() => mock.Object.Branch).Callback(_ => { });

            Assert.Null(mock.Object.Branch);
        }

        [Fact]
        public void SyntaxSetupKeepsReturnValueOfSameMember()
        {
            var mock = new Mock<IRecursiveBranch>();
            var leaf = new RecursiveLeaf();

            Setup(() => mock.Object.GetLeaf(1)).Returns(leaf);
            Setup(() => mock.Object.GetLeaf(1)).Callback(_ => { });

            Assert.Same(leaf, mock.Object.GetLeaf(1));
        }

        [Fact]
        public void VerificationKeepsReturnValue()
        {
            var mock = new Mock<IRecursiveBranch>();
            var leaf = new RecursiveLeaf();
            mock.GetLeaf(1).Returns(leaf);
            mock.Object.GetLeaf(1);

            Verify.Called(() => mock.Object.GetLeaf(1));

            Assert.Same(leaf, mock.Object.GetLeaf(1));
        }

        [Fact]
        public void VerificationKeepsReturnHandler()
        {
            var mock = new Mock<IRecursiveBranch>();
            var leaf = new RecursiveLeaf();
            mock.GetLeaf(Arg<int>.Any).Returns(index => leaf);
            mock.Object.GetLeaf(1);

            Verify.Called(() => mock.Object.GetLeaf(Any<int>()));

            Assert.Same(leaf, mock.Object.GetLeaf(2));
        }

        [Fact]
        public void VerifierKeepsReturnValue()
        {
            var mock = new Mock<IRecursiveBranch>();
            var leaf = new RecursiveLeaf();
            mock.GetLeaf(1).Returns(leaf);
            mock.Object.GetLeaf(1);

            Verify.Called(mock).GetLeaf(1);

            Assert.Same(leaf, mock.Object.GetLeaf(1));
        }

        [Fact]
        public void VerificationWithoutSetupDoesNotSetUp()
        {
            var mock = new Mock<IRecursiveRoot>();

            Verify.NotCalled(() => mock.Object.Branch);
            Verify.NotCalled(() => mock.Object.Branch.Leaf.Name);
            Assert.Throws<VerifyException>(() => Verify.Called(() => mock.Object.Branch.GetLeaf(1)));
            Assert.Empty(MockRuntime.InvocationsFor(() => mock.Object.Branch.GetLeaf(1)));

            Assert.Null(mock.Object.Branch);
        }

        [Fact]
        public void VerificationThroughRecursiveMockFindsItsCalls()
        {
            var mock = new Mock<IRecursiveRoot>();
            Setup(() => mock.Object.Branch.Leaf.Name).Returns("foo");
            var branch = mock.Object.Branch;
            _ = branch.Leaf.Name;

            Verify.Called(() => mock.Object.Branch.Leaf.Name, 1);
            Verify.NotCalled(() => mock.Object.Branch.GetLeaf(1));

            Assert.Same(branch, mock.Object.Branch);
            Assert.Null(branch.GetLeaf(1));
        }
    }

    public interface IRecursiveRoot
    {
        IRecursiveBranch Branch { get; }
    }

    public interface IRecursiveBranch
    {
        string Name { get; }

        IRecursiveLeaf Leaf { get; }

        IRecursiveLeaf GetLeaf(int index);
    }

    public interface IRecursiveLeaf
    {
        string Name { get; set; }
    }

    public class RecursiveLeaf : IRecursiveLeaf
    {
        public string Name { get; set; } = "";
    }

    public class RecursiveOwner
    {
        public virtual RecursivePart Part { get; } = new RecursivePart();

        public virtual IRecursiveBranch Branch => null;
    }

    public class RecursivePart
    {
        public virtual string Name => "base";

        public virtual int Count() => 1;
    }
}
