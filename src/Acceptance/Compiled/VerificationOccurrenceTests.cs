using System;
using Moq;
using Moq.Sdk;
using Xunit;

public interface IOccurrenceLookup
{
    int Read(int key);
}

public class VerificationOccurrenceTests
{
    [Fact]
    public void SlimFastPathSupportsAllOccurrenceVerbsAndCustomMessages()
    {
        var mock = new Mock<IOccurrenceLookup>();
        var slim = Assert.IsAssignableFrom<IMockSlim>(mock.Object).Slim;
        Assert.NotNull(slim);

        mock.Read(1).Returns(42);

        // 0 calls
        mock.Verify.Read(1).Never();
        mock.Verify.Read(1).Never("should never be called");
        mock.Verify.Read(1).AtMostOnce();
        mock.Verify.Read(1).AtMostOnce("at most once");
        mock.Verify.Read(1).AtMost(2);
        mock.Verify.Read(1).AtMost(2, "at most two");
        mock.Verify.Read(1).Occurs(Times.AtMostOnce);

        Assert.Equal("Expected 1 calls to Read, found 0.", Assert.Throws<VerifyException>(() => mock.Verify.Read(1).Once()).Message);
        Assert.Equal("custom once", Assert.Throws<VerifyException>(() => mock.Verify.Read(1).Once("custom once")).Message);
        Assert.Equal("custom at least once", Assert.Throws<VerifyException>(() => mock.Verify.Read(1).AtLeastOnce("custom at least once")).Message);
        Assert.Equal("custom exactly", Assert.Throws<VerifyException>(() => mock.Verify.Read(1).Exactly(1, "custom exactly")).Message);
        Assert.Equal("custom at least", Assert.Throws<VerifyException>(() => mock.Verify.Read(1).AtLeast(2, "custom at least")).Message);
        Assert.Equal("custom between", Assert.Throws<VerifyException>(() => mock.Verify.Read(1).Between(1, 2, "custom between")).Message);
        Assert.Equal("custom occurs", Assert.Throws<VerifyException>(() => mock.Verify.Read(1).Occurs(Times.Between(1, 2), "custom occurs")).Message);

        // 1 call
        Assert.Equal(42, mock.Object.Read(1));
        mock.Verify.Read(1).Once();
        mock.Verify.Read(1).Once("custom once");
        mock.Verify.Read(1).AtLeastOnce();
        mock.Verify.Read(1).AtLeastOnce("custom at least once");
        mock.Verify.Read(1).AtMostOnce();
        mock.Verify.Read(1).AtMostOnce("custom at most once");
        mock.Verify.Read(1).AtMost(2);
        mock.Verify.Read(1).AtMost(2, "custom at most");
        mock.Verify.Read(1).Between(1, 2);
        mock.Verify.Read(1).Between(1, 2, "custom between");
        mock.Verify.Read(1).Occurs(Times.Between(1, 2));
        mock.Verify.Read(1).Occurs(Times.Between(1, 2), "custom occurs");
        Assert.Equal("custom never", Assert.Throws<VerifyException>(() => mock.Verify.Read(1).Never("custom never")).Message);

        // 2 calls
        Assert.Equal(42, mock.Object.Read(1));
        mock.Verify.Read(1).AtLeast(2);
        mock.Verify.Read(1).AtLeast(2, "custom at least");
        mock.Verify.Read(1).AtMost(2);
        mock.Verify.Read(1).AtMost(2, "custom at most");
        mock.Verify.Read(1).Between(1, 2);
        mock.Verify.Read(1).Between(1, 2, "custom between");
        mock.Verify.Read(1).Occurs(Times.Between(1, 2), "custom occurs");
        Assert.Equal("Expected at most 1 calls to Read, found 2.", Assert.Throws<VerifyException>(() => mock.Verify.Read(1).AtMostOnce()).Message);
        Assert.Equal("custom at most once", Assert.Throws<VerifyException>(() => mock.Verify.Read(1).AtMostOnce("custom at most once")).Message);

        // 3 calls
        Assert.Equal(42, mock.Object.Read(1));
        mock.Verify.Read(1).AtLeast(2);
        Assert.Equal("Expected at most 2 calls to Read, found 3.", Assert.Throws<VerifyException>(() => mock.Verify.Read(1).AtMost(2)).Message);
        Assert.Equal("custom at most", Assert.Throws<VerifyException>(() => mock.Verify.Read(1).AtMost(2, "custom at most")).Message);
        Assert.Equal("Expected between 1 and 2 calls to Read, found 3.", Assert.Throws<VerifyException>(() => mock.Verify.Read(1).Between(1, 2)).Message);
        Assert.Equal("custom between", Assert.Throws<VerifyException>(() => mock.Verify.Read(1).Between(1, 2, "custom between")).Message);
        Assert.Equal("custom occurs", Assert.Throws<VerifyException>(() => mock.Verify.Read(1).Occurs(Times.Between(1, 2), "custom occurs")).Message);
    }

    [Fact]
    public void SlimFastPathStaysUnmaterializedOnPassingVerifications()
    {
        var mock = new Mock<IOccurrenceLookup>();
        mock.Read(1).Returns(7);
        Assert.Equal(7, mock.Object.Read(1));
        Assert.Equal(7, mock.Object.Read(1));

        // All passing verifications hit the MockSlim fast path without materializing.
        mock.Verify.Read(1).AtLeast(2);
        mock.Verify.Read(1).AtMost(2);
        mock.Verify.Read(1).Between(1, 3);
        mock.Verify.Read(1).Occurs(Times.Between(1, 3), "ok");
        mock.Verify.Read(99).AtMostOnce("never called");

        // Accessing Sdk afterward still sees the full call history.
        Assert.Equal(2, mock.Sdk.Invocations.Count);
        mock.Verify.Read(1).Between(2, 2);
    }

    [Fact]
    public void SlimFastPathValidatesInvalidCounts()
    {
        var mock = new Mock<IOccurrenceLookup>();
        mock.Read(1).Returns(7);

        Assert.Throws<ArgumentOutOfRangeException>(() => mock.Verify.Read(1).Exactly(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => mock.Verify.Read(1).AtLeast(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => mock.Verify.Read(1).AtMost(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => mock.Verify.Read(1).Between(-1, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => mock.Verify.Read(1).Between(3, 2));
    }
}
