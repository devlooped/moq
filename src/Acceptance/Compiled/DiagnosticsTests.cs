using System;
using Moq;
using Sample;
using Xunit;

public interface IDiagnosticsLookup
{
    int Read(int key);
    int Other(int key);
}

public class DiagnosticsTests
{
    [Fact]
    public void SlimFastPathPreservesDiagnosticsOnMaterialization()
    {
        var mock = new Mock<IDiagnosticsLookup>();
        var slim = Assert.IsAssignableFrom<IMockSlim>(mock.Object).Slim;
        Assert.NotNull(slim);
        Assert.False(slim!.Materialized);

        mock.Read(1).Returns(42);
        mock.Read(2).Returns(99);
        mock.Other(7).Returns(10);

        Assert.Equal(42, mock.Object.Read(1));
        Assert.Equal(10, mock.Object.Other(7));
        mock.Verify.Read(1).Once();

        Assert.False(slim.Materialized);

        var diagnostics = mock.Sdk.GetDiagnostics();

        Assert.Equal(3, diagnostics.TotalSetups);
        Assert.Equal(2, diagnostics.ExercisedSetups);
        var unused = Assert.Single(diagnostics.UnusedSetups);
        Assert.Equal(nameof(IDiagnosticsLookup.Read), unused.Invocation.MethodBase.Name);
        Assert.Empty(diagnostics.UnmatchedCalls);
        var unverified = Assert.Single(diagnostics.UnverifiedCalls);
        Assert.Equal(nameof(IDiagnosticsLookup.Other), unverified.MethodBase.Name);

        var summary = diagnostics.ToString();
        Assert.Contains("Setups: 2/3 exercised (1 unused)", summary, StringComparison.Ordinal);
        Assert.Contains("Unused setups:", summary, StringComparison.Ordinal);
        Assert.DoesNotContain("Unmatched calls:", summary, StringComparison.Ordinal);
        Assert.Contains("Unverified calls:", summary, StringComparison.Ordinal);
    }

    [Fact]
    public void SlimFastPathWithUnmatchedCallReportsAllCategories()
    {
        var mock = new Mock<IDiagnosticsLookup>();
        mock.Read(1).Returns(42);
        mock.Read(2).Returns(99);

        Assert.Equal(42, mock.Object.Read(1));
        mock.Verify.Read(1).Once();
        Assert.Equal(0, mock.Object.Read(3));

        var diagnostics = mock.Sdk.GetDiagnostics();

        Assert.Equal(2, diagnostics.TotalSetups);
        Assert.Equal(1, diagnostics.ExercisedSetups);
        var unused = Assert.Single(diagnostics.UnusedSetups);
        Assert.Equal(nameof(IDiagnosticsLookup.Read), unused.Invocation.MethodBase.Name);
        var unmatched = Assert.Single(diagnostics.UnmatchedCalls);
        Assert.Equal(nameof(IDiagnosticsLookup.Read), unmatched.MethodBase.Name);
        Assert.Equal(3, unmatched.Arguments.GetValue(0));
        var unverified = Assert.Single(diagnostics.UnverifiedCalls);
        Assert.Same(unmatched, unverified);

        var summary = diagnostics.ToString();
        Assert.Contains("Setups: 1/2 exercised (1 unused)", summary, StringComparison.Ordinal);
        Assert.Contains("Unused setups:", summary, StringComparison.Ordinal);
        Assert.Contains("Unmatched calls:", summary, StringComparison.Ordinal);
        Assert.Contains("Unverified calls:", summary, StringComparison.Ordinal);
    }

    [Fact]
    public void CalculatorDiagnosticsWorksWithOnlyMoqUsing()
    {
        var calc = new Mock<ICalculator>();
        calc.Add(2, 3).Returns(5);
        calc.Add(4, 5).Returns(9);

        Assert.Equal(5, calc.Object.Add(2, 3));
        calc.Object.TurnOn();
        calc.Verify.Add(2, 3).Once();

        var diagnostics = calc.Sdk.GetDiagnostics();

        Assert.Equal(2, diagnostics.TotalSetups);
        Assert.Equal(1, diagnostics.ExercisedSetups);
        Assert.Single(diagnostics.UnusedSetups);
        Assert.Equal(nameof(ICalculator.TurnOn), Assert.Single(diagnostics.UnmatchedCalls).MethodBase.Name);
        Assert.Equal(nameof(ICalculator.TurnOn), Assert.Single(diagnostics.UnverifiedCalls).MethodBase.Name);
    }
}
