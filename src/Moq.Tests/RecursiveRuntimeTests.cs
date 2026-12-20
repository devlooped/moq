using System;
using System.Linq;
using System.Threading.Tasks;
using Moq.Sdk;
using Xunit;

namespace Moq.Tests
{
    public class RecursiveRuntimeTests
    {
        public interface INode
        {
            INode Next(int key);
            string Name { get; set; }
            void Save();
            INode Many(params int[] keys);
            INode Child { get; }
            Fragile Create();
            void Change<T>(ref T[] values);
        }

        public class Fragile
        {
            public static bool Fail;
            public Fragile()
            {
                if (Fail)
                    throw new InvalidOperationException();
            }

            public virtual void Save() { }
        }

        static IRecursiveSetup<Func<int, INode>, INode> Next(IMock<INode> mock, int key)
            => SetupFactory.RecursiveCapture<Func<int, INode>, INode>(mock, () => mock.Object.Next(key), SetupFactory.Matcher<int>(key));

        static Verification<INode> Children(IMock<INode> mock)
            => SetupFactory.Verify<INode, INode>(SetupFactory.Verify(mock), "Next", x => x.Next(0), SetupFactory.Matcher(Arg<int>.Any));

        static Verification Saves(IMock<INode> mock)
            => SetupFactory.Verify(Children(mock), "Save", x => x.Save());

        [Fact]
        public void ParallelCallsRetainEveryReturnAssociation()
        {
            var root = new Mock<INode>();
            var child = Next(root, 1).Object;
            Parallel.For(0, 256, _ => root.Object.Next(1).Save());

            Children(root).Exactly(256);
            Saves(root).Exactly(256);
            Assert.All(root.Sdk.Invocations, call => Assert.Same(child, MockRecordingBehavior.ReturnedMock(root.Sdk, call)));
        }

