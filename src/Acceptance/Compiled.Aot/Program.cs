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

static string Read(IRoot root) => root.Find(1).Name;

public interface IRoot
{
    IChild Find(int id);
}

public interface IChild
{
    string Name { get; }
}
