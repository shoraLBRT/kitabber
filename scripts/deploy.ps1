#!/usr/bin/env pwsh
# Deploys one image tag to a stand (E01-03, docs/DEPLOY.md). A rollback is the same command with an earlier tag.
#   pwsh scripts/deploy.ps1 -EnvFile stage.env -Tag sha-1a2b3c4
# Docker is reached the usual way: locally, or on the stand's host with DOCKER_HOST=ssh://user@host.
# Order: validate the compose file, pull the images, run the migrator of the new version (a failed migration stops
# the deploy and the running version stays), then replace the containers and wait for every healthcheck.
# With TELEGRAM_AMQPS_PORT in the env file the broker also gets its TLS port for a Telegram gateway on another server
# (#650, deploy/compose.stage.amqps.yaml): its values are checked before Docker is called at all.
param(
    [Parameter(Mandatory)][string]$EnvFile,
    [Parameter(Mandatory)][string]$Tag,
    [string]$ComposeFile = (Join-Path (Split-Path -Parent $PSScriptRoot) 'deploy/compose.stage.yaml'),
    [string]$AmqpsFile = (Join-Path (Split-Path -Parent $PSScriptRoot) 'deploy/compose.stage.amqps.yaml'),
    # The images are already on the Docker host (the smoke test builds them there).
    [switch]$NoPull
)
$ErrorActionPreference = 'Stop'
if ($Tag -notmatch '^[A-Za-z0-9_][A-Za-z0-9_.-]{0,127}$') { throw "not a valid image tag: '$Tag'" }

# A value as compose reads it: the process environment wins over the env file.
function Get-Setting([string]$Name) {
    $value = [Environment]::GetEnvironmentVariable($Name)
    if ($null -ne $value) { return $value.Trim() }
    foreach ($line in Get-Content -Encoding utf8 -LiteralPath $EnvFile) {
        if ($line -match "^\s*$Name=(.*)$") { $value = $Matches[1].Trim() -replace '^([''"])(.*)\1$', '$2' }
    }
    "$value"
}

# Every reason not to open the port, all at once. No message holds a value: the key and the password stay out of the log.
function Get-AmqpsProblem {
    $port = Get-Setting 'TELEGRAM_AMQPS_PORT'
    if ($port -notmatch '^\d{1,5}$' -or [int]$port -lt 1 -or [int]$port -gt 65535) { 'TELEGRAM_AMQPS_PORT is not a port number' }
    if ((Get-Setting 'TELEGRAM_GATEWAY_PASSWORD') -notmatch '^[A-Za-z0-9_-]{16,}$') {
        'TELEGRAM_GATEWAY_PASSWORD must be at least 16 letters, digits, - or _ (it is a part of the address the gateway uses)'
    }
    if ((Get-Setting 'TELEGRAM_BRIDGE_URL') -notmatch '^amqp://[^/]+/telegram$') {
        'TELEGRAM_BRIDGE_URL must lead to the virtual host telegram: amqp://platform:<password>@rabbitmq:5672/telegram'
    }
    if ($PSVersionTable.PSVersion -lt [version]'7.4') { 'checking the certificates needs PowerShell 7.4 or later'; return }
    $pem = @{}
    foreach ($name in 'TELEGRAM_AMQPS_CA', 'TELEGRAM_AMQPS_CERTIFICATE', 'TELEGRAM_AMQPS_KEY') {
        $value = Get-Setting $name
        if (-not $value) { "$name is not set"; continue }
        try { $pem[$name] = [System.Text.Encoding]::ASCII.GetString([Convert]::FromBase64String($value)) }
        catch { "$name is not base64 of a PEM file in one line" }
    }
    # These two are visible in the settings of the container.
    foreach ($name in 'TELEGRAM_AMQPS_CA', 'TELEGRAM_AMQPS_CERTIFICATE') {
        if ($pem[$name] -match 'PRIVATE KEY') { "$name holds a private key: it must hold certificates only"; $pem.Remove($name) }
    }
    $now = [DateTime]::Now
    if ($pem['TELEGRAM_AMQPS_CA']) {
        $authorities = [System.Security.Cryptography.X509Certificates.X509Certificate2Collection]::new()
        try { $authorities.ImportFromPem($pem['TELEGRAM_AMQPS_CA']) } catch { $authorities.Clear() }
        if (-not $authorities.Count) { 'TELEGRAM_AMQPS_CA holds no certificate' }
        foreach ($authority in $authorities) {
            $isCa = $authority.Extensions | Where-Object { $_ -is [System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension] -and $_.CertificateAuthority }
            if (-not $isCa) { 'TELEGRAM_AMQPS_CA holds a certificate that is not of an authority' }
            if ($authority.NotAfter -le $now -or $authority.NotBefore -gt $now) { 'TELEGRAM_AMQPS_CA has expired or is not valid yet' }
        }
    }
    if ($pem['TELEGRAM_AMQPS_CERTIFICATE'] -and $pem['TELEGRAM_AMQPS_KEY']) {
        try {
            $certificate = [System.Security.Cryptography.X509Certificates.X509Certificate2]::CreateFromPem($pem['TELEGRAM_AMQPS_CERTIFICATE'], $pem['TELEGRAM_AMQPS_KEY'])
            if ($certificate.NotAfter -le $now -or $certificate.NotBefore -gt $now) { 'TELEGRAM_AMQPS_CERTIFICATE has expired or is not valid yet' }
        }
        catch { 'TELEGRAM_AMQPS_CERTIFICATE and TELEGRAM_AMQPS_KEY are not a certificate and its own key without a passphrase' }
    }
}

