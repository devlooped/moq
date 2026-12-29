using System;
using System.Linq;
using System.Runtime.CompilerServices;
using Moq.Sdk;
using Xunit;
using static Moq.Syntax;

namespace Moq.Tests
{
    public class MockContextTests
    {
        public interface IHolder
        {
            object Value { get; }
            object Find(object key);
        }

        [Fact]
        public void CallDoesNotKeepReturnedObjectAlive()
            => AssertCollected(mock => _ = mock.Object.Value);

        [Fact]
        public void CallDoesNotKeepReturnedObjectAliveAfterReadingTheContext()
            => AssertCollected(mock =>
            {
                _ = mock.Object.Value;
                Assert.NotNull(MockContext.CurrentInvocation);
                Assert.NotNull(MockContext.CurrentSetup);
            });

        [Fact]
        public void SyntaxSetupDoesNotKeepMockAlive()
            => AssertCollected(mock => Setup(() => mock.Object.Find(Any<object>())).Returns(new object()));

        [Fact]
        public void SetupScopeDoesNotKeepMockAlive()
            => AssertCollected(mock =>
            {
                using (Setup())
                    _ = mock.Object.Find(Any<object>());
            });

        [Fact]
        public void LambdaVerificationDoesNotKeepMockAlive()
            => AssertCollected(mock =>
            {
                _ = mock.Object.Value;
                Verify.Called(() => mock.Object.Value);
            });

        [Fact]
        public void VerifierDoesNotKeepMockAlive()
            => AssertCollected(mock =>
            {
                _ = mock.Object.Find(5);
                _ = Verify.Called(mock).Object.Find(Any<object>());
            });

        [Fact]
        public void InvocationsForDoesNotKeepMockAlive()
            => AssertCollected(mock => _ = MockRuntime.InvocationsFor(() => _ = mock.Object.Value));

        [Fact]
        public void LastCallIsAvailableWhileItsMockIsAlive()
        {
            var mock = new Mock<IHolder>();
            var key = new object();
            _ = mock.Object.Find(key);

            Collect();

            var invocation = MockContext.CurrentInvocation;
            Assert.Same(mock.Sdk.Invocations.Single(), invocation);

            var setup = MockContext.CurrentSetup;
            Assert.Same(invocation, setup.Invocation);
            Assert.Same(setup, MockContext.CurrentSetup);
            Assert.True(setup.AppliesTo(invocation));
        }

        [Fact]
        public void CurrentSetupIsAvailableForTheWholeScope()
        {
            using (Setup())
            {
                CallNewMock();
                using (Setup()) { }

                Collect();

                Assert.NotNull(MockContext.CurrentSetup);
                Assert.Same(MockContext.CurrentInvocation, MockContext.CurrentSetup.Invocation);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void CallNewMock() => _ = new Mock<IHolder>().Object.Value;

        static void AssertCollected(Action<Mock<IHolder>> use)
        {
            var (mock, value) = Run(use);
            Collect();

            Assert.False(value.IsAlive, "The object returned by the mock is alive.");
            Assert.False(mock.IsAlive, "The mock is alive.");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static (WeakReference Mock, WeakReference Value) Run(Action<Mock<IHolder>> use)
        {
            var value = new object();
            var mock = new Mock<IHolder>();
            mock.Value.Get().Returns(value);
            use(mock);

            return (new WeakReference(mock.Object), new WeakReference(value));
        }

        static void Collect()
        {
            for (var i = 0; i < 3; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }
    }
}
