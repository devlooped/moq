using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Moq;
using Moq.Sdk;
using Stunts;
using Xunit;

public interface ILookup
{
    int Read(int key);
    int Read(string key);
    int Other(int key);
    int Lookup(int key);
    int Lookup(int key, string scope);
    void Reset();
}

public interface IStorageNames
{
    int __slim(int __method0);
    int __pipeline(int __result);
}

public class ConstantSetupTests
{
    [Fact]
    public void VerifyAllTransfersTheOriginalLocationWithoutMaterializingForReturns()
    {
        var mock = new Mock<ILookup>();
        var slim = ((IMockSlim)mock.Object).Slim!;
#line 42 "UnarySetupTest.cs"
        mock.Read(7)
            .Returns(10);
#line default
        Assert.False(slim.Materialized);
        var failure = Assert.Throws<VerifyException>(() => mock.VerifyAll());
        Assert.Contains("UnarySetupTest.cs:42", failure.Message);
        Assert.Equal(10, mock.Object.Read(7));
        mock.Verify.Read(7).Once();
    }

    [Fact]
    public void ShortUnaryOverloadKeepsTheFluentLocationUntilMaterialization()
    {
        var mock = new Mock<ILookup>();
        var slim = ((IMockSlim)mock.Object).Slim!;
        IValueSetup<System.Func<int, int>, int> setup = mock.Lookup(7);
#line 55 "UnarySetupTest.cs"
        setup.Returns(10);
#line default
        Assert.False(slim.Materialized);
        Assert.Contains("UnarySetupTest.cs:55", Assert.Throws<VerifyException>(() => mock.VerifyAll()).Message);
        Assert.Equal(10, mock.Object.Lookup(7));
    }

    [Fact]
    public void UnaryDispatchRespectsTargetAfterReplacingMockBehaviors()
    {
        var mock = new Mock<ILookup>();
        mock.Other(1).Returns(42);
        Assert.Equal(42, mock.Object.Other(1));

        var target = new Mock<ILookup>();
        target.Other(1).Returns(7);
        var behaviors = mock.Sdk.Behaviors;
        behaviors.Clear();
        behaviors.Add(new TargetBehavior(target.Object));
        Assert.Equal(7, mock.Object.Other(1));
        target.Verify.Other(1).Once();
    }

    [Fact]
    public void ConstantReturnsAlsoSupportHandlersAndTheOriginalSetupInterface()
    {
        var mock = new Mock<ILookup>();
        IValueSetup<System.Func<int, int>, int> setup = mock.Other(1);
        ISetup<System.Func<int, int>, int> original = setup;
        Assert.Same(original, setup.Returns(7));
        Assert.Equal(7, mock.Object.Other(1));
        original.Returns(8);
        Assert.Equal(8, mock.Object.Other(1));
        mock.Other(2).Returns(() => 9);
        mock.Other(k => k > 2).Returns(k => k * 2);
        Assert.Equal(9, mock.Object.Other(2));
        Assert.Equal(6, mock.Object.Other(3));
        mock.Verify.Other(1).Exactly(2);
        mock.Verify.Other(Arg<int>.Any).Exactly(4);
    }

    [Fact]
    public void ExactSetupRejectsNullReceiverLikeOtherTypedSetups()
    {
        IMock<ILookup> mock = null!;
        Assert.Throws<System.ArgumentNullException>("mock", () => mock.Read(1));
    }

    [Fact]
    public void FirstAndRepeatedCallsRetainActualArgumentsInInvocationOrder()
    {
        var mock = new Mock<ILookup>();
        var first = new string('x', 2);
        var repeated = new string('x', 2);
        mock.Read("xx").Returns(5);
        mock.Other(7).Returns(6);
        Assert.Equal(5, mock.Object.Read(first));
        Assert.Equal(6, mock.Object.Other(7));
        Assert.Equal(5, mock.Object.Read(repeated));
        mock.Verify.Read("xx").Exactly(2);

        var calls = mock.Sdk.Invocations.ToArray();
        Assert.Equal(3, calls.Length);
        Assert.Same(first, calls[0].Arguments.Get<string>(0));
        Assert.Equal(7, calls[1].Arguments.Get<int>(0));
        Assert.Same(repeated, calls[2].Arguments.Get<string>(0));
        Assert.Same(calls[2], MockContext.CurrentInvocation);
        mock.Verify.Read("xx").Exactly(2);
    }

    [Fact]
    public void GeneratedStorageDoesNotShadowContractMembers()
    {
        var mock = new Mock<IStorageNames>();
        mock.__slim(1).Returns(5);
        mock.__pipeline(2).Returns(6);
        Assert.Equal(5, mock.Object.__slim(1));
        Assert.Equal(6, mock.Object.__pipeline(2));
        mock.Verify.__slim(1).Once();
        mock.Verify.__pipeline(2).Once();
    }

    [Fact]
    public void RepeatedConstructionKeepsStrictAndLooseMocksIndependent()
    {
        var loose = new Mock<ILookup>();
        var strict = new Mock<ILookup>(MockBehavior.Strict);
        var another = new Mock<ILookup>();
        Assert.Equal(0, loose.Object.Read(2));
        Assert.Throws<StrictMockException>(() => strict.Object.Read(2));
        Assert.Equal(0, another.Object.Read(2));
    }

