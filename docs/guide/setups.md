---
title: Setups and arguments
---

# Setups and arguments

Set up a member on the wrapper. Moq generates a typed setup signature from the
contract, so the compiler checks the arguments and result. Calling the same
member on `.Object` runs the configured behavior.

## Match inputs

```csharp
var calc = new Mock<ICalculator>();
var digit = Arg<int>.Is(n => n is >= 0 and <= 9);
calc.Add(0, digit).Returns(42);

Assert.Equal(42, calc.Object.Add(0, 7));
Assert.Equal(0, calc.Object.Add(0, 10));
```

| Input | Matches |
| --- | --- |
| `7`, `Arg.Is(7)`, or `Arg<int>.Equal(7)` | Exactly seven |
| `Arg.Any()` or `Arg<int>.Any` | Every value (`Arg.Any()` infers the parameter type) |
| `Arg.AnyArgs()` | Every parameter of a non-generic, non-overloaded method |
| `Arg<int>.Not(7)` or `Arg.Not(matcher)` | Any value not matching the inner value or matcher |
| `n => n > 0` or `Arg.Is<int>(n => n > 0)` | Values satisfying a predicate |
| `Arg.IsNull()` / `Arg.IsNotNull()` | Null or non-null values (type inferred) |
| `Arg.IsOfType<TDerived>()` | Non-null instances assignable to `TDerived` |
| `Arg.IsSameAs(instance)` | Exact reference equality (`ReferenceEquals`) |
| `Arg.IsInRange(min, max)` | Inclusive range `[min, max]` |
| `Arg.IsIn(1, 2, 3)` / `Arg.IsNotIn(1, 2)` | Membership or non-membership in a set |
| `Arg.StartsWith(...)` / `EndsWith(...)` / `Contains(...)` / `Matches(pattern)` | Non-null strings matching prefix, suffix, substring, or regex |
| `Arg.HasCount(n)` / `Arg.IsEmpty()` / `Arg.SequenceEquals(expected)` | Collections by count, emptiness, or element sequence |
| `Arg.Contains<TCollection, TElement>(item)` | Collections containing `item` |
| `Arg<T>.From(matcher)` or `Arg.Matches<T>(matcher)` | A compatible SDK `IArgumentMatcher` |

Use `Arg<T>.Is(...)` when a delegate overload would make an inline predicate
ambiguous, and `Arg.IsNull()` or `Arg<string?>.Equal(null)` for a null string
when a predicate overload exists. With optional parameters, omission and bare
`default` match the declared default. Pass `0` or `Arg<int>.Equal(default)` to
explicitly match zero.

### Match collections

Constant arguments in typed and lambda setups and verifications use object
equality first. If object equality fails and both values implement
`IEnumerable`, Moq compares their elements in order, including nested
collections. Negating a constant with `Arg<T>.Not(value)` or `Not(value)`
inverts the same comparison. An array and a list can match. A null argument
and an empty collection are distinct. For example, given a mock `service` with
`int Sum(IEnumerable<int> values)`, the setup below accepts a fresh list.

```csharp
var expected = new[] { 1, 2 };
service.Sum(expected).Returns(3);

Assert.Equal(3, service.Object.Sum(new List<int> { 1, 2 }));
service.Verify.Sum(new[] { 1, 2 }).Once();
service.Verify.Sum(Arg.IsSameAs(expected)).Never();
```

Use finite, repeatable sequences because Moq reads them when matching each call.
Strings, mock objects (`IMocked`) and `IQueryable` values use object equality only.
The sequence comparison stops with a mismatch if it encounters a cycle or
needs to descend beyond 64 levels. Use `Arg.IsSameAs(instance)` to require
the original collection.

For `params`, give one descriptor per element to match length and order,
or use a single `Arg<T[]>` to match the entire array.

### Match generic type arguments

Use `AnyType` in a setup or verification when a generic method can be called
with a type your test cannot name. For example, `LogInformation` calls
`ILogger.Log<TState>` with an internal state type. With
`using Microsoft.Extensions.Logging;`, verify the log level and rendered
message with a two-argument predicate.

```csharp
var logger = new Mock<ILogger>();
logger.Object.LogInformation("Found {Id}", 42);

logger.Verify.Log<AnyType>(LogLevel.Information, Arg.Any(),
    Arg<AnyType>.IsWithType((value, type) => value?.ToString() == "Found 42"),
    Arg.Any(), Arg.Any()).Once();
```

