using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Stunts;
using Xunit;

namespace Moq.Sdk.Tests
{
    public class MockDiagnosticsTests
    {
        [Fact]
        public void GetDiagnosticsThrowsOnNullRuntime()
        {
            IMockRuntime runtime = null!;

            Assert.Throws<ArgumentNullException>("runtime", () => runtime.GetDiagnostics());
        }

        [Fact]
        public void ConstructorValidatesArguments()
        {
            var emptySetups = Array.Empty<IMockSetup>();
            var emptyCalls = Array.Empty<IMethodInvocation>();

            Assert.Throws<ArgumentNullException>("unusedSetups", () => new MockDiagnostics(null!, emptyCalls, emptyCalls, 0, 0));
            Assert.Throws<ArgumentNullException>("unmatchedCalls", () => new MockDiagnostics(emptySetups, null!, emptyCalls, 0, 0));
            Assert.Throws<ArgumentNullException>("unverifiedCalls", () => new MockDiagnostics(emptySetups, emptyCalls, null!, 0, 0));
            Assert.Throws<ArgumentOutOfRangeException>("totalSetups", () => new MockDiagnostics(emptySetups, emptyCalls, emptyCalls, -1, 0));
            Assert.Throws<ArgumentOutOfRangeException>("exercisedSetups", () => new MockDiagnostics(emptySetups, emptyCalls, emptyCalls, 1, -1));
            Assert.Throws<ArgumentOutOfRangeException>("exercisedSetups", () => new MockDiagnostics(emptySetups, emptyCalls, emptyCalls, 1, 2));

            var valid = new MockDiagnostics(emptySetups, emptyCalls, emptyCalls, 2, 2);
            Assert.Equal(2, valid.TotalSetups);
            Assert.Equal(2, valid.ExercisedSetups);
        }

        [Fact]
        public void CleanMockReturnsZeroCountsAndHeaderOnlyToString()
        {
            var mock = new InvokableFakeMock();

            var diagnostics = mock.Runtime.GetDiagnostics();

            Assert.Equal(0, diagnostics.TotalSetups);
            Assert.Equal(0, diagnostics.ExercisedSetups);
            Assert.Empty(diagnostics.UnusedSetups);
            Assert.Empty(diagnostics.UnmatchedCalls);
            Assert.Empty(diagnostics.UnverifiedCalls);
            Assert.Equal("Setups: 0/0 exercised", diagnostics.ToString());
        }

        [Fact]
        public void TracksExercisedUnusedUnmatchedAndUnverifiedCalls()
        {
            var mock = new InvokableFakeMock();
            var toStringMethod = typeof(object).GetMethod(nameof(object.ToString))!;
            var hashCodeMethod = typeof(object).GetMethod(nameof(object.GetHashCode))!;
            var getTypeMethod = typeof(object).GetMethod(nameof(object.GetType))!;

            var usedSetup = new MockSetup(new MethodInvocation(mock, toStringMethod), Array.Empty<IArgumentMatcher>());
            var unusedSetup = new MockSetup(new MethodInvocation(mock, hashCodeMethod), Array.Empty<IArgumentMatcher>());
            mock.Runtime.GetPipeline(usedSetup);
            mock.Runtime.GetPipeline(unusedSetup);

            var matchedCall = new MethodInvocation(mock, toStringMethod);
            var unmatchedCall = new MethodInvocation(mock, getTypeMethod);
            mock.Invoke(matchedCall);
            mock.Invoke(unmatchedCall);

            var beforeVerify = mock.Runtime.GetDiagnostics();
            Assert.Equal(2, beforeVerify.TotalSetups);
            Assert.Equal(1, beforeVerify.ExercisedSetups);
            Assert.Same(unusedSetup, Assert.Single(beforeVerify.UnusedSetups));
            Assert.Same(unmatchedCall, Assert.Single(beforeVerify.UnmatchedCalls));
            Assert.Equal(2, beforeVerify.UnverifiedCalls.Count);
            Assert.Same(matchedCall, beforeVerify.UnverifiedCalls[0]);
            Assert.Same(unmatchedCall, beforeVerify.UnverifiedCalls[1]);

            MockRecordingBehavior.MarkVerified(mock.Runtime, matchedCall);

            var afterVerify = mock.Runtime.GetDiagnostics();
            Assert.Equal(2, afterVerify.TotalSetups);
            Assert.Equal(1, afterVerify.ExercisedSetups);
            Assert.Same(unusedSetup, Assert.Single(afterVerify.UnusedSetups));
            Assert.Same(unmatchedCall, Assert.Single(afterVerify.UnmatchedCalls));
            Assert.Same(unmatchedCall, Assert.Single(afterVerify.UnverifiedCalls));

            var text = afterVerify.ToString();
            Assert.Contains("Setups: 1/2 exercised (1 unused)", text, StringComparison.Ordinal);
            Assert.Contains("Unused setups:", text, StringComparison.Ordinal);
            Assert.Contains($"  - {unusedSetup}", text, StringComparison.Ordinal);
            Assert.Contains("Unmatched calls:", text, StringComparison.Ordinal);
            Assert.Contains($"  - {unmatchedCall}", text, StringComparison.Ordinal);
            Assert.Contains("Unverified calls:", text, StringComparison.Ordinal);
        }

