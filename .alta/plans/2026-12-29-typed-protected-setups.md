---
title: Set up and verify protected members directly on typed mocks
status: done
created: 2026-12-29
summary: Expose overridable protected class members on typed mocks targeting .NET 10 or later. Use UnsafeAccessor for lazy capture and verify the result in a published Native AOT executable.
---

# Set up and verify protected members directly on typed mocks

On .NET 10 or later with C# 14 or later, a test can configure `mock.Load(7)` and verify `mock.Verify.Load(7).Once()` even when `Load` is protected. The application still calls the public entry point, and C# still rejects `mock.Object.Load(7)` outside the class hierarchy.

```csharp
public abstract class Catalog
{
    public string Find(int id) => Load(id);
    protected abstract string Load(int id);
}

public class CatalogTests
{
    [Fact]
    public void FindCallsLoad()
    {
        var mock = new Mock<Catalog>();
        mock.Load(Arg<int>.Any).Returns("sample");
        Assert.Empty(mock.Sdk.Invocations);

        Assert.Equal("sample", mock.Object.Find(7));
        mock.Verify.Load(7).Once();
        Assert.Single(mock.Sdk.Invocations);
    }
}
```

## What changes

### Discover the same members for setups and verification paths

Stunts already intercepts protected overrides. Both `MockSetupRenderer` and `ContractMemberTable.Build` in `MockChainDiscovery.cs` currently require access from the consumer assembly. Share a classification in `src/Moq.CodeAnalysis` that distinguishes direct access, protected access through the proxy, and unsupported members. Apply it separately to getters and setters.

Include inherited virtual, abstract and unsealed override members. Keep the current signature checks and require the generated code to be able to name the declaring type, parameter types, results and generic constraints. Skip inaccessible nested types, sealed overrides, nonvirtual members, private accessors and init-only setters. Keep the existing getter requirement for properties and indexers.

### Capture the proxy invocation lazily, including on Native AOT

Use the existing one-shot capture in `SetupFactory.Identify`. It needs a callable entry point before the pipeline can supply a `MethodBase`. Generate a private static `UnsafeAccessor` for each protected method or accessor on supported frameworks. The .NET 10 Native AOT compiler emits a virtual call for this case.[^dispatch] The first setup or verification can therefore reach the override even if the application has never called it.

```csharp
// Generated for Catalog.Load. Both capture paths use the same entry point.
[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Load")]
private static extern string CallLoad(Catalog target, int id);

// Inside the respective setup and verification methods
Action setup = () => CallLoad(mock.Object, idValue);
Action<Catalog> verify = target => CallLoad(target, idValue);
```

Stunts already caches the override's method metadata on first use in its inline dispatch path. `SetupScopeBehavior` captures the actual invocation and returns immediately. Reuse that first invocation for the requested setup or verification. Each later capture needs its own target, arguments and matchers. Share the generated accessor and any stateless delegate, never a captured invocation or a delegate bound to a mock. Rebinding from `MethodBase` would duplicate the caller we already have.

### Match the declaring type and target framework

Enable the new surface only when the consumer compilation targets .NET 10 or later and resolves `UnsafeAccessorAttribute`. Check the target references once per compilation, using the identity and major version of the assembly defining `System.Object` (`System.Runtime` in reference assemblies or `System.Private.CoreLib` in runtime-based tests). The SDK running the generator and the presence of the attribute alone cannot establish eligibility.

On earlier targets, keep the existing accessibility rules in both discovery and rendering. A public getter with a protected setter stays read-only on the typed receiver. Emit no reflection fallback. On supported targets, use the declaring type and metadata name of each method or accessor. Preserve the original signature, by-reference modifiers, generic parameter positions and constraints.[^generic]

Leave directly accessible calls unchanged. Preserve matcher overloads, lazy property handles, getter assignment, `.Set(...)`, indexers and qualified names for collisions. Protected events use the existing event handle and subscription behavior.

