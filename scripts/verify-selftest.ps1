#!/usr/bin/env pwsh
# Self-test of the verification itself (E01-02), run as a step of scripts/verify.ps1:
# - a failing step (a failed test or linter) makes verify exit non-zero and shows up in the run summary;
# - test reports (TRX, JUnit) reach the run summary;
# - the linters really reject bad code;
# - the CI workflow runs verify.ps1 within 30 minutes (10 on the empty skeleton, E01-02; raised to 20 in #375 and to 30 in #468), with caches and test reports, in parallel parts that together run every step (#475);
# - a hung test process or Docker does not hang verify (#333);
# - the screen-spec check (scripts/ui-specs-test.ps1) rejects broken specs.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$shell = (Get-Process -Id $PID).Path
$temp = Join-Path ([System.IO.Path]::GetTempPath()) "verify-selftest-$PID"
$problems = @()

function Assert($condition, [string]$message) {
    if (-not $condition) { $script:problems += $message }
}

New-Item -ItemType Directory -Force $temp | Out-Null
try {
    # 1. The harness: failed steps fail the run and appear in the summary next to the test reports.
    $reports = Join-Path $temp 'reports'
    New-Item -ItemType Directory -Force (Join-Path $reports 'backend'), (Join-Path $reports 'frontend') | Out-Null
    Set-Content -Encoding utf8 (Join-Path $reports 'backend/sample.trx') @'
<?xml version="1.0" encoding="utf-8"?>
<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
  <ResultSummary outcome="Failed"><Counters total="3" executed="3" passed="2" failed="1" error="0" notExecuted="0" /></ResultSummary>
</TestRun>
'@
    # dotnet test names a colliding report run[1].trx: the brackets must not be read as a wildcard.
    Copy-Item -LiteralPath (Join-Path $reports 'backend/sample.trx') -Destination (Join-Path $reports 'backend/sample[1].trx')
    Set-Content -Encoding utf8 (Join-Path $reports 'frontend/junit.xml') @'
<?xml version="1.0" encoding="UTF-8"?>
<testsuites><testsuite name="a" tests="4" failures="0" errors="0" skipped="1" /></testsuites>
'@
    $lib = Join-Path $PSScriptRoot 'verify-lib.ps1'
    $run = Join-Path $temp 'run.ps1'
    Set-Content -Encoding utf8 $run @"
param([switch]`$Fail)
. '$lib'
Step 'passing step' { }
Step 'skipped step' { Skip-Step 'no tool' }
if (`$Fail) {
    Step 'throwing step' { throw 'boom' }
    Step 'exit code step' { & '$shell' -NoProfile -Command 'exit 3' }
}
exit (Complete-Verify '$reports')
"@
    $outerSummary = $env:GITHUB_STEP_SUMMARY
    foreach ($fail in $true, $false) {
        $summary = Join-Path $temp "summary-$fail.md"
        $env:GITHUB_STEP_SUMMARY = $summary
        $runArgs = @('-NoProfile', '-File', $run) + @(if ($fail) { '-Fail' })
        try { & $shell @runArgs | Out-Null; $code = $LASTEXITCODE }
        finally { $env:GITHUB_STEP_SUMMARY = $outerSummary }
        $text = if (Test-Path $summary) { Get-Content -Raw -Encoding utf8 $summary } else { '' }
        if ($fail) {
            Assert ($code -eq 1) "harness: a failing step must exit 1, got $code"
            Assert ($text.Contains('## verify: FAILED')) 'harness: summary must say FAILED'
            Assert ($text.Contains('| throwing step | **failed** |')) 'harness: summary must mark a throwing step'
            Assert ($text.Contains('| exit code step | **failed** |')) 'harness: summary must mark a non-zero exit code'
        }
        else {
            Assert ($code -eq 0) "harness: passing steps must exit 0, got $code"
            Assert ($text.Contains('## verify: OK')) 'harness: summary must say OK'
            Assert ($text.Contains('| skipped step | skipped |')) 'harness: a skipped step must show as skipped and not fail the run'
        }
        Assert ($text.Contains('| backend/sample.trx | 3 | 2 | 1 | 0 |')) 'harness: TRX report must reach the summary'
        Assert ($text.Contains('| backend/sample[1].trx | 3 | 2 | 1 | 0 |')) 'harness: a report named with brackets must reach the summary'
        Assert ($text.Contains('| frontend/junit.xml | 4 | 3 | 0 | 1 |')) 'harness: JUnit report must reach the summary'
    }
    $global:LASTEXITCODE = 0

    # 2. The linters reject bad code (skipped for an app whose dependencies are not installed).
    # Native tools write to stderr; Windows PowerShell would turn that into a terminating error under Stop.
    $ErrorActionPreference = 'Continue'
    foreach ($app in 'frontend', 'admin') {
        $dir = Join-Path $root $app
        if (-not (Test-Path (Join-Path $dir 'node_modules'))) { continue }
        $bad = Join-Path $dir "verify-selftest-$PID.ts"
        Set-Content -Encoding utf8 $bad "export const  a: any=1`n"
        Push-Location $dir
        try {
            $out = pnpm exec eslint $bad 2>&1 | Out-String
            Assert ($LASTEXITCODE -ne 0 -and $out.Contains('no-explicit-any')) "${app}: ESLint must reject an explicit any"
            $out = pnpm exec prettier --check $bad 2>&1 | Out-String
            Assert ($LASTEXITCODE -ne 0) "${app}: Prettier must reject unformatted code"
        }
        finally { Pop-Location; Remove-Item -Force $bad; $global:LASTEXITCODE = 0 }
    }
    if (Get-Command dotnet -ErrorAction SilentlyContinue) {
        $cs = Join-Path $temp 'cs'
        New-Item -ItemType Directory -Force $cs | Out-Null
        Copy-Item (Join-Path $root '.editorconfig') $cs
        Set-Content -Encoding utf8 (Join-Path $cs 'Bad.cs') "namespace Bad;`npublic   class Bad{  }`n"
        dotnet format whitespace $cs --folder --verify-no-changes -v q 2>&1 | Out-Null
        Assert ($LASTEXITCODE -ne 0) 'backend: dotnet format must reject unformatted code'
        $global:LASTEXITCODE = 0
    }

    # 2a. Nothing hangs verify (#333). A tiny test project that never ends, in a test or before the first one (as a
    # container fixture did), run by the function verify.ps1 uses: the run ends, fails, names the test, leaves no process.
    . $lib
    if (Get-Command dotnet -ErrorAction SilentlyContinue) {
        $hang = Join-Path $temp 'hang'
        New-Item -ItemType Directory -Force $hang | Out-Null
        Copy-Item (Join-Path $root 'global.json') $hang
        [xml]$packages = Get-Content -Raw -Encoding utf8 (Join-Path $root 'backend/Directory.Packages.props')
        $references = foreach ($id in 'Microsoft.NET.Test.Sdk', 'xunit.runner.visualstudio', 'xunit.v3') {
            $version = $packages.SelectSingleNode("//*[local-name()='PackageVersion'][@Include='$id']").Version
            "<PackageReference Include=`"$id`" Version=`"$version`" />"
        }
        $project = 'VerifyHang'
        Set-Content -Encoding utf8 (Join-Path $hang "$project.csproj") @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType><ImplicitUsings>enable</ImplicitUsings>
    <IsTestProject>true</IsTestProject><IsTestingPlatformApplication>false</IsTestingPlatformApplication>
  </PropertyGroup>
  <ItemGroup>$references</ItemGroup>
</Project>
"@
        Set-Content -Encoding utf8 (Join-Path $hang 'HangingTests.cs') @'
[assembly: Xunit.AssemblyFixture(typeof(HangingFixture))]
public sealed class HangingFixture
{
    public HangingFixture()
    {
        var where = Environment.GetEnvironmentVariable("VERIFY_HANG");
        var errors = Directory.CreateDirectory(Environment.GetEnvironmentVariable("TEST_SERVER_ERRORS_DIR")!);
        File.WriteAllText(Path.Combine(errors.FullName, "sample.log"), "sample error");
        if (where == "fixture") Thread.Sleep(Timeout.Infinite);
        if (where == "docker") throw new InvalidOperationException("Docker is not responding: sample");
    }
}
public sealed class HangingTests
{
    [Xunit.Fact] public void Passes() { }
    [Xunit.Fact] public void NeverEnds()
    {
        File.WriteAllText(Environment.GetEnvironmentVariable("VERIFY_HANG_PID")!, Environment.ProcessId.ToString());
        if (Environment.GetEnvironmentVariable("VERIFY_HANG") != "none") Thread.Sleep(Timeout.Infinite);
    }
}
'@
        $out = dotnet build $hang --nologo -v q 2>&1 | Out-String
        if ($LASTEXITCODE) { Assert $false "hang: the sample test project must build: $out" }
        else {
            foreach ($where in 'test', 'fixture', 'docker', 'none') {
                $results = Join-Path $temp "hang-$where"
                # A job: if the timeout stopped working, the self-test must report it, not hang itself.
                $job = Start-Job -ArgumentList $lib, $hang, $results, $where -ScriptBlock {
                    param($lib, $target, $results, $where)
                    $env:VERIFY_HANG = $where
                    $env:VERIFY_HANG_PID = "$results.pid"
                    . $lib
                    Invoke-DotnetTest $target $results '10s' 2>&1 | Out-String
                    "exit code $LASTEXITCODE"
                }
                $ended = Wait-Job $job -Timeout 120
                $out = Receive-Job $job | Out-String
                Remove-Job $job -Force
                Assert $ended "hang in a ${where}: dotnet test must end by its hang timeout"
                # The errors of the test hosts stay with the reports of a failed run only (#363).
                $kept = Test-Path (Join-Path $results 'server-errors/sample.log')
                if ($where -eq 'none') {
                    Assert ($out.Contains('exit code 0')) "no hang: dotnet test must pass, got: $out"
                    Assert (-not $kept) 'server errors: a passed run must keep none'
                    continue
                }
                Assert $kept "server errors: a failed run ($where) must keep them"
                Assert ($out.Contains('exit code 1')) "hang in a ${where}: dotnet test must fail, got: $out"
                if ($where -eq 'test') {
                    Assert ($out.Contains('HangingTests.NeverEnds')) "hang in a test: the output must name it, got: $out"
                    Assert (Test-Path "$results.pid") 'hang in a test: the sample test must have run'
                    if (Test-Path "$results.pid") {
                        $left = Get-Process -Id ([int](Get-Content -Raw "$results.pid")) -ErrorAction SilentlyContinue |
                            Where-Object ProcessName -eq $project
                        Assert (-not $left) 'hang in a test: the test process must not stay behind'
                        $left | Stop-Process -Force -ErrorAction SilentlyContinue
                    }
                }
                if ($where -eq 'docker') {
                    Assert ([regex]::Matches($out, 'Docker is not responding: sample').Count -eq 1) "hung Docker: the output must give the reason once, got: $out"
                }
                # The dumps and the sequence file of a killed run lie next to the reports.
                try { $null = Get-TestReports $results }
                catch { Assert $false "hang in a ${where}: its files must not break the summary: $_" }
            }
        }
        $global:LASTEXITCODE = 0
    }
    # A fake docker: the shell itself, silent, failing or well.
    foreach ($case in @('Start-Sleep 60', 'hung', 3), @('exit 1', 'down', 60), @('exit 0', 'ok', 60)) {
        $state = Get-DockerState -TimeoutSeconds $case[2] -Executable $shell -Arguments "-NoProfile -Command `"$($case[0])`""
        Assert ($state -eq $case[1]) "docker state: '$($case[0])' must be '$($case[1])', got '$state'"
    }
    $verifyText = Get-Content -Raw -Encoding utf8 (Join-Path $PSScriptRoot 'verify.ps1')
    Assert ($verifyText.Contains('Invoke-DotnetTest $target') -and $verifyText -notmatch '(?m)^\s*dotnet test') 'verify.ps1: must run the backend tests through Invoke-DotnetTest, with its hang timeout'
    Assert ($verifyText.Contains('$state = Get-DockerState') -and $verifyText -notmatch 'docker info 2') 'verify.ps1: must ask Docker through Get-DockerState, with its timeout'

    # 3. The CI workflow calls this script and keeps within the limits of E01-02. Since #475 it runs the script in
    # parallel parts (verify.ps1 -Only <part>, one matrix job each), and the job verify, the status branch protection
    # requires, fails unless every part succeeded.
    $ci = Get-Content -Raw -Encoding utf8 (Join-Path $root '.github/workflows/ci.yml')
    Assert ($ci -match '(?m)^\s+run: \./scripts/verify\.ps1 -Only \$\{\{ matrix\.part \}\}\s*$') 'ci.yml: the part jobs must run ./scripts/verify.ps1 -Only <part>'
    $timeouts = @([regex]::Matches($ci, 'timeout-minutes:\s*(\d+)') | ForEach-Object { [int]$_.Groups[1].Value })
    Assert ($timeouts.Count -ge 2 -and -not ($timeouts | Where-Object { $_ -gt 30 })) 'ci.yml: every job must time out within 30 minutes'
    $verifyPath = Join-Path $PSScriptRoot 'verify.ps1'
    $parts = @((Get-Command $verifyPath).Parameters['Only'].Attributes |
            Where-Object { $_ -is [System.Management.Automation.ValidateSetAttribute] } |
            ForEach-Object { $_.ValidValues } | Where-Object { $_ -ne 'all' })
    $matrix = [regex]::Match($ci, '(?m)^\s+part:\s*\[([^\]]*)\]')
    $ciParts = @($matrix.Groups[1].Value -split ',' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    Assert ($parts -and (($ciParts | Sort-Object) -join ',') -eq (($parts | Sort-Object) -join ',')) "ci.yml: the matrix must run every part of verify.ps1 ($($parts -join ', '))"
    Assert (($ci -match '(?m)^  verify:\s*$') -and ($ci -match '(?m)^    needs: part\s*$') -and ($ci -match '(?m)^    if: always\(\)\s*$') -and
        ($ci -match 'needs\.part\.result') -and ($ci -match 'test "\$RESULT" = success')) 'ci.yml: job verify must need the parts, always run and fail unless they all succeeded'
    # The parts together run every step of the full verify.ps1, and each part runs something.
    $all = @(& $shell -NoProfile -File $verifyPath -List)
    Assert ($LASTEXITCODE -eq 0 -and $all.Count -gt 0) 'verify.ps1 -List must name the steps'
    $covered = @()
    foreach ($part in $parts) {
        $steps = @(& $shell -NoProfile -File $verifyPath -Only $part -List)
        Assert ($steps.Count -gt 0) "verify.ps1 -Only ${part}: runs no step"
        $covered += $steps
    }
    $global:LASTEXITCODE = 0
    $missed = @($all | Where-Object { $covered -notcontains $_ -and $_ -notmatch ' e2e \(' })
    Assert (-not $missed) "verify.ps1: no part runs $($missed -join ', ')"
    # #627: the backend format runs once, and every test project on disk runs in exactly one of the backend parts.
    Assert (@($covered | Where-Object { $_ -eq 'backend format' }).Count -eq 1) 'verify.ps1: the backend format must run in exactly one part'
    $backendParts = @($parts | Where-Object { $_ -like 'backend*' })
    $solution = Join-Path $root 'backend/Platform.slnx'
    $run = @(foreach ($part in $backendParts) {
            $filter = New-BackendFilter $solution $part (Join-Path $temp 'filters')
            (Get-Content -Raw -Encoding utf8 $filter | ConvertFrom-Json).solution.projects | ForEach-Object { Split-Path -Leaf $_ }
        })
    $testProjects = @(Get-ChildItem -Path (Join-Path $root 'backend') -Recurse -File -Filter *Tests.csproj | ForEach-Object Name)
    Assert ($testProjects.Count -gt 0) 'backend: no test projects found'
    foreach ($name in $testProjects) {
        $times = @($run | Where-Object { $_ -eq $name }).Count
        Assert ($times -eq 1) "verify.ps1: $name must run in exactly one of $($backendParts -join ', '), runs in $times"
    }
    foreach ($app in 'frontend', 'admin') {
        foreach ($viewport in 'desktop', 'mobile') {
            Assert ($covered | Where-Object { $_ -match "^$app e2e \(.*\b$viewport\b" }) "verify.ps1: no part runs the $app e2e tests in profile $viewport"
        }
    }
    # #632: every profile runs whole, each shard 1..N in exactly one part; without -Only nothing is sharded.
    $shardSteps = @($covered | Where-Object { $_ -match '^frontend e2e' } | Sort-Object)
    $expectedShards = @(foreach ($viewport in 'desktop', 'mobile') {
            1..$script:E2eShards | ForEach-Object { "frontend e2e ($viewport, shard $_/$script:E2eShards)" }
        }) | Sort-Object
    Assert (($shardSteps -join ';') -eq ($expectedShards -join ';')) "verify.ps1: the parts must run every e2e shard once: expected $($expectedShards -join '; '), got $($shardSteps -join '; ')"
    Assert (@($all | Where-Object { $_ -match '^frontend e2e' }) -join ';' -eq 'frontend e2e (desktop + mobile)') 'verify.ps1: without -Only the e2e tests must run whole, in both profiles'
    Assert ($verifyText.Contains('"--project=$($profiles[0])"') -and $verifyText.Contains('"--shard=$shard"') -and
        $verifyText.Contains('pnpm run e2e @projects @shards')) 'verify.ps1: a part must pass its profile and shard to Playwright'
    Assert (@($covered | Where-Object { $_ -eq 'frontend performance budget' }).Count -eq 1) 'verify.ps1: the performance budget must run in exactly one part'
    Assert ($ci -match '(?m)^\s+name: test-results-\$\{\{ matrix\.part \}\}\s*$') 'ci.yml: every part must upload its reports under its own name'
    Assert ($ci -match 'cache:\s*pnpm') 'ci.yml: pnpm store must be cached'
    Assert ($ci -match '\.nuget/packages') 'ci.yml: NuGet packages must be cached'
    Assert ($ci -match 'artifacts/test-results') 'ci.yml: test reports must be uploaded'
    Assert ($ci -match 'path: ~/\.cache/ms-playwright') 'ci.yml: Playwright browsers must be cached'
    # #302: Chromium's system packages come from cached .deb files, not from the Ubuntu mirror on every run.
    Assert (($ci -match 'scripts/ci/playwright-deps\.sh plan') -and ($ci -match 'scripts/ci/playwright-deps\.sh install') -and
        ($ci -match 'path: ~/\.cache/playwright-deps')) 'ci.yml: Playwright system packages must be installed from a cache'
    $verifyScript = Get-Content -Raw -Encoding utf8 (Join-Path $root 'scripts/verify.ps1')
    Assert ($verifyScript -notmatch '--with-deps') 'verify.ps1: --with-deps would hit the Ubuntu mirror on every CI run'

    # 3a. verify.ps1 runs the client tests (E01-16): unit tests, then Playwright in both profiles after the build.
    $verify = Get-Content -Raw -Encoding utf8 (Join-Path $PSScriptRoot 'verify.ps1')
    foreach ($expected in 'pnpm run --if-present test', 'pnpm run e2e', 'pnpm exec playwright install chromium') {
        Assert $verify.Contains($expected) "verify.ps1: must run '$expected'"
    }
    Assert ($verify.IndexOf('"$app build"') -lt $verify.IndexOf('"$app e2e (')) 'verify.ps1: e2e must run after the build'
    foreach ($app in 'frontend', 'admin') {
        $scripts = (Get-Content -Raw -Encoding utf8 (Join-Path $root "$app/package.json") | ConvertFrom-Json).scripts
        Assert ($scripts.e2e -eq 'playwright test') "$app/package.json: script e2e must run Playwright"
        Assert ($scripts.test -match "junit=\.\./artifacts/test-results/$app/") "$app/package.json: Vitest must write JUnit to artifacts/test-results/$app"
        Assert (Test-Path (Join-Path $root "$app/playwright.config.ts")) "$app/playwright.config.ts is missing"
    }
    Assert ($ci -match 'gitleaks_\$\{GITLEAKS_VERSION\}_checksums\.txt') 'ci.yml: gitleaks must be installed and its checksum checked for the secret scan'
    # E17-06 (ADR-0263): the dependency scanner is a step of the part CI runs, never skipped.
    Assert ((@(& $shell -NoProfile -File $verifyPath -Only rest -List) -contains 'dependency audit') -and
        $verify.Contains("& (Join-Path `$PSScriptRoot 'dependency-audit.ps1')")) 'verify.ps1: part rest must run the dependency audit'
    $global:LASTEXITCODE = 0

    # 3b. Renovate sees the gitleaks version in ci.yml (#285): a regex manager of renovate.json covers ci.yml and
    # extracts exactly the version the install step uses, from GitHub releases.
    $renovate = Get-Content -Raw -Encoding utf8 (Join-Path $root 'renovate.json') | ConvertFrom-Json
    $installed = [regex]::Match($ci, '(?m)^\s+GITLEAKS_VERSION:\s*(\S+)\s*$').Groups[1].Value
    $found = $false
    foreach ($manager in @($renovate.customManagers) | Where-Object { $_ -and $_.customType -eq 'regex' }) {
        $files = @($manager.managerFilePatterns) | Where-Object { '.github/workflows/ci.yml' -match $_.Trim('/') }
        if (-not $files) { continue }
        foreach ($pattern in $manager.matchStrings) {
            $match = [regex]::Match($ci, $pattern)
            if ($match.Success -and $match.Groups['depName'].Value -eq 'gitleaks/gitleaks' -and
                $match.Groups['datasource'].Value -eq 'github-releases' -and $match.Groups['currentValue'].Value -eq $installed) {
                $found = $true
            }
        }
    }
    Assert ($installed -and $found) "renovate.json: a regex manager must extract the gitleaks version '$installed' from ci.yml"

    # 4. The screen-spec check (E02-03) rejects a broken tree: missing screen, sections, FR, tokens, anchors, links.
    # The state headings are Russian; the script stays ASCII so Windows PowerShell 5.1 reads it without a BOM.
    $empty, $loading, $failure = '\u041f\u0443\u0441\u0442\u043e', '\u0417\u0430\u0433\u0440\u0443\u0437\u043a\u0430', '\u041e\u0448\u0438\u0431\u043a\u0430' | ForEach-Object { [regex]::Unescape($_) }
    $tree = Join-Path $temp 'ui-tree'
    New-Item -ItemType Directory -Force (Join-Path $tree 'docs/ui'), (Join-Path $tree 'brand') | Out-Null
    Copy-Item -LiteralPath (Join-Path $root 'docs/spec.md') -Destination (Join-Path $tree 'docs')
    Copy-Item -LiteralPath (Join-Path $root 'brand/tokens.json'), (Join-Path $root 'brand/brand.json') -Destination (Join-Path $tree 'brand')
    Get-ChildItem -LiteralPath (Join-Path $root 'docs/ui') -Filter *.md | Where-Object Name -ne 'settings.md' |
        Copy-Item -Destination (Join-Path $tree 'docs/ui')
    Set-Content -Encoding utf8 -LiteralPath (Join-Path $tree 'docs/ARCHITECTURE.md') '# Architecture'
    $feed = Join-Path $tree 'docs/ui/feed.md'
    $text = (Get-Content -Raw -Encoding utf8 -LiteralPath $feed) -replace '390 px', '390' -replace "### $loading", '### x'
    $text += "`nFR-NOPE, ``--color-nope``, breakpoint.xl, [anchor](../spec.md#no-such-section)`n"
    Set-Content -Encoding utf8 -LiteralPath $feed $text
    Set-Content -Encoding utf8 -LiteralPath (Join-Path $tree 'docs/ui/post.md') "# Post`n`n## 1440 px`n## 390 px`n### $empty`n### $loading`n### $failure`n"
    $out = & $shell -NoProfile -File (Join-Path $PSScriptRoot 'ui-specs-test.ps1') -Root $tree 2>&1 | Out-String
    Assert ($LASTEXITCODE -ne 0) 'ui specs: a broken tree must fail'
    foreach ($expected in 'docs/ui/settings.md is missing', 'docs/ui/feed.md: no section for 390 px', "docs/ui/feed.md: no section for $loading",
        'docs/ui/feed.md: FR-NOPE is not a section', 'docs/ui/feed.md: unknown token --color-nope', 'unknown token breakpoint.xl',
        'no heading for ../spec.md#no-such-section', 'docs/ui/post.md: no FR requirement referenced', 'docs/ARCHITECTURE.md does not link ui/README.md') {
        Assert $out.Contains($expected) "ui specs: must report '$expected'"
    }
    $global:LASTEXITCODE = 0

    # 5. The images are built and the deploy is smoke-tested on every PR in their own job (E01-03), outside verify.
    $images = Get-Content -Raw -Encoding utf8 (Join-Path $root '.github/workflows/images.yml')
    Assert ($images -match '(?m)^  pull_request:') 'images.yml: must run on every pull request'
    Assert ($images -match '(?m)^  build:\s*$' -and $images -match '(?m)run: \./scripts/deploy-test\.ps1 -Smoke ') 'images.yml: job build must run scripts/deploy-test.ps1 -Smoke'
}
finally {
    Remove-Item -Recurse -Force $temp -ErrorAction SilentlyContinue
}

if ($problems) {
    $problems | ForEach-Object { Write-Host "  $_" }
    exit 1
}
Write-Host 'verify self-test: OK'
