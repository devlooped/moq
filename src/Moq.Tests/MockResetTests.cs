using System;
using Moq.Sdk;
using Sample;
using Xunit;

namespace Moq.Tests
{
    public class MockResetTests
    {
        public interface IResettable
        {
            void Reset();
            int Read(int key);
        }

        public interface ISequenceService
        {
            int Next();
        }

        sealed class CustomState
        {
            public CustomState(string value) => Value = value;

            public string Value { get; }
        }

        [Fact]
        public void DefaultResetClearsCallsAndInvokeCountsWhilePreservingSetupsSequenceStateAndConfig()
        {
            var calc = new Mock<ICalculator>();
            calc.Sdk.Name = "calc";
            calc.DefaultValue.Register(() => 99);
            calc.Sdk.State.Set("custom", "kept");
            calc.Add(2, 3).Returns(5);
            calc.Object.Mode = CalculatorMode.Scientific;

            var raised = 0;
            calc.Object.TurnedOn += (_, _) => raised++;

            var seq = new Mock<ISequenceService>();
            seq.Next().ReturnsMany(10, 20, 30);

            Assert.Equal(5, calc.Object.Add(2, 3));
            Assert.Equal(10, seq.Object.Next());
            calc.VerifyAll();
            Assert.NotEmpty(calc.Sdk.Invocations);

            // Default Reset() equals Reset.Calls.
            calc.Reset();
            seq.Reset();

            Assert.Empty(calc.Sdk.Invocations);
            Assert.Empty(seq.Sdk.Invocations);
            calc.VerifyNoOtherCalls();
            Assert.Throws<VerifyException>(() => calc.VerifyAll());

            // Setups remain active, and SequenceBehavior preserves its cursor.
            Assert.Equal(5, calc.Object.Add(2, 3));
            calc.VerifyAll();
            Assert.Equal(20, seq.Object.Next());

            // Auto-tracked properties, event subscriptions, custom state, and config are preserved.
            Assert.Equal(CalculatorMode.Scientific, calc.Object.Mode);
            calc.Object.TurnedOn += Raise.Event();
            Assert.Equal(1, raised);
            Assert.True(calc.Sdk.State.TryGetValue<string>("custom", out var custom));
            Assert.Equal("kept", custom);
            Assert.Equal("calc", calc.Sdk.Name);
            Assert.Equal(99, calc.Object.Add(9, 9));
        }

        [Fact]
        public void ResetSetupsRemovesSetupsAndStubPropertiesWhilePreservingInvocationsEventsStateAndConfig()
        {
            var loose = new Mock<ICalculator>();
            loose.Sdk.Name = "loose-calc";
            loose.DefaultValue.Register(() => 77);
            loose.Add(2, 3).Returns(5);
            loose.Object.Mode = CalculatorMode.Scientific;
            loose.Sdk.State.Set("custom", "kept");
            loose.Sdk.State.Set("_Mode", "user-underscore");
            loose.Sdk.State.Set(new CustomState("typed-kept"));

            var raised = 0;
            loose.Object.TurnedOn += (_, _) => raised++;

            Assert.Equal(5, loose.Object.Add(2, 3));
            Assert.Equal(CalculatorMode.Scientific, loose.Object.Mode);

            loose.Reset(Reset.Setups);

            // Recorded invocations remain verifiable.
            loose.Verify.Add(2, 3).Once();
            Assert.Empty(loose.Sdk.Setups);

            // Setup and auto-tracked stub property value are cleared.
            Assert.Equal(77, loose.Object.Add(2, 3));
            Assert.Equal(default, loose.Object.Mode);

            // Events, custom state (including _Mode), and config are preserved.
            loose.Object.TurnedOn += Raise.Event();
            Assert.Equal(1, raised);
            Assert.True(loose.Sdk.State.TryGetValue<string>("custom", out var custom));
            Assert.Equal("kept", custom);
            Assert.True(loose.Sdk.State.TryGetValue<string>("_Mode", out var underscoreMode));
            Assert.Equal("user-underscore", underscoreMode);
            Assert.True(loose.Sdk.State.TryGetValue<CustomState>(out var typedState));
            Assert.Equal("typed-kept", typedState!.Value);
            Assert.Equal("loose-calc", loose.Sdk.Name);

            // Strict mock throws after setups are removed, while preserving prior calls.
            var strict = new Mock<ICalculator>(MockBehavior.Strict);
            strict.Add(1, 1).Returns(2);
            Assert.Equal(2, strict.Object.Add(1, 1));

            strict.Reset(Reset.Setups);

            strict.Verify.Add(1, 1).Once();
            Assert.Throws<StrictMockException>(() => strict.Object.Add(1, 1));
        }

