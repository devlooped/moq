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

If a type is discovered only at run time through reflection, a generic test
helper, or a cross-assembly factory, register it with `[assembly: Mock<T>]`.
You can specify up to 16 additional interfaces.

```csharp
using System;
using Moq;

[assembly: Mock<IClock>]
[assembly: Mock<ICalculator, IDisposable>]
```

The assembly attribute requests both the compile-time proxy and its typed setup
extensions. The Stunts `[assembly: Stunt<T>]` attribute requests a stunt and
does not register a Moq mock.

Moq caches generated proxies in `.vs/moq-cache` at the repository root.
To diagnose a generation problem, rebuild with
`dotnet build -t:Rebuild -p:EnableStuntsCache=false`.

Install `Moq.DynamicProxy` from the same feed and version as `Moq` for
run-time proxy creation. This package brings in Moq and disables compile-time
proxy generation by default. Disabling `EnableCompileTimeMocks` on its own
leaves the project without a factory.

## Mock internal members

In a C# project using compile-time mocks, Stunts exposes the internals of
direct project references by default. The referenced project needs no
`InternalsVisibleTo` declaration. Suppose it defines the following class.

```csharp
internal class Calculator
{
    internal virtual int Double(int value) => value * 2;
    public int Calculate(int value) => Double(value) + 2;
}
```

Use the same typed syntax to set up and verify the internal method as you
would for a public method.

```csharp
var calculator = new Mock<Calculator>();
calculator.Double(7).Returns(40);

Assert.Equal(42, calculator.Object.Calculate(7));
calculator.Verify.Double(7).Once();
```

Stunts gives the compiler a copy of the reference that grants friend access
to the whole test assembly, including handwritten code. The original library
is used at run time and for Native AOT publishing. Build the referenced project
first if the IDE has not yet picked up its internal members.

To turn off automatic access, set `StuntsProjectInternals` to `false` in the
test project. To keep access to selected references, add one
`StuntsAccessInternals` item per assembly using its simple name.

```xml
<PropertyGroup>
  <StuntsProjectInternals>false</StuntsProjectInternals>
</PropertyGroup>
<ItemGroup>
  <StuntsAccessInternals Include="MyApp.Core" />
</ItemGroup>
```

Package and transitive references require explicit selection. The compiler
reference must contain the internal members. Existing `InternalsVisibleTo`
grants still apply. Class members must be overridable. Run-time proxies do
not enable automatic access to internals.

## Mock protected members

With C# 14 or later targeting .NET 10 or later, both proxy engines let you
set up and verify protected members through the typed mock. For example,
a catalog can expose a public entry point and delegate the lookup to a
protected method.

```csharp
public abstract class Catalog
{
    public string Find(int id) => Load(id);
    protected abstract string Load(int id);
}
```

```csharp
var mock = new Mock<Catalog>();
mock.Load(Arg<int>.Any).Returns("sample");
Assert.Empty(mock.Sdk.Invocations);

Assert.Equal("sample", mock.Object.Find(7));
mock.Verify.Load(7).Once();
Assert.Single(mock.Sdk.Invocations);
```

The class keeps its original visibility rules. Calling `mock.Object.Load(7)`
from the test still fails to compile.

The generator includes inherited and declared `protected` and
`protected internal` members that the proxy can override. It must be able to
name the declaring type, parameter and result types, and generic constraints.
A `private protected` member also requires internal access for the proxy
assembly. Properties and indexers need an eligible getter. Use `.Set(...)`
for an eligible setter. Private and init-only setters are excluded.
Use the usual event handle to raise a protected event.

If a property or indexer overrides just one accessor, you can still set up
and verify the inherited accessor when the proxy can override it.
For example, a getter-only override can keep the base property's protected
setter available through `.Set(...)`.

On earlier targets, typed setups require direct access from the test assembly.
For example, a public getter with a protected setter exposes only the getter.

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
