[CmdletBinding()]
param(
    [string]$BackupDirectory = "C:\Users\MaximLoginov\SplitterBackups",
    [string]$OperationsDirectory = "C:\SplitterOps",
    [string]$TaskName = "SplitterPostgresBackup",
    [datetime]$RunAt = [datetime]::Today.AddHours(8)
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$backupScriptPath = Join-Path $OperationsDirectory "backup-production-postgres.ps1"
if (-not (Test-Path -LiteralPath $backupScriptPath)) {
    throw "Backup script is missing: $backupScriptPath. Deploy the backend first."
}

New-Item -ItemType Directory -Path $BackupDirectory -Force | Out-Null

$arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File `"$backupScriptPath`" -BackupDirectory `"$BackupDirectory`""
$action = New-ScheduledTaskAction -Execute "powershell.exe" -Argument $arguments
$trigger = New-ScheduledTaskTrigger -Daily -At $RunAt
$settings = New-ScheduledTaskSettingsSet -StartWhenAvailable -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 10) -ExecutionTimeLimit (New-TimeSpan -Hours 2) -MultipleInstances IgnoreNew
$taskUser = [Security.Principal.WindowsIdentity]::GetCurrent().Name
$principal = New-ScheduledTaskPrincipal -UserId $taskUser -LogonType Interactive

# The same signed-in Windows account owns Docker Desktop. A locked screen is still
# a signed-in session, so the task can use Docker; after a reboot it runs on next sign-in.
Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger -Settings $settings -Principal $principal -Description "Daily logical backup of Telegram Splitter PostgreSQL" -Force | Out-Null

Write-Host "Scheduled task '$TaskName' was created. Run it once now from Task Scheduler to verify the first dump."