        [Fact]
        public void ResetCallsAndSetupsClearsCallsSetupsAndStubPropertiesWhilePreservingEventsStateAndConfig()
        {
            var calc = new Mock<ICalculator>();
            calc.Sdk.Name = "calc";
            calc.Add(2, 3).Returns(5);
            calc.Object.Mode = CalculatorMode.Scientific;
            calc.Sdk.State.Set("custom", "kept");

            var raised = 0;
            calc.Object.TurnedOn += (_, _) => raised++;

            Assert.Equal(5, calc.Object.Add(2, 3));

            calc.Reset(Reset.Calls | Reset.Setups);

            Assert.Empty(calc.Sdk.Invocations);
            Assert.Empty(calc.Sdk.Setups);
            calc.Verify.Add(2, 3).Never();
            Assert.Equal(0, calc.Object.Add(2, 3));
            Assert.Equal(default, calc.Object.Mode);

            // Events, custom state, and config remain intact.
            calc.Object.TurnedOn += Raise.Event();
            Assert.Equal(1, raised);
            Assert.True(calc.Sdk.State.TryGetValue<string>("custom", out var custom));
            Assert.Equal("kept", custom);
            Assert.Equal("calc", calc.Sdk.Name);
        }

        [Fact]
        public void ResetStateClearsCustomStateWhilePreservingCallsSetupsPropertiesEventsAndConfig()
        {
            var calc = new Mock<ICalculator>();
            calc.Sdk.Name = "calc";
            calc.DefaultValue.Register(() => 88);
            calc.Add(2, 3).Returns(5);
            calc.Object.Mode = CalculatorMode.Scientific;
            calc.Sdk.State.Set("custom", "val");
            calc.Sdk.State.Set("_Mode", "user-mode");
            calc.Sdk.State.Set("Name", "custom-name");
            calc.Sdk.State.Set(new CustomState("typed"));

            var raised = 0;
            calc.Object.TurnedOn += (_, _) => raised++;

            Assert.Equal(5, calc.Object.Add(2, 3));

            calc.Reset(Reset.State);

            // Custom state (keyed and type-keyed) is cleared.
            Assert.False(calc.Sdk.State.TryGetValue<string>("custom", out _));
            Assert.False(calc.Sdk.State.TryGetValue<string>("_Mode", out _));
            Assert.False(calc.Sdk.State.TryGetValue<string>("Name", out _));
            Assert.False(calc.Sdk.State.TryGetValue<CustomState>(out _));

            // Recorded calls, setups, stub properties, events, and config are preserved.
            calc.Verify.Add(2, 3).Once();
            Assert.Equal(5, calc.Object.Add(2, 3));
            Assert.Equal(CalculatorMode.Scientific, calc.Object.Mode);
            calc.Object.TurnedOn += Raise.Event();
            Assert.Equal(1, raised);
            Assert.Equal("calc", calc.Sdk.Name);
            Assert.Equal(88, calc.Object.Add(9, 9));

            // Strict behavior, CallBase, and attached target are also preserved.
            var strict = new Mock<ICalculator>(MockBehavior.Strict);
            strict.Sdk.State.Set("custom", "val");
            strict.Reset(Reset.State);
            Assert.Equal(MockBehavior.Strict, strict.Behavior);
            Assert.False(strict.Sdk.State.TryGetValue<string>("custom", out _));
            Assert.Throws<StrictMockException>(() => strict.Object.Add(1, 2));

            var baseMock = new Mock<Calculator> { CallBase = true };
            baseMock.Sdk.State.Set("custom", "val");
            baseMock.Reset(Reset.State);
            Assert.True(baseMock.CallBase);
            Assert.Equal(5, baseMock.Object.Add(2, 3));

            var real = new Calculator();
            var wrapped = Mock.Wrap<ICalculator>(real);
            wrapped.Sdk.State.Set("custom", "val");
            wrapped.Reset(Reset.State);
            Assert.Same(real, wrapped.GetTarget());
            Assert.Equal(4, wrapped.Object.Add(2, 2));
        }

