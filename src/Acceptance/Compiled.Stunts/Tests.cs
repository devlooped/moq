using System;
using Moq;
using Moq.Sdk;
using Stunts;
using Xunit;

[assembly: Stunt<IFormattable>]

/// <summary>
/// Uses the stunts of Stunts and the mocks of the packaged Moq in one project, 
/// where each has its own generator.
/// </summary>
public class Tests
{
    [Fact]
    public void CreatesStuntAndMockOfSameType()
    {
        var stunt = Stunt.Of<IDisposable>();
        var mock = Mock.Of<IDisposable>();

        Assert.False(stunt is IMocked);
        Assert.True(mock is IMocked);
    }

    [Fact]
    public void AssemblyAttributeRequestsStuntOnly()
    {
        var types = typeof(Tests).Assembly.GetTypes();

        Assert.Contains(types, type => typeof(IFormattable).IsAssignableFrom(type) && typeof(IStunt).IsAssignableFrom(type));
        Assert.DoesNotContain(types, type => typeof(IFormattable).IsAssignableFrom(type) && typeof(IMocked).IsAssignableFrom(type));
    }
}
