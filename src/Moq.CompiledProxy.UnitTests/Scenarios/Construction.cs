#pragma warning disable CS0436
using System.Linq;
using Moq.Sdk;
using Xunit;

namespace Moq.Scenarios.Construction
{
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

    /// <summary>
    /// A mock behaves as a mock while its constructor runs, for the members a base class constructor invokes.
    /// </summary>
    public class Test : IRunnable
    {
        public void Run()
        {
            var abstractMock = Mock.Of<AbstractGreeter>();
            Assert.Null(abstractMock.Seen);
            Assert.Equal(nameof(AbstractGreeter.Name), Assert.Single(Mock.Get(abstractMock).Sdk.Invocations).MethodBase.Name);

            var virtualMock = new Mock<Greeter>();
            Assert.Null(virtualMock.Object.Seen);
            Assert.Null(virtualMock.Object.Name());

            Assert.Throws<StrictMockException>(() => new Mock<Greeter>(MockBehavior.Strict));

            // The constructor goes through the pipeline of a compiled mock, and is neither recorded nor rejected.
            var strict = new Mock<Plain>(MockBehavior.Strict);
            Assert.Equal(MockBehavior.Strict, strict.Behavior);
            Assert.Empty(strict.Sdk.Invocations);
            Assert.Throws<StrictMockException>(() => strict.Object.Name());

            var created = virtualMock.Sdk.Behaviors.Select(x => x.GetType()).ToArray();
            ((IMocked)virtualMock.Object).Initialize();
            Assert.Equal(virtualMock.Sdk.Behaviors.Select(x => x.GetType()), created);

            virtualMock.DefaultValue.Register<string>(() => "default");
            Assert.Equal("default", virtualMock.Object.Name());
        }
    }
}
