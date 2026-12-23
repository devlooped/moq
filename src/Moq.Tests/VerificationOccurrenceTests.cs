using System;
using Moq.Sdk;
using Sample;
using Xunit;

namespace Moq.Tests
{
    public class VerificationOccurrenceTests
    {
        public interface IParent
        {
            IChild Child { get; }
        }

        public interface IChild
        {
            int Value { get; }
        }

        [Fact]
        public void TypedVerificationAtMostOnce()
        {
            var calc = new Mock<ICalculator>();

            calc.Verify.TurnOn().AtMostOnce();

            calc.Object.TurnOn();
            calc.Verify.TurnOn().AtMostOnce();

            calc.Object.TurnOn();
            var ex = Assert.Throws<VerifyException>(() => calc.Verify.TurnOn().AtMostOnce());
            Assert.Equal("Expected at most 1 calls to TurnOn, found 2.", ex.Message);
        }

        [Fact]
        public void TypedVerificationAtLeast()
        {
            var calc = new Mock<ICalculator>();

            var ex0 = Assert.Throws<VerifyException>(() => calc.Verify.TurnOn().AtLeast(2));
            Assert.Equal("Expected at least 2 calls to TurnOn, found 0.", ex0.Message);

            calc.Object.TurnOn();
            var ex1 = Assert.Throws<VerifyException>(() => calc.Verify.TurnOn().AtLeast(2));
            Assert.Equal("Expected at least 2 calls to TurnOn, found 1.", ex1.Message);

            calc.Object.TurnOn();
            calc.Verify.TurnOn().AtLeast(2);

            calc.Object.TurnOn();
            calc.Verify.TurnOn().AtLeast(2);
        }

        [Fact]
        public void TypedVerificationAtMost()
        {
            var calc = new Mock<ICalculator>();

            calc.Verify.TurnOn().AtMost(0);
            calc.Verify.TurnOn().AtMost(2);

            calc.Object.TurnOn();
            var ex0 = Assert.Throws<VerifyException>(() => calc.Verify.TurnOn().AtMost(0));
            Assert.Equal("Expected 0 calls to TurnOn, found 1.", ex0.Message);
            calc.Verify.TurnOn().AtMost(2);

            calc.Object.TurnOn();
            calc.Verify.TurnOn().AtMost(2);

            calc.Object.TurnOn();
            var ex2 = Assert.Throws<VerifyException>(() => calc.Verify.TurnOn().AtMost(2));
            Assert.Equal("Expected at most 2 calls to TurnOn, found 3.", ex2.Message);
        }

        [Fact]
        public void TypedVerificationBetween()
        {
            var calc = new Mock<ICalculator>();

            var exLow = Assert.Throws<VerifyException>(() => calc.Verify.TurnOn().Between(2, 3));
            Assert.Equal("Expected between 2 and 3 calls to TurnOn, found 0.", exLow.Message);

            calc.Object.TurnOn();
            var exOne = Assert.Throws<VerifyException>(() => calc.Verify.TurnOn().Between(2, 3));
            Assert.Equal("Expected between 2 and 3 calls to TurnOn, found 1.", exOne.Message);

            calc.Object.TurnOn();
            calc.Verify.TurnOn().Between(2, 3);

            calc.Object.TurnOn();
            calc.Verify.TurnOn().Between(2, 3);

            calc.Object.TurnOn();
            var exHigh = Assert.Throws<VerifyException>(() => calc.Verify.TurnOn().Between(2, 3));
            Assert.Equal("Expected between 2 and 3 calls to TurnOn, found 4.", exHigh.Message);
        }

