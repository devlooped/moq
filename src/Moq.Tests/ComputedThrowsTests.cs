using System;
using System.Threading.Tasks;
using Stunts;
using Xunit;
using static Moq.Syntax;

namespace Moq.Tests
{
    public interface IComputedThrowsService
    {
        int Get0();
        int Get1(int a);
        int Get2(int a, string b);
        int Get3(int a, string b, bool c);
        int Get4(int a, string b, bool c, double d);

        void Run0();
        void Run1(int a);
        void Run2(int a, string b);
        void Run3(int a, string b, bool c);
        void Run4(int a, string b, bool c, double d);

        Task DoAsync(string id);
        ValueTask DoValueAsync(string id);
        Task<int> FetchAsync(string id);
        ValueTask<int> FetchValueAsync(string id);
    }

    public class ComputedThrowsTests
    {
        [Fact]
        public void ParameterlessFactoryProducesFreshExceptionPerCall()
        {
            var mock = new Mock<IComputedThrowsService>();
            var count = 0;

            mock.Get0().Throws(() => new InvalidOperationException($"call-{++count}"));

            var first = Assert.Throws<InvalidOperationException>(() => mock.Object.Get0());
            var second = Assert.Throws<InvalidOperationException>(() => mock.Object.Get0());

            Assert.Equal("call-1", first.Message);
            Assert.Equal("call-2", second.Message);
            Assert.NotSame(first, second);
        }

        [Fact]
        public void GenericThrowsProducesFreshExceptionPerCall()
        {
            var mock = new Mock<IComputedThrowsService>();

            mock.Run0().Throws<InvalidOperationException>();

            var first = Assert.Throws<InvalidOperationException>(() => mock.Object.Run0());
            var second = Assert.Throws<InvalidOperationException>(() => mock.Object.Run0());

            Assert.NotSame(first, second);
        }

        [Fact]
        public void TypedReturnValueFactoriesReceiveOneToFourArguments()
        {
            var mock = new Mock<IComputedThrowsService>();

            mock.Get1(Arg<int>.Any)
                .Throws(a => new ArgumentOutOfRangeException(nameof(a), a, $"a={a}"));
            mock.Get2(Arg<int>.Any, Arg<string>.Any)
                .Throws((a, b) => new InvalidOperationException($"{a}:{b}"));
            mock.Get3(Arg<int>.Any, Arg<string>.Any, Arg<bool>.Any)
                .Throws((a, b, c) => new InvalidOperationException($"{a}:{b}:{c}"));
            mock.Get4(Arg<int>.Any, Arg<string>.Any, Arg<bool>.Any, Arg<double>.Any)
                .Throws((a, b, c, d) => new InvalidOperationException($"{a}:{b}:{c}:{d:0.0}"));

            var ex1 = Assert.Throws<ArgumentOutOfRangeException>(() => mock.Object.Get1(7));
            Assert.Equal(7, ex1.ActualValue);
            Assert.Contains("a=7", ex1.Message);

            var ex2 = Assert.Throws<InvalidOperationException>(() => mock.Object.Get2(2, "two"));
            Assert.Equal("2:two", ex2.Message);

            var ex3 = Assert.Throws<InvalidOperationException>(() => mock.Object.Get3(3, "three", true));
            Assert.Equal("3:three:True", ex3.Message);

            var ex4 = Assert.Throws<InvalidOperationException>(() => mock.Object.Get4(4, "four", false, 1.5));
            Assert.Equal("4:four:False:1.5", ex4.Message);
        }

