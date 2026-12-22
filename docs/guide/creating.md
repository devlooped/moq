---
title: Creating mocks
---

# Creating mocks

Use `new Mock<T>()` when the test will configure or verify calls. Pass its
`Object` property to code that expects `T`. If you only need an instance, use
`Mock.Of<T>()`. You can recover the wrapper later.

```csharp
ICalculator calculator = Mock.Of<ICalculator>();
var calc = Mock.Get(calculator);
calc.Add(2, 3).Returns(5);

Assert.Equal(5, calculator.Add(2, 3));
```

## Loose and strict mocks

A loose mock supplies defaults for unconfigured members, such as zero for an
`int`. Use a strict mock when an unexpected call should fail immediately.

```csharp
var calc = new Mock<ICalculator>(MockBehavior.Strict);
calc.Add(2, 3).Returns(5);
calc.TurnOn();

calc.Object.TurnOn();
Assert.Equal(5, calc.Object.Add(2, 3));
```

The bare `calc.TurnOn()` setup permits the call. A call to `calc.Object.Add(3, 2)`
would throw `StrictMockException`. Strictness checks calls as they happen.
Use [verification](verification.md) to catch a call that never happened.

## Classes and additional interfaces

For a class, use a non-sealed type and an overridable member. Pass the base
constructor arguments to `Mock<T>`. Set `CallBase = true` to run the base
implementation for unconfigured virtual calls that have one.

```csharp
var clock = new Mock<Clock>(12) { CallBase = true };
Assert.Equal(12, clock.Object.Hour);
```

Here `Clock` has a public constructor taking the hour and a virtual getter.

```csharp
public class Clock(int hour)
{
    public virtual int Hour => hour;
}
```

To give a single object two contracts, request both at creation. Use `As<T>`
to configure the additional interface.

```csharp
var calc = new Mock<ICalculator, IDisposable>();
var lifetime = calc.As<IDisposable>();
lifetime.Dispose();

((IDisposable)calc.Object).Dispose();
lifetime.Verify.Dispose().Once();
```

See [how Moq generates proxies](generation.md) for the requirements on the test project.
