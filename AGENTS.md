# Moq design notes

## Stunts dependency

Moq builds on [Stunts](https://github.com/devlooped/stunts). `StuntsVersion` in `src/Directory.Packages.props`
pins one exact published version for every Stunts package: `Stunts`, `Stunts.CodeAnalysis`,
`Stunts.CompiledProxy`, `Stunts.DynamicProxy` and `ManualStunts`.

A sibling `..\stunts` clone replaces it with its locally packed `42.42.42` build when `..\stunts\bin`
holds `Stunts.CompiledProxy.42.42.42.nupkg` (`StuntsLocalBuild` in `src/Directory.props`). The check
names that file because a `bin` folder with only some of the packages cannot restore. `src/Acceptance`
then restores with `nuget.local.config`, which maps the Stunts packages to that feed.

## Compile-time mocks

`MockGenerator` (`src/Moq.CompiledProxy`) is a `Stunts.StuntGenerator` configured with:

- `MockNamingConvention`: namespace `Mocks`, suffix `Mock`.
- `[MockGenerator]` as the attribute that marks generator methods and constructors.
- Two processors after the Stunts ones: `DefaultImports` for the `Moq.Sdk` and `System.Threading`
  namespaces, and `CSharpMocked`, which implements `IMocked` on the generated class.
- `MockCandidatesProvider` (`IStuntCandidatesProvider`), for the types to mock that generator method invocations do not name.

Stunts qualifies the generated `pipeline` and `implementation` field accesses with `this`, and keeps
its locals and lambda parameters clear of the names of the intercepted signature, so `CSharpMocked`
does not rewrite them. `Scenarios/DelegateNameCollision.cs` covers that.

### Generation cache

Stunts reuses the text of a generated type while the types it implements keep their shape, across
builds and across the projects of a repository. `Stunts.targets` sets the compiler-visible
`StuntsCacheDir`, by default `.vs/stunts-cache` at the repository root; `EnableStuntsCache=false`
turns it off. Moq consumers get it because the Moq package depends on Stunts.

The cache is used only while every processor is cacheable. A processor from an assembly other than
Stunts disables it for the whole generator, unless it is marked `[SyntaxOnlyProcessor]`. `CSharpMocked`
is marked, so it must only rewrite the syntax it receives: reading the compilation, a semantic model
or a symbol from its `ProcessorContext` is the error `ST022`, reported by the Stunts analyzers when
`Moq.CompiledProxy` builds. A processor whose output depends on its constructor arguments implements
`IConfiguredSyntaxProcessor`, as `DefaultImports` does.

Mocks have their own folder in the cache. Its name hashes the module versions of the generator,
Roslyn and the processor assemblies, `Moq.CompiledProxy` included, so a rebuilt `Moq.CompiledProxy`
starts from an empty folder.

`STUNTS_PROFILE=<file>` makes the generator write its timings there: cache hits and misses, and the
time spent in `discover`, `cache`, `process`, `normalize` and `register`.

### Candidate discovery

Discovery is not cached. It runs on every compilation, and it is most of the generator's time once
the mocks come from the cache, so `MockCandidatesProvider` (matching one `CompilationUnitSyntax` per
file) avoids binding what cannot reach a mock:

- One `SemanticModel` per syntax tree for the whole generation (`CompilationState`, keyed per
  `Compilation` with `ConditionalWeakTable`). A model keeps what it binds; a new one per node binds
  the containing statement again each time.
- Object creations are bound only when they can create a constructed generic type: a generic name,
  a using alias, or a target-typed `new()`.
- Recursive mocks start from the variables that hold a mock: the declarators initialized from a
  generator call. Finding them binds every declarator initialized from an invocation or an object
  creation. A member access is then bound only inside a member that declares such a local (the whole
  file for top-level statements), or when the expression its chain starts at contains the name of a
  field that holds one.
- Symbol checks come before `AnalyzeDataFlow`, and the flow of an enclosing lambda is computed once.

The rules that decide what is a mock access did not change with any of this: the candidates are the
same as with one model and one data flow analysis per node. On a synthetic test project of 1,000
test methods and 37,000 member accesses, discovery went from about a minute to about 1.4 seconds.
What remains is binding the statements of the members that use mocks.

A member returning an array or a type parameter is not a candidate. Stunts fails the whole
generation on a null candidate type; `Scenarios/RecursiveUnmockableReturns.cs` covers it.

### Creating mocks

`StaticMockFactory` derives from `Stunts.CompiledStuntFactory`. The generator emits a module
initializer that registers a typed constructor delegate for every generated mock, keyed by the
generator attribute, the requesting assembly and the set of mocked types. `CreateMock` looks the
mock up there: no type name lookup, no `Activator`, safe for trimming and Native AOT. A delegate
mock is registered as the delegate bound to the generated instance, which is why `Mock.Create`
unwraps `Delegate.Target`. The registrations need C# 9 (`ST020`).

The generator attribute keeps the generators of a project apart. `StaticMockFactory` passes
`typeof(MockGeneratorAttribute)` to its base constructor, so it only creates mocks; the parameterless
`CompiledStuntFactory` only creates the stunts of `Stunt.Of<T>()`. Stunts also derives the name of
the registrations class from that attribute, so a project can have a stunt and a mock of the same
type. `src/Acceptance/Compiled.Stunts` covers it against the packed Moq, in a project that references
Stunts directly: `Stunt.Of<T>()` is not available through the Moq dependency alone.

### Packaging the generator

`Moq.CompiledProxy` is built into the `Moq` package and has no NuGet package of its own. It
references only `Stunts.CompiledProxy`, which brings the compiler API, `Stunts` and
`Stunts.CodeAnalysis`, turns on `EnforceExtendedAnalyzerRules` and keeps itself out of the package
NuGetizer builds. Both `StuntGenerator` and `MockGenerator` implement `IIncrementalGenerator`
(`Moq.CompiledProxy` treats `RS1038` and `RS1042` as errors). The `Moq` package ships
`tools/netstandard2.0/Moq.CompiledProxy.dll` and none of its dependencies, and does not depend on
`Moq.DynamicProxy` or `Stunts.DynamicProxy`.

The compiler resolves the dependencies of an analyzer among the analyzers of the project, not among
the files next to it. In a consumer they are all there already: `Stunts.dll` and
`Stunts.CodeAnalysis.dll` in `analyzers/dotnet` of the Stunts package, `Stunts.CompiledProxy.dll`
added by the `ResolveCompileTimeStunts` target of `Stunts.targets`, and `Moq.Sdk.dll` in
`analyzers/dotnet` of the Moq package. `AddMockGenerator` in `Moq.targets` runs after that target and
adds `Moq.CompiledProxy.dll` only when it added the Stunts one. A copy of `Stunts.CompiledProxy.dll`
added as an analyzer would run the Stunts generator twice.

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

- `[assembly: Stunt<T>]` asks for a stunt, and `MockGenerator` does not read it. Moq has no
  registration attribute of its own (`StuntGenerator.WithRegistrationAttribute`), so a mock that no
  generator call and no access through a mock names cannot be requested.
- A mock that was not generated throws the `NotSupportedException` of `CompiledStuntFactory`, whose
  message suggests `[assembly: Stunt<...>]`. That does not generate a mock.