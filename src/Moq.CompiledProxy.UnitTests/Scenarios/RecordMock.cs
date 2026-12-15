#pragma warning disable CS0436
using Moq.Sdk;
using Xunit;
using static Moq.Syntax;

namespace Moq.Scenarios.RecordMock
{
    public class Test : IRunnable
    {
        readonly IParent fieldMock = Mock.Of<IParent>();

        public void Run()
        {
            var rec = Mock.Of<SampleRecord>();
            Assert.IsAssignableFrom<IMocked>(rec);
            Setup(() => rec.Title).Returns("recorded");
            Assert.Equal("recorded", rec.Title);

            var wrapper = new Mock<IParent>();
            Setup(() => wrapper.Object.Child.Value).Returns("nested");
            Assert.Equal("nested", wrapper.Object.Child.Value);

            Mock<ITargetTyped> target = new();
            Assert.IsAssignableFrom<IMocked>(target.Object);

            Setup(() => fieldMock.Child.Value).Returns("field");
            Assert.Equal("field", fieldMock.Child.Value);

            CheckShadowedReceiver(new FakeMockFactory());
        }

        static void CheckShadowedReceiver(FakeMockFactory Mock)
        {
            Assert.Null(Mock.Of<INotMocked>());
        }
    }

    public record SampleRecord
    {
        public virtual string Title => "";
    }

    public interface IParent
    {
        IChild Child { get; }
    }

    public interface IChild
    {
        string Value { get; }
    }

    public interface ITargetTyped
    {
        void Execute();
    }

    public interface INotMocked
    {
        void Ignored();
    }

    public sealed class FakeMockFactory
    {
        public T? Of<T>() where T : class => null;
    }
}
