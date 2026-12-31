---
title: Moving from Moq 4
---

# Moving from Moq 4

Try the [preview](readme.md) in a single test project first. Both versions
use the package ID `Moq`. Keep projects that still need v4 on their existing
version while you migrate.

## Automate the migration

Restore the projects first. Run `dnx dotnet-moq migrate --dry-run` from the
solution directory to preview changes, then `dnx dotnet-moq migrate` to apply
them. Pass a solution, project or directory to limit the scope. Without a path
the tool processes all solutions in the current directory. It rewrites C#
source and leaves package versions and project settings to you.

If your project declares `Microsoft.CodeAnalysis.EmbeddedAttribute`, the tool
adds `partial` so it can share Moq 5's declaration. You can also apply
**Add partial keyword** in the editor when [MOQ101](diagnostics.md) appears.

The tool exits with code `0` when no migration diagnostics remain. If any
require manual changes, it lists their locations and exits with code `2`.
If an input fails, the tool exits with code `1` and the remaining count is
unknown. Counts cover only loaded projects. For MSBuild workspace load
failures, use `--verbose` to identify missing build prerequisites and rerun
after fixing them.

**MOQ100** identifies an obsolete Moq 4 API. Use the Moq code fix on a call,
document, project or solution. Review any remaining diagnostics, select Moq 5
and C# 14 or later, then build and run your tests.

## Translate a test

In Moq 4 the setup and verification use expression trees.

```csharp
var calc = new Mock<ICalculator>();
calc.Setup(c => c.Add(0, It.IsAny<int>())).Returns(42);
Assert.Equal(42, calc.Object.Add(0, 7));
calc.Verify(c => c.Add(0, 7), Times.Once());
```

With C# 14 the preview generates members on the setup and verification receivers.

```csharp
var calc = new Mock<ICalculator>();
calc.Add(0, Arg.Any()).Returns(42);
Assert.Equal(42, calc.Object.Add(0, 7));
calc.Verify.Add(0, 7).Once();
```

