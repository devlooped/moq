using System;
using System.Linq;
using Contracts;
using Moq;

CheckCatalog("first", 1);
CheckCatalog("second", 2);

static void CheckCatalog(string expected, int id)
{
    var mock = new Mock<Catalog>(MockBehavior.Strict);
    mock.Verify.Count().Never();
    mock.Load(id).Returns(expected);
    mock.Count().Returns(id);
    mock.Load(expected).Returns("overload");
    mock.Convert<string>(expected).Returns("converted");
    mock.Current = id;
    mock.Current.Set(id);
    mock[id].Returns(42);
    mock[id].Set(id);
    if (mock.Sdk.Invocations.Count != 0)
        throw new InvalidOperationException("Capture recorded a protected call.");

    if (mock.Object.Find(id) != expected || mock.Object.ReadCount() != id ||
        mock.Object.Find(expected) != "overload" || mock.Object.Read(expected) != "converted" ||
        mock.Object.Update(id) != 42)
        throw new InvalidOperationException("Protected dispatch missed a setup.");

    mock.Verify.Load(id).Once();
    mock.Verify.Count().Once();
    mock.Verify.Load(expected).Once();
    mock.Verify.Convert<string>(expected).Once();
    mock.Verify.Current.Get().Once();
    mock.Verify.Current.Set(id).Once();
    mock.Verify[id].Get().Once();
    mock.Verify[id].Set(id).Once();
    if (mock.Sdk.Invocations.Count != 8)
        throw new InvalidOperationException("Verification changed protected call history.");
    foreach (var call in mock.Sdk.Invocations)
    {
        var matched = mock.Sdk.Setups.Single(p => p.Setup.AppliesTo(call)).Setup;
        if (!Equals(matched.Invocation.MethodBase, call.MethodBase))
            throw new InvalidOperationException("Capture and dispatch used different methods.");
    }
}

var calculator = new Mock<Calculator>();
calculator.Double(7).Returns(20);
calculator.Offset = 2;
calculator.Memory.Read(7).Returns(20);
if (calculator.Object.Calculate(7) != 42)
    throw new InvalidOperationException("The internal members did not use their setups.");
calculator.Verify.Double(7).Once();
calculator.Verify.Offset.Get().Once();
calculator.Verify.Memory.Read(7).Once();

var root = new Mock<IRoot>();
root.Find(1).Name = "Alice";
if (Read(root.Object) != "Alice")
    throw new InvalidOperationException("The configured child was not returned.");
root.Verify.Find(1).Name.Get().Once();
root.Verify.Find(2).Name.Get().Never();

var echo = new Mock<Func<int, int>>();
echo.Invoke(Arg<int>.Any).Returns((int value) => value);
if (echo.Object(42) != 42)
    throw new InvalidOperationException("The configured delegate did not run.");
echo.Verify.Invoke(42).Once();

var calls = 0;
EventHandler handler = (_, _) => calls++;
root.Object.Changed += handler;
root.Object.Changed += Raise.Event();
root.Object.Changed -= handler;
root.Object.Changed += Raise.Event();
if (calls != 1)
    throw new InvalidOperationException("Event subscription or removal failed.");

var formatted = new Moq.Sdk.AnyMatcher(new { Id = 1, Names = Array.Empty<string>() }.GetType()).ToString();
if (formatted != "Any<{int Id, string[] Names}>")
    throw new InvalidOperationException(formatted);

var lookup = new Mock<ILookup>();
lookup.Read(7).Returns(42);
if (lookup.Object.Read(7) != 42)
    throw new InvalidOperationException("The configured scalar result was not returned.");
lookup.Verify.Read(7).Once();
if (lookup.Sdk.Invocations.Count != 1)
    throw new InvalidOperationException("The earlier call was lost when accessing the SDK.");
lookup.Verify.Read(7).Once();

var staticMock = ILookup.Mock();
staticMock.Read(9).Returns(99);
if (staticMock.Object.Read(9) != 99)
    throw new InvalidOperationException("Static T.Mock() failed under AOT.");
staticMock.Verify.Read(9).Once();

var strictStaticMock = ILookup.Mock(MockBehavior.Strict);
strictStaticMock.Read(1).Returns(11);
if (strictStaticMock.Object.Read(1) != 11)
    throw new InvalidOperationException("Static T.Mock(MockBehavior) failed under AOT.");

static string Read(IRoot root) => root.Find(1).Name;

public interface ILookup
{
    int Read(int key);
}

public interface IRoot
{
    event EventHandler? Changed;
    IChild Find(int id);
}

public interface IChild
{
    string Name { get; }
}
