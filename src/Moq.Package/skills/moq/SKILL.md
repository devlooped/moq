---
name: moq
description: Migrate C# tests from Moq 4 to Moq 5 when MOQ100 appears and review patterns that require manual changes.
---

# Migrate Moq 4 tests

**MOQ100** marks a Moq 4 API that is obsolete in Moq 5. It covers expression
setups and verification, matchers, counts, sequences, events, configuration,
invocations, predicate factories, constructor expressions and protected mocks.
The compatibility members exist for the compiler and throw when invoked.

1. Start with a clean working tree or save existing changes. Update the `Moq`
   package reference to Moq 5 (removing Moq 4-only companion packages such as
   `Moq.Sequences`), ensure C# 14 or later (`<LangVersion>latest</LangVersion>`
   or `14`), and run `dotnet restore` so Roslyn can resolve the Moq symbols.
2. From the repository root run `dnx dotnet-moq migrate` for all solutions
   (`.sln`/`.slnx`), or `dnx dotnet-moq migrate <solution.sln|slnx>` for one.
   A project or directory also works. Add `--dry-run --verbose` for a preview.
   Alternatively install with `dotnet tool install -g dotnet-moq && dotnet moq`.
3. Review the diff and remaining diagnostics, then build and run the tests.
   A successful rewrite alone cannot verify behavior.

## Review remaining calls

- **Generic mock helpers (`NotSupportedException`)**: Compile-time mock
  generation discovers concrete types from `new Mock<T>()` and `Mock.Of<T>()`.
  If a generic helper method creates `new Mock<T>()`, annotate the helper with
  `[MockGenerator]` (or register concrete types with `[assembly: Mock<T>]`).
- **Collection and array arguments**: Non-string collections and arrays match
  by element sequence equality by default (as in Moq 4). Use `Arg.IsSameAs(arr)`
  when you specifically need reference equality.
- **Accessibility (`CS0050`–`CS0053`)**: `Mock<T>` is source-shipped as an
  `internal` partial class in Moq 5. Change public or protected test helper
  properties, fields, parameters, or return types from `Mock<T>` to `IMock<T>`
  (or make the helper class `internal`).
- **`ref struct` / `Span<T>` contracts (`MOQ003`)**: Mocking types such as
  `Stream` that declare virtual `Span<T>`/`ReadOnlySpan<T>` members requires
  `<AllowUnsafeBlocks>true</AllowUnsafeBlocks>` in the test project.
- **Direct `Castle.Core`**: Moq 5 no longer brings `Castle.Core` transitively;
  add a direct reference if tests use Castle APIs.

- Use `mock.Read(Arg<int>.Any).Returns(42)` and
  `mock.Verify.Read(1).Once()`. For dynamic call counts, pass `Moq.Sdk.Times`
  to `.Occurs(times)`. Prefer `Arg<T>.Is(predicate)` in typed setups.
  For a property use `mock.Mode = 3` or `mock.Mode.Get().Returns(factory)`.
  Use `mock.Mode.Set(value)` for a setter. The default property behavior
  remembers values. Use `mock.Sdk.Invocations` for recorded calls.
- Replace `ReturnsAsync` and `ThrowsAsync` with `Returns` and `Throws`.
  Only `Task<T>` and `ValueTask<T>` support typed result paths. Use
  `mock.CountAsync().Result = 42` or `mock.CountAsync().Returns(42)`.
  Keep `.Result` in chains such as `mock.GetAsync(1).Result.Name = "Alice"`
  and `mock.Verify.GetAsync(1).Result.Save().Once()`. Supply a mockable
  result explicitly with `.Returns(customer)`.
  Preserve deliberate delays in an async handler. Use `Then()` or `ReturnsMany`
  for sequences, including `ReturnsMany(value)` for a single value. Exhausted
  sequences return the member's default, including null tasks.
  `.Then().Throws<TException>()` consumes one step. To throw on every extra
  call, put `.Throws<TException>()` directly after the last sequence value.
  Use `Verify.InOrder` for order assertions.
- On .NET 10 or later with C# 14 or later, overridable protected class members
  support typed setups and verification directly (`mock.SendAsync(...)`,
  `mock.Verify.SendAsync(...).Once()`), so `dotnet-moq migrate` rewrites
  `Protected()` / `ItExpr` calls and removes `using Moq.Protected;`. On earlier
  targets (or for dynamic names / `Protected().As<T>()`), replace `Protected()`
  and `ItExpr` with a test subclass or an extracted interface.
- For open-generic setups such as `ILogger.Log<TState>`, use `AnyType`,
  `Subtype<T>`, or `AnyValueType` with `Arg<AnyType>.IsWithType((v, t) => ...)` and
  `Arg<Func<AnyType, Exception?, string>>.Any`.
- Declare extra interfaces up front with `new Mock<T, TInterface>()`.
  `As<TInterface>()` selects a view of an existing interface. Replace dynamic
  AutoMocker creation with explicit, closed mocks and inject their objects.
- On `MockRepository`, replace `Create<T>(...)` with `Of<T>(...)` and
  `repo.Verify()` with `repo.VerifyAll()` (or `Verify.Called(m)` per mock).
- Raise events with `mock.Changed.Raise(args)`. Verify subscriptions with
  `mock.Verify.Changed.Add().Once()` / `.Remove().Once()`, or
  hook them with `OnSubscribe<THandler>` / `OnUnsubscribe<THandler>`.
- Review defaults, capture, ref/out callbacks, and custom verification messages.
  Use `Arg.Capture<T>()` for captured values. Use `mock.Reset(Reset.All)`
  for a full reset. Parameterless reset clears calls only.
