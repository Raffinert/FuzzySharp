param(
    [int]$Affinity = 1024,
    [int]$IterationCount = 7,
    [int]$IterationTimeMs = 200,
    # 0 selects 5 warmups with DOTNET_TieredCompilation=0, or 20 with the default JIT. Under a
    # single-CPU affinity the default JIT was observed to tier up only after several seconds
    # in a process, so five 200 ms warmups let that transition land inside measurements.
    [int]$WarmupCount = 0,
    [int]$LaunchCount = 2,
    [string[]]$Filter = @('*LodestarComparisonBenchmarks*'),
    [string]$BaselineRef = '',
    [switch]$DefaultJit,
    [switch]$VerifyOnly
)
$ErrorActionPreference = 'Stop'
# Under default JIT, millisecond-scale 1024-unit workloads tier up in several
# stages and need about 50 warmups (CharFastPaths-README, Default JIT section).
if ($WarmupCount -le 0) { $WarmupCount = if ($DefaultJit) { 50 } else { 5 } }
$repo = Split-Path -Parent $PSScriptRoot
$revision = '52d30eae62e4222014d789d30dd0de8c5e07bb4d'
$source = Join-Path $repo 'artifacts/lodestar-source'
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
if (!(Test-Path -LiteralPath (Join-Path $source '.git'))) {
    git clone --filter=blob:none --no-checkout https://github.com/CyrilB1531/lodestar.git $source
    if ($LASTEXITCODE) { throw 'Lodestar clone failed' }
}
git -C $source sparse-checkout set src/Lodestar.Fuzzy src/Lodestar.Text src/Lodestar.Abstractions src/Shared
if ($LASTEXITCODE) { throw 'Sparse checkout failed' }
git -C $source fetch origin $revision --depth 1
if ($LASTEXITCODE) { throw 'Cannot fetch pinned Lodestar revision' }
git -C $source checkout --detach $revision
if ($LASTEXITCODE) { throw 'Lodestar checkout failed' }
dotnet build (Join-Path $source 'src/Lodestar.Fuzzy/Lodestar.Fuzzy.csproj') -c Release -f net10.0 -p:GeneratePackageOnBuild=false -v minimal
if ($LASTEXITCODE) { throw 'Lodestar build failed' }
$oldRoot = $env:FuzzySharpLodestarRoot
$oldBaseline = $env:FuzzySharpPerformanceBaseline
try {
    $env:FuzzySharpLodestarRoot = Join-Path $source 'src/Lodestar.Fuzzy/bin/Release/net10.0'
    $env:FuzzySharpPerformanceBaseline = $baselineAssembly
    $project = Join-Path $PSScriptRoot 'FuzzySharp.Benchmarks.csproj'
    dotnet build $project -c Release -t:Rebuild -p:GeneratePackageOnBuild=false -v minimal
    if ($LASTEXITCODE) { throw 'Benchmark build failed' }
    @("Lodestar revision: $revision", "Raffinert revision: $(git -C $repo rev-parse HEAD)",
      "Before revision: $baselineCommit; default JIT: $DefaultJit",
      "Affinity: $Affinity; warmups: $WarmupCount; iterations: $IterationCount; target ms: $IterationTimeMs; launches: $LaunchCount",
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
        dotnet run --project $project -c Release --no-build -- --filter $Filter --affinity $Affinity @jitArguments --iterationCount $IterationCount --iterationTime $IterationTimeMs --warmupCount $WarmupCount --launchCount $LaunchCount --outliers DontRemove --artifacts (Join-Path $output 'benchmarks')
        if ($LASTEXITCODE) { throw 'Benchmark run failed' }
        $reports = @(Get-ChildItem (Join-Path $output 'benchmarks/results') -Filter '*report.csv')
        if (!$reports.Count) { throw 'No benchmark results' }
        foreach ($report in $reports) {
            if (@(Import-Csv $report.FullName | Where-Object Mean -NotMatch '\d').Count) { throw 'Missing benchmark measurements' }
        }
    }
}
finally {
    $env:FuzzySharpLodestarRoot = $oldRoot
    $env:FuzzySharpPerformanceBaseline = $oldBaseline
}
Write-Host "Results: $output"
