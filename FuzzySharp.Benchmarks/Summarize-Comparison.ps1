<#
.SYNOPSIS
    Summarizes a Before/current/Lodestar benchmark run as Markdown, and optionally
    compares it with an earlier run.

.DESCRIPTION
    -Results and -Against accept a Compare-Lodestar.ps1 output folder (with
    benchmarks/results) or a BenchmarkDotNet artifacts folder (with results).
    Rows are matched by their benchmark parameters. Against an earlier run, each
    method's change is also divided by Before's change: Before is the same
    assembly in both runs, so its ratio estimates the machine's drift.
#>
param(
    [Parameter(Mandatory)] [string]$Results,
    [string]$Against = '',
    [string]$Output = '',
    # Rows whose 99.9% CI half-width exceeds this share of the mean are listed as noisy.
    [double]$NoiseThreshold = 0.05,
    # Current means above Before by more than this factor are listed as regressions.
    [double]$RegressionFactor = 1.05,
    [switch]$FailOnRegression
)
$ErrorActionPreference = 'Stop'
$culture = [Globalization.CultureInfo]::InvariantCulture
$parameterNames = @('Scenario', 'Operation', 'Count', 'Limit', 'Length', 'Unicode', 'Weighted')

function Resolve-ResultsFolder([string]$path) {
    foreach ($candidate in @((Join-Path $path 'benchmarks/results'), (Join-Path $path 'results'), $path)) {
        if (Get-ChildItem $candidate -Filter '*-report.csv' -ErrorAction SilentlyContinue) { return $candidate }
    }
    throw "No BenchmarkDotNet *-report.csv under $path"
}

function ConvertTo-Nanoseconds([string]$value) {
    $parts = $value.Trim().Split(' ', [StringSplitOptions]::RemoveEmptyEntries)
    if ($parts.Count -ne 2) { return [double]::NaN }
    $factor = switch -Regex ($parts[1]) { '^ns$' { 1 } '^(us|μs|µs)$' { 1e3 } '^ms$' { 1e6 } '^s$' { 1e9 } default { [double]::NaN } }
    [double]::Parse($parts[0], $culture) * $factor
}

function Format-Time([double]$ns) {
    if ([double]::IsNaN($ns)) { return '—' }
    if ($ns -ge 1e6) { return ($ns / 1e6).ToString('N2', $culture) + ' ms' }
    if ($ns -ge 1e4) { return ($ns / 1e3).ToString('N2', $culture) + ' µs' }
    $ns.ToString('N1', $culture) + ' ns'
}

function Format-Ratio([double]$value) {
    if ([double]::IsNaN($value) -or [double]::IsInfinity($value)) { '—' } else { $value.ToString('N2', $culture) + '×' }
}

# Mean of $numerator over mean of $denominator, NaN when either row is missing.
function Get-Ratio($numerator, $denominator) {
    if (!$numerator -or !$denominator) { return [double]::NaN }
    $numerator.Mean / $denominator.Mean
}

# Groups rows by suite and parameters: suite -> key -> method -> row.
function Read-Run([string]$path) {
    $groups = [ordered]@{}
    foreach ($file in Get-ChildItem (Resolve-ResultsFolder $path) -Filter '*-report.csv' | Sort-Object Name) {
        $suite = ($file.BaseName -replace '-report$', '') -replace '^.*\.', ''
        foreach ($row in Import-Csv $file.FullName) {
            $names = @($parameterNames | Where-Object { $row.PSObject.Properties[$_] -and $row.$_ -ne '' })
            $key = ($names | ForEach-Object { "$_=$($row.$_)" }) -join ', '
            if (!$groups.Contains($suite)) { $groups[$suite] = [ordered]@{} }
            if (!$groups[$suite].Contains($key)) { $groups[$suite][$key] = @{} }
            $groups[$suite][$key][$row.Method] = [pscustomobject]@{
                Mean = ConvertTo-Nanoseconds $row.Mean; Error = ConvertTo-Nanoseconds $row.Error; Allocated = $row.Allocated }
        }
    }
    $groups
}

function Get-Verdict($current, $rival) {
    if (!$current -or !$rival) { return '' }
    if ($current.Mean + $current.Error -lt $rival.Mean - $rival.Error) { return 'win' }
    if ($current.Mean - $current.Error -gt $rival.Mean + $rival.Error) { return 'loss' }
    'overlap'
}

$run = Read-Run $Results
$lines = [Collections.Generic.List[string]]::new()
$noisy = [Collections.Generic.List[string]]::new()
$regressions = [Collections.Generic.List[string]]::new()
$verdicts = @{ win = 0; loss = 0; overlap = 0 }

