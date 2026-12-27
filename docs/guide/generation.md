---
title: Proxies and the SDK
---

# Proxies and the SDK

## Choose how to create proxies

| Project | Package | Setup style |
| --- | --- | --- |
| C# 14 or later | `Moq` | Typed members or lambdas |
| C# 9 through 13 | `Moq` | Lambdas |
| C# 8 | `Moq.DynamicProxy` | Lambdas |
| Visual Basic | `Moq.DynamicProxy` | Run-time mocks and the syntax API |

The main package uses [Stunts](https://www.devlooped.com/stunts/) to generate
proxy classes at compile time. A module initializer registers factories in
the consuming assembly. Keep a concrete creation site such as
`new Mock<IClock>()`, `IClock.Mock()`, or `Mock.Of<IClock>()` visible to the
generator.

For types discovered only at run time (for example via reflection, generic test
helpers, or cross-assembly factories), register them explicitly at the assembly
level with `[assembly: GenerateMock<T>]` (supporting up to 16 additional
interfaces):

```csharp
using Moq;

[assembly: GenerateMock<IClock>]
[assembly: GenerateMock<ICalculator, IDisposable>]
```

`GenerateMock<...>` emits both the compile-time proxy and its typed setup
extensions. The Stunts `[assembly: Stunt<T>]` attribute requests a stunt and
does not register a Moq mock.

Moq caches generated proxies in `.vs/moq-cache` at the repository root.
To diagnose a generation problem, rebuild with
`dotnet build -t:Rebuild -p:EnableStuntsCache=false`.

Install `Moq.DynamicProxy` from the same feed and version as `Moq` for
run-time proxy creation. This package brings in Moq and disables compile-time
proxy generation by default. Disabling `EnableCompileTimeMocks` on its own
leaves the project without a factory.

## Inspect a mock

The SDK exposes lower-level information through `mock.Sdk`. A typed setup
describes an expected call, so the invocation list stays empty until the
test or application calls the mock.

```csharp
var calc = new Mock<ICalculator>();
calc.Add(1, 2).Returns(3);
Assert.Empty(calc.Sdk.Invocations);

_ = calc.Object.Add(1, 2);
var call = Assert.Single(calc.Sdk.Invocations);
Assert.Equal(nameof(ICalculator.Add), call.MethodBase.Name);
```

For a structured overview of setup coverage and call matching, call
`mock.Sdk.GetDiagnostics()` (available directly with `using Moq;`):

```csharp
var calc = new Mock<ICalculator>();
calc.Add(1, 2).Returns(3);
calc.Add(4, 5).Returns(9);

_ = calc.Object.Add(1, 2);
_ = calc.Object.Add(9, 9); // unmatched

var diag = calc.Sdk.GetDiagnostics();
Assert.Equal(2, diag.TotalSetups);
Assert.Equal(1, diag.ExercisedSetups);
Assert.Single(diag.UnusedSetups);
Assert.Single(diag.UnmatchedCalls);
Assert.Equal(2, diag.UnverifiedCalls.Count);
```

`diag.ToString()` formats a multi-line summary of exercised/unused setups,
unmatched calls, and unverified calls.

Use `Setups` to inspect configured behavior pipelines, `Behaviors` for the
ordered behaviors that process invocations, and `State` for per-mock data.
Reading the SDK materializes the full pipeline on a slim mock (`MockSlim`),
preserving recorded call counts, verification state, and invocation order.
Keep setup capture first and preserve recording if the test uses verification.

## Customize creation

To change the default behavior for all parameterless mock factories without
overriding explicit `MockBehavior` arguments, set `Mock.DefaultBehavior`:

```csharp
Mock.DefaultBehavior = MockBehavior.Strict;
```

Moq also ships `Mock`, `Mock<T>`, and `MockRepository` as source. Add a partial
class in the test project to apply a custom policy to newly constructed
wrappers.

```csharp
namespace Moq;

partial class Mock<T>
{
    partial void OnCreated() => this.Sdk.Name = typeof(T).Name;
}
```

`Mock.Get` wraps an existing instance and skips `OnCreated()`.

The [API reference](/api/) covers the compiled `Moq`, `Moq.Sdk`, and
`Moq.Extensions` assemblies. See [creating mocks](creating.md) for the source
files, [setups](setups.md) for members generated specifically for your
contracts, and [extensions](extensions.md) for optional packages.