    [Fact]
    public void RetainsOrderAndIdentityWhenTheSdkIsRequested()
    {
        var mock = new Mock<ILookup>();
        Assert.NotNull(Assert.IsAssignableFrom<IMockSlim>(mock.Object).Slim);
        var first = mock.Read(1).Returns(42);
        mock.Read("1").Returns(17);
        mock.Other(1).Returns(20);
        var check = mock.Verify.Read(1);
        check.Never();

        Assert.Equal(42, mock.Object.Read(1));
        Assert.Equal(17, mock.Object.Read("1"));
        Assert.Equal(20, mock.Object.Other(1));
        check.Once();
        mock.Verify.Read("1").Once();
        mock.Verify.Other(1).Once();

        var calls = mock.Sdk.Invocations.ToArray();
        Assert.Equal(3, calls.Length);
        Assert.True(first.Sdk.AppliesTo(calls[0]));
        Assert.False(first.Sdk.AppliesTo(calls[1]));
        Assert.Same(calls[2], MockContext.CurrentInvocation);
        Assert.Same(calls[2], MockContext.CurrentSetup!.Invocation);
        first.Returns(9);
        Assert.Equal(9, mock.Object.Read(1));
        check.Exactly(2);
    }

    [Fact]
    public void EquivalentSetupsKeepSeparateHandlesAndShareReturns()
    {
        var mock = new Mock<ILookup>();
        var original = mock.Read(1).Returns(10);
        Assert.Equal(10, mock.Object.Read(1));
        var replacement = mock.Read(1).Returns(20);
        Assert.NotSame(original.Sdk, replacement.Sdk);
        Assert.Equal(20, mock.Object.Read(1));
        original.Returns(30);
        Assert.Equal(30, mock.Object.Read(1));
        mock.Verify.Read(1).Exactly(3);
    }

    [Fact]
    public void CallbackAndMatcherSeeEarlierCalls()
    {
        var mock = new Mock<ILookup>();
        var count = 0;
        var setup = mock.Read(1).Returns(42);
        Assert.Equal(42, mock.Object.Read(1));
        setup.Callback(() => count++);
        Assert.Equal(0, count);
        Assert.Equal(42, mock.Object.Read(1));
        Assert.Equal(1, count);
        mock.Read(Arg<int>.Any).Returns(8);
        Assert.Equal(8, mock.Object.Read(1));
        mock.Verify.Read(1).Exactly(3);
        mock.Verify.Read(Arg<int>.Any).Exactly(3);
    }

    [Fact]
    public void StrictMockRetainsConfiguredAndBareSetupsOnFallback()
    {
        var mock = new Mock<ILookup>(MockBehavior.Strict);
        mock.Read(1).Returns(3);
        mock.Other(2);
        Assert.Equal(3, mock.Object.Read(1));
        Assert.Equal(0, mock.Object.Other(2));
        mock.Verify.Read(1).Once();
        mock.Verify.Other(2).Once();
    }

    [Fact]
    public async Task ContextFlowsAcrossAwaitAndKeepsEachInvocationDistinct()
    {
        var mock = new Mock<ILookup>();
        mock.Read(1).Returns(4);
        Assert.Equal(4, mock.Object.Read(1));
        await Task.Yield();
        var first = MockContext.CurrentInvocation;
        Assert.Equal(4, mock.Object.Read(1));
        Assert.NotSame(first, MockContext.CurrentInvocation);
        Assert.Same(first, mock.Sdk.Invocations.First());
        Assert.Throws<VerifyException>(() => mock.Verify.Read(1).Once());
    }

    [Fact]
    public void LastCallDoesNotKeepItsMockAlive()
    {
        var (mock, argument) = CallNewMock();
        System.GC.Collect();

        Assert.False(mock.IsAlive);
        Assert.False(argument.IsAlive);
        Assert.Null(MockContext.CurrentInvocation);
        Assert.Null(MockContext.CurrentSetup);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static (System.WeakReference Mock, System.WeakReference Argument) CallNewMock()
    {
        var mock = new Mock<ILookup>();
        var argument = new string('x', 2);
        mock.Read("xx").Returns(5);
        Assert.Equal(5, mock.Object.Read(argument));
        Assert.False(Assert.IsAssignableFrom<IMockSlim>(mock.Object).Slim!.Materialized);
        return (new(mock.Object), new(argument));
    }

    [Fact]
    public void ConcurrentCallsAndSdkAccessPreserveEveryInvocation()
    {
        var mock = new Mock<ILookup>();
        mock.Read(2).Returns(10);
        Parallel.For(0, 100, i =>
        {
            if (i == 50)
                _ = mock.Sdk.Invocations.Count;
            Assert.Equal(10, mock.Object.Read(2));
        });
        mock.Verify.Read(2).Exactly(100);
        Assert.Equal(100, mock.Sdk.Invocations.Count);
    }

    [Fact]
    public void LambdaVerificationAndSubsequentSetupUseTheSameHistory()
    {
        var mock = new Mock<ILookup>();
        mock.Read(1).Returns(7);
        Assert.Equal(7, mock.Object.Read(1));
        Verify.Called(() => mock.Object.Read(1), 1);
        Syntax.Setup(() => mock.Object.Read(1)).Returns(9);
        Assert.Equal(9, mock.Object.Read(1));
        mock.Verify.Read(1).Exactly(2);
    }
}
