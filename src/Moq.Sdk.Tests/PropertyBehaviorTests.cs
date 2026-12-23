using System;
using System.Reflection;
using Stunts;
using Xunit;

namespace Moq.Sdk.Tests
{
    public class PropertyBehaviorTests
    {
        [Fact]
        public void AppliesToGet()
        {
            var behavior = new PropertyBehavior();
            Assert.True(behavior.AppliesTo(MethodInvocation.Create(
                new PropertiesMock(),
                typeof(PropertiesMock).GetProperty(nameof(PropertiesMock.Id)).GetGetMethod())));
        }

        [Fact]
        public void AppliesToSet()
        {
            var behavior = new PropertyBehavior();
            Assert.True(behavior.AppliesTo(MethodInvocation.Create(
                new PropertiesMock(),
                typeof(PropertiesMock).GetProperty(nameof(PropertiesMock.Id)).GetSetMethod(),
                "foo")));
        }

        [Fact]
        public void ImplementsBackingState()
        {
            var mock = new PropertiesMock();
            mock.AddBehavior(new PropertyBehavior());

            mock.Id = "foo";

            Assert.Equal("foo", mock.Id);
        }

        [Fact]
        public void ClearsPropertyValuesWithoutClearingCustomState()
        {
            var mock = new PropertiesMock();
            mock.AddBehavior(new PropertyBehavior());
            mock.AddBehavior((m, n) => m.CreateValueReturn(null, m.Arguments));

            mock.Id = "foo";
            var runtime = MockRuntime.Get(mock);
            runtime.State.Set("_Id", "user-value");
            runtime.State.Set("custom", "kept");

            Assert.Equal("foo", mock.Id);

            PropertyBehavior.Clear(runtime);

            Assert.Null(mock.Id);
            Assert.True(runtime.State.TryGetValue<string>("_Id", out var underscoreValue));
            Assert.Equal("user-value", underscoreValue);
            Assert.True(runtime.State.TryGetValue<string>("custom", out var customValue));
            Assert.Equal("kept", customValue);
        }

        [Fact]
        public void ThrowsIfNullInvocation()
            => Assert.Throws<ArgumentNullException>(()
                => new PropertyBehavior().Execute(null, m => throw new NotImplementedException()));

        [Fact]
        public void ThrowsIfTargetNotMocked()
        {
            var behavior = new PropertyBehavior();
            Assert.Throws<ArgumentException>(() => behavior.Execute(MethodInvocation.Create(
                new object(),
                typeof(PropertiesMock).GetProperty(nameof(PropertiesMock.Id)).GetSetMethod(),
                "foo"),
                m => throw new NotImplementedException()));
        }

        public class PropertiesMock : FakeMock
        {
            public string Id
            {
                get => Pipeline.Execute<string>(MethodInvocation.Create(this, MethodBase.GetCurrentMethod()));
                set => Pipeline.Execute(MethodInvocation.Create(this, MethodBase.GetCurrentMethod(), value));
            }
        }
    }
}
