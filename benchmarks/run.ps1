#Requires -Version 7.0
[CmdletBinding()]
param(
    [ValidateRange(1, [int]::MaxValue)][int[]] $TypeCounts = @(100, 1000),
    [ValidateRange(1, [int]::MaxValue)][int] $InstancesPerType = 4,
    [ValidateRange(1, [int]::MaxValue)][int] $SetupsPerMock = 8,
    [ValidateRange(1, [int]::MaxValue)][int] $Samples = 3,
    [ValidateRange(0, [int]::MaxValue)][int] $Warmups = 1,
    [string] $MoqPackage
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
$run = Join-Path $repo "artifacts/benchmarks/$(Get-Date -Format 'yyyyMMdd-HHmmss')-$([guid]::NewGuid().ToString('N').Substring(0, 8))"
$feed = Join-Path $run 'feed'
$packages = Join-Path $run 'packages'
$compilerId = "moq-$([guid]::NewGuid().ToString('N'))"

function Invoke-DotNet($arguments, $log) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    & dotnet @arguments *> $log
    $timer.Stop()
    if ($LASTEXITCODE -ne 0) {
        Get-Content $log -Tail 40 | Write-Host
        throw "dotnet $($arguments[0]) failed with exit code $LASTEXITCODE. See $log"
    }
    return $timer.Elapsed.TotalMilliseconds
}

