using Moq;
using Moq.Sdk;
using Xunit;

public interface ISlimMath
{
    int Double(int value);
}

public class MockResetTests
{
    [Fact]
    public void ResetCallsFastPathResetsCountWithoutMaterializingMockSlim()
    {
        var mock = new Mock<ISlimMath>();
        var slim = Assert.IsAssignableFrom<IMockSlim>(mock.Object).Slim;
        Assert.NotNull(slim);

        mock.Double(2).Returns(4);
        Assert.Equal(4, mock.Object.Double(2));
        Assert.Equal(4, mock.Object.Double(2));
        mock.Verify.Double(2).Exactly(2);
        Assert.False(slim!.Materialized);

        // Default Reset() uses the unmaterialized MockSlim fast path.
        mock.Reset();
        Assert.False(slim.Materialized);

        // Prior calls are cleared; setup remains active without materializing.
        mock.Verify.Double(2).Never();
        Assert.False(slim.Materialized);

        // Unrelated mock call must not materialize or fail on a cleared pending call.
        var other = new Mock<ILookup>();
        other.Object.Reset();
        Assert.False(slim.Materialized);

        // Subsequent calls and verifications continue on the slim fast path.
        Assert.Equal(4, mock.Object.Double(2));
        Assert.False(slim.Materialized);

        // Prior verified count was cleared, so VerifyNoOtherCalls fails until the new call is verified.
        mock.Verify.Double(2).Once();
        Assert.False(slim.Materialized);

        mock.VerifyNoOtherCalls();
        Assert.True(slim.Materialized);
        Assert.Single(mock.Sdk.Invocations);
    }

    [Fact]
    public void ResetCallsClearsPreviousVerifiedCountOnMockSlim()
    {
        var mock = new Mock<ISlimMath>();
        var slim = Assert.IsAssignableFrom<IMockSlim>(mock.Object).Slim!;

        mock.Double(2).Returns(4);
        Assert.Equal(4, mock.Object.Double(2));
        mock.Verify.Double(2).Once();

        mock.Reset();
        Assert.False(slim.Materialized);

        // Invoke again without verifying: VerifyNoOtherCalls must detect the new unverified call.
        Assert.Equal(4, mock.Object.Double(2));
        Assert.Throws<VerifyException>(() => mock.VerifyNoOtherCalls());

        mock.Verify.Double(2).Once();
        mock.VerifyNoOtherCalls();
    }

    [Fact]
    public void ResetSetupsOnMockSlimRemovesSetupWhilePreservingRecordedCalls()
    {
        var mock = new Mock<ISlimMath>();
        var slim = Assert.IsAssignableFrom<IMockSlim>(mock.Object).Slim!;

        mock.Double(2).Returns(4);
        Assert.Equal(4, mock.Object.Double(2));
        Assert.False(slim.Materialized);

        mock.Reset(Reset.Setups);

        mock.Verify.Double(2).Once();
        Assert.Equal(0, mock.Object.Double(2));
    }

    [Fact]
    public void ResetStateAndCallsPlusStateDoNotMaterializeMockSlim()
    {
        var mock = new Mock<ISlimMath>();
        var slim = Assert.IsAssignableFrom<IMockSlim>(mock.Object).Slim!;

        mock.Double(2).Returns(4);
        Assert.Equal(4, mock.Object.Double(2));
        Assert.False(slim.Materialized);

        mock.Reset(Reset.State);
        Assert.False(slim.Materialized);
        mock.Verify.Double(2).Once();
        Assert.False(slim.Materialized);

        mock.Reset(Reset.Calls | Reset.State);
        Assert.False(slim.Materialized);
        mock.Verify.Double(2).Never();
        Assert.Equal(4, mock.Object.Double(2));
        Assert.False(slim.Materialized);
    }

    [Fact]
    public void ResetAllOnMockSlimClearsCallsAndSetupsWhilePreservingBehavior()
    {
        var mock = new Mock<ISlimMath>(MockBehavior.Strict);
        var slim = Assert.IsAssignableFrom<IMockSlim>(mock.Object).Slim!;

        mock.Double(2).Returns(4);
        Assert.Equal(4, mock.Object.Double(2));
        Assert.False(slim.Materialized);

        Mock.Reset(mock, Reset.All);

        Assert.Equal(MockBehavior.Strict, mock.Behavior);
        mock.Verify.Double(2).Never();
        Assert.Throws<StrictMockException>(() => mock.Object.Double(2));
    }
}
