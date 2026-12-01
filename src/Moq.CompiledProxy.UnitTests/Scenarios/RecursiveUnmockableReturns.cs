#pragma warning disable CS0436
using Xunit;
using static Moq.Syntax;

namespace Moq.Scenarios.RecursiveUnmockableReturns
{
    /// <summary>
    /// Members accessed through a mock that return an array or a type parameter
    /// cannot return a recursive mock, and do not stop the other mocks from being generated.
    /// </summary>
    public class Test : IRunnable
    {
        public void Run()
        {
            var mock = Mock.Of<IFoo>();

            Setup(() => mock.GetNames()).Returns(new[] { "hi" });
            Setup(() => mock.Bar.Name).Returns("bar");

            Assert.Equal(new[] { "hi" }, mock.GetNames());
            Assert.Equal("bar", mock.Bar.Name);
            Assert.Null(Get<string>());
        }

        static T Get<T>()
        {
            var mock = Mock.Of<IFoo>();

            return mock.Get<T>();
        }
    }

    public interface IFoo
    {
        IBar Bar { get; }

        string[] GetNames();

        T Get<T>();
    }

    public interface IBar
    {
        string Name { get; }
    }
}
