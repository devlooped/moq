using System;
using Moq.Sdk;
using Sample;
using Xunit;

namespace Moq.Tests
{
    public class VerificationAuditAndOrderTests
    {
        public interface IAuditService
        {
            int Score(int value);
            void Notify();
            void Log(string message);
        }

        public interface IParent
        {
            IChild Child { get; }
        }

        public interface IChild
        {
            int Value { get; }
            void Ping();
        }

        public interface ICollidingAuditContract
        {
            int VerifyAll();
            int VerifyNoOtherCalls();
        }

        public interface ILocated
        {
            int Read(int __file);
            int Read(string __line);
            int Lookup(int id);
            int Lookup(int id, string name);
            void Reset();
            void Save(int id, string name);
            int Once(int id);
            int Sum(params int[] values);
            int Value { get; set; }
            int Total { get; }
            int this[int key] { get; set; }
        }

        [Fact]
        public void VerifyAllIdentifiesEachSetupAtItsOriginalCall()
        {
            var mock = new Mock<ILocated>();
#line 101 "Setups.cs"
            mock.Read(1)
                .Returns(42);
            mock.Read((string name) => name.Length > 0);
            mock.Save(id => id > 0, name => name != "ignored");
            ILocated.Once(mock, id => id > 1);
            mock.Save(Arg.AnyArgs()).Returns();
#line default
            var failure = Assert.Throws<VerifyException>(() => mock.VerifyAll());
            Assert.Equal(5, failure.Setups.Length);
            foreach (var line in new[] { 101, 103, 104, 105, 106 })
                Assert.Contains($"Setups.cs:{line}", failure.Message);
            Assert.DoesNotContain(".g.cs", failure.Message);
        }

        [Fact]
        public void ShorterOverloadUsesReturnsAndLongerOverloadKeepsItsStringArgument()
        {
            var mock = new Mock<ILocated>();
#line 110 "Overloads.cs"
            var shorter = mock.Lookup(id => id > 0);
            shorter.Returns(1);
            mock.Lookup(2, "two").Returns(2);
            mock.Reset();
#line default
            var failure = Assert.Throws<VerifyException>(() => mock.VerifyAll());
            Assert.DoesNotContain("Overloads.cs:110", failure.Message);
            Assert.Contains("Overloads.cs:111", failure.Message);
            Assert.Contains("Reset() at ", failure.Message);
            Assert.Contains("Overloads.cs:112", failure.Message);
            Assert.Contains("Overloads.cs:113", failure.Message);
            Assert.Equal(1, mock.Object.Lookup(1));
            Assert.Equal(2, mock.Object.Lookup(2, "two"));
            mock.Verify.Lookup(2, "two").Once();
        }

        [Fact]
        public void FluentOperationsFillInMissingLocationsAndIndexersStayLazy()
        {
            var mock = new Mock<ILocated>();
            var property = mock.Value;
#line 201 "Properties.cs"
            var item = mock[1];
#line default
            Assert.Empty(mock.Sdk.Setups);
            var sum = mock.Sum(1, 2, 3);
#line 210 "Properties.cs"
            sum.Returns(6);
            property.Returns(() => 7);
            property.Set(8);
            item.Set(9);
            mock[2] = 10;
            mock.Total.Get().Once();
#line default
            var failure = Assert.Throws<VerifyException>(() => mock.VerifyAll());
            Assert.Equal(6, failure.Setups.Length);
            foreach (var line in new[] { 201, 210, 211, 212, 214, 215 })
                Assert.Contains($"Properties.cs:{line}", failure.Message);
            Assert.Equal(6, mock.Object.Sum(1, 2, 3));
            mock.Verify.Sum(1, 2, 3).Once();
        }

        [Fact]
        public void LocationDoesNotAffectIdentityOrAppearOnDirectPropertyAssignment()
        {
            var mock = new Mock<ILocated>();
            var first = mock.Read(1).Sdk;
            var second = mock.Read(1).Sdk;
            Assert.Equal(first, second);
            Assert.Equal(first.GetHashCode(), second.GetHashCode());
            Assert.Single(mock.Sdk.Setups);

            var other = new Mock<ILocated>();
            other.Value = 4;
            var failure = Assert.Throws<VerifyException>(() => other.VerifyAll());
            Assert.DoesNotContain(" at ", failure.Message);
        }

