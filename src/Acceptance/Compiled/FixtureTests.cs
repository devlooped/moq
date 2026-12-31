using Fixture;
using Moq;
using Xunit;

public class FixtureTests
{
    [Fact]
    public void ChildProxyIsRegisteredInTheAssemblyThatNavigatesTheSetup()
    {
        IMock<IParent> parent = ParentFixture.Create();
        parent.Child.Name = "Alice";

        Assert.Same(typeof(ParentFixture).Assembly, parent.Object.GetType().Assembly);
        var child = ReadChild(parent.Object);
        Assert.Same(typeof(FixtureTests).Assembly, child.GetType().Assembly);
        Assert.Equal("Alice", child.Name);
        parent.Verify.Child.Name.Get().Once();
    }

    [Fact]
    public void ProjectMocksTheSameTypeAsItsFixture()
    {
        // CS0436 is an error in this project, so each one has to keep its generated mock to itself.
        var own = new Mock<IParent>();
        var shared = ParentFixture.Create();

        Assert.Same(typeof(FixtureTests).Assembly, own.Object.GetType().Assembly);
        Assert.Same(typeof(ParentFixture).Assembly, shared.Object.GetType().Assembly);
    }

    static IChild ReadChild(IParent parent) => parent.Child;
}