function Write-Workloads($directory, $typeCount, $library) {
    $materialize = ''
    switch ($library) {
        'Moq' {
            $using = 'using Moq;'
            $handle = 'Mock<{0}>'
            $create = 'new Mock<{0}>()'
            $target = 'mock.Object'
            $setup = 'mock.{0}({1}).Returns({2});'
            $verify = 'mock.Verify.{0}({1}).Once();'
        }
        'Moq.v4' {
            $using = 'using Moq;'
            $handle = 'Mock<{0}>'
            $create = 'new Mock<{0}>()'
            # Moq 4 creates the proxy lazily. Include it in Create for phase parity.
            $materialize = "`n            _ = mocks[i].Object;"
            $target = 'mock.Object'
            $setup = 'mock.Setup(x => x.{0}({1})).Returns({2});'
            $verify = 'mock.Verify(x => x.{0}({1}), Times.Once());'
        }
        'TUnit.Mocks' {
            $using = 'using TUnit.Mocks;'
            $handle = 'Mock<{0}>'
            $create = '{0}.Mock()'
            $target = 'mock.Object'
            $setup = 'mock.{0}({1}).Returns({2});'
            $verify = 'mock.{0}({1}).WasCalled(Times.Once);'
        }
        'NSubstitute' {
            $using = 'using NSubstitute;'
            $handle = '{0}'
            $create = 'Substitute.For<{0}>()'
            $target = 'mock'
            $setup = 'mock.{0}(Arg.Is({1})).Returns({2});'
            $verify = 'mock.Received(1).{0}({1});'
        }
        'FakeItEasy' {
            $using = 'using FakeItEasy;'
            $handle = '{0}'
            $create = 'A.Fake<{0}>()'
            $target = 'mock'
            $setup = 'A.CallTo(() => mock.{0}({1})).Returns({2});'
            $verify = 'A.CallTo(() => mock.{0}({1})).MustHaveHappenedOnceExactly();'
        }
    }

    for ($index = 1; $index -le $typeCount; $index++) {
        $contract = "IService$index"
        # Keep the synthetic contracts from creating a single large extension overload set per member.
        $contracts = [Collections.Generic.List[string]]::new($SetupsPerMock)
        $setups = [Collections.Generic.List[string]]::new($SetupsPerMock)
        $calls = [Collections.Generic.List[string]]::new($SetupsPerMock)
        $checks = [Collections.Generic.List[string]]::new($SetupsPerMock)
        for ($member = 1; $member -le $SetupsPerMock; $member++) {
            $name = "Read${index}_$member"
            $value = if ($member -eq 1) { 'FirstResult' } else { $member + 1 }
            $contracts.Add("    int $name(int key);")
            $setups.Add('            ' + ($setup -f $name, $member, $value))
            $calls.Add("            Check(target.$name($member), $value);")
            $checks.Add('            ' + ($verify -f $name, $member))
        }
        @"
$using

namespace Benchmarks;

public interface $contract
{
$($contracts -join "`n")
}

sealed class Workload$index(int instances) : Workload
{
    const int FirstResult = 2;
    readonly $($handle -f $contract)[] mocks = new $($handle -f $contract)[instances];

    public override void Create()
    {
        for (var i = 0; i < mocks.Length; i++)
        {
            mocks[i] = $($create -f $contract);$materialize
        }
    }

    public override void Setup()
    {
        foreach (var mock in mocks)
        {
$($setups -join "`n")
        }
    }

    public override void Invoke()
    {
        foreach (var mock in mocks)
        {
            $contract target = $target;
$($calls -join "`n")
        }
    }

    public override void Verify()
    {
        foreach (var mock in mocks)
        {
$($checks -join "`n")
        }
    }

    static void Check(int actual, int expected)
    {
        if (actual != expected)
            throw new InvalidOperationException(`$"Expected {expected}, received {actual}.");
    }
}
"@ | Set-Content (Join-Path $directory "Workload$index.cs") -Encoding utf8
    }

    $factories = for ($index = 1; $index -le $typeCount; $index++) { "        new Workload$index(instances)," }
    @"
using Benchmarks;

static class Workloads
{
    public static Workload[] Create(int instances) =>
    [
$($factories -join "`n")
    ];
}
"@ | Set-Content (Join-Path $directory 'Workloads.cs') -Encoding utf8
}

function Write-BenchProject($path, $library) {
    $packageId = if ($library -eq 'Moq.v4') { 'Moq' } else { $library }
    @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <LangVersion>14.0</LangVersion>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="$packageId" Version="[$($versions[$library])]" />
  </ItemGroup>
</Project>
"@ | Set-Content $path -Encoding utf8
}

function Add-Result($library, $version, $typeCount, $sample, $metric, $wallMs, $compilerMs, $assemblyBytes, $allocatedBytes) {
    [pscustomobject]@{
        Library = $library
        Version = $version
        Types = $typeCount
        Mocks = [long]$typeCount * $InstancesPerType
        SetupsPerMock = $SetupsPerMock
        SetupsAndVerificationsEach = [long]$typeCount * $InstancesPerType * $SetupsPerMock
        Sample = $sample
        Metric = $metric
        WallMs = [math]::Round($wallMs, 3)
        CompilerMs = $compilerMs
        AssemblyBytes = $assemblyBytes
        AllocatedBytes = $allocatedBytes
    } | Export-Csv (Join-Path $run 'samples.csv') -Append -NoTypeInformation
}

function Get-Median($values) {
    $sorted = @($values | Sort-Object)
    $mid = [int][math]::Floor($sorted.Count / 2)
    if ($sorted.Count % 2 -eq 1) { return $sorted[$mid] }
    return ($sorted[$mid - 1] + $sorted[$mid]) / 2
}

function Get-MoqComparison($summary) {
    foreach ($scale in ($summary | Group-Object Types)) {
        foreach ($metric in 'Cold rebuild', 'Warm build', 'No-change build', 'Total') {
            $rows = $scale.Group | Where-Object Metric -eq $metric | Group-Object Library -AsHashTable -AsString
            $fields = if ($metric -eq 'Total') { 'MedianWallMs', 'MedianAllocatedBytes' } else { 'MedianWallMs' }
            foreach ($field in $fields) {
                $baseline = [double]$rows['TUnit.Mocks'][0].$field
                $value = [double]$rows['Moq'][0].$field
                $comparison = [ordered]@{
                    Types = $scale.Name
                    Metric = "$metric $field"
                    Moq = $value
                    TUnitMocks = $baseline
                    Ratio = if ($baseline -gt 0) { [math]::Round($value / $baseline, 4) }
                    AtMostHalf = if ($baseline -gt 0) { $value -le $baseline / 2 }
                }
                foreach ($other in 'Moq.v4', 'NSubstitute', 'FakeItEasy') {
                    $reference = [double]$rows[$other][0].$field
                    $comparison["RatioTo$($other.Replace('.', ''))"] = if ($reference -gt 0) { [math]::Round($value / $reference, 4) }
                }
                [pscustomobject]$comparison
            }
        }
    }
}

New-Item -ItemType Directory -Path $feed -Force | Out-Null
Write-Host "Benchmark artifacts: $run"
if ($MoqPackage) {
    $package = Copy-Item -LiteralPath $MoqPackage -Destination $feed -PassThru
} else {
    Write-Host 'Packing Moq from this checkout'
    # Local development packages reuse version 42.42.42. Isolate both restore and
    # the compiler so an earlier Stunts generator cannot survive a package rebuild.
    $null = Invoke-DotNet @('pack', (Join-Path $repo 'src/Moq.Package/Moq.Package.msbuildproj'),
        '-c', 'Release', '-o', $feed, "-p:RestorePackagesPath=$run/build-packages",
        '-p:UseSharedCompilation=false') (Join-Path $run 'pack.log')
    $package = Get-ChildItem $feed -Filter 'Moq.*.nupkg' | Where-Object Name -NotLike 'Moq.DynamicProxy.*' | Select-Object -First 1
}
if (!$package) { throw "Moq package not found in $feed" }
$zip = [IO.Compression.ZipFile]::OpenRead($package.FullName)
try {
    $reader = [IO.StreamReader]::new($zip.GetEntry('Moq.nuspec').Open())
    try {
        $manifest = [xml]$reader.ReadToEnd()
        $moqVersion = $manifest.package.metadata.version
        $stuntsDependency = $manifest.SelectSingleNode("//*[local-name()='dependency' and @id='Stunts']")
    }
    finally { $reader.Dispose() }
} finally { $zip.Dispose() }

$versions = [ordered]@{
    'Moq' = $moqVersion
    'Moq.v4' = '4.21.0'
    'TUnit.Mocks' = '1.91.0'
    'NSubstitute' = '6.2.0'
    'FakeItEasy' = '9.0.1'
}
$libraries = @($versions.Keys)
$stunts = Join-Path (Split-Path $repo) 'stunts/bin'
$stuntsPattern = ''
$stuntsRuntime = Join-Path $stunts 'Stunts.42.42.42.nupkg'
if ($stuntsDependency.version -in '42.42.42', '[42.42.42]' -and (Test-Path $stuntsRuntime)) {
    Copy-Item -LiteralPath $stuntsRuntime -Destination $feed
    $stuntsPattern = '<package pattern="Stunts" />'
}
$config = Join-Path $run 'nuget.config'
@"
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <clear />
    <packageSource key="local"><package pattern="Moq" />$stuntsPattern</packageSource>
    <packageSource key="nuget.org">
      <package pattern="*" />
    </packageSource>
  </packageSourceMapping>
</configuration>
"@ | Set-Content $config -Encoding utf8

# Both releases have the NuGet ID Moq. Only the checkout may restore from the local feed.
$publicConfig = Join-Path $run 'nuget.public.config'
@'
<configuration>
  <packageSources>
    <clear />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <clear />
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
'@ | Set-Content $publicConfig -Encoding utf8
$publicPackages = Join-Path $run 'public-packages'

$null = Invoke-DotNet @('--info') (Join-Path $run 'dotnet-info.log')
[ordered]@{
    Versions = $versions
    HarnessDispatch = 'Virtual'
    WarmEdit = 'Change FirstResult in Workload1.cs from 2 to -2'
    SharedCompilationId = $compilerId
    MoqSha256 = (Get-FileHash -LiteralPath $package.FullName).Hash
    LocalStuntsSha256 = if ($stuntsPattern) { (Get-FileHash (Join-Path $feed 'Stunts.42.42.42.nupkg')).Hash }
    TypeCounts = $TypeCounts
    InstancesPerType = $InstancesPerType
    SetupsPerMock = $SetupsPerMock
    Samples = $Samples
    Warmups = $Warmups
    ProcessorCount = [Environment]::ProcessorCount
} | ConvertTo-Json | Set-Content (Join-Path $run 'config.json') -Encoding utf8

foreach ($typeCount in ($TypeCounts | Select-Object -Unique)) {
    $scale = Join-Path $run "$typeCount-types"
    foreach ($library in $libraries) {
        $directory = Join-Path $scale $library
        New-Item -ItemType Directory -Path $directory -Force | Out-Null
        $project = Join-Path $directory 'Bench.csproj'
        Write-BenchProject $project $library
        Copy-Item (Join-Path $PSScriptRoot 'Program.cs') $directory
        Write-Workloads $directory $typeCount $library
        $restoreConfig = if ($library -eq 'Moq') { $config } else { $publicConfig }
        $restorePackages = if ($library -eq 'Moq') { $packages } else { $publicPackages }
        $null = Invoke-DotNet @('restore', $project, '--configfile', $restoreConfig, '--packages', $restorePackages) (Join-Path $directory 'restore.log')
        if ($library -in 'Moq', 'Moq.v4') {
            $assets = Get-Content "$directory/obj/project.assets.json" -Raw | ConvertFrom-Json -AsHashtable
            if (!$assets.libraries.ContainsKey("Moq/$($versions[$library])")) {
                throw "Unexpected Moq version restored for $library in $directory"
            }
        }
    }

    for ($sample = 1; $sample -le $Samples; $sample++) {
        # Rotate order between samples so the same library does not always run first.
        for ($offset = 0; $offset -lt $libraries.Count; $offset++) {
            $library = $libraries[($offset + $sample - 1) % $libraries.Count]
            $directory = Join-Path $scale $library
            $project = Join-Path $directory 'Bench.csproj'
            $assembly = Join-Path $directory 'bin/Release/net10.0/Bench.dll'
            $cache = Join-Path $directory "cache-$sample"
            $source = Join-Path $directory 'Workload1.cs'
            $original = Get-Content -LiteralPath $source -Raw
            $edited = $original.Replace('const int FirstResult = 2;', 'const int FirstResult = -2;')
            if ($edited -eq $original) { throw "Missing setup value in $source" }
            Write-Host "$typeCount types, $library $($versions[$library]), sample $sample/$Samples"
            foreach ($metric in 'Cold rebuild', 'Warm build', 'No-change build') {
                $log = Join-Path $directory "$($metric.Split(' ')[0])-$sample.log"
                $buildArgs = @('build', $project, '-c', 'Release', '--no-restore', '-clp:PerformanceSummary',
                    '-p:UseSharedCompilation=true', "-p:SharedCompilationId=$compilerId", "-p:StuntsCacheDir=$cache")
                if ($metric -eq 'Cold rebuild') { $buildArgs += '-t:Rebuild' }
                if ($metric -eq 'Warm build') { [IO.File]::WriteAllText($source, $edited) }
                $wallMs = Invoke-DotNet $buildArgs $log
                $compiler = Select-String -Path $log -Pattern '^\s*(\d+)\s+ms\s+Csc\s+(\d+)\s+calls?\s*$'
                $calls = if ($compiler) { [int]$compiler.Matches[0].Groups[2].Value } else { 0 }
                $expected = if ($metric -eq 'No-change build') { 0 } else { 1 }
                if ($calls -ne $expected) {
                    throw "Expected $expected Csc calls for $metric, found $calls in $log"
                }
                $compilerMs = if ($compiler) { [long]$compiler.Matches[0].Groups[1].Value } else { 0 }
                Add-Result $library $versions[$library] $typeCount $sample $metric $wallMs `
                    $compilerMs (Get-Item $assembly).Length $null
            }
            if ($sample -lt $Samples) { [IO.File]::WriteAllText($source, $original) }

            $log = Join-Path $directory "runtime-$sample.log"
            $null = Invoke-DotNet @($assembly, "$InstancesPerType", "$Warmups") $log
            foreach ($phase in (Get-Content -Raw $log | ConvertFrom-Json)) {
                Add-Result $library $versions[$library] $typeCount $sample $phase.Phase $phase.WallMs $null $null $phase.AllocatedBytes
            }
        }
    }

    $summary = Import-Csv (Join-Path $run 'samples.csv') | Group-Object Types, Library, Metric | ForEach-Object {
        $first = $_.Group[0]
        [pscustomobject]@{
            Types = $first.Types
            Library = $first.Library
            Version = $first.Version
            Metric = $first.Metric
            MedianWallMs = Get-Median ([double[]]$_.Group.WallMs)
            MedianCompilerMs = if ($first.CompilerMs) { Get-Median ([long[]]$_.Group.CompilerMs) }
            AssemblyBytes = $first.AssemblyBytes
            MedianAllocatedBytes = if ($first.AllocatedBytes) { Get-Median ([long[]]$_.Group.AllocatedBytes) }
        }
    }
    $summary | Export-Csv (Join-Path $run 'summary.csv') -NoTypeInformation
    $comparison = Get-MoqComparison $summary
    $comparison | Export-Csv (Join-Path $run 'comparison.csv') -NoTypeInformation
}
$summary | Format-Table -AutoSize
$comparison | Format-Table -AutoSize
Write-Host "Results: $run"
