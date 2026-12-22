---
title: Home
layout: simple
og_type: website
---

<section class="moq-hero">
  <div>
    <p class="moq-eyebrow">Moq 5 preview &nbsp; / &nbsp; .NET</p>
    <h1>Mock a dependency. <br><span>Verify the call.</span></h1>
    <p class="lead">Write setups that look like the methods you test. Moq generates the proxy and typed C# members when you build.</p>
    <div class="d-flex flex-wrap gap-2">
      <a class="btn btn-primary btn-lg" href="{{site.basepath}}/guide/">Get started <i class="bi bi-arrow-right" aria-hidden="true"></i></a>
      <a class="btn btn-outline-secondary btn-lg" href="{{site.basepath}}/api/">API reference</a>
    </div>
    <p class="mt-4 mb-0 small">Using the stable release? Visit the <a href="https://github.com/devlooped/moq/tree/v4">Moq 4 branch</a>.</p>
  </div>
  <div class="moq-editor">
    <div class="moq-file"><img src="{{site.basepath}}/img/moq.svg" alt="" width="46" height="46"> CalculatorTests.cs <span>C# 14</span></div>

```csharp
var calc = new Mock<ICalculator>();

// Arrange
calc.Add(2, 3).Returns(5);

// Act
int sum = calc.Object.Add(2, 3);

// Assert
Assert.Equal(5, sum);
calc.Verify.Add(2, 3).Once();
```

  </div>
</section>

## What would you like to test?

<div class="moq-examples">
  <div class="nav nav-tabs" role="tablist" aria-label="Setup examples">
    <button class="nav-link active" data-bs-toggle="tab" data-bs-target="#match" id="match-tab" role="tab" aria-controls="match" aria-selected="true">Arguments</button>
    <button class="nav-link" data-bs-toggle="tab" data-bs-target="#child" id="child-tab" role="tab" aria-controls="child" aria-selected="false">Nested calls</button>
    <button class="nav-link" data-bs-toggle="tab" data-bs-target="#error" id="error-tab" role="tab" aria-controls="error" aria-selected="false">Exceptions</button>
  </div>
  <div class="tab-content">
    <div class="tab-pane active" id="match" role="tabpanel" aria-labelledby="match-tab" tabindex="0">

```csharp
var calc = new Mock<ICalculator>();
calc.Add(0, x => x > 0).Returns(42);

Assert.Equal(42, calc.Object.Add(0, 7));
calc.Verify.Add(0, Arg<int>.Any).Once();
```

[Match a range, reuse a predicate or compute a return value](./guide/setups.md)

</div>
    <div class="tab-pane" id="child" role="tabpanel" aria-labelledby="child-tab" tabindex="0">

```csharp
var calc = new Mock<ICalculator>();
calc.Memory.Recall().Returns(42);

Assert.Equal(42, calc.Object.Memory.Recall());
calc.Verify.Memory.Recall().Once();
```

[Configure a getter, a setter or the object a property returns](./guide/members.md)

</div>
    <div class="tab-pane" id="error" role="tabpanel" aria-labelledby="error-tab" tabindex="0">

```csharp
var calc = new Mock<ICalculator>();
calc.TurnOn().Throws(new InvalidOperationException());

Assert.Throws<InvalidOperationException>(() => calc.Object.TurnOn());
calc.Verify.Add(Arg<int>.Any, Arg<int>.Any).Never();
```

[Check which calls happened after a failure](./guide/verification.md)

</div>
  </div>
</div>

<div class="moq-links">
  <a href="{{site.basepath}}/guide/migration/"><i class="bi bi-arrow-left-right" aria-hidden="true"></i><strong>Moving from Moq 4</strong>Translate a test from expression trees to generated members.</a>
  <a href="{{site.basepath}}/guide/generation/"><i class="bi bi-cpu" aria-hidden="true"></i><strong>Behind the proxy</strong>Choose a proxy, inspect calls and customize mock creation.</a>
  <a href="{{site.basepath}}/guide/benchmarks/"><i class="bi bi-bar-chart" aria-hidden="true"></i><strong>Compare five libraries</strong>Explore build time, runtime and allocations for 4,000 mocks.</a>
</div>
