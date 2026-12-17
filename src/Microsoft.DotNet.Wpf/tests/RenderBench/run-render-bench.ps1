<#
.SYNOPSIS
    Builds and runs WpfRenderBench across one or more rendering backends using the locally built wpfgfx_cor3.dll.
.EXAMPLE
    .\run-render-bench.ps1 -Backends d3d9,sw -OutputRoot C:\temp\m0-baseline
    .\run-render-bench.ps1 -Backends d3d12,d3d12-warp -CompareBaseline C:\temp\m0-baseline\d3d9 -OutputRoot C:\temp\m2
#>
param(
    [string[]]$Backends = @("d3d9"),
    [ValidateSet("all", "visual", "bench", "hittest", "wuc", "interactive")]
    [string]$Mode = "all",
    [int]$Frames = 75,
    [string]$Configuration = "Release",
    [string]$OutputRoot = "",
    [string]$CompareBaseline = "",
    [string]$Filter = "",
    [switch]$RebuildWpfGfx
)

$ErrorActionPreference = "Stop"
$repoRoot = (Resolve-Path "$PSScriptRoot\..\..\..\..").Path
$benchDir = $PSScriptRoot
$wpfgfxDll = Join-Path $repoRoot "artifacts\bin\wpfgfx\x64\$Configuration\wpfgfx_cor3.dll"

if ([string]::IsNullOrWhiteSpace($OutputRoot)) {
    $OutputRoot = Join-Path $repoRoot "artifacts\renderbench\$(Get-Date -Format 'yyyyMMdd-HHmmss')"
}

if ($RebuildWpfGfx -or -not (Test-Path $wpfgfxDll)) {
    Write-Host "Building wpfgfx_cor3.dll ($Configuration|x64)..." -ForegroundColor Cyan
    & (Join-Path $repoRoot "build.cmd") `
        -projects (Join-Path $repoRoot "src\Microsoft.DotNet.Wpf\src\WpfGfx\core\dll\wpfgfx.vcxproj") `
        -configuration $Configuration -platform x64 /p:Platform=x64
    if ($LASTEXITCODE -ne 0) { throw "wpfgfx build failed with exit code $LASTEXITCODE" }
}

Write-Host "Building WpfRenderBench ($Configuration)..." -ForegroundColor Cyan
dotnet build (Join-Path $benchDir "WpfRenderBench.csproj") -c $Configuration --nologo
if ($LASTEXITCODE -ne 0) { throw "WpfRenderBench build failed with exit code $LASTEXITCODE" }

$benchExe = Join-Path $benchDir "bin\$Configuration\net11.0-windows\WpfRenderBench.exe"
New-Item -ItemType Directory -Force -Path $OutputRoot | Out-Null

$reports = @{}
foreach ($backend in $Backends) {
    $outDir = Join-Path $OutputRoot $backend
    Write-Host "`n================ Running backend: $backend ================" -ForegroundColor Green
    $cliArgs = @(
        "--mode", $Mode,
        "--backend", $backend,
        "--wpfgfx", $wpfgfxDll,
        "--output", $outDir,
        "--frames", $Frames.ToString()
    )
    if (-not [string]::IsNullOrWhiteSpace($CompareBaseline)) {
        $cliArgs += @("--compare", $CompareBaseline)
    }
    if (-not [string]::IsNullOrWhiteSpace($Filter)) {
        $cliArgs += @("--filter", $Filter)
    }

    & $benchExe @cliArgs
    if ($LASTEXITCODE -ne 0) {
        Write-Warning "WpfRenderBench exited with $LASTEXITCODE for backend '$backend'"
    }

    $jsonFile = Join-Path $outDir "results.json"
    if (Test-Path $jsonFile) {
        $reports[$backend] = Get-Content $jsonFile -Raw | ConvertFrom-Json
    }
}

# Produce combined side-by-side comparison markdown if multiple backends ran
if ($reports.Count -gt 1) {
    $summaryPath = Join-Path $OutputRoot "comparison.md"
    $lines = [System.Collections.Generic.List[string]]::new()
    $lines.Add("# WpfRenderBench Side-by-Side Comparison")
    $lines.Add("")
    $backendList = @($reports.Keys)
    $header = "| Benchmark | " + (($backendList | ForEach-Object { "$_ Mean (ms) | $_ FPS" }) -join " | ") + " |"
    $sep    = "|---|" + (($backendList | ForEach-Object { "---:|---:" }) -join "|") + "|"
    $lines.Add($header)
    $lines.Add($sep)

    $first = $reports[$backendList[0]]
    foreach ($bm in $first.Benchmarks) {
        $row = "| ``$($bm.Name)`` | "
        $cells = foreach ($b in $backendList) {
            $match = $reports[$b].Benchmarks | Where-Object { $_.Name -eq $bm.Name } | Select-Object -First 1
            if ($match) { "$($match.MeanFrameMs) | $($match.Fps)" } else { "- | -" }
        }
        $row += ($cells -join " | ") + " |"
        $lines.Add($row)
    }

    $lines -join "`n" | Set-Content -Path $summaryPath -Encoding UTF8
    Write-Host "`nCombined comparison written to: $summaryPath" -ForegroundColor Cyan
}