        [Fact]
        public void TypedVerificationOccurs()
        {
            var calc = new Mock<ICalculator>();

            var exDefault = Assert.Throws<VerifyException>(() => calc.Verify.TurnOn().Occurs(default));
            Assert.Equal("Expected at least 1 calls to TurnOn, found 0.", exDefault.Message);

            var exBetween = Assert.Throws<VerifyException>(() => calc.Verify.TurnOn().Occurs(Times.Between(1, 2)));
            Assert.Equal("Expected between 1 and 2 calls to TurnOn, found 0.", exBetween.Message);

            calc.Object.TurnOn();
            calc.Verify.TurnOn().Occurs(Times.Once);
            calc.Verify.TurnOn().Occurs(Times.Between(1, 2));
            calc.Verify.TurnOn().Occurs(Times.AtMostOnce);

            calc.Object.TurnOn();
            calc.Verify.TurnOn().Occurs(Times.Between(1, 2));
            calc.Verify.TurnOn().Occurs(Times.AtLeast(2));

            calc.Object.TurnOn();
            var exHigh = Assert.Throws<VerifyException>(() => calc.Verify.TurnOn().Occurs(Times.Between(1, 2)));
            Assert.Equal("Expected between 1 and 2 calls to TurnOn, found 3.", exHigh.Message);
        }

        [Fact]
        public void TypedVerificationCustomFailureMessages()
        {
            var calc = new Mock<ICalculator>();

            // Failing assertions with 0 calls
            Assert.Equal("once msg", Assert.Throws<VerifyException>(() => calc.Verify.TurnOn().Once("once msg")).Message);
            Assert.Equal("at least once msg", Assert.Throws<VerifyException>(() => calc.Verify.TurnOn().AtLeastOnce("at least once msg")).Message);
            Assert.Equal("exactly msg", Assert.Throws<VerifyException>(() => calc.Verify.TurnOn().Exactly(2, "exactly msg")).Message);
            Assert.Equal("at least msg", Assert.Throws<VerifyException>(() => calc.Verify.TurnOn().AtLeast(2, "at least msg")).Message);
            Assert.Equal("between msg", Assert.Throws<VerifyException>(() => calc.Verify.TurnOn().Between(1, 2, "between msg")).Message);
            Assert.Equal("occurs msg", Assert.Throws<VerifyException>(() => calc.Verify.TurnOn().Occurs(Times.Once, "occurs msg")).Message);

            // Passing assertions with 0 calls
            calc.Verify.TurnOn().Never("never msg");
            calc.Verify.TurnOn().AtMostOnce("at most once msg");
            calc.Verify.TurnOn().AtMost(1, "at most msg");

            // 1 call
            calc.Object.TurnOn();
            calc.Verify.TurnOn().Once("once msg");
            calc.Verify.TurnOn().AtLeastOnce("at least once msg");
            calc.Verify.TurnOn().AtMostOnce("at most once msg");
            calc.Verify.TurnOn().Exactly(1, "exactly msg");
            calc.Verify.TurnOn().AtLeast(1, "at least msg");
            calc.Verify.TurnOn().AtMost(1, "at most msg");
            calc.Verify.TurnOn().Between(1, 2, "between msg");
            calc.Verify.TurnOn().Occurs(Times.Once, "occurs msg");

            Assert.Equal("never msg", Assert.Throws<VerifyException>(() => calc.Verify.TurnOn().Never("never msg")).Message);

            // 2 calls
            calc.Object.TurnOn();
            Assert.Equal("at most once msg", Assert.Throws<VerifyException>(() => calc.Verify.TurnOn().AtMostOnce("at most once msg")).Message);
            Assert.Equal("at most msg", Assert.Throws<VerifyException>(() => calc.Verify.TurnOn().AtMost(1, "at most msg")).Message);
            Assert.Equal("once msg", Assert.Throws<VerifyException>(() => calc.Verify.TurnOn().Once("once msg")).Message);
            Assert.Equal("occurs msg", Assert.Throws<VerifyException>(() => calc.Verify.TurnOn().Occurs(Times.AtMostOnce, "occurs msg")).Message);

            // Null custom message falls back to default message
            var fallback = Assert.Throws<VerifyException>(() => calc.Verify.TurnOn().Once(null));
            Assert.Equal("Expected 1 calls to TurnOn, found 2.", fallback.Message);
        }