        [Fact]
        public void VerifyAllPassesWhenAllSetupsSatisfiedAndFailsWhenMissing()
        {
            var svc = new Mock<IAuditService>();
            svc.Score(1).Returns(10);
            svc.Score(2).Returns(20);
            svc.Notify().Exactly(2);
            svc.Log("unused").Never();

            svc.Object.Score(1);
            var missing = Assert.Throws<VerifyException>(() => svc.VerifyAll());
            Assert.Contains("VerifyAll failed", missing.Message);
            Assert.Equal(2, missing.Setups.Length);

            svc.Object.Score(2);
            svc.Object.Notify();
            Assert.Throws<VerifyException>(() => Verify.All(svc));

            svc.Object.Notify();
            svc.VerifyAll();
            Verify.All(svc);
            Mock.VerifyAll(svc);

            // Violating a .Never() setup causes VerifyAll to fail.
            svc.Object.Log("unused");
            var violated = Assert.Throws<VerifyException>(() => Mock.VerifyAll(svc));
            Assert.Single(violated.Setups);
        }

        [Fact]
        public void VerifyAllRejectsNullMock()
        {
            Assert.Throws<ArgumentNullException>(() => MockVerificationExtensions.VerifyAll(null!));
            Assert.Throws<ArgumentNullException>(() => Verify.All(null!));
            Assert.Throws<ArgumentNullException>(() => Mock.VerifyAll(null!));
        }

        [Fact]
        public void VerifyNoOtherCallsDetectsUnverifiedCallsAndPassesOnceVerified()
        {
            var svc = new Mock<IAuditService>();
            svc.Object.Score(1);
            svc.Object.Notify();
            svc.Object.Log("hello");

            // Typed verification
            svc.Verify.Score(1).Once();
            var ex1 = Assert.Throws<VerifyException>(() => svc.VerifyNoOtherCalls());
            Assert.Contains("2 unverified call(s)", ex1.Message);

            // Lambda Verify.Called
            Verify.Called(() => svc.Object.Notify(), 1);
            var ex2 = Assert.Throws<VerifyException>(() => Verify.NoOtherCalls(svc));
            Assert.Contains("1 unverified call(s)", ex2.Message);

            // Lambda Verify.Calls
            Verify.Calls(() => svc.Object.Log("hello"), calls => Assert.Single(calls));

            svc.VerifyNoOtherCalls();
            Verify.NoOtherCalls(svc);
            Mock.VerifyNoOtherCalls(svc);
        }

        [Fact]
        public void VerifyNoOtherCallsWorksWithVerifierClonesAndRecursiveChains()
        {
            var svc = new Mock<IAuditService>();
            svc.Object.Score(1);
            svc.Object.Notify();

            Verify.Called(svc).Score(1);
            Assert.Throws<VerifyException>(() => svc.VerifyNoOtherCalls());

            Verify.Calls(svc).Notify().Once();
            svc.VerifyNoOtherCalls();

            var parent = new Mock<IParent>();
            parent.Child.Value.Returns(42);
            _ = parent.Object.Child.Value;

            Assert.Throws<VerifyException>(() => parent.VerifyNoOtherCalls());

            parent.Verify.Child.Value.Get().Once();
            parent.VerifyNoOtherCalls();
        }