        [Fact]
        public void ResetCallsAndStateClearsCallsAndCustomStateWhilePreservingSetupsPropertiesAndEvents()
        {
            var calc = new Mock<ICalculator>();
            calc.Add(2, 3).Returns(5);
            calc.Object.Mode = CalculatorMode.Scientific;
            calc.Sdk.State.Set("custom", "val");
            calc.Sdk.State.Set(new CustomState("typed"));

            var raised = 0;
            calc.Object.TurnedOn += (_, _) => raised++;

            Assert.Equal(5, calc.Object.Add(2, 3));

            calc.Reset(Reset.Calls | Reset.State);

            Assert.Empty(calc.Sdk.Invocations);
            calc.Verify.Add(2, 3).Never();
            Assert.False(calc.Sdk.State.TryGetValue<string>("custom", out _));
            Assert.False(calc.Sdk.State.TryGetValue<CustomState>(out _));

            // Setups, stub properties, and event subscriptions are preserved.
            Assert.Equal(5, calc.Object.Add(2, 3));
            Assert.Equal(CalculatorMode.Scientific, calc.Object.Mode);
            calc.Object.TurnedOn += Raise.Event();
            Assert.Equal(1, raised);
        }

        [Fact]
        public void ResetSetupsAndStateClearsSetupsPropertiesAndCustomStateWhilePreservingCallsAndEvents()
        {
            var calc = new Mock<ICalculator>();
            calc.Add(2, 3).Returns(5);
            calc.Object.Mode = CalculatorMode.Scientific;
            calc.Sdk.State.Set("custom", "val");
            calc.Sdk.State.Set(new CustomState("typed"));

            var raised = 0;
            calc.Object.TurnedOn += (_, _) => raised++;

            Assert.Equal(5, calc.Object.Add(2, 3));

            calc.Reset(Reset.Setups | Reset.State);

            // Setups, stub properties, and custom state are cleared.
            Assert.Empty(calc.Sdk.Setups);
            Assert.Equal(default, calc.Object.Mode);
            Assert.False(calc.Sdk.State.TryGetValue<string>("custom", out _));
            Assert.False(calc.Sdk.State.TryGetValue<CustomState>(out _));

            // Recorded calls and event subscriptions are preserved.
            calc.Verify.Add(2, 3).Once();
            calc.Object.TurnedOn += Raise.Event();
            Assert.Equal(1, raised);
            Assert.Equal(0, calc.Object.Add(2, 3));
        }

        [Fact]
        public void PropertyBehaviorDoesNotCollideWithUnderscoreCustomStateKey()
        {
            var calc = new Mock<ICalculator>();
            calc.Object.Mode = CalculatorMode.Scientific;
            calc.Sdk.State.Set("_Mode", "custom-value");

            Assert.Equal(CalculatorMode.Scientific, calc.Object.Mode);
            Assert.True(calc.Sdk.State.TryGetValue<string>("_Mode", out var value));
            Assert.Equal("custom-value", value);

            calc.Reset(Reset.State);
            Assert.False(calc.Sdk.State.TryGetValue<string>("_Mode", out _));
            Assert.Equal(CalculatorMode.Scientific, calc.Object.Mode);

            calc.Sdk.State.Set("_Mode", "custom-value-2");
            calc.Reset(Reset.Setups);
            Assert.Equal(default, calc.Object.Mode);
            Assert.True(calc.Sdk.State.TryGetValue<string>("_Mode", out value));
            Assert.Equal("custom-value-2", value);
        }

        [Fact]
        public void ResetAllClearsCallsSetupsAndTransientStateWhilePreservingConfiguration()
        {
            var calc = new Mock<ICalculator>();
            calc.Sdk.Name = "named-calc";
            calc.DefaultValue.Register(() => 77);
            calc.Sdk.State.Set("custom", "transient");
            calc.Sdk.State.Set(new CustomState("transient-typed"));
            calc.Add(2, 3).Returns(5);
            calc.Object.Mode = CalculatorMode.Scientific;

            var raised = 0;
            calc.Object.TurnedOn += (_, _) => raised++;

            Assert.Equal(5, calc.Object.Add(2, 3));
            Assert.Equal(CalculatorMode.Scientific, calc.Object.Mode);
            calc.Object.TurnedOn += Raise.Event();
            Assert.Equal(1, raised);

            calc.Reset(Reset.All);

            Assert.Empty(calc.Sdk.Invocations);
            Assert.Empty(calc.Sdk.Setups);
            calc.Verify.Add(2, 3).Never();

            // Transient state cleared: property value, event subscription, and custom state.
            Assert.Equal(default, calc.Object.Mode);
            calc.Object.TurnedOn += Raise.Event();
            Assert.Equal(1, raised);
            Assert.False(calc.Sdk.State.TryGetValue<string>("custom", out _));
            Assert.False(calc.Sdk.State.TryGetValue<CustomState>(out _));

            // Configuration preserved: Name and DefaultValue provider (with registered default).
            Assert.Equal("named-calc", calc.Sdk.Name);
            Assert.Equal(77, calc.Object.Add(2, 3));

            // Cloning / verifier clones continue to work after Reset.All (including DynamicProxy .ctor state).
            Verify.Called(calc).Add(2, 3);
        }