        [Fact]
        public void SetupOccurrenceConstraintsWithVerifyCalled()
        {
            var atMostOnce = new Mock<ICalculator>();
            atMostOnce.Add(1, 2).Returns(3).AtMostOnce();
            Verify.Called(atMostOnce);
            atMostOnce.Object.Add(1, 2);
            Verify.Called(atMostOnce);
            atMostOnce.Object.Add(1, 2);
            Assert.Throws<VerifyException>(() => Verify.Called(atMostOnce));

            var atLeast = new Mock<ICalculator>();
            atLeast.Add(1, 2).Returns(3).AtLeast(2);
            atLeast.Object.Add(1, 2);
            Assert.Throws<VerifyException>(() => Verify.Called(atLeast));
            atLeast.Object.Add(1, 2);
            Verify.Called(atLeast);
            atLeast.Object.Add(1, 2);
            Verify.Called(atLeast);

            var atMost = new Mock<ICalculator>();
            atMost.Add(1, 2).Returns(3).AtMost(2);
            Verify.Called(atMost);
            atMost.Object.Add(1, 2);
            atMost.Object.Add(1, 2);
            Verify.Called(atMost);
            atMost.Object.Add(1, 2);
            Assert.Throws<VerifyException>(() => Verify.Called(atMost));

            var between = new Mock<ICalculator>();
            between.Add(1, 2).Returns(3).Between(2, 3);
            between.Object.Add(1, 2);
            Assert.Throws<VerifyException>(() => Verify.Called(between));
            between.Object.Add(1, 2);
            Verify.Called(between);
            between.Object.Add(1, 2);
            Verify.Called(between);
            between.Object.Add(1, 2);
            Assert.Throws<VerifyException>(() => Verify.Called(between));

            var occurs = new Mock<ICalculator>();
            occurs.Add(1, 2).Returns(3).Occurs(Times.Between(1, 2));
            Assert.Throws<VerifyException>(() => Verify.Called(occurs));
            occurs.Object.Add(1, 2);
            Verify.Called(occurs);
            occurs.Object.Add(1, 2);
            Verify.Called(occurs);
            occurs.Object.Add(1, 2);
            Assert.Throws<VerifyException>(() => Verify.Called(occurs));
        }

        [Fact]
        public void VerifierOccurrenceConstraintsWithVerifyCalls()
        {
            var calc = new Mock<ICalculator>();
            calc.Add(2, 3).Returns(5);

            Verify.Calls(calc).Add(2, 3).AtMostOnce();
            Verify.Calls(calc).Add(2, 3).AtMost(2);
            Assert.Throws<VerifyException>(() => Verify.Calls(calc).Add(2, 3).AtLeast(2));
            Assert.Throws<VerifyException>(() => Verify.Calls(calc).Add(2, 3).Between(1, 2));
            Assert.Throws<VerifyException>(() => Verify.Calls(calc).Add(2, 3).Occurs(Times.Between(1, 2)));

            calc.Object.Add(2, 3);
            Verify.Calls(calc).Add(2, 3).AtMostOnce();
            Verify.Calls(calc).Add(2, 3).Between(1, 2);
            Verify.Calls(calc).Add(2, 3).Occurs(Times.Between(1, 2));

            calc.Object.Add(2, 3);
            Assert.Throws<VerifyException>(() => Verify.Calls(calc).Add(2, 3).AtMostOnce());
            Verify.Calls(calc).Add(2, 3).AtLeast(2);
            Verify.Calls(calc).Add(2, 3).AtMost(2);
            Verify.Calls(calc).Add(2, 3).Between(1, 2);
            Verify.Calls(calc).Add(2, 3).Occurs(Times.Between(1, 2));

            calc.Object.Add(2, 3);
            Assert.Throws<VerifyException>(() => Verify.Calls(calc).Add(2, 3).AtMost(2));
            Assert.Throws<VerifyException>(() => Verify.Calls(calc).Add(2, 3).Between(1, 2));
            Assert.Throws<VerifyException>(() => Verify.Calls(calc).Add(2, 3).Occurs(Times.Between(1, 2)));
        }

