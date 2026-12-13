#!/usr/bin/env pwsh
# The restore test of the database backups (E17-16, ADR-0267, docs/RUNBOOK.md), a step of scripts/verify.ps1.
# Runs the very scripts of the stand (the inline configs backup-script, backup-offsite-script and
# postgres-exporter-queries of deploy/compose.stage.yaml) in the stand's own pinned images, on this Docker:
#   1. a PostgreSQL with one schema per module, seeded with rows, sequences, indexes and an outbox backlog;
#   2. `backup.sh once` makes a dump and reports it over OTLP to a Prometheus, which then holds the series of the alerts;
#   3. `backup.sh restore latest --yes` restores it into a fresh server, as docs/RUNBOOK.md says: every table has the
#      same rows (a count and a hash per table) and every sequence the same value; without --yes it refuses;
#   4. a failed dump leaves no file and reports the failure; dumps past their retention go after a good one;
#   5. backup-offsite copies the dumps to an S3 bucket (MinIO), and a dump fetched back from it restores the same data;
#   6. postgres-exporter with the stand's queries reports the database up and the outbox backlog per schema.
# Needs the Docker daemon: skipped locally without it, required in CI.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$text = Get-Content -Raw -Encoding utf8 -LiteralPath (Join-Path $root 'deploy/compose.stage.yaml')
$problems = [System.Collections.Generic.List[string]]::new()
function Assert($condition, [string]$message) { if (-not $condition) { $problems.Add($message) } }

function Get-InlineConfig([string]$Name) {
    $m = [regex]::Match($text, "(?m)^  $([regex]::Escape($Name)):\r?\n    content: \|\r?\n((?:(?:      .*)?\r?\n)*)")
    if (-not $m.Success) { throw "deploy/compose.stage.yaml: no inline config $Name" }
    (($m.Groups[1].Value -split '\r?\n' | ForEach-Object { if ($_.Length -ge 6) { $_.Substring(6) } else { '' } }) -join "`n").Replace('$$', '$')
}
function Get-Image([string]$Service, [string]$File = $text) {
    $m = [regex]::Match($File, "(?ms)^  ${Service}:\s*$.*?^    image: (\S+)\s*$")
    if (-not $m.Success) { throw "no image of the service $Service" }
    $m.Groups[1].Value
}
$postgresImage = Get-Image 'backup'
$rcloneImage = Get-Image 'backup-offsite'
$exporterImage = Get-Image 'postgres-exporter'
$prometheusImage = Get-Image 'prometheus'
$minioImage = Get-Image 'minio' (Get-Content -Raw -Encoding utf8 -LiteralPath (Join-Path $root 'compose.yaml'))

$id = "kitabber-backup-test-$PID"
$net = $id
$work = Join-Path ([IO.Path]::GetTempPath()) $id
New-Item -ItemType Directory -Force -Path $work | Out-Null
foreach ($pair in @{ 'backup.sh' = 'backup-script'; 'backup-offsite.sh' = 'backup-offsite-script'; 'queries.yaml' = 'postgres-exporter-queries' }.GetEnumerator()) {
    [IO.File]::WriteAllText((Join-Path $work $pair.Key), (Get-InlineConfig $pair.Value) + "`n")
}
$password = -join ((1..24) | ForEach-Object { '{0:x}' -f (Get-Random -Maximum 16) })
$containers = [System.Collections.Generic.List[string]]::new()
$volumes = [System.Collections.Generic.List[string]]::new()

