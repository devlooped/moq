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

    static IChild ReadChild(IParent parent) => parent.Child;
}
