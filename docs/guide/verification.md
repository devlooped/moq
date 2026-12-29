---
title: Verification
---

# Verification

Start at `mock.Verify`, describe the call using the same arguments as a setup,
then finish with an occurrence assertion. Verification reads the call history.
It does not invoke the dependency again.

```csharp
var calc = new Mock<ICalculator>();
calc.Object.Add(2, 3);
calc.Object.Add(2, 7);

calc.Verify.Add(2, 3).Once();
calc.Verify.Add(2, Arg.Any()).Exactly(2);
calc.Verify.Add(2, x => x > 5).AtLeastOnce();
calc.Verify.TurnOn().Never();
```

| Assertion | Passes when matching call count is |
| --- | --- |
| `.Once()` | Exactly `1` |
| `.Never()` | Exactly `0` |
| `.AtLeastOnce()` | `>= 1` |
| `.AtMostOnce()` | `0` or `1` |
| `.Exactly(n)` | Exactly `n` |
| `.AtLeast(n)` | `>= n` |
| `.AtMost(n)` | `<= n` |
| `.Between(min, max)` | In inclusive range `[min, max]` |
| `.Occurs(times)` | Validated by `Times` (`Times.Between(1, 3)`, etc.) |

Every assertion accepts an optional custom failure message, for example
`calc.Verify.Add(2, 3).Once("expected checkout total")`.

On a loose mock, even calls without a matching setup are recorded.
A failed count throws `VerifyException`. Discarding a typed verification
selector triggers [MOQ007](diagnostics.md#setups-and-verification).

For [events](members.md#events), select the accessor before specifying the count.
For example, `calc.Verify.TurnedOn.Add().Once()` checks all subscriptions and
`calc.Verify.TurnedOn.Remove(handler).Never()` checks one handler.

## Verify a path

A path follows the objects actually returned by earlier calls. If two calls
returned the same child, Moq counts that child's history once per step.
Changing a setup later does not rewrite which child an earlier call returned.

```csharp
var calc = new Mock<ICalculator>();
calc.Memory.Recall().Returns(42);

calc.Verify.Memory.Recall().Never();
_ = calc.Object.Memory.Recall();
calc.Verify.Memory.Get().Once();
calc.Verify.Memory.Recall().Once();
```

A missing path counts as zero. Checking `Never()` creates no child.
If a custom pipeline has removed recording, verification fails because
there is no history available to check.

## Verify all setups and unexpected calls

- `calc.VerifyAll()` (or `Verify.All(calc)`) checks each setup's explicit
  occurrence constraint, or requires at least one call if it has none.
- `calc.VerifyNoOtherCalls()` (or `Verify.NoOtherCalls(calc)`) fails if any
  recorded invocation was not matched by a prior verification.

```csharp
var calc = new Mock<ICalculator>();
calc.Add(2, 3).Returns(5);

Assert.Equal(5, calc.Object.Add(2, 3));

calc.VerifyAll();
calc.Verify.Add(2, 3).Once();
calc.VerifyNoOtherCalls();
```

When `VerifyAll()` fails, Moq includes the file and line of each failing typed
setup when available. Methods and indexers that capture caller information
point to the start of the setup, even when `Returns` is on a later line.

- Shorter overloads, all overloads in a `params` family, and `Arg.AnyArgs()`
  keep their original parameter lists. So do unqualified parameterless
  methods that share a name with a fluent operation or `GetTarget`. They
  can get a location from a fluent call such as `Returns(5)`. For example,
  the two-argument `calc.Add(2, 3)` above uses the line of `Returns`.
- Property setups capture the line of `Get()`, `Set(value)` or `Returns(value)`,
  including through property setup interfaces and recursive properties.
  Direct assignment to a named property such as `calc.IsOn = true` has no
  location. Extension indexer assignments can use the indexer's location.
- Without a location from the initial call, a bare setup or a chain using only
  operations such as `Once`, `Callback`, `Throws` or `ReturnsMany` has no
  location. The same applies to async handlers that take individual arguments.

To run `VerifyAll()` or `VerifyNoOtherCalls()` across a group of mocks at once,
use [`MockRepository`](creating.md#manage-mocks-with-mockrepository).

## Verify call order across mocks

Use `Verify.InOrder(...)` to verify methods, properties and
[event accessors](members.md#events) in chronological order on one or more
mocks. This example checks that the handler was added before the save and
removed afterward.

```csharp
var store = new Mock<IStore>();
var calc = new Mock<ICalculator>();
EventHandler handler = (_, _) => { };

calc.Object.TurnedOn += handler;
store.Object.Save("order-1");
calc.Object.TurnedOn -= handler;

Verify.InOrder(() =>
{
    calc.Verify.TurnedOn.Add(handler).Once();
    store.Verify.Save("order-1").Once();
    calc.Verify.TurnedOn.Remove(handler).Once();
});
```

A step that requires calls consumes the earliest matches it needs after the
previous step. For example, `Once()` consumes one match in order. A standalone
`Once()` checks the total count. A successful block marks the calls it matched
as verified for `VerifyNoOtherCalls()`.

## Inspect calls and diagnostics

For custom assertions or debugging, inspect `calc.Sdk.Invocations` for the full
call log, or call `calc.Sdk.GetDiagnostics()` for a snapshot of setup coverage,
unused setups, unmatched calls, and unverified invocations. See
[the SDK](generation.md#inspect-a-mock).