| Moq 4 | Moq 5 typed setup |
| --- | --- |
| `It.IsAny<int>()` | `Arg.Any()` or `Arg<int>.Any` |
| `It.Is<int>(n => n > 0)` | `n => n > 0` or `Arg<int>.Is(n => n > 0)` |
| `It.IsAnyType`, `It.IsSubtype<T>`, `It.IsValueType` | [`AnyType`, `Subtype<T>`, `AnyValueType`](setups.md#match-generic-type-arguments) |
| `It.Is<It.IsAnyType>((v, t) => ...)` | `Arg<AnyType>.IsWithType((v, t) => ...)` |
| `It.IsInRange(1, 5, Range.Inclusive)` | `Arg.IsInRange(1, 5)` |
| `It.IsRegex("^[a-z]+$")` | `Arg.Matches("^[a-z]+$")` |
| `calc.SetupGet(c => c.IsOn).Returns(true)` | `calc.IsOn = true` |
| `calc.SetupSet(c => c.Mode = mode)` | `calc.Mode.Set(mode)` |
| Constant array or sequence argument | [Constant collection matching](setups.md#match-collections) also compares elements in order. Use `Arg.IsSameAs(instance)` for identity. |
| `calc.Setup(c => c.Memory.Recall()).Returns(42)` | `calc.Memory.Recall().Returns(42)` |
| `mock.Setup(x => x.CountAsync().Result).Returns(42)` | `mock.CountAsync().Result = 42` |
| `mock.Setup(x => x.CountAsync()).ReturnsAsync(42)` | `mock.CountAsync().Returns(42)` |
| `mock.Setup(x => x.CountAsync()).ThrowsAsync(error)` | `mock.CountAsync().Throws(error)` *(returns a faulted task)* |
| `mock.Setup(x => x.CountAsync()).Throws(error)` | `mock.CountAsync().Returns(() => throw error)` *(throws immediately)* |
| `mock.Setup(x => x.CountAsync().Result).Throws(error)` | `mock.CountAsync().Throws(error)` |
| `mock.Setup(x => x.GetCustomerAsync(1).Result.Name).Returns("Alice")` | `mock.GetCustomerAsync(1).Result.Name = "Alice"` |
| `mock.Verify(x => x.GetCustomerAsync(1).Result.Save(), Times.Once())` | `mock.Verify.GetCustomerAsync(1).Result.Save().Once()` |
| `Mock.Of<IService>(x => x.CountAsync().Result == 42)` | `Mock.Of<IService>(x => x.CountAsync().Returns(42))` |
| `calc.SetupSequence(c => c.Add(1, 2)).Returns(3).Returns(6)` | `calc.Add(1, 2).ReturnsMany(3, 6)` or `.Returns(3).Then().Returns(6)` |
| `calc.Raise(c => c.TurnedOn += null, EventArgs.Empty)` | `calc.TurnedOn.Raise()` |
| `calc.Verify(c => c.TurnOn(), Times.Never())` | `calc.Verify.TurnOn().Never()` |
| `calc.VerifyAll()` / `calc.VerifyNoOtherCalls()` | `calc.VerifyAll()` / `calc.VerifyNoOtherCalls()` |
| `calc.VerifyAdd(c => c.TurnedOn += handler, Times.Once())` | `calc.Verify.TurnedOn.Add(handler).Once()` |
| `calc.VerifyRemove(c => c.TurnedOn -= It.IsAny<EventHandler>())` | `calc.Verify.TurnedOn.Remove().AtLeastOnce()` |
| `SetupAdd(...).Callback<EventHandler>(callback)` | `calc.TurnedOn.OnSubscribe<EventHandler>(callback)` for actual subscription changes |
| `SetupRemove(...).Callback<EventHandler>(callback)` | `calc.TurnedOn.OnUnsubscribe<EventHandler>(callback)` for actual subscription changes |
| `MockSequence` + `InSequence(...)` | Assert order after the calls with [`Verify.InOrder(() => { ... })`](verification.md#verify-call-order-across-mocks). |
| `calc.Reset()` | `calc.Reset(Reset.All)` *(default `Reset()` clears calls only)* |
| `new MockRepository(MockBehavior.Strict)` | `new MockRepository(MockBehavior.Strict)` |
| `Mock.Of<ICalculator>(c => c.Add(2, 3) == 5)` | `Mock.Of<ICalculator>(m => m.Add(2, 3).Returns(5))` |
| `repo.OneOf<ICalculator>(c => c.Add(2, 3) == 5)` | `repo.Of<ICalculator>(m => m.Add(2, 3).Returns(5))` |

The code fix and CLI recognize [async result paths](setups.md#set-up-an-async-result)
on `Task<T>` and `ValueTask<T>`. A verification ending at `.Result` counts
calls to the async member. Keep `.Result` to verify a member on the returned
mock. For a mockable result, supply an explicit instance with `.Returns(instance)`.

In an ordinary method call, Moq 4's `It.IsAny<T>()` supplies `default(T)`.
For example, use `client.SendAsync(request, default(CancellationToken))`.
The migration tool leaves **MOQ100** for review if the replacement changes
the selected overload.

Like Moq 4's `SetupSequence`, [sequential setups](setups.md#chain-sequential-responses)
return the member's default after the last step, including `null` for a task.
For a one-step sequence the tool ends the chain with `.Then()` because a
standalone `Returns` or `Throws` applies to every call. When migrating by hand,
use `ReturnsMany(value)` for a single value.

If `MOQ100` remains on a sequence, check whether the test adds steps through
a stored builder or assigns an `out` argument. For async members, check when
the exception should occur. Moq 4's `Throws` can fail synchronously, while
Moq 5's `Throws` returns a faulted task. Use `Returns(() => throw error)` for
a synchronous failure.

For [overridable protected members](generation.md#mock-protected-members)
on .NET 10 or later with C# 14 or later, replace a string-based
`Protected().Setup<string>("Load", 7)` with `mock.Load(7)` and verify with
`mock.Verify.Load(7).Once()`. `dnx dotnet-moq migrate` rewrites `Protected()`
and `ItExpr` calls automatically on .NET 10+ targets and removes unused
`using Moq.Protected;` directives. On earlier targets, expose the member
through a test subclass or interface instead.

See [event handles](members.md#events) for nullable handlers and qualified events,
and [creating mocks](creating.md#configure-a-mock-inline) for inline configuration
actions and repository defaults. For [internal members](generation.md#mock-internal-members),
compile-time mocks can use direct project references to access internals by default.

Translate simple predicates into configuration actions as shown above. Review
arbitrary LINQ to Mocks queries individually using the
[migration coverage matrix](https://github.com/devlooped/moq/blob/main/docs/setup-migration.md).

## Lambda setups in Moq 5

For older C# projects, import `using static Moq.Syntax;` and invoke a member
on the actual object inside the setup lambda. Use `Any<T>()` with these
lambdas. For predicates that need the closed parameter type, use
[`AnyWithType<T>(predicate)`](setups.md#match-generic-type-arguments). Keep `Arg.Any()`
and `Arg<T>.Any` for typed setups.

```csharp
var calc = new Mock<ICalculator>();
Setup(() => calc.Object.Add(2, Any<int>())).Returns(42);
Assert.Equal(42, calc.Object.Add(2, 7));
Verify.Called(() => calc.Object.Add(2, 7), times: 1);
```

Queue matchers return the language default while the lambda runs. In
`Add(0, Any<int>())` either argument could have produced zero. Use the typed
setup shown above to make the position explicit. An unmatched queued matcher
can also cause `UnusedMatcherException`, for example when a numeric conversion
changes the parameter type. See [diagnostics](diagnostics.md).
