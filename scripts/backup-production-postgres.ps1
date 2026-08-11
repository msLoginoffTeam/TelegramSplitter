[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$BackupDirectory,

    [ValidateRange(1, 31)]
    [int]$DailyRetentionDays = 3,

    [ValidateRange(1, 52)]
    [int]$WeeklyRetentionWeeks = 4,

    [ValidateRange(1, 60)]
    [int]$MonthlyRetentionMonths = 6
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$composeProject = "telegram-splitter-backend"
$databaseService = "db"
$databaseName = "splitterdb"
$databaseUser = "splitter"
$backupPrefix = "splitterdb_"

function Invoke-Docker {
    param(
        [Parameter(Mandatory = $true)]
        [string[]]$Arguments
    )

    # Docker Desktop may emit a harmless seccomp warning to stderr. Capture it and
    # rely on the exit code, otherwise Windows PowerShell treats that warning as an error.
    $previousErrorActionPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = "Continue"
        $output = & docker @Arguments 2>&1
        $exitCode = 0
        $lastExitCodeVariable = Get-Variable -Name LASTEXITCODE -Scope Global -ErrorAction SilentlyContinue
        if ($null -ne $lastExitCodeVariable) {
            $exitCode = $global:LASTEXITCODE
        }
    }
    finally {
        $ErrorActionPreference = $previousErrorActionPreference
    }

    if ($exitCode -ne 0) {
        $message = ($output | ForEach-Object { $_.ToString() }) -join [Environment]::NewLine
        throw "Docker command failed (exit code $exitCode): docker $($Arguments -join ' ')$([Environment]::NewLine)$message"
    }

    return @($output | ForEach-Object { $_.ToString() })
}

function Get-WeekKey {
    param([datetime]$Date)

    $calendar = [Globalization.CultureInfo]::InvariantCulture.Calendar
    $week = $calendar.GetWeekOfYear(
        $Date,
        [Globalization.CalendarWeekRule]::FirstFourDayWeek,
        [DayOfWeek]::Monday)

    return "{0}-W{1:D2}" -f $Date.Year, $week
}

function Keep-LatestPerPeriod {
    param(
        [System.IO.FileInfo[]]$Files,
        [scriptblock]$KeySelector,
        [System.Collections.Generic.HashSet[string]]$Keep
    )

    $Files |
        Group-Object -Property $KeySelector |
        ForEach-Object {
            $latest = $_.Group | Sort-Object LastWriteTime -Descending | Select-Object -First 1
            [void]$Keep.Add($latest.FullName)
        }
}

New-Item -ItemType Directory -Path $BackupDirectory -Force | Out-Null
$resolvedBackupDirectory = (Resolve-Path -LiteralPath $BackupDirectory).Path

$containerIds = @(
    Invoke-Docker @(
        "ps",
        "--filter", "label=com.docker.compose.project=$composeProject",
        "--filter", "label=com.docker.compose.service=$databaseService",
        "--format", "{{.ID}}"
    ) | Where-Object { $_ -match "^[0-9a-f]{12,64}$" } | Sort-Object -Unique
)

if ($containerIds.Count -ne 1) {
    throw "Expected exactly one running production database container, found $($containerIds.Count)."
}

$containerId = $containerIds[0]
$timestamp = Get-Date -Format "yyyy-MM-dd_HH-mm-ss"
$backupFileName = "$backupPrefix$timestamp.dump"
$backupPath = Join-Path $resolvedBackupDirectory $backupFileName
$containerBackupPath = "/tmp/$backupFileName"

if (Test-Path -LiteralPath $backupPath) {
    throw "Backup file already exists: $backupPath"
}

try {
    $null = Invoke-Docker @(
        "exec", $containerId,
        "sh", "-c",
        "set -eu; pg_dump -U '$databaseUser' -d '$databaseName' -Fc --file '$containerBackupPath'"
    )
    $null = Invoke-Docker @("exec", $containerId, "pg_restore", "--list", $containerBackupPath)
    $null = Invoke-Docker @("cp", "${containerId}:$containerBackupPath", $backupPath)
}
finally {
    # A failed cleanup must not hide the original backup error.
    try {
        $null = Invoke-Docker @("exec", $containerId, "rm", "-f", $containerBackupPath)
    }
    catch {
        Write-Warning "Unable to remove temporary dump from the database container: $($_.Exception.Message)"
    }
}

$backupFile = Get-Item -LiteralPath $backupPath
if ($backupFile.Length -eq 0) {
    throw "Created backup is empty: $backupPath"
}

$now = Get-Date
$keep = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$allBackups = @(Get-ChildItem -LiteralPath $resolvedBackupDirectory -File -Filter "$backupPrefix*.dump" | Sort-Object LastWriteTime -Descending)

# Keep every backup from today and the two preceding calendar days.
$dailyCutoff = $now.Date.AddDays(-($DailyRetentionDays - 1))
$dailyBackups = @($allBackups | Where-Object { $_.LastWriteTime.Date -ge $dailyCutoff })
foreach ($file in $dailyBackups) {
    [void]$keep.Add($file.FullName)
}

# From older backups retain the latest one per week for four weeks and per month for six months.
$weeklyCandidates = @($allBackups | Where-Object { $_.LastWriteTime -ge $now.AddDays(-7 * $WeeklyRetentionWeeks) })
Keep-LatestPerPeriod -Files $weeklyCandidates -KeySelector { Get-WeekKey $_.LastWriteTime } -Keep $keep

$monthlyCandidates = @($allBackups | Where-Object { $_.LastWriteTime -ge $now.AddMonths(-$MonthlyRetentionMonths) })
Keep-LatestPerPeriod -Files $monthlyCandidates -KeySelector { "{0:yyyy-MM}" -f $_.LastWriteTime } -Keep $keep

$removedCount = 0
foreach ($file in $allBackups) {
    if (-not $keep.Contains($file.FullName)) {
        Remove-Item -LiteralPath $file.FullName -Force
        $removedCount++
    }
}

Write-Host "Backup created: $backupPath ($([Math]::Round($backupFile.Length / 1MB, 2)) MB). Retention removed: $removedCount file(s)."
