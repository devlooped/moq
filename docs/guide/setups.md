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
| `7` or `Arg<int>.Equal(7)` | Exactly seven |
| `Arg<int>.Any` | Every integer, including zero |
| `Arg<int>.Not(7)` | Any integer except seven |
| `n => n > 0` | Positive integers on inputs that support inline predicates |
| `Arg<string?>.Equal(null)` | A null string, even when there is a predicate overload |
| `Arg<T>.From(matcher)` | A compatible SDK argument matcher |

Use `Arg<T>.Is(...)` when a delegate overload would make an inline predicate
ambiguous. With optional parameters, omission and bare `default` match the
declared default. Pass `0` or `Arg<int>.Equal(default)` to explicitly match zero.

For `params`, give one descriptor per element to match length and order,
or use a single `Arg<T[]>` to match the entire array.

## Return a result or throw

A handler can compute the result from the actual inputs. A callback can
observe calls separately from the return value.

```csharp
var calc = new Mock<ICalculator>();
var calls = 0;
calc.Add(Arg<int>.Any, Arg<int>.Any)
    .Callback(() => calls++)
    .Returns((x, y) => x + y);

Assert.Equal(7, calc.Object.Add(3, 4));
Assert.Equal(1, calls);
```

For a failure path, use `calc.TurnOn().Throws(new InvalidOperationException())`.
For a method returning `Task<int>`, configure the task directly with
`.Returns(Task.FromResult(42))` or `.Returns(Task.FromException<int>(error))`.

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
