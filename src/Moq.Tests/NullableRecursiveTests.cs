#nullable enable
using System;
using Moq.Sdk;
using Xunit;

namespace Moq.Tests
{
    public class NullableRecursiveTests
    {
        public interface IChild<T>
        {
            T Read();
        }

        public interface IParent
        {
            IChild<string?>? Find(int key);
            IChild<string?>? Current { get; set; }
        }

        [Fact]
        public void NullableResultRetainsHandlerAndNestedAnnotations()
        {
            var root = new Mock<IParent>();
            var method = SetupFactory.RecursiveCapture<Func<int, IChild<string?>?>, IChild<string?>>(
                root, () => root.Object.Find(1), SetupFactory.Matcher<int>(1));
            var callbacks = 0;
            method.Callback((int key) => callbacks++);
            var terminal = SetupFactory.RecursiveCapture<Func<int, IChild<string?>?>, IChild<string?>>(
                root, () => root.Object.Find(2), SetupFactory.Matcher<int>(2));
            terminal.Returns((int key) => null);
            Assert.Null(root.Object.Find(2));
            IMock<IChild<string?>> child = method;
            SetupFactory.Capture<Func<string?>, string?>(child, () => child.Object.Read()).Returns((string?)null);
            Assert.Same(child.Object, root.Object.Find(1));
            Assert.Equal(1, callbacks);

            var property = SetupFactory.RecursiveProperty<IParent, Func<IChild<string?>?>, Action<IChild<string?>?>, IChild<string?>>(
                root, "Current", x => _ = x.Current, (x, value) => x.Current = value);
            Assert.Same(property.Object, root.Object.Current);
            var path = SetupFactory.VerifyProperty<IParent, IChild<string?>?>(SetupFactory.Verify(root), "Current", x => _ = x.Current);
            path.Get().AtLeastOnce();
        }
    }
}