        [Fact]
        public void ToStringIncludesOnlyNonEmptySections()
        {
            var mock = new InvokableFakeMock();
            var toStringMethod = typeof(object).GetMethod(nameof(object.ToString))!;
            var setup = new MockSetup(new MethodInvocation(mock, toStringMethod), Array.Empty<IArgumentMatcher>());
            mock.Runtime.GetPipeline(setup);

            var call = new MethodInvocation(mock, toStringMethod);
            mock.Invoke(call);
            MockRecordingBehavior.MarkVerified(mock.Runtime, call);

            var diagnostics = mock.Runtime.GetDiagnostics();
            var text = diagnostics.ToString();

            Assert.Equal("Setups: 1/1 exercised", text);
            Assert.DoesNotContain("unused", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Unused setups:", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Unmatched calls:", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Unverified calls:", text, StringComparison.Ordinal);
        }

        [Fact]
        public void CustomRuntimeWithoutHistoryFallsBackToScanningInvocations()
        {
            var runtime = new CustomRuntime();
            var toStringMethod = typeof(object).GetMethod(nameof(object.ToString))!;
            var hashCodeMethod = typeof(object).GetMethod(nameof(object.GetHashCode))!;
            var getTypeMethod = typeof(object).GetMethod(nameof(object.GetType))!;

            var matchedSetup = new MockSetup(new MethodInvocation(runtime.Object, toStringMethod), Array.Empty<IArgumentMatcher>());
            var unusedSetup = new MockSetup(new MethodInvocation(runtime.Object, hashCodeMethod), Array.Empty<IArgumentMatcher>());
            runtime.AddPipeline(new CustomPipeline(matchedSetup));
            runtime.AddPipeline(new CustomPipeline(unusedSetup));

            var matchedCall = new MethodInvocation(runtime.Object, toStringMethod);
            var unmatchedCall = new MethodInvocation(runtime.Object, getTypeMethod);
            runtime.Invocations.Add(matchedCall);
            runtime.Invocations.Add(unmatchedCall);

            Assert.False(MockRecordingBehavior.TracksReturns(runtime));

            var diagnostics = runtime.GetDiagnostics();
            Assert.Equal(2, diagnostics.TotalSetups);
            Assert.Equal(1, diagnostics.ExercisedSetups);
            Assert.Same(unusedSetup, Assert.Single(diagnostics.UnusedSetups));
            Assert.Same(unmatchedCall, Assert.Single(diagnostics.UnmatchedCalls));
            Assert.Equal(2, diagnostics.UnverifiedCalls.Count);
            Assert.Same(matchedCall, diagnostics.UnverifiedCalls[0]);
            Assert.Same(unmatchedCall, diagnostics.UnverifiedCalls[1]);
        }

        sealed class InvokableFakeMock : FakeMock
        {
            public IMethodReturn Invoke(IMethodInvocation invocation)
                => Pipeline.Invoke(invocation);
        }

        sealed class CustomPipeline : IMockBehaviorPipeline
        {
            public CustomPipeline(IMockSetup setup) => Setup = setup;

            public ObservableCollection<IMockBehavior> Behaviors { get; } = new ObservableCollection<IMockBehavior>();

            public IMockSetup Setup { get; }

            public bool AppliesTo(IMethodInvocation invocation) => Setup.AppliesTo(invocation);

            public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next) => next(invocation);
        }

        sealed class CustomRuntime : IMockRuntime
        {
            readonly List<IMockBehaviorPipeline> setups = new List<IMockBehaviorPipeline>();

            public IList<IStuntBehavior> Behaviors { get; } = new List<IStuntBehavior>();

            public ICollection<IMethodInvocation> Invocations { get; } = new List<IMethodInvocation>();

            public object Object { get; } = new object();

            public StateBag State { get; set; } = new StateBag();

            public IEnumerable<IMockBehaviorPipeline> Setups => setups;

            public void AddPipeline(IMockBehaviorPipeline pipeline) => setups.Add(pipeline);

            public IMockBehaviorPipeline GetPipeline(IMockSetup setup)
                => setups.First(p => p.Setup.Equals(setup));
        }
    }
}
