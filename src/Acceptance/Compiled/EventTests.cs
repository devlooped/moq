using System;
using Moq;
using Sample;
using Xunit;

public interface IEventChild
{
    event EventHandler? Changed;
    event EventHandler<string>? Updated;
}

public interface IEventHost
{
    IEventChild Child { get; }
    void Trigger();
}

public class EventTests
{
    [Fact]
    public void UnmaterializedMockSlimDoesNotMaterializeOnInspectOrRaise()
    {
        var calc = new Mock<ICalculator>();
        var slim = Assert.IsAssignableFrom<IMockSlim>(calc.Object).Slim;
        Assert.NotNull(slim);
        Assert.False(slim!.Materialized);

        Assert.Equal(0, calc.TurnedOn.Subscribers);
        Assert.False(calc.TurnedOn.WasSubscribed);
        calc.TurnedOn.Raise();
        calc.TurnedOn.Raise(EventArgs.Empty);
        calc.TurnedOn.Raise(calc.Object, EventArgs.Empty);

        Assert.False(slim.Materialized);
    }

    [Fact]
    public void SubscribingRaisingAndSetupRaisesWorkOnCompiledProxy()
    {
        var calc = new Mock<ICalculator>();
        var subscribed = 0;
        var unsubscribed = 0;
        var raised = 0;

        calc.TurnedOn
            .OnSubscribe(() => subscribed++)
            .OnUnsubscribe(() => unsubscribed++);

        EventHandler handler = (_, _) => raised++;
        calc.Object.TurnedOn += handler;

        Assert.Equal(1, subscribed);
        Assert.Equal(1, calc.TurnedOn.Subscribers);
        Assert.True(calc.TurnedOn.WasSubscribed);

        calc.TurnOn().Raises(calc.TurnedOn);
        calc.Object.TurnOn();
        Assert.Equal(1, raised);

        calc.Object.TurnedOn -= handler;
        Assert.Equal(1, unsubscribed);
        Assert.Equal(0, calc.TurnedOn.Subscribers);
        Assert.True(calc.TurnedOn.WasSubscribed);
    }

    [Fact]
    public void RecursiveChildEventsWorkOnCompiledProxies()
    {
        var host = new Mock<IEventHost>();
        var subCount = 0;
        var changedCount = 0;
        string? lastUpdate = null;

        host.Child.Changed.OnSubscribe(() => subCount++);
        host.Object.Child.Changed += (_, _) => changedCount++;
        host.Object.Child.Updated += (_, msg) => lastUpdate = msg;

        Assert.Equal(1, subCount);
        Assert.Equal(1, host.Child.Changed.Subscribers);

        host.Child.Changed.Raise();
        Assert.Equal(1, changedCount);

        host.Trigger()
            .Raises(host.Child.Changed)
            .Raises(host.Child.Updated, "done");

        host.Object.Trigger();
        Assert.Equal(2, changedCount);
        Assert.Equal("done", lastUpdate);
    }
}
