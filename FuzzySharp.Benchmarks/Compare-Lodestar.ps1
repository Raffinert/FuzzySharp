param(
    # Processor mask for the timed processes. 0 picks one performance core
    # automatically on Windows (none elsewhere); -1 runs without affinity.
    [long]$Affinity = 0,
    [int]$IterationCount = 7,
    [int]$IterationTimeMs = 200,
    # 0 selects 5 warmups with DOTNET_TieredCompilation=0, or 50 with the default JIT. Under a
    # single-CPU affinity the default JIT was observed to tier up only after several seconds
    # in a process, so five 200 ms warmups let that transition land inside measurements.
    [int]$WarmupCount = 0,
    [int]$LaunchCount = 2,
    [string[]]$Filter = @('*LodestarComparisonBenchmarks*'),
    [string]$BaselineRef = '',
    # Lodestar.Fuzzy package version to compare with; empty keeps the project's default.
    [string]$LodestarVersion = '',
    # An earlier output folder to compare with in summary.md.
    [string]$Against = '',
    # One launch and three warmups/iterations, for quick checks while iterating.
    [switch]$Quick,
    [switch]$DefaultJit,
    [switch]$VerifyOnly
)
$ErrorActionPreference = 'Stop'
if ($Quick) {
    if (!$PSBoundParameters.ContainsKey('LaunchCount')) { $LaunchCount = 1 }
    if (!$PSBoundParameters.ContainsKey('IterationCount')) { $IterationCount = 3 }
    if (!$PSBoundParameters.ContainsKey('WarmupCount')) { $WarmupCount = 3 }
}
# Under default JIT, millisecond-scale 1024-unit workloads tier up in several
# stages and need about 50 warmups (CharFastPaths-README, Default JIT section).
if ($WarmupCount -le 0) { $WarmupCount = if ($DefaultJit) { 50 } else { 5 } }

