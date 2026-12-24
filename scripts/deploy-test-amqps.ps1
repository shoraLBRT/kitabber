# The part of scripts/deploy-test.ps1 about the AMQPS port of the stand's broker (#650, deploy/compose.stage.amqps.yaml).
# Dot-sourced by it: uses its Assert, $root, $compose, $template and $problems. The certificates are made for one run
# and never leave the memory or the temporary folder of that run.
$amqpsCompose = Join-Path $root 'deploy/compose.stage.amqps.yaml'
$amqpsVars = 'TELEGRAM_AMQPS_CA', 'TELEGRAM_AMQPS_CERTIFICATE', 'TELEGRAM_AMQPS_KEY'

function New-TestAuthority([string]$Name) {
    $key = [System.Security.Cryptography.RSA]::Create(2048)
    $request = [System.Security.Cryptography.X509Certificates.CertificateRequest]::new("CN=$Name", $key, 'SHA256', [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $request.CertificateExtensions.Add([System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new($true, $false, 0, $true))
    $request.CertificateExtensions.Add([System.Security.Cryptography.X509Certificates.X509KeyUsageExtension]::new('KeyCertSign', $true))
    $request.CreateSelfSigned([DateTimeOffset]::UtcNow.AddDays(-3), [DateTimeOffset]::UtcNow.AddDays(2))
}

# A certificate for localhost, for a server and for a client alike: its PEM texts and the object with the key.
function New-TestCertificate($Authority, [double]$Days = 1) {
    $key = [System.Security.Cryptography.RSA]::Create(2048)
    $request = [System.Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=localhost', $key, 'SHA256', [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $names = [System.Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder]::new()
    $names.AddDnsName('localhost')
    $request.CertificateExtensions.Add($names.Build())
    $serial = [System.Security.Cryptography.RandomNumberGenerator]::GetBytes(8)
    $serial[0] = $serial[0] -band 0x7F
    $certificate = $request.Create($Authority, [DateTimeOffset]::UtcNow.AddDays(-2), [DateTimeOffset]::UtcNow.AddDays($Days), $serial)
    $withKey = [System.Security.Cryptography.X509Certificates.RSACertificateExtensions]::CopyWithPrivateKey($certificate, $key)
    [pscustomobject]@{
        Certificate = $certificate.ExportCertificatePem()
        Key = $key.ExportPkcs8PrivateKeyPem()
        # Windows cannot use a key in TLS until it has been through PKCS#12.
        Object = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($withKey.Export('Pkcs12'))
    }
}

function ConvertTo-Base64([string]$Text) { [Convert]::ToBase64String([System.Text.Encoding]::ASCII.GetBytes($Text)) }

function Test-AmqpsConfig {
    $overlay = Get-Content -Raw -Encoding utf8 -LiteralPath $amqpsCompose
    foreach ($line in 'listeners.ssl.default = 5671', 'ssl_options.verify = verify_peer', 'ssl_options.fail_if_no_peer_cert = true',
        'ssl_options.versions.1 = tlsv1.3', 'ssl_options.versions.2 = tlsv1.2') {
        Assert ($overlay -match "(?m)^      $([regex]::Escape($line))\s*$") "deploy/compose.stage.amqps.yaml: the broker's settings lack '$line'"
    }
    Assert (@([regex]::Matches($overlay, 'ssl_options\.versions')).Count -eq 2) 'deploy/compose.stage.amqps.yaml: only TLS 1.2 and 1.3 may be allowed'
    Assert ($overlay -notmatch 'rabbitmq_management|-management|15672|listeners\.tcp') 'deploy/compose.stage.amqps.yaml: must not touch the plain listener or turn on the management console'
    # The rights the gateway is tested with (Brokers.cs) are the rights the deploy gives.
    $rights = '^telegram-(events|commands)(_error|_skipped)?$'
    Assert ($overlay.Contains("queues='$($rights.Replace('$', '$$'))'")) "deploy/compose.stage.amqps.yaml: the gateway's rights must be $rights"
    Assert ((Read-Text 'backend/tests/Platform.Telegram.IntegrationTests/Brokers.cs').Contains("`"$rights`"")) "Brokers.cs: the gateway must be tested with the rights $rights"

    if ($PSVersionTable.PSVersion -lt [version]'7.4') {
        Write-Host '  (PowerShell older than 7.4: the checks of the AMQPS certificates skipped)'
        return
    }
    $folder = Join-Path ([IO.Path]::GetTempPath()) "kitabber-amqps-$PID"
    New-Item -ItemType Directory -Force -Path $folder | Out-Null
    $file = Join-Path $folder 'stage.env'
    # Runs the real deploy script with a stand-in for docker that only writes down what it is called with.
    function Invoke-RecordedDeploy([hashtable]$Settings) {
        $lines = @(Get-Content -Encoding utf8 -LiteralPath $template) + @($Settings.Keys | ForEach-Object { "$_=$($Settings[$_])" })
        Set-Content -Encoding utf8 -LiteralPath $file $lines
        $calls = [System.Collections.Generic.List[string]]::new()
        $stdin = [System.Collections.Generic.List[string]]::new()
        function docker {
            foreach ($item in $input) { $stdin.Add("$item") }
            $calls.Add("$args".Replace($compose, 'BASE').Replace($amqpsCompose, 'AMQPS').Replace($file, 'ENV'))
            if ("$args" -match ' exec ') { $calls.Add("hostname $env:TELEGRAM_BROKER_HOSTNAME") }
            $global:LASTEXITCODE = 0
            if ($args[0] -eq 'inspect') { '0123456789ab' } elseif ("$args" -match ' ps --all --quiet rabbitmq$') { 'container' }
        }
        $failure = ''
        try { & (Join-Path $PSScriptRoot 'deploy.ps1') -EnvFile $file -Tag 'sha-1' 6>$null | Out-Null } catch { $failure = "$_" }
        [pscustomobject]@{ Calls = @($calls); Stdin = $stdin -join '|'; Failure = $failure }
    }
    try {
        # Off: exactly the calls of a deploy without the port, whatever else is set.
        $base = 'compose -f BASE --env-file ENV'
        $expected = "$base config --quiet", "$base ps --format {{.Image}} api", "$base --profile tools pull --quiet",
            "$base run --rm --quiet-pull migrator migrate", "$base up --detach --wait --remove-orphans"
        foreach ($settings in @{}, @{ TELEGRAM_AMQPS_CA = 'x'; TELEGRAM_GATEWAY_PASSWORD = 'x' }) {
            $run = Invoke-RecordedDeploy $settings
            Assert (-not $run.Failure -and ($run.Calls -join "`n") -eq ($expected -join "`n")) "scripts/deploy.ps1: without TELEGRAM_AMQPS_PORT a deploy must not change: $($run.Failure) $($run.Calls -join '; ')"
        }

        $authority = New-TestAuthority 'Deploy test'
        $server = New-TestCertificate $authority
        $password = 'Test-gateway_password-0'
        $on = @{
            TELEGRAM_AMQPS_PORT = '5671'
            TELEGRAM_AMQPS_CA = ConvertTo-Base64 $authority.ExportCertificatePem()
            TELEGRAM_AMQPS_CERTIFICATE = ConvertTo-Base64 $server.Certificate
            TELEGRAM_AMQPS_KEY = ConvertTo-Base64 $server.Key
            TELEGRAM_GATEWAY_PASSWORD = $password
            TELEGRAM_BRIDGE_URL = 'amqp://platform:change-me@rabbitmq:5672/telegram'
        }
        $run = Invoke-RecordedDeploy $on
        $base = 'compose -f BASE -f AMQPS --env-file ENV'
        $expected = 'compose -f BASE --env-file ENV ps --all --quiet rabbitmq', 'inspect --format {{.Config.Hostname}} container',
            "$base config --quiet", "$base ps --format {{.Image}} api", "$base --profile tools pull --quiet", "$base run --rm --quiet-pull migrator migrate",
            "$base up --detach --wait --wait-timeout 300 rabbitmq", "$base exec -T rabbitmq sh /opt/telegram-access.sh", 'hostname 0123456789ab', "$base up --detach --wait --remove-orphans"
        Assert (-not $run.Failure -and ($run.Calls -join "`n") -eq ($expected -join "`n")) "scripts/deploy.ps1: with TELEGRAM_AMQPS_PORT the deploy went wrong: $($run.Failure) $($run.Calls -join '; ')"
        Assert ($run.Stdin -eq $password) "scripts/deploy.ps1: the gateway's password must go to telegram-access.sh over stdin"
        Assert (-not $env:TELEGRAM_BROKER_HOSTNAME) 'scripts/deploy.ps1: must not leave TELEGRAM_BROKER_HOSTNAME behind'

        # Half-configured: a clear refusal before docker is called at all, without the values in the message.
        $cases = @($amqpsVars + 'TELEGRAM_GATEWAY_PASSWORD', 'TELEGRAM_BRIDGE_URL' | ForEach-Object { @{ Name = $_; Value = ''; Why = 'empty' } })
        $cases += @{ Name = 'TELEGRAM_AMQPS_PORT'; Value = '56710000'; Why = 'not a port' }
        $cases += @{ Name = 'TELEGRAM_AMQPS_KEY'; Value = ConvertTo-Base64 (New-TestCertificate $authority).Key; Why = 'the key of another certificate' }
        $cases += @{ Name = 'TELEGRAM_AMQPS_KEY'; Value = '/etc/tls/server.key'; Why = 'a path' }
        $cases += @{ Name = 'TELEGRAM_AMQPS_CERTIFICATE'; Value = ConvertTo-Base64 "$($server.Certificate)`n$($server.Key)"; Why = 'with the private key inside' }
        $expired = New-TestCertificate $authority -1
        $cases += @{ Name = 'TELEGRAM_AMQPS_CERTIFICATE'; Value = ConvertTo-Base64 $expired.Certificate; Key = ConvertTo-Base64 $expired.Key; Why = 'expired' }
        $cases += @{ Name = 'TELEGRAM_AMQPS_CA'; Value = ConvertTo-Base64 $server.Certificate; Why = 'not an authority' }
        $cases += @{ Name = 'TELEGRAM_AMQPS_CA'; Value = ConvertTo-Base64 'nothing'; Why = 'no certificate' }
        $cases += @{ Name = 'TELEGRAM_GATEWAY_PASSWORD'; Value = 'change-me'; Why = 'the placeholder' }
        $cases += @{ Name = 'TELEGRAM_BRIDGE_URL'; Value = 'amqp://platform:change-me@rabbitmq:5672/'; Why = 'another virtual host' }
        foreach ($case in $cases) {
            $settings = $on.Clone()
            $settings[$case.Name] = $case.Value
            if ($case.Key) { $settings.TELEGRAM_AMQPS_KEY = $case.Key }
            $run = Invoke-RecordedDeploy $settings
            $what = "scripts/deploy.ps1 with $($case.Name) ($($case.Why))"
            Assert ($run.Failure.Contains($case.Name) -and $run.Failure -match 'nothing was changed') "${what}: must refuse and name it, got '$($run.Failure)'"
            Assert (-not $run.Calls.Count) "${what}: must refuse before it calls docker, called $($run.Calls -join '; ')"
            Assert (-not ($run.Failure.Contains($password) -or $run.Failure.Contains($settings.TELEGRAM_AMQPS_KEY) -and $settings.TELEGRAM_AMQPS_KEY)) "${what}: the message shows a secret"
        }

        # What compose makes of the two files: the broker alone changes, and it publishes 5671 alone.
        if (Get-Command docker -CommandType Application -ErrorAction SilentlyContinue) {
            $lines = @(Get-Content -Encoding utf8 -LiteralPath $template) + @($on.Keys | ForEach-Object { "$_=$($on[$_])" })
            Set-Content -Encoding utf8 -LiteralPath $file $lines
            $before = docker compose -f $compose --env-file $file config --format json | ConvertFrom-Json -AsHashtable -Depth 100
            $failed = $LASTEXITCODE
            $env:TELEGRAM_BROKER_HOSTNAME = 'smoke'
            $rendered = docker compose -f $compose -f $amqpsCompose --env-file $file config --format json | Out-String
            $failed = $failed -or $LASTEXITCODE
            $env:TELEGRAM_BROKER_HOSTNAME = $null
            if ($failed) { $problems.Add('deploy/compose.stage.amqps.yaml: docker compose config failed'); return }
            $after = $rendered | ConvertFrom-Json -AsHashtable -Depth 100
            foreach ($name in $before.services.Keys + $after.services.Keys | Sort-Object -Unique) {
                if ($name -eq 'rabbitmq') { continue }
                $same = ($before.services[$name] | ConvertTo-Json -Depth 100 -Compress) -eq ($after.services[$name] | ConvertTo-Json -Depth 100 -Compress)
                Assert $same "deploy/compose.stage.amqps.yaml: must not change the service $name"
            }
            Assert (-not $before.services.rabbitmq.ports) 'deploy/compose.stage.yaml: the broker must publish no port'
            $ports = @($after.services.rabbitmq.ports | ForEach-Object { "$($_.published):$($_.target)" }) -join ','
            Assert ($ports -eq '5671:5671') "deploy/compose.stage.amqps.yaml: the broker must publish 5671 alone, publishes '$ports'"
            foreach ($secret in $password, $on.TELEGRAM_AMQPS_KEY) { Assert (-not $rendered.Contains($secret)) 'deploy/compose.stage.amqps.yaml: the rendered file shows a secret' }
        }
    }
    finally {
        Remove-Item -Recurse -Force -LiteralPath $folder -ErrorAction SilentlyContinue
        $global:LASTEXITCODE = 0
    }
}

# A client of AMQP 0-9-1 over TLS (without an authority: over plain TCP), just enough to ask the broker what it allows. Every answer is one line:
#   unreachable            no TCP connection
#   refused: ...           the broker ended the TLS session, before it spoke AMQP
#   login refused          the user or the password is wrong
#   403 ... / 530 ...      the broker's own refusal
#   open / messages <n> / published / empty    done
$amqpsProbe = @'
using System;
using System.Buffers.Binary;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;

public static class AmqpsProbe
{
    public static string Run(int port, X509Certificate2 authority, X509Certificate2 client, bool tls12, string user, string password,
        string virtualHost, string queue, bool passive, bool publish, bool read)
    {
        using var tcp = new TcpClient { ReceiveTimeout = 20000, SendTimeout = 20000 };
        try { tcp.Connect("127.0.0.1", port); }
        catch (SocketException) { return "unreachable"; }

        var chain = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust, RevocationMode = X509RevocationMode.NoCheck };
        if (authority != null) chain.CustomTrustStore.Add(authority);
        var options = new SslClientAuthenticationOptions
        {
            TargetHost = "localhost",
            CertificateChainPolicy = chain,
            EnabledSslProtocols = tls12 ? SslProtocols.Tls12 : SslProtocols.Tls12 | SslProtocols.Tls13,
        };
        // As a context it is sent whatever authorities the broker names: a stranger's certificate really reaches it.
        if (client != null) options.ClientCertificateContext = SslStreamCertificateContext.Create(client, null, offline: true);
        using Stream stream = authority == null ? tcp.GetStream() : new SslStream(tcp.GetStream());
        try
        {
            (stream as SslStream)?.AuthenticateAsClient(options);
            stream.Write("AMQP\0\0\u0009\u0001"u8);
            Read(stream, 10, 10);
        }
        catch (Exception e) when (e is IOException or AuthenticationException) { return "refused: " + e.Message; }

        try
        {
            Send(stream, 0, 10, 11, w => { w.Write(0); Short(w, "PLAIN"); Long(w, "\0" + user + "\0" + password); Short(w, "en_US"); });
            byte[] tune;
            try { tune = Read(stream, 10, 30); }
            catch (IOException) { return "login refused"; }
            // Its own limits back, without heartbeats.
            Send(stream, 0, 10, 31, w => { w.Write(tune.AsSpan(4, 6)); w.Write((short)0); });
            Send(stream, 0, 10, 40, w => { Short(w, virtualHost); Short(w, ""); w.Write((byte)0); });
            Read(stream, 10, 41);
            if (string.IsNullOrEmpty(queue)) return "open";

            Send(stream, 1, 20, 10, w => Short(w, ""));
            Read(stream, 20, 11);
            if (publish)
            {
                Declare(stream, queue, false);
                Send(stream, 1, 85, 10, w => w.Write((byte)0));
                Read(stream, 85, 11);
                Send(stream, 1, 60, 40, w => { w.Write((short)0); Short(w, ""); Short(w, queue); w.Write((byte)0); });
                // The header: class, weight, size of the body, the flag of the delivery mode, 2 = persistent.
                Frame(stream, 2, 1, w => { w.Write(BinaryPrimitives.ReverseEndianness((short)60)); w.Write((short)0); w.Write(BinaryPrimitives.ReverseEndianness(4L)); w.Write(BinaryPrimitives.ReverseEndianness((short)0x1000)); w.Write((byte)2); });
                Frame(stream, 3, 1, w => w.Write("kept"u8));
                Read(stream, 60, 80);
                return "published";
            }

            if (read)
            {
                Send(stream, 1, 60, 70, w => { w.Write((short)0); Short(w, queue); w.Write((byte)0); });
                Read(stream, 60, 72);
                return "empty";
            }

            var declared = Declare(stream, queue, passive);
            return "messages " + BinaryPrimitives.ReadInt32BigEndian(declared.AsSpan(5 + declared[4]));
        }
        catch (InvalidOperationException e) { return e.Message; }
        catch (IOException e) { return "closed: " + e.Message; }
    }

    private static byte[] Declare(Stream stream, string queue, bool passive)
    {
        Send(stream, 1, 50, 10, w => { w.Write((short)0); Short(w, queue); w.Write((byte)(passive ? 3 : 2)); w.Write(0); });
        return Read(stream, 50, 11);
    }

    // The next method, which must be the expected one; the broker's Close of the connection or the channel is its refusal.
    private static byte[] Read(Stream stream, short expectedClass, short expectedMethod)
    {
        while (true)
        {
            var head = new byte[7];
            stream.ReadExactly(head);
            var payload = new byte[BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(3)) + 1];
            stream.ReadExactly(payload);
            if (head[0] == 8) continue;
            var (type, method) = (BinaryPrimitives.ReadInt16BigEndian(payload), BinaryPrimitives.ReadInt16BigEndian(payload.AsSpan(2)));
            if (type == expectedClass && method == expectedMethod) return payload;
            if ((type, method) is (10, 50) or (20, 40))
            {
                throw new InvalidOperationException(BinaryPrimitives.ReadInt16BigEndian(payload.AsSpan(4)) + " " + Encoding.UTF8.GetString(payload, 7, payload[6]));
            }

            throw new InvalidOperationException($"unexpected method {type}.{method}");
        }
    }

    private static void Send(Stream stream, short channel, short type, short method, Action<BinaryWriter> arguments) =>
        Frame(stream, 1, channel, w =>
        {
            w.Write(BinaryPrimitives.ReverseEndianness(type));
            w.Write(BinaryPrimitives.ReverseEndianness(method));
            arguments(w);
        });

    private static void Frame(Stream stream, byte kind, short channel, Action<BinaryWriter> payload)
    {
        using var body = new MemoryStream();
        using (var writer = new BinaryWriter(body, Encoding.UTF8, leaveOpen: true)) payload(writer);
        using var frame = new MemoryStream();
        using (var writer = new BinaryWriter(frame, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(kind);
            writer.Write(BinaryPrimitives.ReverseEndianness(channel));
            writer.Write(BinaryPrimitives.ReverseEndianness((int)body.Length));
            writer.Write(body.ToArray());
            writer.Write((byte)0xCE);
        }

        stream.Write(frame.ToArray());
        stream.Flush();
    }

    private static void Short(BinaryWriter writer, string text)
    {
        writer.Write((byte)Encoding.UTF8.GetByteCount(text));
        writer.Write(Encoding.UTF8.GetBytes(text));
    }

    private static void Long(BinaryWriter writer, string text)
    {
        writer.Write(BinaryPrimitives.ReverseEndianness(Encoding.UTF8.GetByteCount(text)));
        writer.Write(Encoding.UTF8.GetBytes(text));
    }
}
'@

# The live part, on a stand that runs without the port: turns it on, renews the certificate and the password, turns it off.
function Test-AmqpsStand([string]$DeployTag, [string]$CorePassword) {
    do { $port = Get-FreePort } while ($port -in $httpPort, $httpsPort)
    $authority = New-TestAuthority 'Deploy smoke'
    $stranger = New-TestAuthority 'Stranger'
    $client = (New-TestCertificate $authority).Object
    $foreign = (New-TestCertificate $stranger).Object

    function Set-Port([string]$Password) {
        $server = New-TestCertificate $authority
        Add-Content -Encoding ascii -LiteralPath $envFile @(
            "TELEGRAM_AMQPS_PORT=$port", "TELEGRAM_AMQPS_CA=$(ConvertTo-Base64 $authority.ExportCertificatePem())",
            "TELEGRAM_AMQPS_CERTIFICATE=$(ConvertTo-Base64 $server.Certificate)", "TELEGRAM_AMQPS_KEY=$(ConvertTo-Base64 $server.Key)",
            "TELEGRAM_GATEWAY_PASSWORD=$Password", "TELEGRAM_BRIDGE_URL=amqp://platform:${CorePassword}@rabbitmq:5672/telegram",
            # The stand's own gateway (the fake) works with the limited user too.
            "TELEGRAM_GATEWAY_URL=amqp://telegram-gateway:${Password}@rabbitmq:5672/telegram"
        )
        ConvertTo-Base64 $server.Key
    }
    function Invoke-Probe([string]$User, [string]$Password, [string]$VirtualHost, [string]$Queue = '', $Certificate = $client, [switch]$Tls12, [switch]$Passive, [switch]$Publish, [switch]$Read) {
        [AmqpsProbe]::Run($port, $authority, $Certificate, $Tls12, $User, $Password, $VirtualHost, $Queue, $Passive, $Publish, $Read)
    }
    function Assert-Answer([string]$Got, [string]$Pattern, [string]$What) { Assert ($Got -match $Pattern) "AMQPS: ${What}: got '$Got'" }
    function Get-Published {
        $id = docker @dc ps --quiet rabbitmq
        @(docker port $id | ForEach-Object { ("$_" -split ' ')[0] } | Sort-Object -Unique) -join ','
    }
    function Assert-Bridge([string]$When) {
        # The core reads telegram-events and the gateway telegram-commands, each with its own user.
        $deadline = [DateTime]::UtcNow.AddMinutes(1)
        do {
            $queues = docker @dc exec -T rabbitmq rabbitmqctl -s list_queues -p telegram name consumers 2>&1 | Out-String
            $ready = $queues -match '(?m)^telegram-events\s+1\s*$' -and $queues -match '(?m)^telegram-commands\s+1\s*$'
            if (-not $ready) { Start-Sleep -Seconds 3 }
        } while (-not $ready -and [DateTime]::UtcNow -lt $deadline)
        Assert $ready "AMQPS: ${When}: the core and the gateway do not both read the bridge's queues: $queues"
    }

    Assert ((Get-Published) -eq '') "AMQPS: without the setting the broker publishes '$(Get-Published)'"
    docker @dc exec -T rabbitmq rabbitmqctl -q add_vhost smoke-kept 2>&1 | Out-Null

    Write-Host '  AMQPS: on'
    $password = New-Password
    $key = Set-Port $password
    $result = Invoke-Deploy $DeployTag
    if ($result.Code) {
        $problems.Add((docker @dc logs --tail 40 rabbitmq 2>&1 | Out-String))
        Stop-WithProblems 'turning the AMQPS port on' $result
    }
    Assert-Running $DeployTag 'with the AMQPS port'
    Assert ((Get-Published) -eq '5671/tcp') "AMQPS: the broker must publish 5671 alone, publishes '$(Get-Published)'"
    $vhosts = docker @dc exec -T rabbitmq rabbitmqctl -s list_vhosts name 2>&1 | Out-String
    Assert ($vhosts -match '(?m)^smoke-kept\s*$') "AMQPS: the broker lost its data when the port was turned on: $vhosts"
    Assert-Bridge 'with the port'

    Assert-Answer (Invoke-Probe 'telegram-gateway' $password 'telegram') '^open$' 'the gateway with a certificate must connect'
    Assert-Answer (Invoke-Probe 'telegram-gateway' $password 'telegram' -Tls12) '^open$' 'the gateway must connect over TLS 1.2'
    Assert-Answer (Invoke-Probe 'telegram-gateway' $password 'telegram' -Certificate $null) '^refused' 'a client without a certificate must be refused'
    Assert-Answer (Invoke-Probe 'telegram-gateway' $password 'telegram' -Certificate $foreign) '^refused' 'a certificate of another authority must be refused'
    Assert-Answer (Invoke-Probe 'telegram-gateway' 'wrong-password' 'telegram') '^login refused$' 'a wrong password must be refused'

    Assert-Answer (Invoke-Probe 'platform' $CorePassword '/' 'smoke-kept' -Publish) '^published$' 'the core must write to its own virtual host'
    Assert-Answer (Invoke-Probe 'platform' $CorePassword 'telegram' 'smoke-private' -Publish) '^published$' "the core must write to the bridge's virtual host"
    Assert-Answer (Invoke-Probe 'telegram-gateway' $password 'telegram' 'telegram-commands_skipped') '^messages 0$' 'the gateway must create its own queue'
    Assert-Answer (Invoke-Probe 'telegram-gateway' $password 'telegram' 'smoke-other') '^403 ' 'the gateway must not create another queue'
    Assert-Answer (Invoke-Probe 'telegram-gateway' $password 'telegram' 'telegram-commands_skipped' -Read) '^empty$' 'the gateway must read its own queue'
    Assert-Answer (Invoke-Probe 'telegram-gateway' $password 'telegram' 'smoke-private' -Read) '^403 ' 'the gateway must not read another queue'
    foreach ($vhost in '/', 'smoke-kept') { Assert-Answer (Invoke-Probe 'telegram-gateway' $password $vhost) '^530 ' "the gateway must not open the virtual host $vhost" }

    # Neither the password nor the key is in the log of the deploy, in the broker's log or in the container's settings.
    $seen = $result.Output + (docker @dc logs rabbitmq 2>&1 | Out-String) + (docker inspect (docker @dc ps --quiet rabbitmq) | Out-String)
    foreach ($secret in $password, $key) { Assert (-not $seen.Contains($secret)) 'AMQPS: a secret is in a log or in the settings of the container' }

    # A renewed certificate and password: the container is replaced, the queues with their messages stay.
    Write-Host '  AMQPS: renewal'
    $renewed = New-Password
    $null = Set-Port $renewed
    $result = Invoke-Deploy $DeployTag
    if ($result.Code) { Stop-WithProblems 'renewing the AMQPS certificate' $result }
    Assert-Bridge 'after the renewal'
    Assert-Answer (Invoke-Probe 'telegram-gateway' $renewed 'telegram') '^open$' 'the gateway must connect after the renewal'
    Assert-Answer (Invoke-Probe 'telegram-gateway' $password 'telegram') '^login refused$' 'the old password must be refused'
    Assert-Answer (Invoke-Probe 'platform' $CorePassword '/' 'smoke-kept' -Passive) '^messages 1$' "the core's message must survive the renewal"
    Assert-Answer (Invoke-Probe 'platform' $CorePassword 'telegram' 'smoke-private' -Passive) '^messages 1$' "the bridge's message must survive the renewal"

    # Off again: the port is closed.
    Write-Host '  AMQPS: off'
    Add-Content -Encoding ascii -LiteralPath $envFile 'TELEGRAM_AMQPS_PORT=', 'TELEGRAM_GATEWAY_URL=', "TELEGRAM_BRIDGE_URL=amqp://platform:${CorePassword}@rabbitmq:5672/"
    $result = Invoke-Deploy $DeployTag
    if ($result.Code) { Stop-WithProblems 'turning the AMQPS port off' $result }
    Assert ((Get-Published) -eq '') "AMQPS: turned off, the broker still publishes '$(Get-Published)'"
}
