using Contracts;
using Moq;
using Xunit;

public class InternalsTests
{
    [Fact]
    public void CanSetUpAndVerifyInternalMembersAcrossProjects()
    {
        var calculator = new Mock<Calculator>();
        calculator.Double(7).Returns(20);
        calculator.Offset = 2;
        calculator.Memory.Read(7).Returns(20);

        Assert.Equal(42, calculator.Object.Calculate(7));
        calculator.Verify.Double(7).Once();
        calculator.Verify.Offset.Get().Once();
        calculator.Verify.Memory.Read(7).Once();
    }
}
