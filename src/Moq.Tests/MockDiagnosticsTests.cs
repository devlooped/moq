using System;
using Moq;
using Sample;
using Xunit;

public class MockDiagnosticsTests
{
    [Fact]
    public void ReportsExercisedUnusedUnmatchedAndUnverifiedCalls()
    {
        var calc = new Mock<ICalculator>();
        calc.Add(2, 3).Returns(5);
        calc.Add(4, 5).Returns(9);

        Assert.Equal(5, calc.Object.Add(2, 3));
        calc.Object.TurnOn();

        var beforeVerify = calc.Sdk.GetDiagnostics();
        Assert.Equal(2, beforeVerify.TotalSetups);
        Assert.Equal(1, beforeVerify.ExercisedSetups);
        Assert.Single(beforeVerify.UnusedSetups);
        Assert.Equal(nameof(ICalculator.Add), beforeVerify.UnusedSetups[0].Invocation.MethodBase.Name);
        Assert.Equal(nameof(ICalculator.TurnOn), Assert.Single(beforeVerify.UnmatchedCalls).MethodBase.Name);
        Assert.Equal(2, beforeVerify.UnverifiedCalls.Count);

        var summary = beforeVerify.ToString();
        Assert.Contains("Setups: 1/2 exercised (1 unused)", summary, StringComparison.Ordinal);
        Assert.Contains("Unused setups:", summary, StringComparison.Ordinal);
        Assert.Contains("Unmatched calls:", summary, StringComparison.Ordinal);
        Assert.Contains("Unverified calls:", summary, StringComparison.Ordinal);

        calc.Verify.Add(2, 3).Once();

        var afterPartialVerify = calc.Sdk.GetDiagnostics();
        Assert.Equal(nameof(ICalculator.TurnOn), Assert.Single(afterPartialVerify.UnverifiedCalls).MethodBase.Name);
        Assert.Equal(nameof(ICalculator.TurnOn), Assert.Single(afterPartialVerify.UnmatchedCalls).MethodBase.Name);

        calc.Verify.TurnOn().Once();

        var afterFullVerify = calc.Sdk.GetDiagnostics();
        Assert.Empty(afterFullVerify.UnverifiedCalls);
        Assert.DoesNotContain("Unverified calls:", afterFullVerify.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ResetCallsMarksSetupsUnusedAndClearsCallLists()
    {
        var calc = new Mock<ICalculator>();
        calc.Add(2, 3).Returns(5);

        Assert.Equal(5, calc.Object.Add(2, 3));
        calc.Object.TurnOn();

        var beforeReset = calc.Sdk.GetDiagnostics();
        Assert.Equal(1, beforeReset.TotalSetups);
        Assert.Equal(1, beforeReset.ExercisedSetups);
        Assert.Empty(beforeReset.UnusedSetups);
        Assert.Single(beforeReset.UnmatchedCalls);
        Assert.Equal(2, beforeReset.UnverifiedCalls.Count);

        calc.Reset(Reset.Calls);

        var afterReset = calc.Sdk.GetDiagnostics();
        Assert.Equal(1, afterReset.TotalSetups);
        Assert.Equal(0, afterReset.ExercisedSetups);
        Assert.Single(afterReset.UnusedSetups);
        Assert.Empty(afterReset.UnmatchedCalls);
        Assert.Empty(afterReset.UnverifiedCalls);
    }

    [Fact]
    public void ResetSetupsClearsRegisteredSetups()
    {
        var calc = new Mock<ICalculator>();
        calc.Add(2, 3).Returns(5);
        calc.Add(4, 5).Returns(9);

        calc.Reset(Reset.Setups);

        var diagnostics = calc.Sdk.GetDiagnostics();
        Assert.Equal(0, diagnostics.TotalSetups);
        Assert.Equal(0, diagnostics.ExercisedSetups);
        Assert.Empty(diagnostics.UnusedSetups);
        Assert.Empty(diagnostics.UnmatchedCalls);
        Assert.Empty(diagnostics.UnverifiedCalls);
    }
}