`Arg<T>.IsWithType` (also `Arg.IsWithType<T>`) receives the boxed value and the
closed parameter type. For a call to `Write<object>("text")`, the type is
`typeof(object)`. It stays available even if the value is null. In a lambda setup
or verification, use `AnyWithType<AnyType>((value, type) => ...)` from
`Moq.Syntax` or qualify it as `Arg.AnyWithType<AnyType>(...)`. The formatter
matcher in a lambda is `Any<Func<AnyType, Exception?, string>>()`.

| Type argument | Matches |
| --- | --- |
| `AnyType` | Any type |
| `Subtype<Stream>` | `Stream` and types assignable to it |
| `AnyValueType` | Value types, including nullable value types |
| `IEnumerable<AnyType>` | Any closed `IEnumerable<T>` |

Moq checks the same generic method overload, preserves fixed type arguments
and matches markers inside constructed generic types and arrays. `Subtype<T>`
tests the closed type argument, so `Write<object>("text")` does not match
`Write<Subtype<string>>(...)`. C# still checks constraints on the marker itself.
For example, `AnyValueType` satisfies `where T : struct`. Use a parameterless
callback when the actual arguments cannot be cast to the marker types.

### Capture matched arguments

Use `Arg.Capture<T>()` to record arguments only after the full setup matches
(so partial argument matches on other setups never leak values):

```csharp
var calc = new Mock<ICalculator>();
var right = Arg.Capture<int>(n => n > 0);
calc.Add(1, right).Returns(10);

calc.Object.Add(99, 5); // first argument does not match — not captured
calc.Object.Add(1, 7);  // full setup matches — captured

Assert.True(right.HasValue);
Assert.Equal(7, right.Latest);
Assert.Equal([7], right.Values);
```

Call `right.Clear()` to reset captured values.

## Return a result or throw

A handler can compute the result from the actual inputs. A callback can
observe calls separately from the return value.

```csharp
var calc = new Mock<ICalculator>();
var calls = 0;
calc.Add(Arg.Any(), Arg.Any())
    .Callback(() => calls++)
    .Returns((x, y) => x + y);

Assert.Equal(7, calc.Object.Add(3, 4));
Assert.Equal(1, calls);
```

For a member returning `object`, `.Returns(() => new Widget())` creates a fresh
widget on each call. To return a delegate itself, pass it as an object with
`.Returns((object)factory)`.

For void methods, call `.Returns()` to configure an explicit no-op (useful on
strict mocks or inside `.Then()` chains):

```csharp
var calc = new Mock<ICalculator>(MockBehavior.Strict);
calc.TurnOn().Returns();
calc.Object.TurnOn();
```

For failure paths, pass an exception instance, a type parameter, or a factory
that computes the exception per call (including from the invocation arguments).
Async methods returning `Task`, `Task<T>`, `ValueTask`, or `ValueTask<T>` return
a faulted task instead of throwing synchronously:

```csharp
calc.TurnOn().Throws<InvalidOperationException>();
calc.Add(Arg.Any(), 0).Throws((x, _) => new DivideByZeroException($"Cannot process {x}"));
```

## Set up an async result

On a typed setup for a method, property or indexer returning `Task<T>` or
`ValueTask<T>`, assign `.Result` to return a completed task. Use `.Returns`
for a factory and `.Throws` for a faulted task.

```csharp
var mock = new Mock<IService>();
mock.CountAsync().Result = 42; // equivalent to mock.CountAsync().Returns(42)
mock.GetCustomerAsync(1).Result.Name = "Alice";
mock.GetCustomerAsync(1).Result.Save().Returns();
mock.GetCustomerAsync(1).Result.AddressAsync().Result.City = "Paris";

var customer = await mock.Object.GetCustomerAsync(1);
Assert.Equal("Alice", customer.Name);
customer.Save();
mock.Verify.GetCustomerAsync(1).Result.Save().Once();
```

When `T` is mockable, `.Result` gives you a child mock. Setting up its first
member creates the child, and equivalent setups share it. To supply your own
customer, configure it separately and use `.Returns(customer)` on the async
member. An explicit return and child navigation are mutually exclusive for
the same setup.
Inline configuration works too, as in
`Mock.Of<IService>(m => m.GetCustomerAsync(1).Result.Name = "Alice")`.