        [Fact]
        public void RecursiveVerificationChainsWithOccurrenceVerbsAndMessages()
        {
            var parent = new Mock<IParent>();
            parent.Child.Value.Returns(42);

            parent.Verify.Child.Value.Get().AtMostOnce("too many child reads");
            Assert.Equal(
                "child value must be read",
                Assert.Throws<VerifyException>(() => parent.Verify.Child.Value.Get().AtLeast(1, "child value must be read")).Message);

            _ = parent.Object.Child.Value;
            parent.Verify.Child.Value.Get().AtMostOnce("too many child reads");
            parent.Verify.Child.Value.Get().Between(1, 2, "out of range");
            parent.Verify.Child.Value.Get().Occurs(Times.Between(1, 2), "out of range");

            _ = parent.Object.Child.Value;
            parent.Verify.Child.Value.Get().Between(1, 2, "out of range");
            parent.Verify.Child.Value.Get().AtLeast(2, "need at least two");
            parent.Verify.Child.Value.Get().AtMost(2, "need at most two");

            var exCustom = Assert.Throws<VerifyException>(() => parent.Verify.Child.Value.Get().AtMostOnce("too many child reads"));
            Assert.Equal("too many child reads", exCustom.Message);

            var exDefault = Assert.Throws<VerifyException>(() => parent.Verify.Child.Value.Get().AtMostOnce());
            Assert.Equal("Expected at most 1 calls to Child.Value, found 2.", exDefault.Message);

            _ = parent.Object.Child.Value;
            var exBetweenDefault = Assert.Throws<VerifyException>(() => parent.Verify.Child.Value.Get().Between(1, 2));
            Assert.Equal("Expected between 1 and 2 calls to Child.Value, found 3.", exBetweenDefault.Message);
            Assert.Equal(
                "out of range",
                Assert.Throws<VerifyException>(() => parent.Verify.Child.Value.Get().Between(1, 2, "out of range")).Message);
        }

        [Fact]
        public void InvalidCountsThrowArgumentOutOfRangeException()
        {
            var calc = new Mock<ICalculator>();

            Assert.Throws<ArgumentOutOfRangeException>(() => calc.Verify.TurnOn().Exactly(-1));
            Assert.Throws<ArgumentOutOfRangeException>(() => calc.Verify.TurnOn().Exactly(-1, "msg"));
            Assert.Throws<ArgumentOutOfRangeException>(() => calc.Verify.TurnOn().AtLeast(0));
            Assert.Throws<ArgumentOutOfRangeException>(() => calc.Verify.TurnOn().AtLeast(-1));
            Assert.Throws<ArgumentOutOfRangeException>(() => calc.Verify.TurnOn().AtLeast(-1, "msg"));
            Assert.Throws<ArgumentOutOfRangeException>(() => calc.Verify.TurnOn().AtMost(-1));
            Assert.Throws<ArgumentOutOfRangeException>(() => calc.Verify.TurnOn().AtMost(-1, "msg"));
            Assert.Throws<ArgumentOutOfRangeException>(() => calc.Verify.TurnOn().Between(-1, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => calc.Verify.TurnOn().Between(-1, 1, "msg"));
            Assert.Throws<ArgumentOutOfRangeException>(() => calc.Verify.TurnOn().Between(3, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => calc.Verify.TurnOn().Between(3, 1, "msg"));

            Assert.Throws<ArgumentOutOfRangeException>(() => calc.TurnOn().AtLeast(0));
            Assert.Throws<ArgumentOutOfRangeException>(() => calc.TurnOn().AtLeast(-1));
            Assert.Throws<ArgumentOutOfRangeException>(() => calc.TurnOn().AtMost(-1));
            Assert.Throws<ArgumentOutOfRangeException>(() => calc.TurnOn().Between(-1, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => calc.TurnOn().Between(3, 1));
        }

        [Fact]
        public void RootVerificationWithoutMemberThrowsInvalidOperationException()
        {
            var calc = new Mock<ICalculator>();

            Assert.Throws<InvalidOperationException>(() => calc.Verify.Once());
            Assert.Throws<InvalidOperationException>(() => calc.Verify.AtMostOnce("msg"));
            Assert.Throws<InvalidOperationException>(() => calc.Verify.Occurs(Times.Between(1, 2), "msg"));
        }
    }
}
