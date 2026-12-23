#!/usr/bin/env pwsh
# The single verification command: run before every PR; CI runs the same script.
# Each kind of check is added here by the task that introduces it.
# CI runs it in parallel jobs, one part each (-Only, #475, ADR-0127); without -Only it runs every part, as before.
param(
    # backend, backend-content: build and tests, each of its own test projects (New-BackendFilter). frontend: the site's
    # lint, types and unit tests. e2e-<profile>-<n>: the site's build and Playwright in one profile, shard n of
    # $E2eShards in verify-lib.ps1 (#632). rest: docs, configs, secret scan, the backend format, the admin app and the
    # self-test.
    [ValidateSet('all', 'backend', 'backend-content', 'frontend', 'e2e-desktop-1', 'e2e-desktop-2', 'e2e-mobile-1', 'e2e-mobile-2', 'rest')]
    [string]$Only = 'all',
    # Prints the names of the steps the part would run without running them (scripts/verify-selftest.ps1 checks that
    # the parts together run every step).
    [switch]$List
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
$reports = Join-Path $root 'artifacts/test-results'
. (Join-Path $PSScriptRoot 'verify-lib.ps1')
$script:VerifyListOnly = $List.IsPresent
function In([string]$Part) { $Only -eq 'all' -or $Only -eq $Part }

if (In 'rest') {
    Step 'required docs' {
        $required = 'CLAUDE.md', 'README.md', 'docs/spec.md', 'docs/ROADMAP.md', 'docs/PROJECT_STATE.md',
        'docs/TESTING.md', 'docs/ARCHITECTURE.md', 'docs/telegram-bridge.md', 'docs/unified-accounts.md', 'docs/content-policy.md'
        $missing = $required | Where-Object { -not (Test-Path $_) }
        if ($missing) { throw "missing: $($missing -join ', ')" }
    }

    Step 'markdown links' {
        $broken = @()
        $files = Get-ChildItem -Recurse -File -Filter *.md |
            Where-Object { $_.FullName -notmatch '[\\/](node_modules|bin|obj|\.git|\.nuxt|\.output)[\\/]' -and $_.Name -ne 'CHANGELOG.md' }
        foreach ($file in $files) {
            $text = Get-Content -Raw -Encoding utf8 -LiteralPath $file.FullName
            foreach ($m in [regex]::Matches($text, '\]\(([^)\s]+)\)')) {
                $target = $m.Groups[1].Value
                if ($target -match '^(https?:|mailto:|#)') { continue }
                $path = ($target -split '#')[0]
                if (-not $path) { continue }
                if (-not (Test-Path (Join-Path $file.DirectoryName $path))) {
                    $broken += "$($file.FullName.Substring($root.Length + 1)): $target"
                }
            }
        }
        if ($broken) { throw "broken links:`n$($broken -join "`n")" }
    }

    Step 'ui specs' { & (Join-Path $PSScriptRoot 'ui-specs-test.ps1') }

    Step 'json files' {
        $files = Get-ChildItem -File -Filter *.json -Force
        $files += Get-ChildItem -File -Filter .*.json -Force
        foreach ($file in ($files | Sort-Object FullName -Unique)) {
            try { Get-Content -Raw -LiteralPath $file.FullName | ConvertFrom-Json | Out-Null }
            catch { throw "$($file.Name): $_" }
        }
    }

    Step 'repository layout' {
        # The skeleton from E01-01: every top-level part exists and docs/ARCHITECTURE.md describes it.
        $parts = [ordered]@{
            'backend'  = 'backend/Platform.slnx', 'backend/Directory.Build.props', 'backend/Directory.Packages.props'
            'frontend' = 'frontend/package.json', 'frontend/pnpm-lock.yaml', 'frontend/nuxt.config.ts'
            'admin'    = 'admin/package.json', 'admin/pnpm-lock.yaml', 'admin/vite.config.ts'
        }
        $files = @($parts.Values | ForEach-Object { $_ }) + 'global.json', '.editorconfig', '.prettierrc.json'
        $missing = $files | Where-Object { -not (Test-Path $_) }
        if ($missing) { throw "missing: $($missing -join ', ')" }
        $architecture = Get-Content -Raw -Encoding utf8 'docs/ARCHITECTURE.md'
        $undocumented = $parts.Keys | Where-Object { -not $architecture.Contains("``$_/``") }
        if ($undocumented) { throw "docs/ARCHITECTURE.md does not describe: $($undocumented -join ', ')" }
    }

    Step 'dev environment config' { & (Join-Path $PSScriptRoot 'dev-env-test.ps1') }

    Step 'dev environment smoke' {
        # Starts compose.yaml for real. Locally it is skipped when Docker is not running (or VERIFY_SKIP_DOCKER=1);
        # CI must always run it.
        $why = $null
        if ($env:VERIFY_SKIP_DOCKER -eq '1') { $why = 'VERIFY_SKIP_DOCKER=1' }
        elseif (-not (Get-Command docker -ErrorAction SilentlyContinue)) { $why = 'docker is not installed' }
        else {
            $state = Get-DockerState
            # A hung daemon is not a machine without Docker: the step fails, as the container tests do (#333).
            if ($state -eq 'hung') { throw 'Docker is not responding: docker info did not finish. Restart Docker or set VERIFY_SKIP_DOCKER=1' }
            if ($state -eq 'down') { $why = 'the Docker daemon is not running' }
        }
        if ($why -and $env:CI) { throw "CI must run the dev environment smoke test: $why" }
        if ($why) { Skip-Step $why }
        & (Join-Path $PSScriptRoot 'dev-env-test.ps1') -Smoke
    }

    Step 'deploy config' { & (Join-Path $PSScriptRoot 'deploy-test.ps1') }
    # The database backups (E17-16, ADR-0267, docs/RUNBOOK.md): the stand's backup scripts dump a seeded PostgreSQL and
    # restore it into a fresh one, also through an S3 bucket (MinIO). Needs Docker: skipped locally without it, as the dev
    # environment smoke; CI must run it.
    Step 'backup restore' {
        $why = $null
        if ($env:VERIFY_SKIP_DOCKER -eq '1') { $why = 'VERIFY_SKIP_DOCKER=1' }
        elseif (-not (Get-Command docker -ErrorAction SilentlyContinue)) { $why = 'docker is not installed' }
        else {
            $state = Get-DockerState
            if ($state -eq 'hung') { throw 'Docker is not responding: docker info did not finish. Restart Docker or set VERIFY_SKIP_DOCKER=1' }
            if ($state -eq 'down') { $why = 'the Docker daemon is not running' }
        }
        if ($why -and $env:CI) { throw "CI must run the restore test of the backups: $why" }
        if ($why) { Skip-Step $why }
        & (Join-Path $PSScriptRoot 'backup-test.ps1')
    }

    # The load test (E17-05, ADR-0262): the scenarios and their thresholds; the run itself is the smoke inside the deploy
    # smoke test and the manual workflow load.yml (docs/LOAD_TESTING.md).
    Step 'load test config' { & (Join-Path $PSScriptRoot 'load-test.ps1') -Static }

    Step 'deploy smoke' {
        # Builds the images, then deploys, upgrades and rolls back the stage compose file on this Docker (E01-03). It takes
        # minutes, so CI runs it in its own job (images / build, checked by the deploy config step and the self-test),
        # not inside verify; locally it runs with VERIFY_IMAGES=1.
        if ($env:VERIFY_IMAGES -ne '1') { Skip-Step 'runs in CI job images / build; set VERIFY_IMAGES=1 to run it here' }
        & (Join-Path $PSScriptRoot 'deploy-test.ps1') -Smoke
    }

    Step 'secret scan' {
        # gitleaks over every file git would commit (scripts/secret-scan.ps1, docs/CONFIG.md). Locally it is skipped
        # when gitleaks is not installed; CI installs it and must always run it.
        if (-not (Get-Command gitleaks -ErrorAction SilentlyContinue)) {
            if ($env:CI) { throw 'CI must run the secret scan: gitleaks is not installed' }
            Skip-Step 'gitleaks is not installed (https://github.com/gitleaks/gitleaks#installing)'
        }
        & (Join-Path $PSScriptRoot 'secret-scan.ps1')
    }

    # The dependency scanner (E17-06, ADR-0263): NuGet audit settings of the backend build, pnpm audit of the site and
    # the admin panel against scripts/dependency-audit-exceptions.json. Needs the npm registry, so it runs online.
    Step 'dependency audit' { & (Join-Path $PSScriptRoot 'dependency-audit.ps1') }
}

$solution = Get-ChildItem -Path backend -Filter *.sln* -ErrorAction SilentlyContinue | Select-Object -First 1
if ($solution) {
    $backend = (In 'backend') -or (In 'backend-content')
    $target = $solution.FullName
    if ($backend -and $Only -ne 'all') { $target = New-BackendFilter $target $Only (Join-Path $root 'artifacts') }
    if ($backend) { Step 'backend build' { dotnet build $target --nologo -v q -warnaserror } }
    # Needs no build and takes about two minutes: part rest has the time (#627).
    if (In 'rest') { Step 'backend format' { dotnet format $solution.FullName --verify-no-changes -v q } }
    if ($backend) { Step 'backend tests' { Invoke-DotnetTest $target (Join-Path $reports 'backend') } }
}

# The profile and the shard of a part e2e-<profile>-<n> (#632); a run without -Only is not sharded.
$e2eProfile, $e2eShard = if ($Only -match '^e2e-(\w+)-(\d+)$') { $Matches[1], [int]$Matches[2] } else { $null, 0 }

foreach ($app in 'frontend', 'admin') {
    # The site: lint, types and unit tests in part frontend; its build and Playwright, half of one profile per part, in
    # e2e-desktop-1 to e2e-mobile-2. The admin app takes seconds and runs whole in part rest.
    $checks = if ($app -eq 'frontend') { In 'frontend' } else { In 'rest' }
    $profiles = @('desktop', 'mobile' | Where-Object { if ($app -eq 'frontend') { $Only -eq 'all' -or $e2eProfile -eq $_ } else { In 'rest' } })
    if (-not $checks -and -not $profiles) { continue }
    if (Test-Path "$app/package.json") {
        Push-Location $app
        try {
            Step "$app install" { pnpm install --frozen-lockfile --silent }
            if ($checks) {
                Step "$app lint" { pnpm run --if-present lint }
                Step "$app typecheck" { pnpm run --if-present typecheck }
            }
            if ($profiles) { Step "$app build" { pnpm run --silent build } }
            if ($checks) { Step "$app unit tests" { pnpm run --if-present test } }
            if ($profiles) {
                $shard = if ($e2eShard) { "$e2eShard/$script:E2eShards" }
                Step "$app e2e ($($profiles -join ' + ')$(if ($shard) { ", shard $shard" }))" {
                    # Playwright against the build above in the profiles desktop and mobile (E01-16, docs/TESTING.md); a
                    # part with one profile passes --project and its --shard. Only Chromium is installed (headless shell, reused when
                    # present). Its system libraries on the Linux CI runner are prepared by ci.yml from a cache
                    # (scripts/ci/playwright-deps.sh, #302), not by Playwright here.
                    pnpm exec playwright install chromium --only-shell
                    if ($LASTEXITCODE) { throw "playwright install: exit code $LASTEXITCODE" }
                    $projects = @(if ($profiles.Count -eq 1) { "--project=$($profiles[0])" })
                    $shards = @(if ($shard) { "--shard=$shard" })
                    pnpm run e2e @projects @shards
                }
            }
            # The performance budget of the home page and a post page (E17-04, ADR-0261): Lighthouse CI on the mobile
            # profile's conditions, so it runs with the mobile e2e tests, once: in their last shard.
            if ($app -eq 'frontend' -and $profiles -contains 'mobile' -and $e2eShard -in 0, $script:E2eShards) {
                Step 'frontend performance budget' { pnpm run --silent perf }
            }
        }
        finally { Pop-Location }
    }
}

if (In 'rest') { Step 'verify self-test' { & (Join-Path $PSScriptRoot 'verify-selftest.ps1') } }

if ($List) { exit 0 }
exit (Complete-Verify $reports)