Verification follows recorded calls without waiting for tasks. It can follow
successfully completed `Task<T>` instances and results Moq wrapped in
`ValueTask<T>`. If you supplied a `ValueTask<T>` directly, verifying a child
throws because consuming it again may be unsafe. You can still verify the
async call itself with `mock.Verify.GetCustomerAsync(1).Once()`.

For a method returning `Task<T>` or `ValueTask<T>`, pass a result to wrap it
automatically or pass the matching task directly. For example, on a method
returning `ValueTask<object>`, both `.Returns(widget)` and
`.Returns(new ValueTask<object>(widget))` yield `widget` when awaited.

For `Task<object>`, `.Returns(task)` preserves the task instance, while
`.Returns((object)task)` wraps it as the result of another task.
`.Returns(default(Task<object>))` returns a null task, while
`.Returns(default(object))` returns a completed task with a null result.

The same rules apply to factories and handlers. For a method returning
`Task<IDisposable>`, `.Returns(() => task)` preserves the original task and
its pending, completed, canceled, or faulted state. Use
`.Returns(() => (IDisposable)task)` to wrap the task as the result.

## Chain sequential responses

Each matching call consumes one step of a `.Then()` chain, even when the step
throws. Later calls return the declared return type's default. For example,
an `int` returns zero, a `Task<int>` returns `null`, and a void call does
nothing. Callbacks and events run only on their configured steps.
For a single step, `.Returns(3).Then()` returns 3 once and then zero.

```csharp
var calc = new Mock<ICalculator>();
calc.Add(1, 2)
    .Returns(3)
    .Then().Returns(6)
    .Then().Throws<InvalidOperationException>();

Assert.Equal(3, calc.Object.Add(1, 2));
Assert.Equal(6, calc.Object.Add(1, 2));
Assert.Throws<InvalidOperationException>(() => calc.Object.Add(1, 2));
Assert.Equal(0, calc.Object.Add(1, 2));
```

To fail every extra call, put `Throws` directly after the last value of a
`Then()` chain or after `ReturnsMany(...)`. Parameterless `Throws()` uses
`InvalidOperationException`. You can also pass an exception instance, specify
an exception type, or supply a factory that runs on each extra call.
Async members return a faulted task. To restart the sequence instead, use
`Loop()`, which replays the steps and their callbacks.

```csharp
calc.Add(1, 2).Returns(3).Then().Returns(6).Throws<TimeoutException>();
calc.Add(2, 3).Returns(5).Then().Returns(8).Loop(); // 5, 8, 5, 8, ...
calc.Add(3, 4).ReturnsMany(7).Throws(new InvalidOperationException("Already read"));
calc.Add(4, Arg<int>.Any).ReturnsMany(1, 2).Throws((x, y) => new Exception($"Extra call for {x}, {y}"));
```

The position of `Then()` matters. `.Then().Throws<TimeoutException>()`
consumes one step. `.Then().Returns(6).Throws<TimeoutException>()` returns
6 for that step and throws on every later call.

For simple value sequences (sync, `Task<T>`, or `ValueTask<T>`), use
`ReturnsMany(...)`. Even a single value is consumed once. Use `Returns(value)`
for a constant that applies to every call.

```csharp
calc.Add(1, 2).ReturnsMany(3, 6, 9);

Assert.Equal(3, calc.Object.Add(1, 2));
Assert.Equal(6, calc.Object.Add(1, 2));
Assert.Equal(9, calc.Object.Add(1, 2));
Assert.Equal(0, calc.Object.Add(1, 2));
```

`ReturnsMany(...)` accepts either `params T[]` or `IEnumerable<T>` and composes
with `.Then()`. Async sequences follow the same rules as `.Returns()`.
For a `Task<object>` member, `.ReturnsMany(firstTask, lastTask)` returns those
exact tasks in order, then returns `null`.

## Pass arguments by reference

Use variables of type `Arg<T>` for `ref` inputs. The handler receives the actual
argument types and assigns the output. Here `TryAdd` has an `out int?` result.

```csharp
var calc = new Mock<ICalculator>();
Arg<int> x = Arg<int>.Any, y = Arg<int>.Any;
calc.TryAdd(ref x, ref y, out _).Returns((ref a, ref b, out sum) =>
{
    sum = a + b;
    return true;
});

int left = 2, right = 3;
Assert.True(calc.Object.TryAdd(ref left, ref right, out var result));
Assert.Equal(5, result);
```

The lambda API uses a different matcher syntax. See [migration](migration.md)
if a test uses `Any<int>()` or `SetupRef`.
