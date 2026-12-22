# Large-scale mocking benchmark

Run from the repository root with PowerShell 7, the .NET 10 runtime, and a .NET SDK that supports C# 14.

```powershell
pwsh -File benchmarks/run.ps1
```

The runner compares five implementations. `Moq` uses this checkout's compiled proxies and typed setups. `Moq.v4` uses the public stable [Moq 4.21.0](https://www.nuget.org/packages/Moq/4.21.0) with expression-based setups and verifications. TUnit.Mocks, NSubstitute and FakeItEasy complete the matrix. The runner pins all public package versions and restores them from NuGet.org with a separate package cache because both Moq entries share the same package ID.

By default the runner packs this checkout using the repository's usual Stunts dependency selection, including a packed sibling `stunts` checkout when present. `-MoqPackage` replaces only the local `Moq` entry.

```powershell
# Quick check with an existing package
pwsh -File benchmarks/run.ps1 -TypeCounts 2 -InstancesPerType 2 -SetupsPerMock 3 -Samples 1 -MoqPackage bin/Moq.42.42.42.nupkg

# Compare three samples at 1,000 types using the checkout
pwsh -File benchmarks/run.ps1 -TypeCounts 1000 -Samples 3

# Compare first-use runtime costs at 1,000 types
pwsh -File benchmarks/run.ps1 -TypeCounts 1000 -Warmups 0
```

The default scales are 100 and 1,000 distinct interface types. Each type has eight methods, with one source-level setup and verification call site per method. Each interface uses distinct method names to keep extension overload groups from growing with the number of types. Each runtime batch creates four mocks per type, performs eight exact-argument setups per mock, checks each configured return value, and verifies that each configured call happened exactly once. The 1,000-type batch performs 4,000 creations and 32,000 operations in each of the setup, invocation, and verification phases. `-TypeCounts` and `-SetupsPerMock` change the size of the compiled source. `-InstancesPerType` changes the runtime workload only.

## Build measurements

Each library compiles its interfaces, mock creation, setups, calls and verifications in one Release project. Packing, restore, workload generation and source edits happen outside the timers. Each sample runs three builds in sequence with `--no-restore`.

| Measurement | Input | MSBuild target | Expected C# compiler calls |
| --- | --- | --- | --- |
| Cold rebuild | Original source and a fresh Moq generation cache | `Rebuild` | 1 |
| Warm build | Change one setup and its expected return value from 2 to −2 in `Workload1.cs` | Default `Build` | 1 |
| No-change build | Leave the edited project unchanged | Default `Build` | 0 |

The warm build measures the edit-and-build cycle. MSBuild keeps prior outputs and checks which targets need work. A C# source edit still triggers compilation of the project. The no-change build measures the cost of checking that everything is up to date. The runner checks the `Csc` task count in every log and reports elapsed time, `Csc` time (including analyzers and generators) and benchmark DLL size.

All projects in one run share a compiler server ID unique to that run. Cold refers to the project outputs and Moq generation cache. The compiler process and operating system caches can already be warm. Earlier runs with build servers disabled and two forced rebuilds used a different protocol.

## Runtime measurements

Each sample starts a new process using the edited build. It runs one untimed batch by default and then measures a fresh batch. Results report elapsed time and managed allocation bytes separately for creation, setup, invocation, and verification, plus the whole measured batch. Creation includes accessing `Mock<T>.Object` on Moq v4 to materialize its lazy proxy. Startup, the warmup, and allocation of the harness arrays are outside the measurement. With `-Warmups 0`, first-use costs inside the measured phases, such as JIT and runtime proxy generation, are included.

The harness dispatches each phase through a virtual method on a common base class. This keeps thousands of workload types from competing for the runtime's interface dispatch cache. The actual mock calls still go through the contract interfaces for every library. Earlier results using `IWorkload` include that additional harness overhead and should be compared separately.

## Results

The runner takes three samples per library and scale by default and rotates library order between samples. Under `artifacts/benchmarks/`, each run keeps `samples.csv`, `summary.csv` with medians for completed scales, build and runtime logs, generated projects, and a record of the SDK, versions, workload settings, dispatch method, and local package hashes.

`comparison.csv` divides the local Moq median by each competitor's median for each build's wall time, total runtime and total managed bytes. `Ratio` and `AtMostHalf` compare Moq with TUnit.Mocks. `RatioToMoqv4`, `RatioToNSubstitute` and `RatioToFakeItEasy` show the other comparisons. A zero baseline leaves its ratio and comparison blank.
