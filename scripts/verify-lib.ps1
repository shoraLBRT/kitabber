# The harness behind scripts/verify.ps1: named steps, a result table, test reports and the exit code.
# Dot-source it (". ./scripts/verify-lib.ps1"); scripts/verify-selftest.ps1 checks it.
$script:VerifyResults = [System.Collections.Generic.List[object]]::new()

function Step($name, [scriptblock]$body) {
    # verify.ps1 -List: only name the step.
    if ($script:VerifyListOnly) { Write-Output $name; return }
    Write-Host "== $name"
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    $status = 'ok'
    try {
        & $body
        if ($LASTEXITCODE) { throw "exit code $LASTEXITCODE" }
    }
    catch [System.OperationCanceledException] {
        Write-Host "SKIPPED: $name - $($_.Exception.Message)"
        $status = 'skipped'
    }
    catch {
        Write-Host "FAILED: $name - $_"
        $status = 'failed'
    }
    $global:LASTEXITCODE = 0
    $script:VerifyResults.Add([pscustomobject]@{ Name = $name; Status = $status; Seconds = [math]::Round($watch.Elapsed.TotalSeconds, 1) })
}

# Ends the current step as skipped: shown in the summary, does not fail verify. Only for a check that cannot run
# on this machine; a check that CI must run refuses to skip there itself.
function Skip-Step([string]$Reason) {
    throw [System.OperationCanceledException]::new($Reason)
}

# The backend in two CI parts (#627, ADR-0127). backend-content names its test projects; backend takes every other
# project of the solution, so a new one lands there by itself. Returns a solution filter to build and test.
$script:BackendContent = 'Blogs', 'Comments', 'Media', 'Messages', 'Polls', 'Posts', 'Reactions', 'Search' |
    ForEach-Object { "tests/Platform.Modules.$_.IntegrationTests/Platform.Modules.$_.IntegrationTests.csproj" }

function New-BackendFilter([string]$Solution, [ValidateSet('backend', 'backend-content')][string]$Part, [string]$Directory) {
    [xml]$xml = Get-Content -Raw -Encoding utf8 -LiteralPath $Solution
    $all = @($xml.SelectNodes('//Project') | ForEach-Object { $_.Path })
    $unknown = @($script:BackendContent | Where-Object { $all -notcontains $_ })
    if ($unknown) { throw "verify-lib.ps1: not in the solution: $($unknown -join ', ')" }
    $projects = @($all | Where-Object { ($script:BackendContent -contains $_) -eq ($Part -eq 'backend-content') })
    New-Item -ItemType Directory -Force $Directory | Out-Null
    $filter = Join-Path $Directory "$Part.slnf"
    $content = @{ solution = @{ path = $Solution; projects = $projects } } | ConvertTo-Json -Depth 4
    [System.IO.File]::WriteAllText($filter, $content)
    $filter
}

# The site's e2e tests run in CI in this many shards per profile, each its own part e2e-<profile>-<n> of verify.ps1 and
# of the matrix in ci.yml (#632, ADR-0127); the self-test checks that no shard is missing.
$script:E2eShards = 2

# Runs built .NET tests with TRX reports. A test process in which no test has started or ended for $HangTimeout is
# killed, the run fails and names the test it was stuck on (#333). The time counts from the last test event of that
# process, not from the start of the suite; it stays above DockerTimeouts.Start (Platform.Testing: 3 minutes in CI, 10
# locally), and in CI it leaves room inside the job's timeout-minutes. The small dump is there for its side effect too:
# with the type none only testhost is killed, and the xUnit v3 process under it stays behind and locks the binaries.
# -v q prints only the names of failed tests, so the reason all of them share when Docker hangs is printed here, once.
# What the test hosts log as errors (ServerErrorLog in Platform.Testing, #363) is in server-errors next to the reports,
# one file per test process; a passed run keeps none: tests cause errors on purpose.
function Invoke-DotnetTest([string]$Target, [string]$ResultsDirectory, [string]$HangTimeout = $(if ($env:CI) { '5m' } else { '15m' })) {
    $began = Get-Date
    $serverErrors = Join-Path $ResultsDirectory 'server-errors'
    if (Test-Path $serverErrors) { Remove-Item -Recurse -Force $serverErrors }
    $env:TEST_SERVER_ERRORS_DIR = $serverErrors
    dotnet test $Target --nologo --no-build -v q --logger trx --results-directory $ResultsDirectory --blame-hang-timeout $HangTimeout --blame-hang-dump-type mini
    $env:TEST_SERVER_ERRORS_DIR = $null
    if (-not $LASTEXITCODE -and (Test-Path $serverErrors)) { Remove-Item -Recurse -Force $serverErrors }
    if ($LASTEXITCODE -and (Test-Path $serverErrors)) { Write-Output "  errors of the test hosts: $serverErrors" }
    if ($LASTEXITCODE -and (Test-Path $ResultsDirectory)) {
        Get-ChildItem -Path $ResultsDirectory -Recurse -File -Filter *.trx | Where-Object LastWriteTime -ge $began |
            ForEach-Object { [regex]::Matches([System.IO.File]::ReadAllText($_.FullName), 'Docker is not responding: [^<
]*') } |
            ForEach-Object { [System.Net.WebUtility]::HtmlDecode($_.Value).Trim() } | Sort-Object -Unique | ForEach-Object { Write-Output "  $_" }
    }
}

# 'ok', 'down' (docker info failed) or 'hung' (it did not finish in time and was killed, #333).
function Get-DockerState([int]$TimeoutSeconds = 30, [string]$Executable = 'docker', [string]$Arguments = 'info') {
    $start = [System.Diagnostics.ProcessStartInfo]::new($Executable, $Arguments)
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $process = [System.Diagnostics.Process]::Start($start)
    # Read and dropped, so that a full pipe does not stop the process.
    $null = $process.StandardOutput.ReadToEndAsync()
    $null = $process.StandardError.ReadToEndAsync()
    if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
        try { $process.Kill() } catch { Write-Host "  could not stop ${Executable}: $_" }
        return 'hung'
    }
    if ($process.ExitCode) { 'down' } else { 'ok' }
}