$files = @('-f', $ComposeFile)
$amqps = [bool](Get-Setting 'TELEGRAM_AMQPS_PORT')
if ($amqps) {
    $found = @(Get-AmqpsProblem)
    if ($found) { throw "the AMQPS port is on, but its settings are not complete, nothing was changed (docs/DEPLOY.md):`n  $($found -join "`n  ")" }
    $files += '-f', $AmqpsFile
}

function Invoke-Compose {
    & docker compose @files --env-file $EnvFile @args
    if ($LASTEXITCODE) { throw "docker compose $($args -join ' ') failed (exit code $LASTEXITCODE)" }
}

# The tag on the command line wins over IMAGE_TAG in the env file.
$previousTag = $env:IMAGE_TAG
$env:IMAGE_TAG = $Tag
$previousHostname = $env:TELEGRAM_BROKER_HOSTNAME
try {
    if ($amqps) {
        # The broker's data belong to its host name: the new container takes over the name of the present one.
        $broker = & docker compose -f $ComposeFile --env-file $EnvFile ps --all --quiet rabbitmq | Select-Object -First 1
        if ($LASTEXITCODE) { throw "cannot look up the broker's container (exit code $LASTEXITCODE)" }
        $hostname = if ($broker) { & docker inspect --format '{{.Config.Hostname}}' $broker } else { 'rabbitmq' }
        if ($LASTEXITCODE -or -not $hostname) { throw "cannot read the host name of the broker's container" }
        $env:TELEGRAM_BROKER_HOSTNAME = "$hostname".Trim()
    }
    Invoke-Compose config --quiet
    $running = & docker compose @files --env-file $EnvFile ps --format '{{.Image}}' api 2>$null | Select-Object -First 1
    $global:LASTEXITCODE = 0
    Write-Host "deploy: $Tag (running now: $(if ($running) { $running } else { 'nothing' }))"
    if (-not $NoPull) { Invoke-Compose --profile tools pull --quiet }
    Invoke-Compose run --rm --quiet-pull migrator migrate
    if ($amqps) {
        # Before the workers connect: the bridge's virtual host and the gateway's user. The password goes over stdin.
        Invoke-Compose up --detach --wait --wait-timeout 300 rabbitmq
        Get-Setting 'TELEGRAM_GATEWAY_PASSWORD' | & docker compose @files --env-file $EnvFile exec -T rabbitmq sh /opt/telegram-access.sh
        if ($LASTEXITCODE) { throw "creating the gateway's access to the broker failed (exit code $LASTEXITCODE)" }
    }
    Invoke-Compose up --detach --wait --remove-orphans
    Write-Host "deploy: $Tag is up; roll back with -Tag <previous tag>"
}
finally {
    $env:IMAGE_TAG = $previousTag
    $env:TELEGRAM_BROKER_HOSTNAME = $previousHostname
}
