using System;
using System.Collections.Generic;
using Moq;
using Xunit;

public interface IStatefulService
{
    int Double(int value);
    string Status();
    bool Connect();
    void Disconnect();
    event EventHandler? Connected;
}

public class StateMachineTests
{
    [Fact]
    public void GetStateAndNullSetStateDoNotMaterializeMockSlim()
    {
        var mock = new Mock<IStatefulService>();
        var slim = Assert.IsAssignableFrom<IMockSlim>(mock.Object).Slim;
        Assert.NotNull(slim);
        Assert.False(slim!.Materialized);

        Assert.Null(mock.GetState());
        Assert.False(slim.Materialized);

        mock.SetState(null);
        Assert.False(slim.Materialized);

        mock.SetState("Connected");
        Assert.True(slim.Materialized);
        Assert.Equal("Connected", mock.GetState());

        mock.Reset(Reset.State);
        Assert.Null(mock.GetState());
    }

    [Fact]
    public void InStateAndWhenStateWorkOnSingleArgUnaryMockSlimMethods()
    {
        var mock = new Mock<IStatefulService>();
        mock.Double(2).Returns(4);

        mock.InState("Connected", m => m.Double(2).Returns(20));
        mock.Double(2).WhenState("Boosted").Returns(200);

        Assert.Equal(4, mock.Object.Double(2));

        mock.SetState("Connected");
        Assert.Equal(20, mock.Object.Double(2));

        mock.SetState("Boosted");
        Assert.Equal(200, mock.Object.Double(2));

        mock.SetState(null);
        Assert.Equal(4, mock.Object.Double(2));
    }

    [Fact]
    public void WhenStateOnFreshMockSlimMaterializesAndAppliesCondition()
    {
        var mock = new Mock<IStatefulService>();
        mock.Double(2).WhenState("Connected").Returns(20);

        Assert.Equal(0, mock.Object.Double(2));

        mock.SetState("Connected");
        Assert.Equal(20, mock.Object.Double(2));
    }

    [Fact]
    public void TransitionsToOnFreshMockSlimMaterializesAndTransitions()
    {
        var mock = new Mock<IStatefulService>();
        mock.Double(2).Returns(4).TransitionsTo("Warmed");

        Assert.Null(mock.GetState());
        Assert.Equal(4, mock.Object.Double(2));
        Assert.Equal("Warmed", mock.GetState());
    }

    [Fact]
    public void CompiledProxyStateMachineFlowWorksEndToEnd()
    {
        var mock = new Mock<IStatefulService>();
        var events = new List<string?>();
        mock.Object.Connected += (_, _) => events.Add(mock.GetState());

        mock.SetState("Disconnected");

        mock.InState("Disconnected", m =>
        {
            m.Status().Returns("offline");
            m.Double(2).Returns(0);
            m.Connect()
                .Returns(true)
                .TransitionsTo("Connected")
                .Raises(m.Connected);
        });

        mock.InState("Connected", m =>
        {
            m.Status().Returns("online");
            m.Double(2).Returns(20);
            m.Disconnect().TransitionsTo("Disconnected");
        });

        Assert.Equal("offline", mock.Object.Status());
        Assert.Equal(0, mock.Object.Double(2));

        Assert.True(mock.Object.Connect());
        Assert.Equal("Connected", mock.GetState());
        Assert.Equal(new string?[] { "Connected" }, events);
        Assert.Equal("online", mock.Object.Status());
        Assert.Equal(20, mock.Object.Double(2));

        mock.Object.Disconnect();
        Assert.Equal("Disconnected", mock.GetState());
        Assert.Equal("offline", mock.Object.Status());
        Assert.Equal(0, mock.Object.Double(2));
    }
}
