using Moq;

namespace Fixture;

public interface IParent
{
    IChild Child { get; }
}

public interface IChild
{
    string Name { get; }
}

public static class ParentFixture
{
    public static IMock<IParent> Create() => new Mock<IParent>();
}