        [Fact]
        public async Task SameSetupSharesOneChild()
        {
            var root = new Mock<INode>(MockBehavior.Strict);
            var first = Next(root, 1);
            await Task.Yield();
            var other = Next(root, 2);
            var again = Next(root, 1);
            var children = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(() => (i % 2 == 0 ? first : again).Object)));
            Assert.All(children, child => Assert.Same(first.Object, child));
            Assert.NotSame(other.Object, first.Object);
            Assert.Equal(MockBehavior.Strict, first.Behavior);
            Assert.Same(root.DefaultValue, first.DefaultValue);
            Assert.Empty(root.Sdk.Invocations);
            Assert.Same(first.Object, root.Object.Next(1));
            Assert.Throws<InvalidOperationException>(() => first.Returns(root.Object));
        }

        [Fact]
        public void ExplicitReturnsAreNeverEvaluatedDuringNavigation()
        {
            var root = new Mock<INode>();
            var setup = Next(root, 1);
            var calls = 0;
            setup.Returns(() => { calls++; return root.Object; });
            Assert.Throws<InvalidOperationException>(() => setup.Object);
            Assert.Equal(0, calls);
        }

        [Fact]
        public void HistoryFollowsDistinctActualReturns()
        {
            var root = new Mock<INode>();
            var a = new Mock<INode>();
            var b = new Mock<INode>();
            var path = Saves(root);
            path.Never();
            Assert.Contains("Next.Save", Assert.Throws<VerifyException>(() => path.Once()).Message);
            Assert.Empty(root.Sdk.Setups);
            var setup = Next(root, 1);
            setup.Returns(a.Object);
            root.Object.Next(1).Save();
            root.Object.Next(1);
            setup.Returns(b.Object);
            root.Object.Next(1).Save();
            setup.Returns(root.Object);
            path.Exactly(2);
            Assert.Equal(3, root.Sdk.Invocations.Count);
            Assert.Single(root.Sdk.Setups);
            var recorded = root.Sdk.Invocations.First();
            Assert.Same(a.Object, MockRecordingBehavior.ReturnedMock(root.Sdk, recorded));
            root.Sdk.Invocations.Clear();
            Assert.Throws<InvalidOperationException>(() => MockRecordingBehavior.ReturnedMock(root.Sdk, recorded));
            path.Never();
            root.Sdk.Behaviors.Remove(root.Sdk.Behaviors.OfType<MockRecordingBehavior>().Single());
            Assert.Throws<InvalidOperationException>(() => path.Never());
        }

        [Fact]
        public void StrictThrowsCountOnlyAtTerminal()
        {
            var root = new Mock<INode>(MockBehavior.Strict);
            Assert.Throws<StrictMockException>(() => root.Object.Next(1));
            Children(root).Once();
            Saves(root).Never();
            Assert.Empty(root.Sdk.Setups);
        }

        [Fact]
        public void EquivalentParamsAndNestedPropertyShareChildren()
        {
            var root = new Mock<INode>();
            IRecursiveSetup<Func<int[], INode>, INode> Many(Arg<int>[] args)
                => SetupFactory.RecursiveCapture<Func<int[], INode>, INode>(root,
                    () => root.Object.Many(SetupFactory.ParamsValue(args)), SetupFactory.ParamsMatcher(args));

            Arg<int>[] keys = [1, 2];
            var captured = Many(keys);
            keys[0] = 3;
            Assert.Same(captured.Object, Many([1, 2]).Object);
            Assert.NotSame(captured.Object, Many(keys).Object);
            var nested = SetupFactory.RecursiveProperty<INode, Func<INode>, INode>(captured, "Child", x => _ = x.Child);
            SetupFactory.Capture<Action>(nested, () => nested.Object.Save());
            Assert.Empty(root.Sdk.Invocations);
            Assert.Same(nested.Object, root.Object.Many(1, 2).Child);
        }

        [Fact]
        public void FailedConstructionDoesNotPublishAChild()
        {
            var root = new Mock<INode>();
            var setup = SetupFactory.RecursiveCapture<Func<Fragile>, Fragile>(root, () => root.Object.Create());
            Fragile.Fail = true;
            try
            {
                Assert.NotNull(Record.Exception(() => setup.Object));
            }
            finally
            {
                Fragile.Fail = false;
            }
            Assert.Same(setup.Object, root.Object.Create());
        }

        [Fact]
        public void CyclesAndNestedCaptureAreIsolated()
        {
            var root = new Mock<INode>();
            var other = new Mock<INode>();
            Next(root, 1).Returns(root.Object);
            root.Object.Next(1).Save();
            var path = SetupFactory.Verify<INode, INode>(Children(root), "Next", x => x.Next(1), SetupFactory.Matcher<int>(1));
            var visited = 0;
            var terminal = SetupFactory.Verify(path, "Save", x =>
            {
                visited++;
                SetupFactory.Verify(SetupFactory.Verify(other), "Save", y => y.Save()).Never();
                x.Save();
            });
            Assert.Equal(0, visited);
            terminal.Once();
            Assert.Equal(1, visited);
            Assert.Empty(other.Sdk.Invocations);
            Assert.Equal(2, root.Sdk.Invocations.Count);
        }

        public interface ISpecialNode : INode { }

        [Fact]
        public void MissingAndHeterogeneousReturnsAreTraversedOncePerProxy()
        {
            var root = new Mock<INode>();
            var first = new Mock<INode>();
            var second = new Mock<ISpecialNode>();
            Assert.Null(root.Object.Next(0));
            Next(root, 1).Returns(first.Object);
            Next(root, 2).Returns(second.Object);
            root.Object.Next(1).Save();
            root.Object.Next(2).Save();
            Saves(root).Exactly(2);
            Assert.Empty(first.Sdk.Setups);
            Assert.Empty(second.Sdk.Setups);
        }

        [Fact]
        public void DelegateCaptureUsesTheOriginalDelegateAndItsProxyTarget()
        {
            var mock = new Mock<Func<int, INode>>();
            var node = new Mock<INode>();
            SetupFactory.Capture<Func<int, INode>, INode>(mock, () => mock.Object(1), SetupFactory.Matcher<int>(1)).Returns(node.Object);
            mock.Object(1).Save();
            var child = SetupFactory.Verify<Func<int, INode>, INode>(SetupFactory.Verify(mock), "Invoke", f => f(1), SetupFactory.Matcher<int>(1));
            SetupFactory.Verify(child, "Save", x => x.Save()).Once();
            Assert.Single(mock.Sdk.Invocations);
        }

        [Fact]
        public void ClosedGenericRefCallsStayDistinct()
        {
            var root = new Mock<INode>();
            int[] numbers = [1];
            string[] words = ["one"];
            root.Object.Change(ref numbers);
            SetupFactory.Verify(SetupFactory.Verify(root), "Change", x => x.Change(ref numbers), SetupFactory.Matcher(Arg<int[]>.Any)).Once();
            SetupFactory.Verify(SetupFactory.Verify(root), "Change", x => x.Change(ref words), SetupFactory.Matcher(Arg<string[]>.Any)).Never();
            Assert.Single(root.Sdk.Invocations);
        }

        [Fact]
        public void MissingReturnAssociationCannotPassNever()
        {
            var root = new Mock<INode>();
            root.Object.Next(1);
            var call = root.Sdk.Invocations.Single();
            root.Sdk.Invocations.Clear();
            root.Sdk.Invocations.Add(call);
            Assert.Throws<InvalidOperationException>(() => Saves(root).Never());
        }

        [Fact]
        public void DefaultWrapperStillAssignsTheDefaultValue()
        {
            PropertyValue<Func<string>, string> readOnly = default;
            PropertyValue<Func<int>, Action<int>, int> writable = default;
            Assert.Null(readOnly.Value);
            Assert.Equal(0, writable.Value);
        }

        [Fact]
        public void AssignmentOnlyConfiguresGetter()
        {
            var root = new Mock<INode>();
            var child = Next(root, 3);
            var property = SetupFactory.Property<INode, Func<string>, Action<string>, string>(child, "Name", x => _ = x.Name, (x, v) => x.Name = v);
            PropertyValue<Func<string>, Action<string>, string> value = "Alice";
            SetupFactory.Assign(property, value.Value);
            var live = new PropertyValue<Func<string>, Action<string>, string>(property);
            Assert.Throws<InvalidOperationException>(() => live.Value);
            Assert.Equal("Alice", root.Object.Next(3).Name);
            var verify = SetupFactory.VerifyProperty<INode, string>(Children(root), "Name", x => _ = x.Name, (x, v) => x.Name = v);
            verify.Get().Once();
            verify.Set(Arg<string>.Any).Never();
            child.Object.Name = "Bob";
            verify.Set("Bob").Once();
        }
    }
}
