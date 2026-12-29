---
title: Creating mocks
---

# Creating mocks

Use `new Mock<T>()` or the C# 14 static extension `T.Mock()` to keep a wrapper
for setup and verification. Pass its `Object` property to code that expects
`T`. To get a `T` directly, use `Mock.Of<T>()`.

## Configure a mock inline

Pass an action to `Mock.Of<T>` to set up the mock where you need the instance.
The action runs once and receives an `IMock<T>` with the usual
[typed setups](setups.md). Assigning `IsOn` configures its read-only getter.

```csharp
ICalculator calculator = Mock.Of<ICalculator>(m =>
{
    m.IsOn = true;
    m.Add(2, 3).Returns(5);
});

Assert.True(calculator.IsOn);
Assert.Equal(5, calculator.Add(2, 3));
Mock.Get(calculator).Verify.Add(2, 3).Once();
```

Use `Mock.Get(instance)` to recover the wrapper later. The factory uses
`Mock.DefaultBehavior` unless you pass a behavior after the action.

```csharp
var strict = Mock.Of<ICalculator>(m => m.TurnOn(), MockBehavior.Strict);
```

The inline overload takes no constructor arguments. For a class with required
constructor arguments, create a wrapper first and configure it before passing
its `Object` to the test subject. In older C# or Visual Basic, use
[lambda setups](migration.md#lambda-setups-in-moq-5) inside the action.

## Loose and strict mocks

A loose mock supplies defaults for unconfigured members, such as zero for an
`int`. Use a strict mock when an unexpected call should fail immediately.

```csharp
var calc = ICalculator.Mock(MockBehavior.Strict);
calc.Add(2, 3).Returns(5);
calc.TurnOn();

calc.Object.TurnOn();
Assert.Equal(5, calc.Object.Add(2, 3));
```

The bare `calc.TurnOn()` setup permits the call. A call to `calc.Object.Add(3, 2)`
would throw `StrictMockException`. Strictness checks calls as they happen.
Use [verification](verification.md) to catch a call that never happened.

`Mock.DefaultBehavior` starts at `MockBehavior.Loose`. Set it to change the
behavior of future factories that omit a behavior, including `new Mock<T>()`,
`T.Mock()`, `Mock.Of<T>()`, `Mock.Wrap<T>(target)`, and `new MockRepository()`.

```csharp
Mock.DefaultBehavior = MockBehavior.Strict;

var strict = new Mock<ICalculator>();                  // uses Strict
var loose = new Mock<ICalculator>(MockBehavior.Loose); // explicit override
```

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

## Wrap an existing instance

Use `Mock.Wrap(...)` to create a mock that forwards unconfigured loose calls to
a real implementation while letting explicit setups override specific members
and recording every invocation.

```csharp
var real = new RealCalculator();
var calc = Mock.Wrap<ICalculator>(real);
calc.Add(2, 3).Returns(99);

Assert.Equal(99, calc.Object.Add(2, 3)); // setup overrides target
Assert.Equal(7, calc.Object.Add(3, 4));  // unconfigured call forwards to real
calc.Verify.Add(3, 4).Once();
```

You can attach, swap, or detach a target on any mock with `calc.SetTarget(target)`
(or `calc.SetTarget(null)` to stop forwarding) and inspect the current target with
`calc.GetTarget()`.

## Manage mocks with `MockRepository`

Use `MockRepository` to create, track, verify, and reset a group of mocks
together. Register mocks with `repo.Of<T>()` (or `repo.Of<T, T1..T3>()`),
`repo.Wrap<T>(target)`, or `repo.Track(existing)`:

```csharp
var repo = new MockRepository(MockBehavior.Loose);
var calc = repo.Of<ICalculator>();
calc.Add(2, 3).Returns(5);

Assert.Equal(5, calc.Object.Add(2, 3));

repo.VerifyAll();
calc.Verify.Add(2, 3).Once();
repo.VerifyNoOtherCalls();
repo.Reset(Reset.Calls);
```

Each `repo.Of` overload copies `repo.CallBase` (initially `false`) and the current
`repo.DefaultValue` provider reference to the new mock. Changing `CallBase`
or replacing the provider affects future mocks only. Registering a value on
the provider affects every mock that shares it. `Wrap` uses the repository's
behavior by default and leaves `CallBase` and `DefaultValue` at the wrapped
mock's own defaults. `Track` adds an existing mock as configured.

To get a `T` directly, configure the mock inline. The action can override
both defaults. The repository tracks the mock after the action succeeds.
It uses `repo.Behavior` unless you pass a behavior after the action. For a class
that requires constructor arguments, use the overload that returns a wrapper.

```csharp
var repo = new MockRepository(MockBehavior.Strict);
ICalculator calc = repo.Of<ICalculator>(m => m.Add(2, 3).Returns(5));

Assert.Equal(5, calc.Add(2, 3));
repo.VerifyAll();
```

To pass an `Action<IMock<T>>` to a mocked class constructor, use
`repo.Of<T>(constructorArgs: new object[] { action })`.

Batch `VerifyAll()` and `VerifyNoOtherCalls()` evaluate every tracked mock and
gather all failures into a single `AggregateException`.

## Reset a mock

Call `mock.Reset(...)` to clear parts of a mock between phases of a test without
recreating it. `Reset` is a `[Flags]` enum that defaults to `Reset.Calls`.

| Flag | Clears | Preserves |
| --- | --- | --- |
| `Reset.Calls` *(default)* | Recorded invocations and setup call counts | Setups, stubbed property values, event subscriptions, custom state, configuration |
| `Reset.Setups` | Configured setups and auto-tracked property values | Recorded invocations, event subscriptions, custom state, configuration |
| `Reset.State` | Custom entries in `mock.Sdk.State` (including state-machine state) | Recorded invocations, setups, event subscriptions, configuration |
| `Reset.All` | Calls, setups, property values, event subscriptions and hooks, and custom state | `Behavior`, `DefaultValue`, `CallBase`, `Name`, and attached target |

Flags combine freely, for example `calc.Reset(Reset.Calls | Reset.State)`.

See [how Moq generates proxies](generation.md) for the requirements on the test project.
