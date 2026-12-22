---
title: Getting started
---

# Getting started

This guide covers **Moq 5 preview**. For the stable Moq 4 release, see the
[Moq 4 quickstart](https://github.com/devlooped/moq/wiki/Quickstart).

## Install the preview

Start with an xUnit test project using C# 14 or later, for example a .NET 10 project.
Keep NuGet.org enabled for dependencies. Add the CI feed and the Moq package to the
test project's `.csproj` inside `<Project>`.

```xml
<PropertyGroup>
  <RestoreAdditionalProjectSources>https://pkg.kzu.app/index.json</RestoreAdditionalProjectSources>
</PropertyGroup>
<ItemGroup>
  <PackageReference Include="Moq" Version="42.42.*-main" />
</ItemGroup>
```

The floating version selects builds from `main`. Pin the resolved version to keep
builds reproducible. If you manage versions centrally, put the version in
`Directory.Packages.props`. For Visual Basic or an older C# compiler see
[proxy options](generation.md).

## Test a dependency

Suppose a checkout asks a calculator to add the price and shipping charge. This
test isolates the checkout's choice of arguments. Returning a distinctive value
also checks that the checkout passes the result back to its caller.

```csharp
using Moq;
using Xunit;

public interface ICalculator
{
    int Add(int x, int y);
}

public class Checkout(ICalculator calculator)
{
    public int Total(int price) => calculator.Add(price, 3);
}

public class CheckoutTests
{
    [Fact]
    public void AddsShippingOnce()
    {
        var calc = new Mock<ICalculator>();
        calc.Add(20, 3).Returns(99);

        var checkout = new Checkout(calc.Object);

        Assert.Equal(99, checkout.Total(20));
        calc.Verify.Add(20, 3).Once();
    }
}
```

Run `dotnet test`. Try changing the shipping charge to 4. The setup no longer
matches, so the loose mock returns zero and the equality assertion fails.

## Three ways to use a mock

| Expression | What happens |
| --- | --- |
| `calc.Add(20, 3)` | Describes a call. Finish with `.Returns(99)` to set its result. |
| `calc.Object.Add(20, 3)` | Calls the dependency and records the invocation. |
| `calc.Verify.Add(20, 3).Once()` | Checks the recorded calls and fails if the count differs from one. |

The examples that follow use independent tests and extend the calculator contract as needed.
See the [full sample interface](https://github.com/devlooped/moq/blob/main/src/Sample/ICalculator.cs)
or continue to [creating mocks](creating.md).