        [Fact]
        public void FailingVerificationsDoNotMarkCallsVerified()
        {
            var svc = new Mock<IAuditService>();
            svc.Object.Score(1);
            svc.Object.Notify();
            svc.Object.Log("hi");

            // Typed failing verifications must not mark calls verified.
            Assert.Throws<VerifyException>(() => svc.Verify.Score(1).Never());
            Assert.Throws<VerifyException>(() => svc.Verify.Score(1).Exactly(2));
            Assert.Throws<VerifyException>(() => svc.VerifyNoOtherCalls());

            // Lambda failing verifications must not mark calls verified.
            Assert.Throws<VerifyException>(() => Verify.Called(() => svc.Object.Notify(), 2));
            Assert.Throws<VerifyException>(() => Verify.NotCalled(() => svc.Object.Notify()));
            Assert.Throws<InvalidOperationException>(() => Verify.Calls(() => svc.Object.Log("hi"), _ => throw new InvalidOperationException("boom")));
            Assert.Throws<VerifyException>(() => svc.VerifyNoOtherCalls());

            // Verifier clone failing verifications must not mark calls verified.
            Assert.Throws<VerifyException>(() => Verify.Calls(svc).Score(1).Exactly(2));
            Assert.Throws<VerifyException>(() => svc.VerifyNoOtherCalls());

            // Recursive failing verification must not mark intermediate or leaf calls verified.
            var parent = new Mock<IParent>();
            parent.Child.Value.Returns(7);
            _ = parent.Object.Child.Value;
            Assert.Throws<VerifyException>(() => parent.Verify.Child.Value.Get().Exactly(2));
            Assert.Throws<VerifyException>(() => parent.VerifyNoOtherCalls());

            // Now verify all calls cleanly and confirm VerifyNoOtherCalls passes.
            svc.Verify.Score(1).Once();
            svc.Verify.Notify().Once();
            svc.Verify.Log("hi").Once();
            svc.VerifyNoOtherCalls();

            parent.Verify.Child.Value.Get().Once();
            parent.VerifyNoOtherCalls();
        }

        [Fact]
        public void VerifyNoOtherCallsRejectsNullMock()
        {
            Assert.Throws<ArgumentNullException>(() => MockVerificationExtensions.VerifyNoOtherCalls(null!));
            Assert.Throws<ArgumentNullException>(() => Verify.NoOtherCalls(null!));
            Assert.Throws<ArgumentNullException>(() => Mock.VerifyNoOtherCalls(null!));
        }

        [Fact]
        public void ContractMembersTakePrecedenceOverIMockAuditExtensions()
        {
            var mock = new Mock<ICollidingAuditContract>();
            mock.VerifyAll().Returns(1);
            mock.VerifyNoOtherCalls().Returns(2);

            Assert.Equal(1, mock.Object.VerifyAll());
            Assert.Equal(2, mock.Object.VerifyNoOtherCalls());

            Verify.All(mock);
            mock.Verify.VerifyAll().Once();
            mock.Verify.VerifyNoOtherCalls().Once();
            Verify.NoOtherCalls(mock);
        }

        [Fact]
        public void InOrderVerifiesCrossMockChronologicalAndInterleavedCalls()
        {
            var svc = new Mock<IAuditService>();
            var calc = new Mock<ICalculator>();

            svc.Object.Notify();
            calc.Object.TurnOn();
            svc.Object.Score(42);
            svc.Object.Notify();

            Verify.InOrder(() =>
            {
                svc.Verify.Notify().Once();
                calc.Verify.TurnOn().Once();
                svc.Verify.Score(42).Once();
                svc.Verify.Notify().Once();
            });

            // All matched calls in Verify.InOrder are marked verified.
            svc.VerifyNoOtherCalls();
            calc.VerifyNoOtherCalls();

            // Reversed order fails with VerifyException.
            Assert.Throws<VerifyException>(() => Mock.VerifyInOrder(() =>
            {
                svc.Verify.Score(42).Once();
                calc.Verify.TurnOn().Once();
            }));
        }

        [Fact]
        public void InOrderSupportsNeverAtMostOnceBetweenAndCustomMessages()
        {
            var svc = new Mock<IAuditService>();
            var calc = new Mock<ICalculator>();

            svc.Object.Notify();
            svc.Object.Score(1);
            svc.Object.Score(1);
            calc.Object.TurnOn();

            Verify.InOrder(() =>
            {
                svc.Verify.Log(Arg<string>.Any).Never();
                svc.Verify.Notify().AtMostOnce();
                svc.Verify.Score(1).Between(1, 3);
                calc.Verify.TurnOn().Once();
                calc.Verify.Add(1, 2).AtMostOnce();
            });

            // Never failure with custom message.
            var neverEx = Assert.Throws<VerifyException>(() => Verify.InOrder(() =>
            {
                svc.Verify.Notify().Never("notify must not run");
            }));
            Assert.Equal("notify must not run", neverEx.Message);

            // AtMostOnce failure when 2 calls exist after watermark.
            var atMostEx = Assert.Throws<VerifyException>(() => Verify.InOrder(() =>
            {
                svc.Verify.Notify().Once();
                svc.Verify.Score(1).AtMostOnce("too many score calls");
            }));
            Assert.Equal("too many score calls", atMostEx.Message);

            // Out-of-order failure with custom message.
            var orderEx = Assert.Throws<VerifyException>(() => Verify.InOrder(() =>
            {
                calc.Verify.TurnOn().Once();
                svc.Verify.Notify().Once("notify came after turnOn");
            }));
            Assert.Equal("notify came after turnOn", orderEx.Message);
        }