function Invoke-Docker {
    $a = $args
    $out = & { $ErrorActionPreference = 'Continue'; docker @a 2>&1 | Out-String }
    [pscustomobject]@{ Code = $LASTEXITCODE; Output = $out }
}
function Start-Container([string]$Name, [string[]]$Arguments) {
    $r = Invoke-Docker run -d --name "$id-$Name" --network $net @Arguments
    if ($r.Code) { throw "docker run $Name failed: $($r.Output)" }
    $containers.Add("$id-$Name")
    "$id-$Name"
}
function Start-Postgres([string]$Name) {
    $c = Start-Container $Name @('-e', 'POSTGRES_USER=platform', '-e', "POSTGRES_PASSWORD=$password", '-e', 'POSTGRES_DB=platform', $postgresImage)
    $deadline = [DateTime]::UtcNow.AddMinutes(2)
    # pg_isready over TCP: the image's first start runs the server on the socket only while it initialises.
    while ((Invoke-Docker exec $c pg_isready -h 127.0.0.1 -U platform -d platform).Code) {
        if ([DateTime]::UtcNow -gt $deadline) { throw "PostgreSQL $Name did not start: $((Invoke-Docker logs --tail 20 $c).Output)" }
        Start-Sleep -Seconds 1
    }
    $c
}
function Invoke-Sql([string]$Container, [string]$Sql) {
    $out = & { $ErrorActionPreference = 'Continue'; $Sql | docker exec -i $Container psql -v ON_ERROR_STOP=1 -U platform -d platform -At -q 2>&1 | Out-String }
    if ($LASTEXITCODE) { throw "psql in ${Container}: $out" }
    $out.Trim()
}
# The scripts run as the stand runs them: the image, the volume of the dumps, the variables of compose.stage.yaml.
function Invoke-Backup([string]$PgHost, [string]$Volume, [string[]]$Command, [string[]]$Extra = @()) {
    Invoke-Docker run --rm --network $net -v "${Volume}:/backups" -v "${work}:/scripts:ro" `
        -e "PGHOST=$PgHost" -e PGUSER=platform -e "PGPASSWORD=$password" -e PGDATABASE=platform `
        -e BACKUP_INTERVAL_HOURS=6 -e BACKUP_RETENTION_DAYS=14 -e "BACKUP_METRICS_URL=http://${id}-prometheus:9090/api/v1/otlp/v1/metrics" `
        @Extra --entrypoint sh $postgresImage /scripts/backup.sh @Command
}
function Invoke-Offsite([string]$Volume, [string[]]$Command) {
    Invoke-Docker run --rm --network $net -v "${Volume}:/backups" -v "${work}:/scripts:ro" `
        -e RCLONE_CONFIG_OFFSITE_TYPE=s3 -e RCLONE_CONFIG_OFFSITE_PROVIDER=Other -e "RCLONE_CONFIG_OFFSITE_ENDPOINT=http://${id}-minio:9000" `
        -e RCLONE_CONFIG_OFFSITE_REGION=us-east-1 -e RCLONE_CONFIG_OFFSITE_ACCESS_KEY_ID=backup -e "RCLONE_CONFIG_OFFSITE_SECRET_ACCESS_KEY=$password" `
        -e BACKUP_STORAGE_BUCKET=backups -e "BACKUP_METRICS_URL=http://${id}-prometheus:9090/api/v1/otlp/v1/metrics" `
        --entrypoint sh $rcloneImage /scripts/backup-offsite.sh @Command
}
function Get-HostUrl([string]$Container, [int]$Port) {
    $mapped = ((Invoke-Docker port $Container $Port).Output -split '\r?\n' | Where-Object { $_ -match '^127\.0\.0\.1:\d+$' } | Select-Object -First 1)
    "http://$mapped"
}
function Get-Text([string]$Url) {
    try { (Invoke-WebRequest -Uri $Url -TimeoutSec 10 -SkipHttpErrorCheck).Content } catch { '' }
}
function Get-PromValue([string]$Query) {
    $body = Get-Text "$promUrl/api/v1/query?query=$([uri]::EscapeDataString($Query))"
    try { $result = ($body | ConvertFrom-Json).data.result } catch { return $null }
    if ($result.Count) { [double]$result[0].value[1] } else { $null }
}
function Wait-Until([scriptblock]$Condition, [int]$Seconds = 60) {
    $deadline = [DateTime]::UtcNow.AddSeconds($Seconds)
    while (-not (& $Condition)) {
        if ([DateTime]::UtcNow -gt $deadline) { return $false }
        Start-Sleep -Seconds 2
    }
    $true
}

# Every table: its rows counted and hashed; every sequence: its value. Equal on both servers means the same data.
$fingerprint = @'
SELECT string_agg(line, E'\n' ORDER BY line) FROM (
  SELECT format('%s.%s rows=%s md5=%s', table_schema, table_name,
    (xpath('/row/n/text()', query_to_xml(format('SELECT count(*) AS n FROM %I.%I', table_schema, table_name), false, true, '')))[1]::text,
    (xpath('/row/h/text()', query_to_xml(format('SELECT md5(coalesce(string_agg(t::text, ''|'' ORDER BY t::text), '''')) AS h FROM %I.%I t', table_schema, table_name), false, true, '')))[1]::text) AS line
  FROM information_schema.tables
  WHERE table_schema NOT IN ('pg_catalog', 'information_schema') AND table_type = 'BASE TABLE'
  UNION ALL
  SELECT format('%s.%s last_value=%s', schemaname, sequencename, coalesce(last_value::text, '-')) FROM pg_sequences
) lines;
'@
$seed = @'
CREATE SCHEMA identity;
CREATE SCHEMA posts;
CREATE SCHEMA comments;
CREATE TABLE identity.accounts (id bigserial PRIMARY KEY, email text NOT NULL UNIQUE, created_at timestamptz NOT NULL DEFAULT now());
INSERT INTO identity.accounts (email) SELECT 'user' || g || '@example.org' FROM generate_series(1, 500) g;
CREATE TABLE posts.posts (id uuid PRIMARY KEY DEFAULT gen_random_uuid(), author_id bigint NOT NULL, title text NOT NULL, body jsonb NOT NULL, published_at timestamptz);
CREATE INDEX ix_posts_published_at ON posts.posts (published_at DESC);
INSERT INTO posts.posts (author_id, title, body, published_at)
  SELECT g % 500 + 1, 'Пост ' || g, jsonb_build_object('text', repeat('текст ', g % 50)), now() - g * interval '1 hour' FROM generate_series(1, 2000) g;
CREATE TABLE posts.post_versions (id bigserial PRIMARY KEY, post_id uuid NOT NULL REFERENCES posts.posts (id), version int NOT NULL);
INSERT INTO posts.post_versions (post_id, version) SELECT id, v FROM posts.posts, generate_series(1, 2) v;
CREATE TABLE comments.comments (id bigserial PRIMARY KEY, post_id uuid NOT NULL, body text NOT NULL);
INSERT INTO comments.comments (post_id, body) SELECT id, 'Комментарий ' || n FROM posts.posts, generate_series(1, 3) n;
-- MassTransit's outbox (ADR-0005): two messages of posts wait, the oldest for twenty minutes; that of comments is empty.
CREATE TABLE posts.outbox_message (sequence_number bigserial PRIMARY KEY, sent_time timestamptz NOT NULL, body text NOT NULL);
INSERT INTO posts.outbox_message (sent_time, body) VALUES (now() - interval '20 minutes', '{}'), (now() - interval '1 minute', '{}');
CREATE TABLE comments.outbox_message (sequence_number bigserial PRIMARY KEY, sent_time timestamptz NOT NULL, body text NOT NULL);
'@

$null = & { $ErrorActionPreference = 'Continue'; docker version --format '{{.Server.Version}}' 2>&1 }
if ($LASTEXITCODE) {
    if ($env:CI) { Write-Host '  CI must run the restore test of the backups: the Docker daemon is not running'; exit 1 }
    Write-Host '  (the Docker daemon is not running: the restore test of the backups skipped)'
    exit 0
}

try {
    $r = Invoke-Docker network create $net
    if ($r.Code) { throw "docker network create: $($r.Output)" }
    foreach ($v in 'dumps', 'fetched') { $volumes.Add("$id-$v") }
    $prom = Start-Container 'prometheus' @('-p', '127.0.0.1::9090', $prometheusImage, '--config.file=/etc/prometheus/prometheus.yml', '--web.enable-otlp-receiver')
    $minio = Start-Container 'minio' @('-e', 'MINIO_ROOT_USER=backup', '-e', "MINIO_ROOT_PASSWORD=$password", $minioImage, 'server', '/data')
    $source = Start-Postgres 'source'
    $target = Start-Postgres 'target'
    $exporter = Start-Container 'exporter' @('-p', '127.0.0.1::9187', '-v', "${work}:/queries:ro",
        '-e', "DATA_SOURCE_URI=${id}-source:5432/platform?sslmode=disable", '-e', 'DATA_SOURCE_USER=platform', '-e', "DATA_SOURCE_PASS=$password",
        '-e', 'PG_EXPORTER_EXTEND_QUERY_PATH=/queries/queries.yaml', $exporterImage)
    $promUrl = Get-HostUrl $prom 9090
    $null = Invoke-Sql $source $seed
    $expected = Invoke-Sql $source $fingerprint
    Assert ($expected -match '(?m)^posts\.posts rows=2000 ' -and $expected -match '(?m)^comments\.comments rows=6000 ') "the seed did not fill the source: $expected"

    # 1. A dump, reported to Prometheus. Retention: a dump older than 14 days goes after a good one.
    $null = Invoke-Docker run --rm -v "$id-dumps:/backups" --entrypoint sh $postgresImage -c "touch -d '2020-01-01 00:00' /backups/platform-20200101T000000Z.dump"
    $r = Invoke-Backup $source "$id-dumps" @('once')
    Assert ($r.Code -eq 0) "backup.sh once failed: $($r.Output)"
    $list = (Invoke-Backup $source "$id-dumps" @('list')).Output
    $dumps = @($list -split '\r?\n' | Where-Object { $_ -match '^platform-\d{8}T\d{6}Z\.dump$' })
    Assert ($dumps.Count -eq 1 -and $dumps[0] -ne 'platform-20200101T000000Z.dump') "after one dump the list should hold it alone (the old one removed), got: $list"

    # 2. The restore refuses without --yes, then restores into the fresh server.
    $r = Invoke-Backup $target "$id-dumps" @('restore', 'latest')
    Assert ($r.Code -eq 2) "restore without --yes must refuse with exit code 2, got $($r.Code): $($r.Output)"
    $null = Invoke-Sql $target 'CREATE TABLE public.leftover (id int);'
    $r = Invoke-Backup $target "$id-dumps" @('restore', 'latest', '--yes')
    Assert ($r.Code -eq 0) "backup.sh restore latest --yes failed: $($r.Output)"
    $actual = Invoke-Sql $target $fingerprint
    Assert ($actual -eq $expected) "the restored database differs from the source:`n--- source`n$expected`n--- restored`n$actual"

    # 3. A failed dump: no file, a non-zero exit, the failure reported.
    $r = Invoke-Backup "$id-nowhere" "$id-dumps" @('once')
    Assert ($r.Code -ne 0) 'backup.sh once against a missing server must fail'
    $list = (Invoke-Backup $source "$id-dumps" @('list')).Output
    Assert (@($list -split '\r?\n' | Where-Object { $_ -match '^platform-' }).Count -eq 1) "a failed dump must leave no file, got: $list"
    Assert (Wait-Until { (Get-PromValue 'kitabber_backup_last_run_failed{job="platform-backup"}') -eq 1 }) 'Prometheus has no kitabber_backup_last_run_failed 1 after the failed dump'
    $last = Get-PromValue 'kitabber_backup_last_success_timestamp_seconds{job="platform-backup"}'
    $now = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
    Assert ($last -and [math]::Abs($now - $last) -lt 600) "Prometheus has no fresh kitabber_backup_last_success_timestamp_seconds: $last"
    Assert ((Get-PromValue 'kitabber_backup_interval_seconds{job="platform-backup"}') -eq 21600) 'Prometheus has no kitabber_backup_interval_seconds 21600'
    Assert ((Get-PromValue 'kitabber_backup_size_bytes{job="platform-backup"}') -gt 0) 'Prometheus has no kitabber_backup_size_bytes'

    # 4. The copy outside the server, and a restore from it alone.
    $r = Invoke-Docker run --rm --network $net -e RCLONE_CONFIG_OFFSITE_TYPE=s3 -e RCLONE_CONFIG_OFFSITE_PROVIDER=Other `
        -e "RCLONE_CONFIG_OFFSITE_ENDPOINT=http://${id}-minio:9000" -e RCLONE_CONFIG_OFFSITE_ACCESS_KEY_ID=backup `
        -e "RCLONE_CONFIG_OFFSITE_SECRET_ACCESS_KEY=$password" $rcloneImage mkdir offsite:backups
    Assert ($r.Code -eq 0) "rclone mkdir of the bucket failed: $($r.Output)"
    $r = Invoke-Offsite "$id-dumps" @('once')
    Assert ($r.Code -eq 0) "backup-offsite.sh once failed: $($r.Output)"
    $r = Invoke-Offsite "$id-fetched" @('fetch', 'latest')
    Assert ($r.Code -eq 0 -and $r.Output -match "fetch: $([regex]::Escape($dumps[0]))") "backup-offsite.sh fetch latest failed: $($r.Output)"
    $null = Invoke-Sql $target 'DROP SCHEMA posts CASCADE;'
    $r = Invoke-Backup $target "$id-fetched" @('restore', 'latest', '--yes')
    Assert ($r.Code -eq 0) "restore of the fetched dump failed: $($r.Output)"
    $actual = Invoke-Sql $target $fingerprint
    Assert ($actual -eq $expected) "the database restored from the bucket differs from the source:`n$actual"
    Assert (Wait-Until { (Get-PromValue 'kitabber_backup_offsite_last_success_timestamp_seconds{job="platform-backup"}') -gt 0 }) 'Prometheus has no kitabber_backup_offsite_last_success_timestamp_seconds'

    # 5. postgres-exporter with the stand's queries.
    $exporterUrl = Get-HostUrl $exporter 9187
    $metrics = ''
    $ready = Wait-Until { $script:metrics = Get-Text "$exporterUrl/metrics"; $script:metrics -match '(?m)^kitabber_outbox_messages\{' }
    Assert ($ready) "postgres-exporter has no kitabber_outbox_messages: $((Invoke-Docker logs --tail 20 $exporter).Output)"
    Assert ($metrics -match '(?m)^pg_up(\{[^}]*\})? 1$') 'postgres-exporter does not report pg_up 1'
    Assert ($metrics -match '(?m)^kitabber_outbox_messages\{[^}]*schema="posts"[^}]*\} 2$') 'postgres-exporter: kitabber_outbox_messages of posts is not 2'
    Assert ($metrics -match '(?m)^kitabber_outbox_messages\{[^}]*schema="comments"[^}]*\} 0$') 'postgres-exporter: kitabber_outbox_messages of comments is not 0'
    $m = [regex]::Match($metrics, '(?m)^kitabber_outbox_oldest_seconds\{[^}]*schema="posts"[^}]*\} (\S+)$')
    Assert ($m.Success -and [double]$m.Groups[1].Value -ge 1200) "postgres-exporter: kitabber_outbox_oldest_seconds of posts is not 20 minutes: $($m.Value)"
    Assert ($metrics -match '(?m)^pg_settings_max_connections(\{[^}]*\})? \d' -and $metrics -match '(?m)^pg_stat_database_numbackends\{') 'postgres-exporter lacks pg_settings_max_connections or pg_stat_database_numbackends (PostgresConnectionsHigh)'
}
catch { $problems.Add("$_") }
finally {
    foreach ($c in $containers) { $null = Invoke-Docker rm -f -v $c }
    foreach ($v in $volumes) { $null = Invoke-Docker volume rm -f $v }
    $null = Invoke-Docker network rm $net
    Remove-Item -Recurse -Force -LiteralPath $work -ErrorAction SilentlyContinue
}
if ($problems.Count) {
    $problems | ForEach-Object { Write-Host "  $_" }
    exit 1
}
Write-Host 'backup restore: OK'
