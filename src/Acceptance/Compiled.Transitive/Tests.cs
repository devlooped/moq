using Fixture;
using Moq;
using Xunit;

public interface IClock
{
    int Read(string zone);
}

public class Tests
{
    [Fact]
    public void CreatesItsOwnMocks()
    {
        var own = new Mock<IParent>();
        var shared = ParentFixture.Create();

        own.Child.Name.Returns("own");
        shared.Child.Name.Returns("shared");

        Assert.Equal("own", own.Object.Child.Name);
        Assert.Equal("shared", shared.Object.Child.Name);
        Assert.Same(typeof(Tests).Assembly, own.Object.GetType().Assembly);
        Assert.Same(typeof(ParentFixture).Assembly, shared.Object.GetType().Assembly);
    }

    [Fact]
    public void SetsUpAndVerifiesThroughRepository()
    {
        var repository = new MockRepository(MockBehavior.Strict);
        var clock = repository.Of<IClock>(m => m.Read("UTC").Returns(12));

        Assert.Equal(12, clock.Read("UTC"));
        Mock.Get(clock).Verify.Read("UTC").Once();
        repository.VerifyAll();
    }
}