        [Fact]
        public void InOrderDoesNotMarkPartialCallsVerifiedOnFailure()
        {
            var svc = new Mock<IAuditService>();
            var calc = new Mock<ICalculator>();

            svc.Object.Notify();
            calc.Object.TurnOn();

            Assert.Throws<VerifyException>(() => Verify.InOrder(() =>
            {
                svc.Verify.Notify().Once();
                calc.Verify.Add(1, 2).Once();
            }));

            // Step 1 matched Notify(), but step 2 failed, so Notify() must still be unverified.
            Assert.Throws<VerifyException>(() => svc.VerifyNoOtherCalls());
        }

        [Fact]
        public void InOrderWorksWithRecursiveChainsAndMarksIntermediatesVerified()
        {
            var parent = new Mock<IParent>();
            var svc = new Mock<IAuditService>();
            parent.Child.Value.Returns(99);

            _ = parent.Object.Child.Value;
            svc.Object.Notify();

            Verify.InOrder(() =>
            {
                parent.Verify.Child.Value.Get().Once();
                svc.Verify.Notify().Once();
            });

            parent.VerifyNoOtherCalls();
            svc.VerifyNoOtherCalls();
        }

        [Fact]
        public void InOrderRejectsNestedCallsAndNullAction()
        {
            Assert.Throws<ArgumentNullException>(() => Verify.InOrder(null!));
            Assert.Throws<ArgumentNullException>(() => Mock.VerifyInOrder(null!));

            Assert.Throws<InvalidOperationException>(() => Verify.InOrder(() =>
            {
                Verify.InOrder(() => { });
            }));

            // Thread-local collecting state is cleaned up after nested exception.
            var svc = new Mock<IAuditService>();
            svc.Object.Notify();
            Verify.InOrder(() => svc.Verify.Notify().Once());
        }

        [Fact]
        public void SdkRecordingAndPipelineHelpersTrackSequenceMatchedVerifiedAndInvokeCount()
        {
            var svc = new Mock<IAuditService>();
            var setup = svc.Score(1).Returns(10);

            Assert.Equal(10, svc.Object.Score(1));
            svc.Object.Notify();

            var runtime = svc.Sdk;
            var invocations = new System.Collections.Generic.List<Stunts.IMethodInvocation>(runtime.Invocations);
            Assert.Equal(2, invocations.Count);

            var seq1 = MockRecordingBehavior.GetSequenceNumber(runtime, invocations[0]);
            var seq2 = MockRecordingBehavior.GetSequenceNumber(runtime, invocations[1]);
            Assert.True(seq1 > 0);
            Assert.True(seq2 > seq1);

            Assert.True(MockRecordingBehavior.IsMatched(runtime, invocations[0]));
            Assert.False(MockRecordingBehavior.IsMatched(runtime, invocations[1]));
            Assert.Single(MockRecordingBehavior.GetUnmatchedInvocations(runtime));

            Assert.False(MockRecordingBehavior.IsVerified(runtime, invocations[0]));
            Assert.Equal(2, MockRecordingBehavior.GetUnverifiedInvocations(runtime).Count);

            var pipeline = Assert.IsType<MockBehaviorPipeline>(runtime.GetPipeline(setup.Sdk));
            Assert.Equal(1, pipeline.InvokeCount);
            pipeline.AddInvokeCount(2);
            Assert.Equal(3, pipeline.InvokeCount);
            pipeline.ResetInvokeCount();
            Assert.Equal(0, pipeline.InvokeCount);
        }
    }
}
