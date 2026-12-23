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
`new Mock<IClock>()` or `Mock.Of<IClock>()` visible to the generator.
A type discovered only at run time may have no registered mock. The Stunts
assembly registration attribute requests a stunt, which cannot substitute
for a Moq registration.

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

Use `Setups` to inspect configured behavior pipelines, `Behaviors` for the
ordered behaviors that process invocations and `State` for per-mock data.
Reading the SDK can initialize the full pipeline on a compiled interface mock.
Keep setup capture first and preserve recording if the test uses verification.

## Customize creation

Moq ships `Mock` and `Mock<T>` as source. Add a partial class in the test
project to apply a policy to newly constructed wrappers.

```csharp
namespace Moq;

partial class Mock<T>
{
    partial void OnCreated() => Behavior = MockBehavior.Strict;
}
```

This overrides the behavior even if the caller requested a loose mock.
`Mock.Get` wraps an existing instance and skips the hook.

The [API reference](/api/) covers the compiled `Moq` and
`Moq.Sdk` assemblies. See [creating mocks](creating.md) for the source files
and [setups](setups.md) for members generated specifically for your contracts.
