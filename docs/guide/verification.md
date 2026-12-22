---
title: Verification
---

# Verification

Start at `mock.Verify`, describe the call using the same arguments as a setup,
then finish with a count. Verification reads the call history. It does not
invoke the dependency again.

```csharp
var calc = new Mock<ICalculator>();
calc.Object.Add(2, 3);
calc.Object.Add(2, 7);

calc.Verify.Add(2, 3).Once();
calc.Verify.Add(2, Arg<int>.Any).Exactly(2);
calc.Verify.Add(2, x => x > 5).AtLeastOnce();
calc.Verify.TurnOn().Never();
```

On a loose mock, even calls without a matching setup are recorded.
A failed count throws `VerifyException`. Leaving out the count on a typed
verification triggers [MOQ007](diagnostics.md).

## Verify a path

A path follows the objects actually returned by earlier calls. If two calls
returned the same child, Moq counts that child's history once per step.
Changing a setup later does not rewrite which child an earlier call returned.

```csharp
var calc = new Mock<ICalculator>();
calc.Memory.Recall().Returns(42);

calc.Verify.Memory.Recall().Never();
_ = calc.Object.Memory.Recall();
calc.Verify.Memory.Get().Once();
calc.Verify.Memory.Recall().Once();
```

A missing path counts as zero. Checking `Never()` creates no child.
If a custom pipeline has removed recording, verification fails because
there is no history available to check.

## Inspect individual calls

For a failure message or custom assertion, inspect `calc.Sdk.Invocations`.
It exposes the method and arguments for each recorded invocation.
Use [the SDK](generation.md) when the information you need goes beyond counts.
