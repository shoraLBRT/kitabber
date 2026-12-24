# The part of scripts/deploy-test.ps1 about the data of the stand's broker (#754): a new container keeps the queues.
# Dot-sourced by it: uses its Assert, $images, $Registry, $Tag and $rabbitPassword, and the AMQP client of
# scripts/deploy-test-amqps.ps1. The broker publishes no port, so a relay on the stand's network leads to it.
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
