using System;
using Moq;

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

static string Read(IRoot root) => root.Find(1).Name;

public interface IRoot
{
    event EventHandler? Changed;
    IChild Find(int id);
}

public interface IChild
{
    string Name { get; }
}
