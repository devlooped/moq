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

See [protected members](generation.md#mock-protected-members) for class
properties, indexers and events whose accessors have restricted visibility.

## Events

Subscribe on `.Object` and use the typed event handle on the wrapper to inspect
or raise the event. `Subscribers` is the current count. `WasSubscribed` stays
true after the last handler is removed. `Reset(Reset.All)` clears both the
subscription state and the hooks.

```csharp
var calc = new Mock<ICalculator>();
var fired = false;
var subscriptions = 0;

calc.TurnedOn.OnSubscribe(() => subscriptions++);
EventHandler handler = (_, _) => fired = true;
calc.Object.TurnedOn += handler;

Assert.Equal(1, subscriptions);
Assert.Equal(1, calc.TurnedOn.Subscribers);
Assert.True(calc.TurnedOn.WasSubscribed);

calc.TurnedOn.Raise();
Assert.True(fired);

calc.TurnOn().Raises(calc.TurnedOn);
calc.Object.TurnOn();

calc.Object.TurnedOn -= handler;
calc.Verify.TurnedOn.Add().Once();
calc.Verify.TurnedOn.Remove(handler).Once("expected cleanup");
```

`Add()` and `Remove()` count every recorded `+=` and `-=` call, including a null
handler, duplicate subscriptions and attempts to remove an absent handler.
Pass a delegate, method group or `Arg<THandler>` to narrow the assertion.
For an event declared as `EventHandler?`, use `Arg<EventHandler?>` or
`Arg.IsNull()` to select null handlers. Finish with an occurrence assertion
such as `.Once()`. Discarding the selector result triggers
[MOQ007](diagnostics.md#setups-and-verification).

Hooks run in registration order after a non-null handler is added or successfully
removed. Specify the event's delegate type to receive the actual handler, or
use a parameterless callback. Exceptions propagate to the caller after the
subscription has changed.

```csharp
EventHandler? observed = null;
calc.TurnedOn
    .OnSubscribe<EventHandler>(h => observed = h)
    .OnUnsubscribe((EventHandler h) => Assert.Same(observed, h));
```

For generic `EventHandler<TEventArgs>` and supported custom delegates,
`.Raise(...)` takes a typed payload. `.Raises(...)` raises after a successful
setup invocation and accepts a payload or a factory that computes it.

When a fluent or wrapper member hides an event, Moq generates a qualified
extension on the declaring type. Append `Event` to the event name, as in
`IView.OnceEvent(mock).Raise()` and `IView.OnceEvent(mock.Verify).Add().Once()`.
This also works on children, for example
`IView.OnceEvent(parent.Verify.View).Remove(handler).Once()`. If the contract
already declares that extension name, Moq appends `_` until it is unique.
For a name known only at run time, `mock.Event("EventName")` returns an untyped
handle for inspection, hooks and raising.
