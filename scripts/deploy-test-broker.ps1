# The part of scripts/deploy-test.ps1 about the data of the stand's broker (#754): a new container keeps the queues.
# Dot-sourced by it: uses its Assert, $images, $Registry, $Tag and $rabbitPassword, and the AMQP client of
# scripts/deploy-test-amqps.ps1. The broker publishes no port, so a relay on the stand's network leads to it.
# The static part: both compose files start the broker with the script that keeps the name of its node.
function Test-BrokerConfig {
    $service = Get-ComposeService 'rabbitmq'
    Assert ($service -match '(?m)^    hostname: rabbitmq\s*$') 'deploy/compose.stage.yaml: the broker must have a fixed host name'
    Assert ($service -match '(?m)^    entrypoint: \[sh, /opt/broker-start\.sh\]\s*$') 'deploy/compose.stage.yaml: the broker must start with broker-start'
    Assert ((Read-Text 'deploy/compose.stage.amqps.yaml') -match '(?m)^        exec sh /opt/broker-start\.sh "\$\$@"\s*$') 'deploy/compose.stage.amqps.yaml: the broker must start with broker-start'
}

# The stand's compose file as it was before #754: the broker is named after its container.
function New-ComposeBeforeFix {
    $text = (Read-Text 'deploy/compose.stage.yaml') -replace "`r", ''
    $added = "    hostname: rabbitmq`n    entrypoint: [sh, /opt/broker-start.sh]`n    command: [rabbitmq-server]`n    configs:`n      - source: broker-start`n        target: /opt/broker-start.sh`n"
    if (-not $text.Contains($added)) { throw 'deploy/compose.stage.yaml: the start of the broker is not as the smoke test expects it' }
    $file = Join-Path $temp 'compose.before.yaml'
    Set-Content -Encoding utf8 -NoNewline -LiteralPath $file $text.Replace($added, '')
    $file
}

$brokerRelay = "deploy-test-relay-$PID"

function Start-BrokerRelay([string]$Network) {
    if (-not ('AmqpsProbe' -as [type])) { Add-Type -TypeDefinition $amqpsProbe }
    $script = "require('net').createServer(s=>{const c=require('net').connect(5672,'rabbitmq');s.on('error',()=>c.destroy());c.on('error',()=>s.destroy());s.pipe(c).pipe(s)}).listen(5672)"
    $output = docker run --detach --name $brokerRelay --network $Network --publish 127.0.0.1::5672 --entrypoint node "$Registry/frontend:$Tag" -e $script 2>&1 | Out-String
    if ($LASTEXITCODE) { throw "the relay to the broker did not start: $output" }
    $script:brokerPort = [int]("$(docker port $brokerRelay 5672/tcp | Select-Object -First 1)" -split ':')[-1]
}
function Stop-BrokerRelay { docker rm --force $brokerRelay 2>&1 | Out-Null }

# What the broker answers to the core about its durable queue smoke-durable in the virtual host /.
function Assert-Core([string]$Pattern, [string]$What, [switch]$Publish) {
    # A healthy broker opens its port a moment later than its healthcheck passes.
    $deadline = [DateTime]::UtcNow.AddMinutes(1)
    while ($true) {
        $got = [AmqpsProbe]::Run($brokerPort, $null, $null, $false, 'platform', $rabbitPassword, '/', 'smoke-durable', -not $Publish, $Publish, $false)
        if ($got -notmatch '^(unreachable|refused|closed)' -or [DateTime]::UtcNow -gt $deadline) { break }
        Start-Sleep -Seconds 2
    }
    Assert ($got -match $Pattern) "broker: ${What}: got '$got'"
}
function Get-BrokerNode { "$(docker @dc exec -T rabbitmq rabbitmqctl -q eval 'node().' 2>&1)".Trim().Trim("'") }

# A stand that starts with the fix, on a volume of its own; then data that the start script cannot place.
function Test-NewBroker {
    Write-Host '  broker: a new stand'
    Stop-BrokerRelay
    $new = @('compose', '-p', "$project-new", '-f', $compose, '--env-file', $envFile)
    try {
        docker @new up --detach --wait rabbitmq 2>&1 | Out-Null
        Start-BrokerRelay "${project}-new_default"
        Assert-Core '^published$' 'a new broker must take a message' -Publish
        docker @new up --detach --wait --force-recreate rabbitmq 2>&1 | Out-Null
        Assert-Core '^messages 1$' 'the message must survive a new container on a new stand'
        $node = docker @new exec -T rabbitmq cat /var/lib/rabbitmq/node-name 2>&1 | Out-String
        Assert ($node.Trim() -eq 'rabbit@rabbitmq') "broker: a new one must be rabbit@rabbitmq, is '$node'"

        docker @new stop rabbitmq 2>&1 | Out-Null
        $foreign = 'cd /var/lib/rabbitmq && rm -rf node-name mnesia && mkdir -p mnesia/other@host && exec sh /opt/broker-start.sh true'
        $output = docker @new run --rm --no-deps --entrypoint sh rabbitmq -c $foreign 2>&1 | Out-String
        Assert ($LASTEXITCODE -ne 0 -and $output -match 'cannot tell which node owns the data') "broker: must refuse data of an unknown node, got: $output"
    }
    finally {
        Stop-BrokerRelay
        docker @new down -v --remove-orphans --timeout 5 2>&1 | Out-Null
    }
}
