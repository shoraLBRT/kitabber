#!/usr/bin/env pwsh
# The load test (E17-05, #245, docs/LOAD_TESTING.md): k6 from a pinned image runs tools/load/load.js against a stand.
#   (no switch)  runs it: -Profile smoke (20 s at 10 requests a second) or full (-Rate requests a second for -Duration)
#                against -BaseUrl; the summary goes to artifacts/load/. Exit code 0 when every threshold holds.
#   -Static      a step of scripts/verify.ps1: the image is pinned, the scenarios cover the hot paths with the
#                requirement of spec section 6, the CI smoke and the manual workflow run it, the doc describes it; with
#                Docker, k6 itself checks that the script loads in both profiles.
# Examples:
#   ./scripts/load-test.ps1 -BaseUrl http://localhost:5103 -SkipPages              # the API run by dotnet run
#   ./scripts/load-test.ps1 -Profile full -BaseUrl https://stage.example -Rate 500  # the stage stand
param(
    [ValidateSet('smoke', 'full')]
    [string]$Profile = 'smoke',
    [string]$BaseUrl = 'http://localhost:5103',
    # The Host header, when -BaseUrl is an address and Caddy picks the site by name (the deploy smoke test).
    [string]$HostHeader = '',
    [ValidateRange(1, 100000)]
    [int]$Rate = 500,
    [string]$Duration = '5m',
    # Leaves out the server-rendered pages: a stand without the site.
    [switch]$SkipPages,
    # A Docker network to run k6 in (the stand's compose network); without it localhost means this machine.
    [string]$Network = '',
    [string]$OutDir = '',
    [switch]$Static
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
# grafana/k6 2.4.0; Renovate's docker manager does not see this line, so bump it by hand with the digest.
$image = 'grafana/k6:2.4.0@sha256:d41bb79cd8de5a7ad619b53570e3712633e8bff0937010a5c6c57a4747e7a276'
$scripts = Join-Path $root 'tools/load'

function Invoke-K6([string[]]$K6Args, [string[]]$DockerArgs = @()) {
    $all = @('run', '--rm', '-v', "${scripts}:/scripts:ro") + $DockerArgs + @($image) + $K6Args
    & docker @all | Out-Host
    $LASTEXITCODE
}

if ($Static) {
    $problems = [System.Collections.Generic.List[string]]::new()
    function Assert($condition, [string]$message) { if (-not $condition) { $problems.Add($message) } }
    function Read-Text([string]$Path) { Get-Content -Raw -Encoding utf8 -LiteralPath (Join-Path $root $Path) }

    Assert ($image -match '^grafana/k6:\d+\.\d+\.\d+@sha256:[0-9a-f]{64}$') 'scripts/load-test.ps1: the k6 image must be pinned by version and digest'
    $js = Read-Text 'tools/load/load.js'
    # The hot paths of the issue: feeds, a post, its comments, the search and the pages that render them.
    foreach ($path in '/api/v1/feeds/fresh', '/api/v1/feeds/popular', '/api/v1/feeds/top/', '/api/v1/posts/${post}`',
        '/api/v1/posts/${post}/comments', '/api/v1/search/suggestions', '${base}/`', '${base}/u/') {
        Assert ($js.Contains($path)) "tools/load/load.js: no request to $path"
    }
    # Spec section 6: the feed API answers within 200 ms at the 95th percentile, at 500 requests a second at peak.
    Assert ($js -match "'http_req_duration\{kind:feed\}': \['p\(95\)<200'\]") 'tools/load/load.js: the full profile must hold the feed to p(95)<200 (spec section 6)'
    Assert ($js -match "__ENV\.RATE \|\| 500") 'tools/load/load.js: the default peak rate must be 500 requests a second (spec section 6)'
    Assert ($js -match "http_req_failed: \['rate<0\.01'\]") 'tools/load/load.js: failed requests must stay under 1 %'
    $spec = Read-Text 'docs/spec.md'
    Assert ($spec -match '500 запросов в секунду' -and $spec -match '200 мс на 95-м перцентиле') 'docs/spec.md: section 6 no longer names 500 requests a second and 200 ms at p95: update tools/load/load.js with it'

    $deploy = Read-Text 'scripts/deploy-test.ps1'
    Assert ($deploy -match 'load-test\.ps1''\) -Profile smoke') 'scripts/deploy-test.ps1: the deploy smoke test must run the load smoke against the stand'
    $workflow = Read-Text '.github/workflows/load.yml'
    Assert ($workflow -match 'workflow_dispatch' -and $workflow -match 'scripts/load-test\.ps1 -Profile') '.github/workflows/load.yml: must run scripts/load-test.ps1 by hand'
    $doc = Read-Text 'docs/LOAD_TESTING.md'
    Assert ($doc.Contains('scripts/load-test.ps1')) 'docs/LOAD_TESTING.md: must describe scripts/load-test.ps1'
    Assert ($doc -match '## Результаты') 'docs/LOAD_TESTING.md: must keep the results of the runs'
    # A run on 40 demo posts measures mostly the cache (#691): the doc tells how to seed a load stand and has such a run.
    Assert ($doc.Contains('--Seed:Scale=')) 'docs/LOAD_TESTING.md: must describe how to seed a load stand with Seed:Scale'
    Assert ($doc -match '(?m)^### .*Seed:Scale=\d+') 'docs/LOAD_TESTING.md: must keep the result of a run on scaled data (a heading with Seed:Scale=N)'

    if (Get-Command docker -ErrorAction SilentlyContinue) {
        $null = & { $ErrorActionPreference = 'Continue'; docker info 2>&1 }
        if ($LASTEXITCODE -eq 0) {
            foreach ($p in 'smoke', 'full') {
                $out = & { $ErrorActionPreference = 'Continue'; docker run --rm -v "${scripts}:/scripts:ro" -e "PROFILE=$p" $image inspect /scripts/load.js 2>&1 | Out-String }
                Assert ($LASTEXITCODE -eq 0) "tools/load/load.js: k6 inspect of profile $p failed: $out"
            }
        }
        else { Write-Host '  (the Docker daemon is not running: k6 inspect skipped)' }
    }
    else { Write-Host '  (docker is not installed: k6 inspect skipped)' }

    if ($problems.Count) {
        Write-Host "load test config: $($problems.Count) problem(s)"
        $problems | ForEach-Object { Write-Host "  - $_" }
        exit 1
    }
    Write-Host 'load test config: ok'
    exit 0
}

if (-not $OutDir) { $OutDir = Join-Path $root "artifacts/load/$Profile-$(Get-Date -Format 'yyyyMMdd-HHmmss')" }
New-Item -ItemType Directory -Force $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path
$target = $BaseUrl
$docker = @('-v', "${OutDir}:/out")
if ($Network) { $docker += @('--network', $Network) }
else {
    # k6 runs in a container: this machine's localhost is host.docker.internal there (on Linux through host-gateway).
    $target = $target -replace '^(https?://)(localhost|127\.0\.0\.1)([:/]|$)', '${1}host.docker.internal$3'
    $docker += @('--add-host', 'host.docker.internal:host-gateway')
}
$envs = @{ BASE_URL = $target; HOST_HEADER = $HostHeader; PROFILE = $Profile; RATE = "$Rate"; DURATION = $Duration; PAGES = $(if ($SkipPages) { '0' } else { '1' }); SUMMARY = '/out/summary.json' }
foreach ($name in $envs.Keys) { $docker += @('-e', "$name=$($envs[$name])") }
# The progress bar would fill the logs; the summary is printed at the end.
$code = Invoke-K6 @('run', '--quiet', '--no-color', '/scripts/load.js') $docker
Write-Host "summary: $OutDir/summary.json"
if ($code -eq 99) { Write-Host 'load test: a threshold failed' }
exit $code
