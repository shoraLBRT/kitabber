#!/usr/bin/env pwsh
# The dependency scanner (E17-06, ADR-0263), run as a step of scripts/verify.ps1 (part rest).
# - Backend: NuGet audit runs inside every restore and build (backend/Directory.Build.props); this step only checks that
#   its settings are still in place, so a vulnerable package fails the backend build.
# - Site and admin panel: `pnpm audit` over each lockfile against the npm advisories. A critical advisory anywhere in
#   the tree fails, and so does a high one in what ships (`--prod`), unless scripts/dependency-audit-exceptions.json
#   names the package for that app with a reason, an issue and a date it expires on. An expired or unused exception
#   fails too, so the list never outlives its reason.
param([string]$Exceptions = (Join-Path $PSScriptRoot 'dependency-audit-exceptions.json'))
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$problems = [System.Collections.Generic.List[string]]::new()

# 1. NuGet audit settings.
$props = Get-Content -Raw -Encoding utf8 (Join-Path $root 'backend/Directory.Build.props')
foreach ($setting in '<NuGetAudit>true</NuGetAudit>', '<NuGetAuditMode>all</NuGetAuditMode>', '<NuGetAuditLevel>low</NuGetAuditLevel>') {
    if (-not $props.Contains($setting)) { $problems.Add("backend/Directory.Build.props must keep $setting") }
}
foreach ($code in 'NU1901', 'NU1902', 'NU1903', 'NU1904') {
    if ($props -notmatch "<WarningsAsErrors>[^<]*\b$code\b") { $problems.Add("backend/Directory.Build.props must treat $code as an error") }
}

# 2. pnpm audit of each app.
# An empty list `[]` is one empty array in Windows PowerShell; the filter enumerates it into nothing.
$allowed = @(Get-Content -Raw -Encoding utf8 $Exceptions | ConvertFrom-Json | Where-Object { $_ })
$today = (Get-Date).ToUniversalTime().Date
$used = [System.Collections.Generic.HashSet[string]]::new()
foreach ($entry in $allowed) {
    foreach ($field in 'app', 'package', 'reason', 'issue', 'until') {
        if ([string]::IsNullOrWhiteSpace($entry.$field)) { $problems.Add("exception $($entry.app)/$($entry.package): no $field") }
    }
    if ($entry.until -and [datetime]::ParseExact($entry.until, 'yyyy-MM-dd', $null) -lt $today) {
        $problems.Add("exception $($entry.app)/$($entry.package) expired on $($entry.until): fix it or renew it with a reason ($($entry.issue))")
    }
}

function Get-Advisories([string]$App, [string[]]$Extra) {
    Push-Location (Join-Path $root $App)
    try {
        $json = & { $ErrorActionPreference = 'Continue'; pnpm audit --json @Extra 2>$null } | Out-String
        $global:LASTEXITCODE = 0
    }
    finally { Pop-Location }
    $report = $json | ConvertFrom-Json
    if ($report.PSObject.Properties.Name -contains 'error' -or $null -eq $report.advisories) {
        throw "pnpm audit of $App gave no report (offline?): $($json.Substring(0, [Math]::Min(300, $json.Length)))"
    }
    @($report.advisories.PSObject.Properties.Value)
}

$counts = @()
foreach ($app in 'frontend', 'admin') {
    $all = Get-Advisories $app @()
    $shipped = Get-Advisories $app @('--prod')
    foreach ($advisory in $all | Where-Object severity -EQ 'critical') {
        $problems.Add("${app}: critical $($advisory.github_advisory_id) in $($advisory.module_name) $($advisory.vulnerable_versions) (fixed in $($advisory.patched_versions))")
    }
    foreach ($advisory in $shipped | Where-Object severity -EQ 'high') {
        $exception = $allowed | Where-Object { $_.app -eq $app -and $_.package -eq $advisory.module_name } | Select-Object -First 1
        if ($exception) { [void]$used.Add("$app/$($advisory.module_name)"); continue }
        $problems.Add("${app}: high $($advisory.github_advisory_id) in $($advisory.module_name) $($advisory.vulnerable_versions) (fixed in $($advisory.patched_versions)) ships with the app")
    }
    $counts += "${app}: $(@($all).Count) advisories, $(@($shipped).Count) in what ships"
}
foreach ($entry in $allowed | Where-Object { -not $used.Contains("$($_.app)/$($_.package)") }) {
    $problems.Add("exception $($entry.app)/$($entry.package) is no longer needed: remove it from $(Split-Path -Leaf $Exceptions)")
}

if ($problems.Count) {
    $problems | ForEach-Object { Write-Host "  $_" }
    throw "dependency audit: $($problems.Count) problem(s)"
}
Write-Host "dependency audit: NuGet audit on; $($counts -join '; ')"
