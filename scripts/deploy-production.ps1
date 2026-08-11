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

docker compose -f compose.production.yml up -d --build --remove-orphans
if ($LASTEXITCODE -ne 0) {
    throw "Backend deployment failed."
}

$operationsDirectory = "C:\SplitterOps"
New-Item -ItemType Directory -Path $operationsDirectory -Force | Out-Null
foreach ($scriptName in @("backup-production-postgres.ps1", "install-production-backup-task.ps1")) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $scriptName) -Destination (Join-Path $operationsDirectory $scriptName) -Force
}