foreach ($suite in $run.Keys) {
    $methods = @('Before', 'Raffinert', 'Lodestar') | Where-Object { $m = $_; @($run[$suite].Values | Where-Object { $_.ContainsKey($m) }).Count }
    $lines.Add("## $suite"); $lines.Add('')
    $header = '| Parameters | ' + (($methods | ForEach-Object { if ($_ -eq 'Raffinert') { 'Current' } else { $_ } }) -join ' | ')
    $divider = '| --- | ' + (($methods | ForEach-Object { '---:' }) -join ' | ')
    if ($methods -contains 'Before') { $header += ' | Before / current'; $divider += ' | ---:' }
    if ($methods -contains 'Lodestar') { $header += ' | Lodestar / current | vs Lodestar'; $divider += ' | ---: | ---' }
    $header += ' | Allocated |'; $divider += ' | --- |'
    $lines.Add($header); $lines.Add($divider)
    foreach ($key in $run[$suite].Keys) {
        $group = $run[$suite][$key]
        foreach ($method in $group.Keys) {
            $row = $group[$method]
            if ($row.Error / $row.Mean -gt $NoiseThreshold) { $noisy.Add("$suite [$key] $method ±$((100 * $row.Error / $row.Mean).ToString('N1', $culture))%") }
        }
        $current = $group['Raffinert']
        $cells = @($methods | ForEach-Object { if ($group[$_]) { Format-Time $group[$_].Mean } else { '—' } })
        $line = "| $key | " + ($cells -join ' | ')
        if ($methods -contains 'Before') {
            $line += ' | ' + (Format-Ratio (Get-Ratio $group['Before'] $current))
            if ($current -and $group['Before'] -and $current.Mean -gt $RegressionFactor * $group['Before'].Mean) {
                $regressions.Add("$suite [$key] current $(Format-Time $current.Mean) vs Before $(Format-Time $group['Before'].Mean)")
            }
        }
        if ($methods -contains 'Lodestar') {
            $verdict = Get-Verdict $current $group['Lodestar']
            if ($verdict) { $verdicts[$verdict]++ }
            $line += ' | ' + (Format-Ratio (Get-Ratio $group['Lodestar'] $current)) + " | $verdict"
        }
        $line += ' | ' + (($methods | ForEach-Object { if ($group[$_]) { $group[$_].Allocated } else { '—' } }) -join ' / ') + ' |'
        $lines.Add($line)
    }
    $lines.Add('')
}

$summary = [Collections.Generic.List[string]]::new()
$summary.Add("# Benchmark summary"); $summary.Add('')
$summary.Add("Results: ``$Results``. Times are means; ratios divide the two means; ""vs Lodestar"" compares 99.9% confidence intervals.")
$summary.Add('')
if ($verdicts.win + $verdicts.loss + $verdicts.overlap) {
    $summary.Add("- Against Lodestar: $($verdicts.win) wins, $($verdicts.loss) losses, $($verdicts.overlap) overlapping intervals.")
}
$summary.Add("- More than $((($RegressionFactor - 1) * 100).ToString('N0', $culture))% slower than Before: $(if ($regressions.Count) { $regressions.Count } else { 'none' }).")
foreach ($item in $regressions) { $summary.Add("  - $item") }
$summary.Add("- Noisy rows (CI half-width above $(($NoiseThreshold * 100).ToString('N0', $culture))% of the mean; repeat them): $(if ($noisy.Count) { $noisy.Count } else { 'none' }).")
foreach ($item in $noisy) { $summary.Add("  - $item") }
$summary.Add('')

if ($Against) {
    $earlier = Read-Run $Against
    $lines.Add("## Change against ``$Against``"); $lines.Add('')
    $lines.Add('Ratios are this run / the earlier run. "Adjusted" divides by Before''s ratio, the same assembly in both runs, to remove machine drift.')
    $lines.Add('')
    $lines.Add('| Suite | Parameters | Before (drift) | Current | Current adjusted | Lodestar | Lodestar adjusted | Note |')
    $lines.Add('| --- | --- | ---: | ---: | ---: | ---: | ---: | --- |')
    foreach ($suite in $run.Keys) {
        if (!$earlier.Contains($suite)) { continue }
        foreach ($key in $run[$suite].Keys) {
            if (!$earlier[$suite].Contains($key)) { continue }
            $now = $run[$suite][$key]; $then = $earlier[$suite][$key]
            $drift = Get-Ratio $now['Before'] $then['Before']
            $currentChange = Get-Ratio $now['Raffinert'] $then['Raffinert']
            $lodestarChange = Get-Ratio $now['Lodestar'] $then['Lodestar']
            # A noisy Before makes the drift estimate, and so the adjusted columns, unreliable.
            $note = if (@($now['Before'], $then['Before'] | Where-Object { $_ -and $_.Error / $_.Mean -gt $NoiseThreshold }).Count) { 'noisy Before: use raw ratios' } else { '' }
            $lines.Add("| $suite | $key | $(Format-Ratio $drift) | $(Format-Ratio $currentChange) | $(Format-Ratio ($currentChange / $drift)) | $(Format-Ratio $lodestarChange) | $(Format-Ratio ($lodestarChange / $drift)) | $note |")
        }
    }
    $lines.Add('')
}

$markdown = ($summary + $lines) -join [Environment]::NewLine
if ($Output) { Set-Content -LiteralPath $Output -Value $markdown -Encoding utf8 } else { $markdown }
if ($FailOnRegression -and $regressions.Count) { exit 1 }