# Test reports: TRX (dotnet test --logger trx) and JUnit XML (Vitest, Playwright) under $Directory.
function Get-TestReports([string]$Directory) {
    if (-not (Test-Path $Directory)) { return @() }
    Get-ChildItem -Path $Directory -Recurse -File -Include *.trx, *.xml | Sort-Object FullName | ForEach-Object {
        [xml]$xml = Get-Content -Raw -Encoding utf8 -LiteralPath $_.FullName
        $relative = $_.FullName.Substring((Resolve-Path $Directory).Path.TrimEnd('\', '/').Length + 1) -replace '\\', '/'
        if ($xml.TestRun) {
            $c = $xml.TestRun.ResultSummary.Counters
            [pscustomobject]@{ Report = $relative; Total = [int]$c.total; Passed = [int]$c.passed; Failed = [int]$c.failed + [int]$c.error; Skipped = [int]$c.notExecuted }
        }
        elseif ($xml.testsuites -or $xml.testsuite) {
            $suites = if ($xml.testsuites) { @($xml.testsuites.testsuite) } else { @($xml.testsuite) }
            $total = ($suites | ForEach-Object { [int]$_.tests } | Measure-Object -Sum).Sum
            $failed = ($suites | ForEach-Object { [int]$_.failures + [int]$_.errors } | Measure-Object -Sum).Sum
            $skipped = ($suites | ForEach-Object { [int]$_.skipped } | Measure-Object -Sum).Sum
            [pscustomobject]@{ Report = $relative; Total = $total; Passed = $total - $failed - $skipped; Failed = $failed; Skipped = $skipped }
        }
    }
}

function Format-VerifySummary([string]$ReportsDirectory) {
    $failed = @($script:VerifyResults | Where-Object Status -eq 'failed')
    $lines = @("## verify: $(if ($failed) { 'FAILED' } else { 'OK' })", '', '| Step | Result | Seconds |', '| --- | --- | --- |')
    $lines += $script:VerifyResults | ForEach-Object { "| $($_.Name) | $(if ($_.Status -eq 'failed') { '**failed**' } else { $_.Status }) | $($_.Seconds) |" }
    $lines += '', '### Tests', ''
    $reports = @(Get-TestReports $ReportsDirectory)
    if ($reports) {
        $lines += '| Report | Total | Passed | Failed | Skipped |', '| --- | --- | --- | --- | --- |'
        $lines += $reports | ForEach-Object { "| $($_.Report) | $($_.Total) | $($_.Passed) | $($_.Failed) | $($_.Skipped) |" }
    }
    else { $lines += 'No test reports yet.' }
    $lines -join "`n"
}

# Prints the outcome, appends the summary to the GitHub run summary when there is one, returns the exit code.
function Complete-Verify([string]$ReportsDirectory) {
    if ($env:GITHUB_STEP_SUMMARY) {
        Add-Content -Path $env:GITHUB_STEP_SUMMARY -Encoding utf8 -Value (Format-VerifySummary $ReportsDirectory)
    }
    $skipped = @($script:VerifyResults | Where-Object Status -eq 'skipped' | ForEach-Object Name)
    if ($skipped) { Write-Host "`nverify: skipped ($($skipped -join '; '))" }
    $failed = @($script:VerifyResults | Where-Object Status -eq 'failed' | ForEach-Object Name)
    if ($failed) {
        Write-Host "`nverify: FAILED ($($failed -join '; '))"
        return 1
    }
    Write-Host "`nverify: OK"
    return 0
}
