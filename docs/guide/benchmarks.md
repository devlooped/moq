---
title: Benchmarks
---

# Benchmarks

How much does a test suite pay at build time, and how much when the tests run?
This comparison uses **1,000 interfaces**, four mocks per interface and eight
exact-argument setups per mock. Each batch makes and verifies 32,000 calls.

<div class="moq-stats">
  <div><strong>16.49 ms</strong>Moq 5 runtime</div>
  <div><strong>7.90 MiB</strong>Managed allocations</div>
  <div><strong>5.39 s</strong>Build after one edit</div>
</div>

Moq 5 had the lowest median runtime and allocated the fewest bytes in this
workload. After an edit, Moq 5 took
5.39 seconds to build, compared with 2.76 seconds for Moq 4 and 11.19 seconds
for TUnit.Mocks.

## Build time versus runtime

Each circle represents one library. Moving left means faster tests and moving
down means a faster build after a single edit. Circle area shows managed
allocations. Hover or tap a circle to read all three medians.

<div class="moq-chart" id="tradeoffs">
  <p>See the results table below for the three measurements.</p>
</div>

## Runtime and allocations

Choose a phase to see where time and memory go. Bars show medians, dots show
individual samples and the line spans their range. Hover or tap a row for
exact measurements. Lower values are better.

<div class="moq-chart" id="runtime">
  <p>See the results table and sample download below for the measurements.</p>
</div>

## Build costs

Each sample starts with a Release rebuild and a fresh Moq generation cache.
The next build changes one setup and its expected result. The final build
leaves the source untouched. Only the first two runs invoke the C# compiler.

<div class="moq-chart" id="build">
  <p>See the results table and sample download below for the measurements.</p>
</div>

The compiler server is shared within the run. A cold rebuild can still
benefit from compiler and OS caches. Restore, packing, source generation by
the benchmark harness and the edit itself are outside the timers. Compiler
time includes analyzers and source generators.

## Results

Medians of three samples. Build and runtime columns are in milliseconds.
Allocated bytes cover the whole measured batch.

| Library | Cold | Edited | Unchanged | Runtime | Allocated bytes |
| --- | ---: | ---: | ---: | ---: | ---: |
| **Moq 5 preview** | 5615.717 | 5391.139 | 419.990 | 16.491 | 8,288,000 |
| Moq 4.21.0 | 2568.315 | 2763.834 | 404.568 | 433.626 | 164,128,048 |
| TUnit.Mocks 1.91.0 | 11404.182 | 11189.873 | 378.859 | 37.402 | 24,768,000 |
| NSubstitute 6.2.0 | 1215.526 | 1314.230 | 404.423 | 398.166 | 150,548,512 |
| FakeItEasy 9.0.1 | 1939.022 | 2116.293 | 393.883 | 481.913 | 211,770,088 |

[Download all samples (CSV)](/data/samples.csv) including
per-phase measurements, compiler times and assembly sizes.

## Reproduce the workload

The recorded run (`20261222-013138-1cd60572`) used Windows x64, 24 logical processors,
.NET SDK 11.0.100, `net10.0` and C# 14. The runner used a local build of
Moq 5 and Stunts (both `42.42.42`) and the public packages listed above.
From the repository root with PowerShell 7, run

```powershell
pwsh -File benchmarks/run.ps1 -TypeCounts 1000 -InstancesPerType 4 -SetupsPerMock 8 -Samples 3 -Warmups 1
```

The runner rotates library order and starts a new process for each runtime
sample. It runs one untimed batch before measuring creation, setup, invocation
and verification. Process startup and harness arrays are excluded. Moq 4
creation includes accessing `.Object` to create its lazy proxy.

These results describe a warmed batch of simple calls. A suite dominated by
first use, callbacks or complex predicates can have different costs. Run
with `-Warmups 0` to measure first use separately. See the
[benchmark protocol](https://github.com/devlooped/moq/blob/main/benchmarks/readme.md)
for the workload and output files.

<script type="module" src="{{site.basepath}}/js/benchmarks.js"></script>
