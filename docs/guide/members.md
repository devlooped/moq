---
title: Properties and children
---

# Properties and children

## Read and write a property

Assignment on the wrapper sets up a constant getter, even for a read-only
contract property. Use `.Get().Returns(value)` for a value that needs another
conversion. To respond to a write, set up the setter separately.

```csharp
var calc = new Mock<ICalculator>();
calc.IsOn = true;
var changes = 0;
calc.Mode.Set(CalculatorMode.Scientific).Callback(() => changes++);

Assert.True(calc.Object.IsOn);
calc.Object.Mode = CalculatorMode.Scientific;
Assert.Equal(1, changes);
calc.Verify.Mode.Set(CalculatorMode.Scientific).Once();
```

A constant getter keeps its configured value. For ordinary read/write storage,
leave the property unconfigured and write through `.Object`. The default
property behavior remembers the last value.

## Indexers

In C# 14 the generated setup for `int? this[string name]` is
`calc.Item("memory").Returns(42)`. The contract itself still uses
`calc.Object["memory"]`. Compilers supporting extension indexers can use
`calc["memory"]` on the wrapper as well. Use `.Set(value)` for writes.

## Follow a child

If `Memory` returns another interface, a setup can continue through it.
Moq supplies a child for the intermediate step and configures `Recall` on it.

```csharp
var calc = new Mock<ICalculator>();
calc.Memory.Recall().Returns(42);

Assert.Equal(42, calc.Object.Memory.Recall());
calc.Verify.Memory.Recall().Once();
```

To supply your own instance, stop at `calc.Memory.Get().Returns(memory)`.
This preserves the supplied value. A child Moq creates inherits strictness
and the default value provider from its parent.

If a child defines a method named `Once` that collides with a fluent operation,
qualify it on the declaring contract, for example `IChild.Once(parent.Child).Returns(1)`.
For a child method such as `Get(string key)`, spell out the type in
`parent.Child.Get(default(string))`. A bare `default` can bind to the optional
source location on `IPropertySetup.Get`.

## Events

Each event on a mocked contract exposes a typed handle directly on the wrapper.
Subscribe on `.Object`, inspect subscriptions with `Subscribers`, `WasSubscribed`,
`OnSubscribe`, and `OnUnsubscribe`, raise imperatively with `.Raise(...)`, or raise
automatically from a setup with `.Raises(...)`.

```csharp
var calc = new Mock<ICalculator>();
var fired = false;
var subscriptions = 0;

calc.TurnedOn.OnSubscribe(() => subscriptions++);
calc.Object.TurnedOn += (_, _) => fired = true;

Assert.Equal(1, subscriptions);
Assert.Equal(1, calc.TurnedOn.Subscribers);
Assert.True(calc.TurnedOn.WasSubscribed);

calc.TurnedOn.Raise();
Assert.True(fired);

// Automatically raise after a setup succeeds
calc.TurnOn().Raises(calc.TurnedOn);
calc.Object.TurnOn();
```

For generic `EventHandler<TEventArgs>` or custom delegate events, `.Raise(...)`
and `.Raises(...)` accept the typed payload directly — or a factory that computes
the event payload from the invocation arguments. If an event name collides with a
member on `IMock`, access it via `mock.Event("EventName")`.