        [Fact]
        public void ResetAllPreservesStrictBehaviorCallBaseAndAttachedTarget()
        {
            // Strict behavior preserved.
            var strict = new Mock<ICalculator>(MockBehavior.Strict);
            strict.Add(1, 2).Returns(3);
            Assert.Equal(3, strict.Object.Add(1, 2));

            strict.Reset(Reset.All);

            Assert.Equal(MockBehavior.Strict, strict.Behavior);
            Assert.Throws<StrictMockException>(() => strict.Object.Add(1, 2));

            // CallBase preserved on class mocks.
            var baseMock = new Mock<Calculator> { CallBase = true };
            baseMock.Add(2, 3).Returns(99);
            Assert.Equal(99, baseMock.Object.Add(2, 3));

            baseMock.Reset(Reset.All);

            Assert.True(baseMock.CallBase);
            Assert.Equal(5, baseMock.Object.Add(2, 3));

            // Attached target preserved for Mock.Wrap / SetTarget.
            var real = new Calculator();
            var wrapped = Mock.Wrap<ICalculator>(real);
            wrapped.Add(2, 2).Returns(5);
            Assert.Equal(5, wrapped.Object.Add(2, 2));

            wrapped.Reset(Reset.All);

            Assert.Same(real, wrapped.GetTarget());
            Assert.Equal(4, wrapped.Object.Add(2, 2));
        }

        [Fact]
        public void StaticMockResetHelpersWork()
        {
            var calc = new Mock<ICalculator>();
            calc.Add(1, 2).Returns(10);
            calc.Object.Mode = CalculatorMode.Scientific;
            Assert.Equal(10, calc.Object.Add(1, 2));

            Mock.Reset(calc);
            Assert.Empty(calc.Sdk.Invocations);
            Assert.Equal(10, calc.Object.Add(1, 2));
            Assert.Equal(CalculatorMode.Scientific, calc.Object.Mode);

            Mock.Reset(calc, Reset.All);
            Assert.Empty(calc.Sdk.Invocations);
            Assert.Empty(calc.Sdk.Setups);
            Assert.Equal(0, calc.Object.Add(1, 2));
            Assert.Equal(default, calc.Object.Mode);
        }

        [Fact]
        public void ContractResetMethodTakesPrecedenceOverIMockResetExtension()
        {
            var mock = new Mock<IResettable>();
            var callbackRan = false;

            // Generated IMock<IResettable>.Reset() extension takes precedence over IMock.Reset(Reset = Calls).
            mock.Reset().Callback(() => callbackRan = true);
            mock.Read(1).Returns(42);

            mock.Object.Reset();
            Assert.True(callbackRan);
            Assert.Equal(42, mock.Object.Read(1));
            mock.Verify.Reset().Once();
            mock.Verify.Read(1).Once();

            // Explicit IMock cast or static Mock.Reset resets the mock.
            ((IMock)mock).Reset();
            mock.Verify.Reset().Never();
            mock.Verify.Read(1).Never();
            Assert.Equal(42, mock.Object.Read(1));

            Mock.Reset(mock, Reset.All);
            mock.Verify.Read(1).Never();
            Assert.Equal(0, mock.Object.Read(1));
        }

        [Fact]
        public void ResetRejectsNullMock()
        {
            Assert.Throws<ArgumentNullException>("mock", () => ResetExtensions.Reset(null!));
            Assert.Throws<ArgumentNullException>("mock", () => Mock.Reset(null!));
            Assert.Throws<ArgumentNullException>("mock", () => Mock.Reset(null!, Reset.All));
        }
    }
}