# The highest efficiency class marks performance cores on hybrid processors; skip
# logical processors 0 and 1, which carry most OS work, when another one qualifies.
function Get-PerformanceCoreMask {
    if (!$IsWindows -and $PSVersionTable.PSEdition -eq 'Core') { return -1 }
    if (-not ('CpuSets' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class CpuSets
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemCpuSetInformation(IntPtr info, uint length, out uint returned, IntPtr process, uint flags);
    // Returns (logical processor index, efficiency class) pairs for group 0.
    public static int[][] Read()
    {
        uint length;
        GetSystemCpuSetInformation(IntPtr.Zero, 0, out length, IntPtr.Zero, 0);
        IntPtr buffer = Marshal.AllocHGlobal((int)length);
        try
        {
            if (!GetSystemCpuSetInformation(buffer, length, out length, IntPtr.Zero, 0)) return new int[0][];
            var result = new System.Collections.Generic.List<int[]>();
            for (int offset = 0; offset < length;)
            {
                int size = Marshal.ReadInt32(buffer, offset);
                // SYSTEM_CPU_SET_INFORMATION: Size, Type, then Id, Group, LogicalProcessorIndex, CoreIndex,
                // LastLevelCacheIndex, NumaNodeIndex, EfficiencyClass.
                short group = Marshal.ReadInt16(buffer, offset + 12);
                if (group == 0)
                    result.Add(new[] { (int)Marshal.ReadByte(buffer, offset + 14), (int)Marshal.ReadByte(buffer, offset + 18) });
                offset += size;
            }
            return result.ToArray();
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }
}
'@
    }
    $cpus = @([CpuSets]::Read() | Where-Object { $_[0] -lt 63 })
    if (!$cpus.Count) { return -1 }
    $best = ($cpus | ForEach-Object { $_[1] } | Measure-Object -Maximum).Maximum
    $candidates = @($cpus | Where-Object { $_[1] -eq $best } | ForEach-Object { $_[0] } | Sort-Object)
    $chosen = @($candidates | Where-Object { $_ -ge 2 })[0]
    if ($null -eq $chosen) { $chosen = $candidates[0] }
    [long]1 -shl $chosen
}
if ($Affinity -eq 0) { $Affinity = Get-PerformanceCoreMask }
$affinityArguments = if ($Affinity -gt 0) { @('--affinity', $Affinity) } else { @() }

$repo = Split-Path -Parent $PSScriptRoot
$output = Join-Path $repo ('artifacts/lodestar-comparison/' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Path $output -Force | Out-Null
$baselineAssembly = $null
$baselineCommit = '(none)'
if ($BaselineRef) {
    $baselineCommit = git -C $repo rev-parse --verify "$BaselineRef^{commit}"
    if ($LASTEXITCODE) { throw "Cannot resolve baseline $BaselineRef" }
    $baselineRoot = Join-Path $output 'baseline'
    New-Item -ItemType Directory -Path $baselineRoot -Force | Out-Null
    $archive = Join-Path $output 'baseline.tar'
    git -C $repo archive $baselineCommit FuzzySharp build Directory.Build.props README.md "--output=$archive"
    if ($LASTEXITCODE) { throw 'Baseline archive failed' }
    tar -xf $archive -C $baselineRoot
    if ($LASTEXITCODE) { throw 'Baseline extraction failed' }
    dotnet build (Join-Path $baselineRoot 'FuzzySharp/FuzzySharp.csproj') -c Release -f NET10.0 -p:AssemblyName=FuzzySharp.PerformanceBaseline -p:GeneratePackageOnBuild=false -v minimal
    if ($LASTEXITCODE) { throw 'Baseline build failed' }
    $baselineAssembly = Join-Path $baselineRoot 'FuzzySharp/bin/Release/net10.0/FuzzySharp.PerformanceBaseline.dll'
}
# Both settings travel as environment variables: BenchmarkDotNet's child build
# inherits those, but not MSBuild properties given on this command line.
$oldBaseline = $env:FuzzySharpPerformanceBaseline
$oldLodestarVersion = $env:LodestarFuzzyVersion
try {
    $env:FuzzySharpPerformanceBaseline = $baselineAssembly
    $env:LodestarFuzzyVersion = $LodestarVersion
    $project = Join-Path $PSScriptRoot 'FuzzySharp.Benchmarks.csproj'
    dotnet build $project -c Release -t:Rebuild -p:GeneratePackageOnBuild=false -v minimal
    if ($LASTEXITCODE) { throw 'Benchmark build failed' }
    $lodestar = (Get-ChildItem (Join-Path $PSScriptRoot 'bin/Release') -Recurse -Filter 'Lodestar.*.dll' |
        Sort-Object Name | ForEach-Object { "$($_.BaseName) $($_.VersionInfo.ProductVersion)" }) -join '; '
    $affinityText = if ($Affinity -gt 0) { "0x{0:X} (logical CPU {1})" -f $Affinity, [Math]::Log($Affinity, 2) } else { 'none' }
    @("Lodestar packages: $lodestar", "Raffinert revision: $(git -C $repo rev-parse HEAD)",
      "Before revision: $baselineCommit; default JIT: $DefaultJit; quick: $Quick",
      "Affinity: $affinityText; warmups: $WarmupCount; iterations: $IterationCount; target ms: $IterationTimeMs; launches: $LaunchCount",
      'No outlier removal; Lodestar scores compared with tolerance 1e-9; optional Before scores checked exactly.',
      (git -C $repo diff --stat)) | Set-Content (Join-Path $output 'run.txt')
    dotnet run --project $project -c Release --no-build -- --verify-lodestar > (Join-Path $output 'scores.csv')
    if ($LASTEXITCODE) { throw 'Score verification failed' }
    $differences = @(Import-Csv (Join-Path $output 'scores.csv') | Where-Object Equal -NE 'True')
    if ($differences.Count) { throw "Score differences found; inspect $output/scores.csv before timing" }
    dotnet run --project $project -c Release --no-build -- --verify-lodestar-extraction > (Join-Path $output 'extraction-check.txt')
    if ($LASTEXITCODE) { throw 'Extraction agreement check failed' }
    dotnet run --project $project -c Release --no-build -- --probe-lodestar-ties > (Join-Path $output 'ties.txt')
    if ($LASTEXITCODE) { throw 'Tie probe failed' }
    if (!$VerifyOnly) {
        $jitArguments = if ($DefaultJit) { @() } else { @('--envVars', 'DOTNET_TieredCompilation:0') }
        dotnet run --project $project -c Release --no-build -- --filter $Filter @affinityArguments @jitArguments --iterationCount $IterationCount --iterationTime $IterationTimeMs --warmupCount $WarmupCount --launchCount $LaunchCount --outliers DontRemove --artifacts (Join-Path $output 'benchmarks')
        if ($LASTEXITCODE) { throw 'Benchmark run failed' }
        $reports = @(Get-ChildItem (Join-Path $output 'benchmarks/results') -Filter '*report.csv')
        if (!$reports.Count) { throw 'No benchmark results' }
        foreach ($report in $reports) {
            if (@(Import-Csv $report.FullName | Where-Object Mean -NotMatch '\d').Count) { throw 'Missing benchmark measurements' }
        }
        $summaryArguments = @{ Results = $output; Output = (Join-Path $output 'summary.md') }
        if ($Against) { $summaryArguments.Against = $Against }
        & (Join-Path $PSScriptRoot 'Summarize-Comparison.ps1') @summaryArguments
    }
}
finally {
    $env:FuzzySharpPerformanceBaseline = $oldBaseline
    $env:LodestarFuzzyVersion = $oldLodestarVersion
}
Write-Host "Results: $output$(if (!$VerifyOnly) { "; summary: $(Join-Path $output 'summary.md')" })"