        [Fact]
        public void TypedVoidFactoriesReceiveOneToFourArguments()
        {
            var mock = new Mock<IComputedThrowsService>();

            mock.Run1(Arg<int>.Any)
                .Throws(a => new InvalidOperationException($"v1={a}"));
            mock.Run2(Arg<int>.Any, Arg<string>.Any)
                .Throws((a, b) => new InvalidOperationException($"v2={a}:{b}"));
            mock.Run3(Arg<int>.Any, Arg<string>.Any, Arg<bool>.Any)
                .Throws((a, b, c) => new InvalidOperationException($"v3={a}:{b}:{c}"));
            mock.Run4(Arg<int>.Any, Arg<string>.Any, Arg<bool>.Any, Arg<double>.Any)
                .Throws((a, b, c, d) => new InvalidOperationException($"v4={a}:{b}:{c}:{d:0.0}"));

            Assert.Equal("v1=11", Assert.Throws<InvalidOperationException>(() => mock.Object.Run1(11)).Message);
            Assert.Equal("v2=12:x", Assert.Throws<InvalidOperationException>(() => mock.Object.Run2(12, "x")).Message);
            Assert.Equal("v3=13:y:True", Assert.Throws<InvalidOperationException>(() => mock.Object.Run3(13, "y", true)).Message);
            Assert.Equal("v4=14:z:False:2.5", Assert.Throws<InvalidOperationException>(() => mock.Object.Run4(14, "z", false, 2.5)).Message);
        }

        [Fact]
        public void ArgumentCollectionFactoryWorksDirectlyAndWithLambdaSetup()
        {
            var mock = new Mock<IComputedThrowsService>();

            // Direct ISetup / multi-arg typed setup using Func<IArgumentCollection, Exception>
            ISetup direct = mock.Get2(Arg<int>.Any, Arg<string>.Any);
            direct.Throws(args => new InvalidOperationException($"direct:{args.GetValue(0)}:{args.GetValue(1)}"));

            Assert.Equal("direct:5:ok", Assert.Throws<InvalidOperationException>(() => mock.Object.Get2(5, "ok")).Message);

            // Lambda Setup(() => ...) for return-value method
            Setup(() => mock.Object.Get3(Any<int>(), Any<string>(), Any<bool>()))
                .Throws(args => new InvalidOperationException($"lambda:{args.GetValue(0)}:{args.GetValue(1)}:{args.GetValue(2)}"));

            Assert.Equal("lambda:9:hi:True", Assert.Throws<InvalidOperationException>(() => mock.Object.Get3(9, "hi", true)).Message);

            // Lambda Setup(() => ...) for void method
            Setup(() => mock.Object.Run2(Any<int>(), Any<string>()))
                .Throws(args => new InvalidOperationException($"void-lambda:{args.GetValue(0)}:{args.GetValue(1)}"));

            Assert.Equal("void-lambda:8:bye", Assert.Throws<InvalidOperationException>(() => mock.Object.Run2(8, "bye")).Message);
        }

        [Fact]
        public async Task AsyncMethodsReturnFreshlyFaultedTasksFromComputedFactories()
        {
            var mock = new Mock<IComputedThrowsService>();

            mock.DoAsync(Arg<string>.Any)
                .Throws(id => new InvalidOperationException($"task:{id}"));
            mock.DoValueAsync(Arg<string>.Any)
                .Throws(id => new InvalidOperationException($"vtask:{id}"));
            mock.FetchAsync(Arg<string>.Any)
                .Throws(id => new InvalidOperationException($"task-t:{id}"));
            mock.FetchValueAsync(Arg<string>.Any)
                .Throws(id => new InvalidOperationException($"vtask-t:{id}"));

            var task1 = mock.Object.DoAsync("a");
            var task2 = mock.Object.DoAsync("b");
            Assert.NotSame(task1, task2);
            var taskEx1 = await Assert.ThrowsAsync<InvalidOperationException>(() => task1);
            var taskEx2 = await Assert.ThrowsAsync<InvalidOperationException>(() => task2);
            Assert.Equal("task:a", taskEx1.Message);
            Assert.Equal("task:b", taskEx2.Message);

            var vtEx1 = await Assert.ThrowsAsync<InvalidOperationException>(() => mock.Object.DoValueAsync("a").AsTask());
            var vtEx2 = await Assert.ThrowsAsync<InvalidOperationException>(() => mock.Object.DoValueAsync("b").AsTask());
            Assert.Equal("vtask:a", vtEx1.Message);
            Assert.Equal("vtask:b", vtEx2.Message);
            Assert.NotSame(vtEx1, vtEx2);

            var ft1 = mock.Object.FetchAsync("a");
            var ft2 = mock.Object.FetchAsync("b");
            Assert.NotSame(ft1, ft2);
            Assert.Equal("task-t:a", (await Assert.ThrowsAsync<InvalidOperationException>(() => ft1)).Message);
            Assert.Equal("task-t:b", (await Assert.ThrowsAsync<InvalidOperationException>(() => ft2)).Message);

            var fvtEx1 = await Assert.ThrowsAsync<InvalidOperationException>(() => mock.Object.FetchValueAsync("a").AsTask());
            var fvtEx2 = await Assert.ThrowsAsync<InvalidOperationException>(() => mock.Object.FetchValueAsync("b").AsTask());
            Assert.Equal("vtask-t:a", fvtEx1.Message);
            Assert.Equal("vtask-t:b", fvtEx2.Message);
            Assert.NotSame(fvtEx1, fvtEx2);
        }

