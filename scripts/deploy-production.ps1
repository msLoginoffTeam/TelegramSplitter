$ErrorActionPreference = "Continue"

foreach ($variableName in @("POSTGRES_PASSWORD", "TELEGRAM_BOT_TOKEN")) {
    if ([string]::IsNullOrWhiteSpace([Environment]::GetEnvironmentVariable($variableName))) {
        throw "Missing required environment variable: $variableName"
    }
}

$dockerReadyBy = (Get-Date).AddMinutes(5)
do {
    & $env:ComSpec /d /c 'docker info >NUL 2>NUL'
    if ($LASTEXITCODE -eq 0) {
        break
    }

    Start-Sleep -Seconds 5
} while ((Get-Date) -lt $dockerReadyBy)

if ($LASTEXITCODE -ne 0) {
    throw "Docker daemon did not become ready within five minutes."
}

docker network inspect splitter-internal *> $null
if ($LASTEXITCODE -ne 0) {
    docker network create splitter-internal
    if ($LASTEXITCODE -ne 0) {
        throw "Unable to create Docker network splitter-internal."
    }
}

$ErrorActionPreference = 'Stop'
function Invoke-CheckedDocker {
    # Windows PowerShell may treat harmless native stderr as an error.
    $ErrorActionPreference = 'Continue'
    & docker @args
    if ($LASTEXITCODE -ne 0) { throw "Docker step failed: $($args[0])" }
}

$compose = @('compose','-f','compose.production.yml')
$operationsDirectory = "C:\SplitterOps"
New-Item -ItemType Directory -Path $operationsDirectory -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'manual-backup.sh') -Destination (Join-Path $operationsDirectory 'manual-backup.sh') -Force
$db = Invoke-CheckedDocker @compose ps -q db
if (!$db) { throw 'Expected existing production database. Refusing to initialize an empty volume.' }
if ($env:POSTGRES_DB -and $env:POSTGRES_DB -ne "splitterdb") { throw "Unexpected database name" }

# Use stdin for quoted PostgreSQL identifiers (Windows PowerShell strips embedded quotes).
$latest = 'SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY 1 DESC LIMIT 1;' | docker exec -i $db psql -U splitter -d splitterdb -At -v ON_ERROR_STOP=1
if ($LASTEXITCODE -ne 0 -or !$latest) { throw 'Cannot identify current schema' }
if ($latest -lt '20261220102441_ActivateGroupMembers' -and $latest -ne '20260811123208_AddSoftDeleteForOperations') {
    throw 'Unexpected intermediate schema. Inspect migrations before deploying.'
}
if ($latest -eq '20260811123208_AddSoftDeleteForOperations') {
    Invoke-CheckedDocker @compose build api
    $id = [Guid]::NewGuid().ToString('N')
    $copy = "splitter_rehearsal_$id"
    $dump = "/tmp/$copy.dump"
    $directory = 'C:\Users\MaximLoginov\SplitterBackups'
    New-Item -ItemType Directory -Path $directory -Force | Out-Null
    $probe = Join-Path $directory "$id.probe"
    New-Item -ItemType File -Path $probe | Out-Null
    Remove-Item -LiteralPath $probe
    $archive = Join-Path $directory "pre_members_$id.dump"
    $created = $false
    Invoke-CheckedDocker @compose stop api
    try {
        Invoke-CheckedDocker exec $db pg_dump -Fc -U splitter -d splitterdb -f $dump
        Invoke-CheckedDocker cp "${db}:$dump" $archive
        if ((Get-Item -LiteralPath $archive).Length -le 0) { throw 'Backup empty' }
        Write-Host "Pre-cutover backup: $archive"
        Invoke-CheckedDocker cp $archive "${db}:$dump"
        Invoke-CheckedDocker exec $db createdb -U splitter $copy
        $created = $true
        Invoke-CheckedDocker exec $db pg_restore --exit-on-error -U splitter -d $copy $dump
        $env:POSTGRES_DB = $copy
        Invoke-CheckedDocker @compose run --rm --no-deps -T api --Logging:LogLevel:Default=Warning --rehearse-members
        Write-Host 'Rehearsal passed: legacy rows, rights, balances and references verified.'
    } catch {
        Remove-Item Env:POSTGRES_DB -ErrorAction SilentlyContinue
        Invoke-CheckedDocker @compose start api
        throw
    } finally {
        Remove-Item Env:POSTGRES_DB -ErrorAction SilentlyContinue
        if ($created) { docker exec $db dropdb -U splitter $copy }
        docker exec $db rm -f $dump
    }
    Invoke-CheckedDocker @compose up -d --no-deps --no-build api
} else {
    Invoke-CheckedDocker @compose up -d --build --remove-orphans api
}
Invoke-CheckedDocker @compose up -d --no-deps --force-recreate manual-backup

$deadline = (Get-Date).AddMinutes(3)
do {
    try {
        $health = Invoke-RestMethod -Uri 'http://127.0.0.1:5050/health' -TimeoutSec 5
        if ($health.status -eq 'ok') { break }
    } catch {}
    Start-Sleep -Seconds 3
} while ((Get-Date) -lt $deadline)
if ($health.status -ne 'ok') { throw 'API did not become healthy' }
$ErrorActionPreference = 'Continue'

foreach ($scriptName in @("backup-production-postgres.ps1", "install-production-backup-task.ps1")) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $scriptName) -Destination (Join-Path $operationsDirectory $scriptName) -Force
}
