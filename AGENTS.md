# Moq design notes

## GitHub issues and pull requests

When submitting an issue or pull request, apply the existing repository labels that
describe it. Use `bug` for defects and fixes, `enhancement` for new features and
improvements, `docs` or `documentation` for documentation, and `dependencies` for
dependency updates. Add labels such as `performance` or `breaking change` when they
also apply. Check the [current labels](https://github.com/devlooped/moq/labels)
or run `gh label list --repo devlooped/moq --limit 100` before submitting.

## Website and package icon

The Lunet site lives in `docs/`. The [build instructions](readme.md#building-the-documentation)
cover local preview. The guide documents generated members and the `Mock` classes shipped
as source. Lunet builds the API reference from the Moq, Moq.Sdk and Moq.Extensions projects.
`docs/.lunet/layouts/_default.api-dotnet-member.sbn-md` adds a `Package` line (mapped from
`api.dotnet.packages` in `docs/config.scriban`, linking to NuGet) to the Definition section
of every API type and member page. Lunet (1.2.1 or later) lists the extension members of a type on its
page, and the layout adds those of its base types and interfaces. An extension of a specific
construction, such as `ISetup<TDelegate, Task<TResult>>`, or of a constrained type parameter is
only on the page of its own class. `docs/filter-api.ps1` excludes `[EditorBrowsable(Never)]`
types and members unless a hidden type contains at least one non-hidden public extension method
(keeping only its non-hidden extension methods so they attach to the extended types).

The header and favicon use `docs/img/moq.svg`. When changing the logo, export a 512px
PNG to `docs/img/moq.png` for social previews and copy it to `src/icon.png`. The shared
pack targets include that file in both Moq and Moq.DynamicProxy.

The charts read `docs/data/samples.csv` from a single benchmark run. When refreshing the
data, update the run details, highlights and fallback table in `docs/guide/benchmarks.md`
from the same run's configuration and summary.

## Stunts dependency

Moq builds on [Stunts](https://github.com/devlooped/stunts). `StuntsVersion` in `src/Directory.Packages.props`
pins one exact published version for every Stunts package: `Stunts`, `Stunts.CompiledProxy`
and `Stunts.DynamicProxy`. `Moq.CodeAnalysis`, `Moq.CompiledProxy`, `Moq.CodeFixes` and
`Moq.Vsix` get `Stunts.CodeAnalysis` from `Stunts.CompiledProxy`.

A sibling `..\stunts` clone replaces it with its locally packed `42.42.42` build when `..\stunts\bin`
holds `Stunts.CompiledProxy.42.42.42.nupkg` (`StuntsLocalBuild` in `src/Directory.props`). The check
names that file because a `bin` folder with only some of the packages cannot restore. `src/Acceptance`
then restores with `nuget.local.config`, which maps the Stunts packages to that feed.

### Investigating generated code

For every code generation issue, trace the failing output to the code that produced it
and check whether the fix belongs in Stunts. Moq's `MockGenerator` runs the Stunts
generator with Moq processors, so the generator name alone cannot establish ownership.
If the cause is in a shared Stunts emitter, processor or helper, fix it and add a
regression test in Stunts. Verify the fix in Moq against the locally packed Stunts
build. Keep Moq-specific fixes here, including the protected `UnsafeAccessor`
declarations that `MockSetupRenderer` emits for setup and verification.

### Project internals

Stunts grants C# compile-time consumers access to internals of direct project references by default.
`src/Directory.props` disables `StuntsProjectInternals` for Moq's own build because friend
access exposes copies of source-shipped helpers. `src/Acceptance/Directory.Build.props` restores the package default.
The published targets inherit the Stunts default.

Stunts compiles its `Stunt` class into every project that gets the package, Moq consumers included.
`src/Directory.props` sets `IncludeStuntApi=false` because Moq's own assemblies do not use it, and it would
add to their size and XML documentation. The acceptance projects restore the default.

Mark the C# source-shipped mock types and generated setup containers with
`Microsoft.CodeAnalysis.Embedded` so a test project referencing a fixture that also uses Moq
binds to its own wrappers and extensions. Multiple contracts can mark the same partial class.
Stunts marks the generated mocks, unless `EmbedStunts` is `false`, so both projects can mock the same
type. `FixtureTests` in `src/Acceptance/Compiled`, where `CS0436` is an error, covers it.

## Compile-time mocks

`MockGenerator` (`src/Moq.CompiledProxy`) is a `Stunts.StuntGenerator` configured with:

- `MockNamingConvention`: namespace `Mocks`, suffix `Mock`.
- `[MockGenerator]` as the attribute that marks generator methods and constructors.
- `[assembly: Mock<T>]` (with up to 16 additional interfaces `T1..T16`) as the registration attribute (`StuntGenerator.WithRegistrationAttribute`).
- One additional processor after the Stunts ones, `CSharpMocked` (`ProcessorPhase.Fixup`), adds
  `global::Moq.Sdk.IMocked` to generated classes and records. It also adds lazy storage and a
  conditional dispatch to eligible expression-bodied methods on single-contract proxies.
- `MockCandidatesProvider` (`IStuntCandidatesProvider`), for the types to mock that generator method invocations do not name.

When Stunts provides `StuntDispatch`, `MockGenerator` emits one `CompiledInterfaceMock` base
in the consumer. Proxies with a Stunts method table and the standard interface constructor
share its object overrides, runtime storage, and single-argument dispatch. Stunts also
emits compact class proxies. Their constructors explicitly call `base()`, so they keep
their original base class. For interface methods with a `DirectTarget` or `GetDirectTarget`
check, Moq reads the slot from the fallback call. This lets it try exact setups before
accessing the pipeline. The shared helper delegates misses to `StuntDispatch.Execute`,
which runs the configured behaviors, including target forwarding. The forwarding table
stays on the proxy and initializes only when the pipeline needs it. Older Stunts versions
and contracts that collide with the helper names keep inline implementations.

Stunts supplies closed generic method metadata. Keep the Native AOT test in
`Compiled.Aot` when updating Stunts. It checks that setup and dispatch agree on
the closed method across two mocks and that inherited accessors reach the pipeline.

Stunts qualifies the generated `pipeline` and `implementation` field accesses with `this`, and keeps
its locals and lambda parameters clear of the names of the intercepted signature, so `CSharpMocked`
does not rewrite them. `Scenarios/DelegateNameCollision.cs` covers that.

### Generation cache

Stunts reuses the text of a generated type while the types it implements keep their shape, across
builds and across the projects of a repository. `Moq.targets` sets the compiler-visible
`StuntsCacheDir` to `.vs/moq-cache` at the repository root before Stunts' `ResolveStuntsCacheDir`
defaults it to `.vs/stunts-cache`; `EnableStuntsCache=false` turns it off. Moq consumers get it
because the Moq package depends on Stunts.

The cache is used only while every processor is cacheable. A processor from an assembly other than
Stunts disables it for the whole generator, unless it is marked `[SyntaxOnlyProcessor]`. `CSharpMocked`
is marked, so it must only rewrite the syntax it receives: reading the compilation, a semantic model
or a symbol from its `ProcessorContext` is the error `ST022`, reported by the Stunts analyzers when
`Moq.CompiledProxy` builds. A processor whose output depends on its constructor arguments implements
`IConfiguredSyntaxProcessor`, as Stunts' `DefaultImports` does.

Because `CSharpMocked` is marked `[SyntaxOnlyProcessor]` and runs in `ProcessorPhase.Fixup` with no
extra `DefaultImports`, `MockGenerator` uses Stunts' `DirectStuntEmitter` on cache misses and runs
only `CSharpMocked` post-emit (avoiding the full 9-stage AST pipeline and `NormalizeWhitespace`).

Mocks have their own folder in the cache. Its name hashes the module versions of the generator,
Roslyn and the processor assemblies, `Moq.CompiledProxy` included, so a rebuilt `Moq.CompiledProxy`
starts from an empty folder.

`STUNTS_PROFILE=<file>` makes the generator write its timings there: cache hits and misses, and the
time spent in `discover`, `cache`, `process`, `normalize` and `register`.

### Candidate discovery

Discovery is not cached. It runs on every compilation, and it is most of the generator's time once
the mocks come from the cache, so `MockCandidatesProvider` (matching one `CompilationUnitSyntax` per
file) avoids binding method bodies and expressions that cannot reach a mock:

- One `SemanticModel` per syntax tree for the whole generation (`CompilationState`, keyed per
  `Compilation` with `ConditionalWeakTable`), with syntax scanning and per-file candidate discovery
  parallelized across syntax trees.
- Known `[MockGenerator]` method and type names are collected once per compilation from MVID-cached
  PE metadata (`GeneratorMetadataScanner`) and source syntax, so non-mock `new ...()` expressions and
  variable declarators are skipped before any semantic lookup.
- Object creations (`new Mock<T>()`, target-typed `new()`) and static generator calls (`Mock.Of<T>()`)
  are resolved with `GetSpeculativeTypeInfo`/`GetSpeculativeSymbolInfo` at the enclosing type or
  generic-method signature position (outside method bodies, memoized per scope), avoiding
  `MethodBodySemanticModel` construction in methods that contain unresolved typed-setup calls.
- Recursive mocks start from variables initialized by a generator call, distinguishing direct mocks
  (`Mock.Of<T>()`) from `Mock<T>`/`IMock<T>` wrappers (whose chains cannot reach intercepted members
  without `.Object`). Unambiguous member chains on uniquely named local or field mocks are walked
  directly on `INamedTypeSymbol` members without binding the method body; lambdas, overloads,
  shadowed names, and complex receivers fall back to `SemanticModel` and `AnalyzeDataFlow` (computed
  once per enclosing lambda).

`MockSetupGenerator` (`src/Moq.CodeAnalysis`) and `MockCandidatesProvider` (`src/Moq.CompiledProxy`)
share `MockChainDiscovery` in `Moq.CodeAnalysis.dll`. Its per-compilation index caches completed
walks of the input syntax trees for both generators. The walks discover observed typed setup and
verification chains without binding another generator's output.
`MockSetupGenerator` discovers chains in parallel across syntax trees when concurrent compilation
is enabled. It returns results in tree order so incremental steps can reuse unchanged inputs.
`MockSetupRenderer.RenderBatch` renders extension members in parallel with shared symbol-formatting
caches and pooled `StringBuilder`s. The generator reports `MOQ012` when an observed chain member
is ambiguous. For a qualified call such as `IChild.Get(mock.Child, key)`,
the first argument is the receiver and the selected overload determines the
next step. `MockCandidatesProvider` registers child proxies for setup
navigation, including qualified calls, and skips verification-only paths.

Stunts needs a bound instance factory call to discover its proxy. When a
`MockRepository.Of<T>` call cannot bind because its inline configuration uses
generated setups, `MockChainDiscovery` uses the candidate configuration overload
to register the root contract for both generators.

A member returning an array or a type parameter is not a candidate. Stunts fails the whole
generation on a null candidate type; `Scenarios/RecursiveUnmockableReturns.cs` covers it.

### Creating mocks

`StaticMockFactory` derives from `Stunts.CompiledStuntFactory`. The generated module initializer
registers factories keyed by the generator attribute, requesting assembly and set of mocked
types. `MockGenerator` also emits `MockFactoryInitializer.g.cs` with a `[ModuleInitializer]` that
runs `Mock`'s static constructor when the assembly loads, so `MockFactory.Default` is initialized
before callers invoke `MockInitializer.CreateRegistered` or `MockFactory.Default` directly. Stunts versions with `RegisterResolver` defer individual registrations until the
first lookup. Stunts can register single-contract mocks with a public parameterless constructor
through `Register<TContract, TStunt>` and preserve their metadata for trimming and Native AOT. A delegate
mock is registered as the delegate bound to the generated instance, which is why `MockRuntime.Get`
unwraps `Delegate.Target`. The registrations need C# 9 (`ST020`).

The generator attribute keeps the generators of a project apart. `StaticMockFactory` passes
`typeof(MockGeneratorAttribute)` to its base constructor, so it only creates mocks; the parameterless
`CompiledStuntFactory` only creates the stunts of `Stunt.Of<T>()`. Stunts also derives the name of
the registrations class from that attribute, so a project can have a stunt and a mock of the same
type. `src/Acceptance/Compiled.Stunts` covers it against the packed Moq.

Compiled mocks of a single interface can defer the behavior pipeline. During Moq construction,
`MockInitializer.CreatePipeline` returns null and the generated constructor creates a `MockSlim`.
After the first successful construction with `MockSlim`, `CreateRegistered<T>` remembers the requesting
assembly weakly. For subsequent calls with the same static factory path and no arguments or
additional interfaces, it passes the behavior in a synchronous thread-local scope. A request
for the SDK runtime or the behavior list initializes the normal pipeline under the storage lock
and publishes it after moving the setups and ordered invocation history.

Other construction paths use `MockInitializer.Create`, so that the instance is a mock while its
constructor runs, as `StuntReference.ToObject` does for a stunt: the mock is created inside
`BehaviorPipelineFactory.UseAmbient`, with a factory that returns the Moq pipeline for a mock and
the pipeline of the factory it hides for any other stunt. A member that a base constructor invokes
returns the default value, is recorded, and throws on a strict mock, as after construction. The
factory does not get the instance, so the first behavior of that pipeline sets the `Behavior` and
the default value provider on the runtime at the first invocation, and ends the constructor
invocation, which is neither recorded nor rejected. A run-time proxy creates its pipeline before
the proxy, for the proxy type the interfaces given to `DynamicStuntFactory.CreateStunt` make, so
`DynamicMockFactory.CreateMock` adds `IMocked` to them first: without it, the factory returns the
pipeline of a stunt. A run-time proxy does not send its constructor through the pipeline, so
`Create` reads the runtime before it leaves the scope and ends the construction there.
`Scenarios/Construction.cs` and `ConstructionTests` cover both kinds of mocks.

`MockRepository.Of` applies the repository's `CallBase` and shared default value
provider to the new mock before invoking an inline configuration action. It
tracks the mock after the action returns successfully. `MockInitializer.ApplyDefaults`
sets these defaults without materializing `MockSlim` when possible.

### Packaging the generator

`Moq.CompiledProxy` is built into the `Moq` package and has no NuGet package of its own. It
references `Moq.Sdk`, `Moq.CodeAnalysis`, and `Stunts.CompiledProxy`. The latter brings the compiler API, `Stunts` and
`Stunts.CodeAnalysis`, turns on `EnforceExtendedAnalyzerRules` and keeps itself out of the package
NuGetizer builds. Both `StuntGenerator` and `MockGenerator` implement `IIncrementalGenerator`
(`Moq.CompiledProxy` treats `RS1038` and `RS1042` as errors). The `Moq` package ships
`tools/netstandard2.0/Moq.CompiledProxy.dll` and does not depend on
`Moq.DynamicProxy` or `Stunts.DynamicProxy`.

The compiler resolves the dependencies of an analyzer among the analyzers of the project, not among
the files next to it. In a consumer they are all there already: `Stunts.dll` and
`Stunts.CodeAnalysis.dll` in `analyzers/dotnet` of the Stunts package, `Stunts.CompiledProxy.dll`
added by the `ResolveCompileTimeStunts` target of `Stunts.targets`, and the Moq package supplies
`analyzers/dotnet/Moq.Sdk.dll` and `analyzers/dotnet/cs/Moq.CodeAnalysis.dll`.
`AddMockGenerator` in `Moq.targets` runs after that target and
adds `Moq.CompiledProxy.dll` only when it added the Stunts one. A copy of `Stunts.CompiledProxy.dll`
added as an analyzer would run the Stunts generator twice.

### Transitive references

`Moq.targets` compiles the `Mock` sources of the package into every C# and Visual Basic project that gets
Moq, directly or through another project or package. They are not content files, which NuGet only adds to
direct references. Each project needs its own copy because mocks are registered under the assembly that
creates them. `Compiled.Transitive` in `src/Acceptance` gets Moq through a project that mocks the same
types, and `Dynamic.Basic` gets it through `Moq.DynamicProxy`.

The sources and the output of the generators need C# 8, so `CheckMoqLangVersion` in `Moq.targets` fails the
build of any of these projects with `MOQ015` below it. `LanguageVersionTests` in `src/Acceptance/Compiled`
builds `Compiled.CSharp7`, which is not in the solution because it must fail.

### Run-time mocks

Compile-time mocks are on by default (`EnableCompileTimeMocks` in `Moq.targets` defaults to
`EnableCompileTimeStunts`, which is false for Visual Basic or when disabled, and cannot be true
without it because the mock generator needs the Stunts generator). Installing the standalone
`Moq.DynamicProxy` package is the explicit opt-out, matching `Stunts.DynamicProxy`:

- `Moq.DynamicProxy` depends on `Moq` and `Stunts.DynamicProxy` (with its build assets intact, so
  `Stunts.DynamicProxy.props` sets `EnableCompileTimeStunts=false` and `StuntsDynamicProxy=true`).
- `Moq.DynamicProxy.props` sets `EnableCompileTimeMocks=false` and `MoqDynamicProxy=true`.
- `Moq.DynamicProxy.targets` compiles `Mock.DynamicFactory` when `EnableCompileTimeMocks != 'true'`.
- When `EnableCompileTimeMocks != 'true'` and `MoqDynamicProxy != 'true'` (for example a Visual Basic
  project without `Moq.DynamicProxy`), `CheckRunTimeMocks` in `Moq.targets` emits warning `MOQ011`.

### Known limits

- `[assembly: Stunt<T>]` asks for a stunt, and `MockGenerator` does not read it. Use
  `[assembly: Mock<T>]` (or `Mock<T, T1, ..., T16>`, supporting up to 16
  additional interfaces) to explicitly register compile-time mocks and typed setups for types that
  no generator call and no access through a mock names.
- A mock that was not generated throws the `NotSupportedException` of `CompiledStuntFactory`, whose
  message suggests `[assembly: Stunt<...>]`. Use `[assembly: Mock<...>]` instead.

## Recursive mocks

`RecursiveMockBehavior` runs while a `SetupScope` is active. When a member that returns a type that
can be mocked has no value, it creates a mock of that type and makes it the value the setup returns,
so `Setup(() => mock.Object.Child.Value)` sets up `Value` on the mock that `Child` returns.

Typed setups use isolated capture. A terminal setup such as `calc.Memory.Get()` does not
create a child. Navigating to `calc.Memory.Recall()` resolves the child for the getter setup.
Both generators work from the input compilation, where generated extensions do not yet bind.
Keep discovery bounded to observed paths. A verification-only path needs the typed members
but never creates a child proxy.

For `SetupScope` paths, whether a member gets a recursive mock and when depends on the `CaptureMode`
of the `SetupFactory.Begin` scope it is invoked in:

- `CaptureMode.Chain`: a syntax setup (`Setup(() => ...)`, `SetupRef`). Its last member is the one
  set up, and the lambda only tells which one that is when it returns, so `SetupFactory` defers the
  mock and keeps it when a member is invoked on it: only then was it a step.
- `CaptureMode.None`: `using (Setup())` and lambda verifications. Every member gets a mock, the last
  one included.

So no setup replaces the value or the handler given to `Returns` for its member with a mock. A
verification (`Verify` with a lambda, `MockRuntime.InvocationsFor`, any `SetupScope(verifying: true)`)
never keeps the mock either: it must not change what a mock returns. It still uses the mock a setup
kept, which is where the calls through it were recorded.

The new mock is configured as the mock it comes from, as inner mocks are in Moq 4. When it is
created, it gets:

- `Behavior`, so a recursive mock of a strict mock is strict.
- `DefaultValue`, the same provider: a value registered on it applies to both mocks.
- `CallBase`, unless it is a mock of an interface, which has no base members. `CallBaseBehavior`
  throws `NotImplementedException` for a member without one, instead of returning its default value.
- The behaviors of the mock in their original order (keeping `SetupScopeBehavior` first), the same
  instances, except its setups.

Because mocks share behavior instances, setting `DefaultValue` replaces the `DefaultValueBehavior`
of the mock with one for the new provider. Changing the behavior in place would change the provider
of every mock that has it.

`src/Acceptance/Compiled` covers typed setups of members that return a class, an interface and
`object`. It reads them in a method that takes the mocked interface: an access through the mock in
the test makes the generator compile the mock of the returned type, and the test passes without
isolated capture.

## The current call

`MockContext` flows the last call with the execution context, which can outlive the mock. An
invocation references its mock, and so everything the mock returns. The context therefore holds a
call only while it can still be set up: a call made in a `SetupScope` is held until the outermost
scope ends, which clears it. After any other call, the context has a weak reference to the
invocation, which is available for as long as the mock keeps it in its history. `CurrentSetup` is
created from that invocation when it is read, unless the call took queued matchers. For a call on a
`MockSlim`, the context has a weak reference to the mock and the sequence number of the call.

The default slots of `CallContext<IMethodInvocation>` and `CallContext<IMockSetup>` read and write
`MockContext`. `MockContextTests` covers what must not be kept alive.

## Typed setups and isolated capture

`MockSetupGenerator` (`src/Moq.CodeAnalysis`) partitions generated extensions by a stable contract
hash across at most 64 partial classes to bound extension lookup costs. Above 64 contracts the
renderer uses file-local aliases for repeated closed types to reduce compiler binding work.
Ordinary methods use `this IMock<T>` and `this Verification<T>` extension methods. Predicate overloads
forward directly to the static method in the same class. Properties, preview indexers, and qualified
members use extension blocks. Qualified members go to a `MockSetupExtensions_<declaring type>` class,
because the compiler also emits a static extension as a method of its container, where a fluent name
such as `Set` would conflict with its ordinary extension. The generated setups take explicit `Arg<T>` descriptors
(`src/Moq/Arg.cs`, a `readonly struct` with implicit conversion
from `T`, `Any`, `Equal`, `Not`, `Is(Predicate<T>)`, and `From(IArgumentMatcher)`).

- `SetupAccess` shares member selection between rendering and chain discovery.
  For classes it queries `Stunts.CodeAnalysis.ProxyAssembly` for the compiled assembly
  or Castle DynamicProxy. Use `GetOverridableGetter` and `GetOverridableSetter` for
  each property and indexer. An override can inherit one accessor from a different
  declaring type. Moq checks whether setup code can name the signature and gives
  directly accessible overloads priority.
  For C# 14+ consumers with .NET 10+ core references and `UnsafeAccessorAttribute`, an
  overridable protected method or accessor can use a static `UnsafeAccessor` on its
  declaring type. Setup and verification share the entry point. Each passes its own
  receiver and arguments through `SetupFactory.Identify`, so the proxy supplies the
  invocation even before the first real call. Keep generic type parameters on the
  accessor container and method parameters on the method. Protected event verification
  uses the same mechanism for the add and remove accessors.
- `VerificationEvent<THandler>` preserves the declared delegate's nullability. Its
  `Add` and `Remove` selectors use isolated capture and ordinary verification history,
  including null handlers and unsuccessful removals. Qualified events use `IChild.OnceEvent(mock.Verify)`
  because C# binds `IChild.Once(...)` to the event delegate before static extensions.
  `EventBehavior` runs typed and parameterless hooks in
  registration order outside the lock only after a subscription changes.
- Typed setup locations are stored as `SetupLocation` on the captured `MockSetup`
  and included in `VerifyAll` failure descriptions. Keep them out of setup equality
  and hashing. Generated methods that need their original signatures can inherit
  a location from a later fluent operation, as covered by
  `VerificationAuditAndOrderTests` and [the guide](docs/guide/verification.md#verify-all-setups-and-unexpected-calls).
- Ordinary methods emit one main method with `Arg<T>` inputs (preserving `ref`, `in`, and
  `ref readonly`, keeping `out T` unconditional, using `= default` for optional parameters so
  omission and bare `default` resolve to the declared default while explicit values like `0` or
  `Arg<int>.Equal(default)` match zero, and snapshotting `params Arg<E>[]` into `ParamsMatcher<E>`
  plus a whole-array `Arg<E[]>` overload with preceding parameters required).
- Eligible ordinary by-value method inputs also get `Predicate<T>` convenience forwarders at
  `[OverloadResolutionPriority(-1)]` (and the pair at `-2` when a method has exactly two eligible
  inputs), skipping `params`, by-reference, `object`, `dynamic`, delegate slots, method type
  parameters inferred only from the predicate slot(s), and slots where a competing member accepts a
  delegate value. When needed and no accessible non-embedded definition exists in the compilation,
  `MockSetupGenerator` emits one internal `OverloadResolutionPriorityAttribute`. `Moq`'s own
  `OverloadResolutionPriorityAttribute` is marked `[Microsoft.CodeAnalysis.Embedded]` so it does not
  collide with `System.Runtime` in friend assemblies.
- Lazy property and indexer accessors (`Item(...)` in C# 14, `this[...]` in newer C#) retain their
  key descriptors directly and `IPropertySetup.Set(Arg<TValue>)` appends the value matcher without
  using the ambient matcher queue. Eligible recursive members return `IRecursiveSetup` /
  `IRecursivePropertySetup` (combining the setup handle with `IMock<TResult>`), non-recursive
  assignable properties return `PropertyValue` (implicit conversion from `TValue` configures a
  constant getter via `SetupFactory.Assign`, while `new()` is blocked by `CS0619`), root `Verify`
  exposes `Verification<T>` following recorded return identities in `MockRecordingBehavior`, and
  colliding contract members are exposed as static extension members on their declaring type (`IChild.Once(parent.Child)`).
- `UnaryMethod<TArg, TResult>` shares a static invoker between setup and verification for ordinary
  single-input interface methods with value-type results. For primitive numeric, Boolean, character,
  and enum results, the generated setup returns `IValueSetup<TDelegate, TResult>`. It extends
  `ISetup<TDelegate, TResult>` with an instance `Returns(TResult)` so the compiler can bind constants
  without searching the async and delegate overloads. Factories and handlers still use the
  existing extension methods. `MockSlim` keeps exact scalar setups, constant
  returns and per-setup counts until a call needs the full pipeline. The setup stores its first
  call, and later calls have their own records. All calls retain the actual argument and their
  position in the invocation history. Reading the ambient call through `MockContext` or
  `CallContext<T>` materializes the same invocation that the SDK exposes. Accessing a setup's
  `Sdk` also materializes its pipeline, so callbacks, matchers and other behaviors use the
  existing SDK. `src/Acceptance/Compiled/ConstantSetupTests.cs` covers the transitions.
- `SetupFactory.Identify` captures the proxy's `IMethodInvocation` through a synchronous
  `[ThreadStatic]` frame intercepted by `SetupScopeBehavior` (which must be first in the mock
  pipeline). It checks target identity against `runtime.Object`, consumes the frame once, returns
  the language default immediately (with language-default `out` slots), restores the previous frame
  in `finally`, and builds `new MockSetup(invocation, matchers)` locally. `SetupFactory.CaptureSetup`
  registers it via `GetPipeline` (for ordinary mocks, including bare setups on strict mocks) or runs
  the shared `Verify.VerifyCalled`/`Verify.VerifyNotCalled` check (for verifier clones), while
  `Verification` evaluates captured segments against recorded history without registering setups.
  `SetupScope`, `MockContext`, the matcher queue, `Freeze`, `DefaultValueProvider`, callbacks,
  recording, `CallBase`, and `RecursiveMockBehavior` do not run on this path.
- `TypedSetupUsageAnalyzer` (`src/Moq.CodeFixes`) reports `MOQ004` (direct queue-producing matchers
  in typed calls), `MOQ005` (boxed `Arg<T>` descriptors), `MOQ006` (null literals bound to
  `Predicate<T>` slots), `MOQ007` (discarded verification calls), and `MOQ008` (direct assignment of
  a live property setup). `HiddenMemberAnalyzer` reports `MOQ009` when a fluent operation hides a
  child member. `MockSetupGenerator` reports `MOQ012` for ambiguous chain members.
  `SimplifySetupAnalyzer` translates safe queue matchers and rebinds the whole fluent chain
  (including recursive chains) or skips the suggestion.

## Constant arguments

Typed descriptors and lambda captures both use `ValueMatcher` for constants.
`ValueMatcher.MatchesValue` and its negation in `NotMatcher<T>` apply object equality
first, then compare eligible sequences recursively (see [Match collections](docs/guide/setups.md#match-collections)).
Keep enumeration out of matcher equality and hashing. The runtime uses matchers
as setup keys, and a collection can change or run user code when enumerated.

## Generic method type wildcards

`MockSetup.AppliesTo` handles both typed and lambda calls. Exact method matches
use the original value-only loop. For different constructions of the same
generic method, `TypeWildcards` compares the type arguments recursively and
`IClosedArgumentMatcher` receives the actual closed parameter type. This lets
`Arg<AnyType>.IsWithType((value, type) => ...)` inspect a null or boxed argument and
`Arg.Any()` match a formatter such as `Func<TState, Exception?, string>`.
Setup equality and hashing still use the exact method so different setups
can coexist. Keep `TypeWildcardTests` shared across both proxy engines.

## Queue-based argument matchers (lambda setups)

For lambda setups (`Setup(() => ...)`, `SetupRef`, `using (Setup())`, and lambda `Verify.*`),
`Arg.Any<T>()`, `Syntax.Any<T>()`, and `Not(...)` push an `IArgumentMatcher` on a queue of the call
context and return `default(T)`, so the mock receives a default value where the matcher was written.
`MockSetup.Freeze` runs on every invocation of a mock and turns the invocation and that queue into
the setup: the queued matchers go, in order, to the arguments that can be them, and every other
argument becomes a `ValueMatcher`.

An argument can be a matcher when it has the default value of the type of the matcher, and the type
of its parameter is assignable from that type. Such a parameter takes the value as it is, so the
matcher gets the values of the actual calls in the type it expects: `Any<int>()` is a boxed `0`
for an `int`, an `int?` or an `object` parameter, and matches any `int` there, not `null`.
The compiler also accepts `Any<int>()` for a `long` parameter, but the matcher would never match
the `long` of a call, so no argument takes it.

A value does not say where the matcher was written: `Add(0, Any<int>())` and `Add(Any<int>(), 0)`
reach the mock as the same invocation with the same queue. `Freeze` therefore throws
`AmbiguousMatcherException` when an argument that can be one of the queued matchers gets none.
The message names the member and those arguments, and the queue is cleared. Every queued matcher
counts, not only the next one, because named arguments are evaluated in the order they are written.

Two kinds of argument never count:

- An `out` argument is not an input. It gets an `AnyMatcher`, and `SetupRef` pushes no matcher for it.
- An optional parameter that has its declared default value and gets no matcher is taken as left out
  of the call. Without that, `Find(Any<string>())` would be ambiguous for
  `Find(string name, string? scope = null)`. The cost is that `Find(null, Any<string>())` is read the
  same way, as `Find(Any<string>(), null)`: only a compile-time check can tell them apart.

`AmbiguousQueueMatcherAnalyzer` (`src/Moq.CodeFixes`) performs that compile-time check and reports
warning `MOQ013` on queue-based mock invocations and indexer accesses (lambda setups, `SetupRef`,
`using (Setup())` / `SetupScope`, lambda verifications, verifier `.Object` calls, and
`MockRuntime.InvocationsFor`) when an explicitly supplied constant or `default` argument (including
explicitly written optional defaults, excluding omitted arguments and `out` parameters) could consume
a direct queue matcher (`MockSyntax.IsQueueMatcher`) under `MockSetup.Freeze`'s type and value
checks. Generated typed setups and typed verifications are excluded (`MOQ004` covers queue matchers
there).

The default value is the one of the language (`null`, `0`), from a `DefaultValueProvider(false)`,
because that is what a matcher returns. The provider of the mock returns an empty array or a
completed task for some types.

A matcher that no argument takes stays in the queue, where the next setup would take it:
`Any<int>()` for a `long` parameter, or as one of the values of a `params` array, which reaches
the mock as an array. `Freeze` cannot report it, because the matcher can be meant for a later
invocation of the same setup: after `int x = Any<int>()`,
`Setup(() => mock.Object.Child.TryFoo(ref x))` invokes `Child` first. The end of the setup reports
it: `MockSetup.ThrowIfUnusedMatchers` throws `UnusedMatcherException`, which names the member and
the matchers, and clears the queue.

`SetupFactory.Current()` calls it. Every lambda setup and lambda verification gets its setup from
there, in a scope of `SetupFactory.Begin()` that also clears the queue when the setup fails for
another reason: `Syntax.Setup`, `SetupRef`, and `Verify.Called`, `Verify.NotCalled` and
`Verify.Calls` with a lambda. The behaviors of a verifier mock (`Verify.Called(mock).Object...`,
`Verify.NotCalled(mock).Object...`) call it before they verify, because they would verify another
call than the one written: `Called` would fail as a call that was not made, and `NotCalled` would
pass. `MockRuntime.InvocationsFor` calls `ThrowIfUnusedMatchers` itself. A block the test opens
with `using (Setup())` is not checked.

`SetupRef` invokes the member through a delegate. `InvokeUnwrapped` (`SetupExtensions`) rethrows
what the member throws, so the exception does not arrive inside a `TargetInvocationException`.
