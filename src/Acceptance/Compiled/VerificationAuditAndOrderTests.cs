using Moq;
using Xunit;

public class VerificationAuditAndOrderTests
{
    [Fact]
    public void SlimMockSupportsVerifyAllBeforeMaterialization()
    {
        var mock = new Mock<ILookup>();
        Assert.NotNull(Assert.IsAssignableFrom<IMockSlim>(mock.Object).Slim);

        mock.Read(1).Returns(10);
        mock.Read(2).Returns(20);

        Assert.Equal(10, mock.Object.Read(1));
        Assert.Throws<VerifyException>(() => mock.VerifyAll());

        Assert.Equal(20, mock.Object.Read(2));
        mock.VerifyAll();
        Verify.All(mock);
        Mock.VerifyAll(mock);
    }

    [Fact]
    public void SlimMockPreservesVerifiedStatusAcrossMaterialization()
    {
        var mock = new Mock<ILookup>();
        mock.Read(1).Returns(42);
        mock.Other(2).Returns(7);

        Assert.Equal(42, mock.Object.Read(1));
        Assert.Equal(42, mock.Object.Read(1));
        Assert.Equal(7, mock.Object.Other(2));

        // Verify Read(1) on unmaterialized slim fast path.
        mock.Verify.Read(1).Exactly(2);

        // Other(2) is still unverified once materialized by VerifyNoOtherCalls.
        Assert.Throws<VerifyException>(() => mock.VerifyNoOtherCalls());

        mock.Verify.Other(2).Once();
        mock.VerifyNoOtherCalls();
    }

    [Fact]
    public void SlimMockDoesNotMarkVerifiedWhenAssertionFailsOrForLaterCalls()
    {
        var mock = new Mock<ILookup>();
        mock.Read(1).Returns(42);

        Assert.Equal(42, mock.Object.Read(1));

        // Failing assertions on slim fast path must NOT mark the call verified.
        Assert.Throws<VerifyException>(() => mock.Verify.Read(1).Never());
        Assert.Throws<VerifyException>(() => mock.Verify.Read(1).Exactly(2));
        Assert.Throws<VerifyException>(() => mock.VerifyNoOtherCalls());

        // Now verify the first call on a fresh unmaterialized slim mock, then invoke again before materializing.
        var fresh = new Mock<ILookup>();
        fresh.Read(1).Returns(42);
        Assert.Equal(42, fresh.Object.Read(1));
        fresh.Verify.Read(1).Once();

        // A second call after verification must NOT be treated as verified.
        Assert.Equal(42, fresh.Object.Read(1));
        Assert.Throws<VerifyException>(() => fresh.VerifyNoOtherCalls());

        fresh.Verify.Read(1).Exactly(2);
        fresh.VerifyNoOtherCalls();
    }

    [Fact]
    public void SlimMocksPreserveCrossMockGlobalOrderInVerifyInOrder()
    {
        var a = new Mock<ILookup>();
        var b = new Mock<ILookup>();

        a.Read(1).Returns(10);
        b.Read(2).Returns(20);
        a.Other(3).Returns(30);

        // Execute interleaved calls while both mocks stay on the unmaterialized MockSlim fast path.
        Assert.Equal(10, a.Object.Read(1));
        Assert.Equal(20, b.Object.Read(2));
        Assert.Equal(30, a.Object.Other(3));
        Assert.Equal(10, a.Object.Read(1));

        Verify.InOrder(() =>
        {
            a.Verify.Read(1).Once();
            b.Verify.Read(2).Once();
            a.Verify.Other(3).Once();
            a.Verify.Read(1).Once();
        });

        a.VerifyNoOtherCalls();
        b.VerifyNoOtherCalls();

        // Wrong cross-mock order fails.
        Assert.Throws<VerifyException>(() => Mock.VerifyInOrder(() =>
        {
            a.Verify.Other(3).Once();
            b.Verify.Read(2).Once();
        }));
    }
}