[^dispatch]: The [.NET 10 compiler's accessor emitter](https://github.com/dotnet/runtime/blob/release/10.0/src/coreclr/tools/Common/TypeSystem/IL/UnsafeAccessors.cs#L695) emits `callvirt` for instance methods.
[^generic]: Microsoft documents [generic signature requirements for UnsafeAccessorAttribute](https://learn.microsoft.com/en-us/dotnet/api/system.runtime.compilerservices.unsafeaccessorattribute?view=net-10.0#remarks).

## Steps

- [x] 1. Split expectations in `IncludesOnlyOverridableAccessibleClassMembers` in `MockSetupGeneratorTests.cs`. Expect `Protected()` and a writable `Value` on `net10.0` and retain the original assertions on `net48`. Cover mixed visibility, inaccessible signatures, inheritance and the same target boundary in `ChainDiscoveryTests.cs`.
- [x] 2. Add the shared eligibility check and use it for rendering and chain discovery. Preserve existing accessible members when names compete. Keep child proxy registration limited to observed setup navigation.
- [x] 3. In `MockSetupRenderer.cs`, emit the accessor for a protected abstract method and a throwing protected virtual method in `Compiled.Contracts`. Publish and run `Compiled.Aot` with first-use setup and verification before expanding coverage.
- [x] 4. Extend emission to qualified and `AnyArgs` methods, properties and indexers. Guard `src/Moq.Tests/ProtectedSetupTests.cs` with `#if NET10_0_OR_GREATER` and link it into `Compiled` and `Dynamic.Typed` like `RecursiveSurfaceTests.cs`.
- [x] 5. Replace the protected-member limitations in `docs/guide/generation.md`, `docs/guide/migration.md` and `docs/setup-migration.md` with a tested example and eligibility rules. Record the capture design in `AGENTS.md`.
- [x] 6. Move contract and accessor discovery into Stunts (`ffvq`). [PR #482](https://github.com/devlooped/stunts/pull/482) merged by rebase and shipped in the RC.8 GitHub release.
- [x] 7. [Stunts PR #483](https://github.com/devlooped/stunts/pull/483) fixed inherited accessors of partial property and indexer overrides (`3m8k`). The PR merged by rebase. All three NuGet packages for RC.9 identify the merged revision `cb68a9e`.
- [x] 8. Use Stunts for member discovery, effective accessors and closed generic metadata. Remove Moq's duplicate walks, proxy visibility checks and generic override fixup, then rerun the checks below.

## How it is verified

- [x] Run `dotnet build -m:1` and `dnx --yes retest -- --no-build`. Verify clean generated C# for overloads, generics, `ref`/`out`, optional arguments, `params`, name collisions, and both indexer forms. A separate negative test must reject direct protected access on `.Object`.
- [x] Run `dotnet test src/Acceptance/Acceptance.sln` against freshly built packages on Windows. On `net10.0`, exercise protected methods, mixed accessors, indexers and event subscriptions through public wrappers on both proxy engines. Confirm setup and verification leave history unchanged, skip callbacks and base code, and work on strict mocks. Keep the existing `net48` suite green.
- [x] Check a protected child path returns the configured child and verification follows recorded results. A verification-only path must create no child or proxy registration.
- [x] Run `dotnet publish src/Acceptance/Compiled.Aot -c Release -r win-x64` and launch the native executable. Require a zero exit code and no new trimming or dynamic-code warnings. Cover cold `.Never()`, setup before any real call, repeated use across two mocks, protected accessors, overloads and a closed generic call. Assert the captured and recorded `MethodBase` agree for each matched call and capture adds no history.
- [x] Inspect generator output for a shared static accessor on `net10.0` with no Moq-generated reflection lookup, runtime generic construction or delegate rebinding. Check that `net48` emits no protected helpers or additional child registrations. Test that the framework check rejects .NET 8 and 9 even with the attribute present.

## Implementation notes

- The solution built with zero warnings and errors. All 1,750 tests passed. The generator's reference check allows the Stunts.CodeAnalysis analyzer shipped with both engines.
- Both win-x64 Native AOT publishes passed with warnings treated as errors. The cold run had seven cache misses and the warm run had seven hits. Both executables exited 0. All 296 Windows acceptance cases passed across the two target frameworks.
- The generated Catalog setup and verification methods share eight static accessors. The inherited setter and indexer getter target CatalogState. The generated setup code contains no reflection or runtime generic construction.

- Moq uses `ProxyAssembly` for class member discovery, effective getters and setters, and recursive result checks. Moq retains signature visibility, framework gating, overload priority and typed capture.
- Moq's original discovery exposed hidden members and internals inaccessible to Castle. It also missed inherited accessors. Stunts RC.6 reported ST015 for the closed generic AOT test. The regression tests exercise these cases without suppressing diagnostics.
- Stunts now supplies closed method metadata, so the local Moq syntax fixup was removed. The verification run uses isolated compilers to avoid reusing analyzers from an earlier local package.

## Decisions

| Decision | Choice | Why |
| --- | --- | --- |
| Public API | Use the existing C# 14+ `IMock<T>` and `Verification<T>` receivers | Keeps completion, argument checking and normal fluent syntax. |
| Visibility | Include `protected` and `protected internal`. Require actual proxy assembly access for `private protected`. | A dynamic proxy lives in a different assembly from the test. |
| Target framework | .NET 10 or later for new protected members, using only `UnsafeAccessor`. | One dispatch mechanism keeps older targets unchanged. |
| Native AOT | Require the published compiled proxy to pass. Use the same accessor for dynamic proxies on .NET 10+ JIT runtimes. | Virtual dispatch reaches the actual proxy without a separate metadata lookup or warm-up call. |

## Risks

- A new overload can change binding for an existing public setup. Test mixed public and protected overloads, predicate forwarders and `Arg.AnyArgs()` before shipping.
- The pinned Stunts emitter closes generic method metadata itself. Exercise this in the published binary. If that path fails, isolate the Stunts issue before shipping. Do not hide diagnostics or fall back to invoking a base body.

## Out of scope

- A string-based `Protected()` API, surrogate interfaces, changes to syntax setups, and widening access on the mocked class.