        [Fact]
        public void ComposesWithThenForReturnValueAndVoidSetups()
        {
            var mock = new Mock<IComputedThrowsService>(MockBehavior.Strict);

            mock.Get1(Arg<int>.Any)
                .Returns(10)
                .Then()
                .Throws(x => new InvalidOperationException($"failed:{x}"));

            Assert.Equal(10, mock.Object.Get1(1));
            Assert.Equal("failed:2", Assert.Throws<InvalidOperationException>(() => mock.Object.Get1(2)).Message);
            Assert.Equal("failed:3", Assert.Throws<InvalidOperationException>(() => mock.Object.Get1(3)).Message);

            mock.Run1(Arg<int>.Any)
                .Returns()
                .Then()
                .Throws(x => new InvalidOperationException($"void-failed:{x}"));

            mock.Object.Run1(1);
            Assert.Equal("void-failed:2", Assert.Throws<InvalidOperationException>(() => mock.Object.Run1(2)).Message);
            Assert.Equal("void-failed:3", Assert.Throws<InvalidOperationException>(() => mock.Object.Run1(3)).Message);
        }

        [Fact]
        public void ReplacingComputedThrowsWithReturnsClearsExceptionFactory()
        {
            var mock = new Mock<IComputedThrowsService>(MockBehavior.Strict);

            mock.Get1(Arg<int>.Any)
                .Throws(x => new InvalidOperationException($"boom:{x}"))
                .Returns(42);

            Assert.Equal(42, mock.Object.Get1(5));

            mock.Run1(Arg<int>.Any)
                .Throws(x => new InvalidOperationException($"boom:{x}"))
                .Returns();

            mock.Object.Run1(5);
        }

