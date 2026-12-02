using System.Linq;
using Moq.Sdk;
using Xunit;

namespace Moq.Tests
{
    /// <summary>
    /// A mock behaves as a mock while its constructor runs, for the members a base class constructor invokes.
    /// </summary>
    public class ConstructionTests
    {
        [Fact]
        public void AbstractMemberInvokedByConstructorReturnsDefaultValue()
        {
            var mock = Mock.Of<AbstractGreeter>();

            Assert.Null(mock.Seen);
            Assert.Equal(nameof(AbstractGreeter.Name), Assert.Single(Mock.Get(mock).Sdk.Invocations).MethodBase.Name);
        }

        [Fact]
        public void VirtualMemberInvokedByConstructorBehavesAsAfterConstruction()
        {
            var mock = new Mock<Greeter>();

            Assert.Null(mock.Object.Seen);
            Assert.Null(mock.Object.Name());
        }

        [Fact]
        public void StrictMockRejectsMemberInvokedByConstructor()
        {
            var error = Record.Exception(() => new Mock<Greeter>(MockBehavior.Strict));

            // Castle creates the proxy by reflection.
            Assert.IsType<StrictMockException>(error is System.Reflection.TargetInvocationException ? error.InnerException : error);
        }

        [Fact]
        public void ConstructorIsNotRecordedNorRejected()
        {
            var mock = new Mock<Plain>(MockBehavior.Strict);

            Assert.Equal(MockBehavior.Strict, mock.Behavior);
            Assert.Empty(mock.Sdk.Invocations);
            Assert.Throws<StrictMockException>(() => mock.Object.Name());
        }

        [Fact]
        public void ConstructionLeavesTheBehaviorsOfInitialize()
        {
            var mock = new Mock<Greeter>();
            var created = mock.Sdk.Behaviors.Select(x => x.GetType()).ToArray();

            ((IMocked)mock.Object).Initialize();

            Assert.Equal(mock.Sdk.Behaviors.Select(x => x.GetType()), created);
        }

        [Fact]
        public void DefaultValueProviderIsTheOneOfTheRuntime()
        {
            var mock = new Mock<Greeter>();

            mock.DefaultValue.Register<string>(() => "default");

            Assert.Equal("default", mock.Object.Name());
        }

        public abstract class AbstractGreeter
        {
            protected AbstractGreeter() => Seen = Name();

            public string Seen { get; }

            public abstract string Name();
        }

        public class Greeter
        {
            public Greeter() => Seen = Name();

            public string Seen { get; }

            public virtual string Name() => "base";
        }

        public class Plain
        {
            public virtual string Name() => "base";
        }
    }
}
