# moq

[![Version](https://img.shields.io/endpoint?url=https://shields.kzu.io/vpre/Moq/main&label=nuget.ci&color=brightgreen)](https://pkg.kzu.io/index.json)
[![Status](https://github.com/moq/moq/workflows/build/badge.svg?branch=main)](https://github.com/moq/moq/actions?query=branch%3Amain+workflow%3Abuild+)
[![License](https://img.shields.io/github/license/moq/moq.svg)](https://github.com/moq/moq/blob/master/LICENSE)
[![Discord Chat](https://img.shields.io/badge/chat-on%20discord-7289DA.svg)](https://discord.gg/8PtpGdu)
[![GitHub](https://img.shields.io/badge/-source-181717.svg?logo=GitHub)](https://github.com/moq/moq)


> [!IMPORTANT]
> This branch now contains the *upcoming* version of Moq (v5).
> Source and license for the current stable Moq v4.x are at the [v4 branch](https://github.com/devlooped/moq/tree/v4)

CI package feed: https://pkg.kzu.app/index.json

Read the [Moq 5 guide](https://www.devlooped.com/moq/guide/) or browse the [API reference](https://www.devlooped.com/moq/api/).

<!-- #content -->
The most popular and friendly mocking framework for .NET

## Usage

```csharp
using Moq;
using static Moq.Syntax;

var calc = new Mock<ICalculator>();       // or Mock.Get(Mock.Of<ICalculator>())

// Typed setups are generated for every mocked type's members (C# 14+).
calc.Add(Arg<int>.Any, Arg<int>.Any).Returns((x, y) => x + y);
calc.Add(2, 3).Returns(5);
calc.Add(0, x => x > 0).Returns(42);
calc.Mode = CalculatorMode.Scientific;
calc.TurnOn().Throws(new InvalidOperationException());
calc.TurnedOn.Raise();

// Navigate directly through an intermediate mock.
calc.Memory.Recall().Returns(42);

// ref/out parameters: typed setups receive them in the handler...
Arg<int> x = Arg<int>.Any, y = Arg<int>.Any;
calc.TryAdd(ref x, ref y, out _).Returns((ref a, ref b, out sum) => { sum = a + b; return true; });
// ...or use a custom delegate, which a code fix generates for you from SetupRef(parser.Object.TryParse).
SetupRef<TryParse>(parser.Object.TryParse).Returns((string input, out DateTimeOffset date) => DateTimeOffset.TryParse(input, out date));

// Verification
_ = calc.Object.Add(2, 3);
_ = calc.Object.Add(0, 7);
calc.Verify.Add(0, x => x > 0).Once();
calc.Verify.TurnOn().Never();
Verify.Called(() => calc.Object.Add(2, 3), times: 1);

// Additional interfaces
var disposable = new Mock<ICalculator, IDisposable>().As<IDisposable>();
```

For C# 14 and later, follow a member on the mock to configure the child it returns.
A terminal setup such as `calc.Memory.Get().Returns(memory)` keeps the supplied value.
Assigning a constant to a supported setup property configures its getter, even when
the contract only exposes a getter. Use `.Get().Returns(value)` for other conversions.
Use `.Set(value)` to configure a setter. Assigning through `.Object` invokes it.

For a member hidden by a fluent operation, call it as a static extension on its
declaring type. For example, `IChild.Once(parent.Child).Returns(1)` configures the
method `Once()` on `IChild`, and `IChild.Once(parent.Verify.Child).Once()` verifies
it. These static extensions are generated only for colliding members. A lambda, a
collection expression or a value requiring another user-defined conversion can be
passed to `Get().Returns(...)`. Use an explicitly typed constructor for a constant.
Target-typed `new()` would construct the setup wrapper.

Start verification at the root and finish with `.Once()`, `.Never()`, `.Exactly(n)`,
`.AtLeastOnce()`, `.AtMostOnce()`, `.AtLeast(n)`, `.AtMost(n)`, `.Between(min, max)` or
`.Occurs(times)`. A path follows the children returned by recorded calls. A shared child
counts once per step, and a missing path has zero calls. See [setup migration coverage](docs/setup-migration.md)
for earlier language versions and scenarios that still use syntax setups.
See [event handles](docs/guide/members.md#events) for verifying subscriptions,
[argument matching](docs/guide/setups.md#match-inputs) for collections and
generic type arguments, and [creating mocks](docs/guide/creating.md) for inline
configuration and repositories.

`Mock<T>` and `Mock.Of<T>` are compiled into your test project as source, so you can customize 
how every mock is created with a partial class:

```csharp
namespace Moq;

partial class Mock<T>
{
    partial void OnCreated() => this.Sdk.Name = typeof(T).Name;
}
```

Mocks are generated at compile-time in C# projects, and created without reflection. The generated 
code is cached in `.vs/moq-cache` at the repository root, so builds and projects reuse the mocks 
of types that did not change (`EnableStuntsCache=false` turns that off). Visual Basic projects, and 
C# projects that want run-time mocks instead, install the `Moq.DynamicProxy` package.
See [proxy generation](docs/guide/generation.md) for `[assembly: Mock<T>]`
registrations, internal project references and protected members.

Use `mock.Sdk` for recorded invocations, setups, state and behaviors.
See [Inspect a mock](docs/guide/generation.md#inspect-a-mock).
<!-- #content -->

## Benchmarks

Explore the [interactive benchmark charts](https://www.devlooped.com/moq/guide/benchmarks/) or [run the comparison locally](benchmarks/readme.md). The benchmark compares Moq 5 with Moq 4, TUnit.Mocks, NSubstitute and FakeItEasy across cold rebuilds, incremental builds with and without a test edit, runtime and managed allocations.

## Building the documentation

Install [Lunet](https://lunet.io) 1.2.1 or later with `dotnet tool install -g lunet`. From the repository root, run `pwsh docs/build.ps1` to generate the site and API reference in `docs/.lunet/build/www`, or `pwsh docs/build.ps1 -Serve` to preview changes locally.

## Testing built packages locally

You can either build from command line or explicitly Pack (from the context menu) the *Moq.Package* project.

Packages are generated in the `bin` folder in the repository root. To test these packages you can just add a package source 
pointing to it. You can also just place a `NuGet.Config` like the following anywhere above the directory with the 
test solution(s):

```xml
<configuration>
	<packageSources>
		<add key="moq" value="[cloned repo dir]\bin" />
  </packageSources>
</configuration>
```

You can also set `RestoreSources` in the project or in `Directory.Build.props` for a folder hierarchy.

```xml
<Project>
  <PropertyGroup>
    <RestoreSources>https://api.nuget.org/v3/index.json;$(RestoreSources)</RestoreSources>
    <RestoreSources Condition="Exists('[cloned repo dir]\bin')">[cloned repo dir]\bin;$(RestoreSources)</RestoreSources>
  </PropertyGroup>
</Project>
```

Local builds default to [`42.42.42`](src/Directory.Build.props#L124). Packing clears the local NuGet
cache for the package so the next restore can unpack the new build.

### Checking generated mock registrations

Even after a fresh restore, the compiler server can reuse a previous generator when local builds
share the same assembly version. To check the newly packed generator, restore the package in the
consumer, then run these PowerShell commands from the consumer project directory. Replace
`net10.0` with the framework you want to test.

```powershell
$generated = Join-Path $PWD "obj/moq-check-$([guid]::NewGuid())"
dotnet build -f net10.0 --no-restore --no-incremental -p:UseSharedCompilation=false `
    -p:EmitCompilerGeneratedFiles=true "-p:CompilerGeneratedFilesOutputPath=$generated"
Get-ChildItem $generated -Recurse -Filter '*Registrations*Moq*.cs' |
    Select-String -Pattern '\.Register[<(]'
```

`UseSharedCompilation=false` runs the compiler in a separate process for this build. The fresh
output directory keeps earlier registrations out of the results. For example, if `m` is a
`Mock<IParent>` and the setup is `IChild.Get(m.Child, default(string)).Returns(7)`, look for both
`IParent` and `IChild`. A verification-only path needs no child proxy.

<!-- include https://github.com/devlooped/sponsors/raw/main/footer.md -->
# Sponsors 

<!-- sponsors.md -->
[![Clarius Org](https://avatars.githubusercontent.com/u/71888636?v=4&s=39 "Clarius Org")](https://github.com/clarius)
[![MFB Technologies, Inc.](https://avatars.githubusercontent.com/u/87181630?v=4&s=39 "MFB Technologies, Inc.")](https://github.com/MFB-Technologies-Inc)
[![SandRock](https://avatars.githubusercontent.com/u/321868?u=99e50a714276c43ae820632f1da88cb71632ec97&v=4&s=39 "SandRock")](https://github.com/sandrock)
[![DRIVE.NET, Inc.](https://avatars.githubusercontent.com/u/15047123?v=4&s=39 "DRIVE.NET, Inc.")](https://github.com/drivenet)
[![Keith Pickford](https://avatars.githubusercontent.com/u/16598898?u=64416b80caf7092a885f60bb31612270bffc9598&v=4&s=39 "Keith Pickford")](https://github.com/Keflon)
[![Thomas Bolon](https://avatars.githubusercontent.com/u/127185?u=7f50babfc888675e37feb80851a4e9708f573386&v=4&s=39 "Thomas Bolon")](https://github.com/tbolon)
[![Jacob Foshee](https://avatars.githubusercontent.com/u/480334?v=4&s=39 "Jacob Foshee")](https://github.com/jfoshee)
[![](https://avatars.githubusercontent.com/u/33566379?u=bf62e2b46435a267fa246a64537870fd2449410f&v=4&s=39 "")](https://github.com/Mrxx99)
[![Eric Johnson](https://avatars.githubusercontent.com/u/26369281?u=41b560c2bc493149b32d384b960e0948c78767ab&v=4&s=39 "Eric Johnson")](https://github.com/eajhnsn1)
[![Jonathan ](https://avatars.githubusercontent.com/u/5510103?u=98dcfbef3f32de629d30f1f418a095bf09e14891&v=4&s=39 "Jonathan ")](https://github.com/Jonathan-Hickey)
[![Ken Bonny](https://avatars.githubusercontent.com/u/6417376?u=569af445b6f387917029ffb5129e9cf9f6f68421&v=4&s=39 "Ken Bonny")](https://github.com/KenBonny)
[![Simon Cropp](https://avatars.githubusercontent.com/u/122666?v=4&s=39 "Simon Cropp")](https://github.com/SimonCropp)
[![agileworks-eu](https://avatars.githubusercontent.com/u/5989304?v=4&s=39 "agileworks-eu")](https://github.com/agileworks-eu)
[![Zheyu Shen](https://avatars.githubusercontent.com/u/4067473?v=4&s=39 "Zheyu Shen")](https://github.com/arsdragonfly)
[![ChilliCream](https://avatars.githubusercontent.com/u/16239022?v=4&s=39 "ChilliCream")](https://github.com/ChilliCream)
[![4OTC](https://avatars.githubusercontent.com/u/68428092?v=4&s=39 "4OTC")](https://github.com/4OTC)
[![domischell](https://avatars.githubusercontent.com/u/66068846?u=0a5c5e2e7d90f15ea657bc660f175605935c5bea&v=4&s=39 "domischell")](https://github.com/DominicSchell)
[![Adrian Alonso](https://avatars.githubusercontent.com/u/2027083?u=129cf516d99f5cb2fd0f4a0787a069f3446b7522&v=4&s=39 "Adrian Alonso")](https://github.com/adalon)
[![torutek](https://avatars.githubusercontent.com/u/33917059?v=4&s=39 "torutek")](https://github.com/torutek)
[![Ryan McCaffery](https://avatars.githubusercontent.com/u/16667079?u=c0daa64bb5c1b572130e05ae2b6f609ecc912d4d&v=4&s=39 "Ryan McCaffery")](https://github.com/mccaffers)
[![Seika Logiciel](https://avatars.githubusercontent.com/u/2564602?v=4&s=39 "Seika Logiciel")](https://github.com/SeikaLogiciel)
[![Andrew Grant](https://avatars.githubusercontent.com/devlooped-user?s=39 "Andrew Grant")](https://github.com/wizardness)
[![eska-gmbh](https://avatars.githubusercontent.com/devlooped-team?s=39 "eska-gmbh")](https://github.com/eska-gmbh)
[![Geodata AS](https://avatars.githubusercontent.com/u/5946299?v=4&s=39 "Geodata AS")](https://github.com/geodata-no)
[![Schüco](https://avatars.githubusercontent.com/u/125355474?v=4&s=39 "Schüco")](https://github.com/schueco)
[![Vertica Open Source Fund](https://avatars.githubusercontent.com/u/359072813?v=4&s=39 "Vertica Open Source Fund")](https://github.com/Vertica-Open-Source-Fund)
[![codefortynine](https://avatars.githubusercontent.com/devlooped-team?s=39 "codefortynine")](https://github.com/codefortynine)


<!-- sponsors.md -->
[![Sponsor this project](https://avatars.githubusercontent.com/devlooped-sponsor?s=118 "Sponsor this project")](https://github.com/sponsors/devlooped)

[Learn more about GitHub Sponsors](https://github.com/sponsors)

<!-- https://github.com/devlooped/sponsors/raw/main/footer.md -->