        [Fact]
        public void NullArgumentsThrowArgumentNullException()
        {
            var mock = new Mock<IComputedThrowsService>();

            ISetup nullSetup = null!;
            ISetup<Func<int, int>, int> nullFunc1 = null!;
            ISetup<Func<int, string, int>, int> nullFunc2 = null!;
            ISetup<Func<int, string, bool, int>, int> nullFunc3 = null!;
            ISetup<Func<int, string, bool, double, int>, int> nullFunc4 = null!;
            ISetup<Action<int>> nullAction1 = null!;
            ISetup<Action<int, string>> nullAction2 = null!;
            ISetup<Action<int, string, bool>> nullAction3 = null!;
            ISetup<Action<int, string, bool, double>> nullAction4 = null!;

            Assert.Throws<ArgumentNullException>("setup", () => nullSetup.Throws<InvalidOperationException>());
            Assert.Throws<ArgumentNullException>("setup", () => nullSetup.Throws(new InvalidOperationException()));
            Assert.Throws<ArgumentNullException>("setup", () => nullSetup.Throws(() => new InvalidOperationException()));
            Assert.Throws<ArgumentNullException>("setup", () => nullSetup.Throws((Func<IArgumentCollection, Exception>)(_ => new InvalidOperationException())));
            Assert.Throws<ArgumentNullException>("setup", () => nullFunc1.Throws(a => new InvalidOperationException()));
            Assert.Throws<ArgumentNullException>("setup", () => nullFunc2.Throws((a, b) => new InvalidOperationException()));
            Assert.Throws<ArgumentNullException>("setup", () => nullFunc3.Throws((a, b, c) => new InvalidOperationException()));
            Assert.Throws<ArgumentNullException>("setup", () => nullFunc4.Throws((a, b, c, d) => new InvalidOperationException()));
            Assert.Throws<ArgumentNullException>("setup", () => nullAction1.Throws(a => new InvalidOperationException()));
            Assert.Throws<ArgumentNullException>("setup", () => nullAction2.Throws((a, b) => new InvalidOperationException()));
            Assert.Throws<ArgumentNullException>("setup", () => nullAction3.Throws((a, b, c) => new InvalidOperationException()));
            Assert.Throws<ArgumentNullException>("setup", () => nullAction4.Throws((a, b, c, d) => new InvalidOperationException()));

            Assert.Throws<ArgumentNullException>("exception", () => mock.Get0().Throws((Exception)null!));
            Assert.Throws<ArgumentNullException>("exceptionFactory", () => mock.Get0().Throws((Func<Exception>)null!));
            Assert.Throws<ArgumentNullException>("exceptionFactory", () => ((ISetup)mock.Get0()).Throws((Func<IArgumentCollection, Exception>)null!));
            Assert.Throws<ArgumentNullException>("exceptionFactory", () => mock.Get1(1).Throws((Func<int, Exception>)null!));
            Assert.Throws<ArgumentNullException>("exceptionFactory", () => mock.Get2(1, "a").Throws((Func<int, string, Exception>)null!));
            Assert.Throws<ArgumentNullException>("exceptionFactory", () => mock.Get3(1, "a", true).Throws((Func<int, string, bool, Exception>)null!));
            Assert.Throws<ArgumentNullException>("exceptionFactory", () => mock.Get4(1, "a", true, 1.0).Throws((Func<int, string, bool, double, Exception>)null!));
            Assert.Throws<ArgumentNullException>("exceptionFactory", () => mock.Run1(1).Throws((Func<int, Exception>)null!));
            Assert.Throws<ArgumentNullException>("exceptionFactory", () => mock.Run2(1, "a").Throws((Func<int, string, Exception>)null!));
            Assert.Throws<ArgumentNullException>("exceptionFactory", () => mock.Run3(1, "a", true).Throws((Func<int, string, bool, Exception>)null!));
            Assert.Throws<ArgumentNullException>("exceptionFactory", () => mock.Run4(1, "a", true, 1.0).Throws((Func<int, string, bool, double, Exception>)null!));
        }

        [Fact]
        public async Task FactoryReturningNullThrowsInvalidOperationException()
        {
            var mock = new Mock<IComputedThrowsService>();

            mock.Get0().Throws(() => null!);
            var ex0 = Assert.Throws<InvalidOperationException>(() => mock.Object.Get0());
            Assert.Equal("Exception factory returned null.", ex0.Message);

            mock.Get1(Arg<int>.Any).Throws((int _) => null!);
            var ex1 = Assert.Throws<InvalidOperationException>(() => mock.Object.Get1(42));
            Assert.Equal("Exception factory returned null.", ex1.Message);

            mock.Run1(Arg<int>.Any).Throws((int _) => null!);
            var ex2 = Assert.Throws<InvalidOperationException>(() => mock.Object.Run1(42));
            Assert.Equal("Exception factory returned null.", ex2.Message);

            mock.DoAsync(Arg<string>.Any).Throws((string _) => null!);
            var ex3 = await Assert.ThrowsAsync<InvalidOperationException>(() => mock.Object.DoAsync("x"));
            Assert.Equal("Exception factory returned null.", ex3.Message);
        }
    }
}
