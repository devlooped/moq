---
title: Extensions
---

# Extensions

The optional **`Moq.Extensions`** package provides higher-level mocking patterns
built on top of `Moq` and `Moq.Sdk`.

## Install

Add `Moq.Extensions` from the same feed and version as `Moq`:

```xml
<ItemGroup>
  <PackageReference Include="Moq.Extensions" Version="42.42.*-main" />
</ItemGroup>
```

`Moq.Extensions` depends on `Moq` and exposes its extension methods in the `Moq`
namespace, so no extra `using` directive is needed.

## State-machine mocking

Use state-machine extensions when a mocked dependency behaves differently
depending on its current state and transitions between states as methods succeed.

- `mock.SetState(state)` / `mock.GetState()` — set or inspect the current state (`null` clears it).
- `mock.InState(state, m => ...)` — scope all setups registered inside the callback to `state`.
- `setup.WhenState(state)` — scope a single setup to `state`.
- `setup.TransitionsTo(state)` — move the mock to `state` after the call succeeds (a throwing call does not transition).

```csharp
var conn = new Mock<IConnection>();
conn.SetState("Disconnected");

conn.InState("Disconnected", m =>
{
    m.Status().Returns("offline");
    m.Connect().Returns(true).TransitionsTo("Connected");
});

conn.InState("Connected", m =>
{
    m.Status().Returns("online");
    m.Connect().Returns(false);
    m.Disconnect().Returns(true).TransitionsTo("Disconnected");
});

conn.Send(Arg.Any()).WhenState("Connected").Returns(true);

Assert.Equal("offline", conn.Object.Status());
Assert.False(conn.Object.Send("ping"));

Assert.True(conn.Object.Connect());
Assert.Equal("Connected", conn.GetState());
Assert.Equal("online", conn.Object.Status());
Assert.True(conn.Object.Send("ping"));

Assert.True(conn.Object.Disconnect());
Assert.Equal("Disconnected", conn.GetState());
```

`TransitionsTo(...)` composes with `.Then()` chains, so individual sequence
steps can transition to different states.

State-machine state is stored as custom mock state, so `mock.Reset(Reset.State)`
and `mock.Reset(Reset.All)` clear it while `mock.Reset(Reset.Calls)` preserves it.
