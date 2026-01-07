param(
  [string]$ServiceName = 'clash-royale-bot',
  [int]$EventHoursBack = 6
)

$ErrorActionPreference = 'Continue'

$outPath = Join-Path $PSScriptRoot 'diag-1053-output.txt'
try {
  Stop-Transcript | Out-Null
} catch {}
try {
  if (Test-Path $outPath) { Remove-Item $outPath -Force -ErrorAction SilentlyContinue }
  Start-Transcript -Path $outPath -Force | Out-Null
} catch {
  Write-Host "(warn) Failed to start transcript: $($_.Exception.Message)"
}

$pd      = Join-Path $env:ProgramData 'ServiceManager'
$hostDir = Join-Path $pd 'host'
$logsDir = Join-Path $pd 'logs'

Write-Host "== Service =="
Write-Host "ServiceName: $ServiceName"

Write-Host "\n== sc qc =="
sc.exe qc "$ServiceName"

Write-Host "\n== sc queryex =="
sc.exe queryex "$ServiceName"

Write-Host "\n== Files =="
$dotnet = 'D:\Applications\Program Files\dotnet\dotnet.exe'
Write-Host ("dotnet: {0} exists={1}" -f $dotnet, (Test-Path $dotnet))
Write-Host ("host:   {0} exists={1}" -f $hostDir, (Test-Path $hostDir))
Write-Host ("logs:   {0} exists={1}" -f $logsDir, (Test-Path $logsDir))

if (Test-Path $hostDir) {
  Write-Host "\n-- host dir listing --"
  Get-ChildItem $hostDir -File |
    Sort-Object Name |
    Select-Object Name, Length, LastWriteTime |
    Format-Table -AutoSize |
    Out-String | Write-Host
}

if (Test-Path $logsDir) {
  Write-Host "\n-- logs dir listing (newest first) --"
  Get-ChildItem $logsDir -File |
    Sort-Object LastWriteTime -Descending |
    Select-Object Name, Length, LastWriteTime |
    Format-Table -AutoSize |
    Out-String | Write-Host
}

$serviceHostLog = Join-Path $logsDir '_service-host.log'
if (Test-Path $serviceHostLog) {
  Write-Host "\n== _service-host.log (tail 120) =="
  Get-Content $serviceHostLog -Tail 120 | Out-String | Write-Host
} else {
  Write-Host "\nNo _service-host.log found."
}

Write-Host "\n== Recent Event Logs (last $EventHoursBack hours) =="
$start = (Get-Date).AddHours(-1 * [Math]::Abs($EventHoursBack))

Write-Host "\n-- System: Service Control Manager --"
Get-WinEvent -FilterHashtable @{ LogName='System'; ProviderName='Service Control Manager'; StartTime=$start } -MaxEvents 50 |
  Select-Object TimeCreated, Id, LevelDisplayName, Message |
  Format-List |
  Out-String | Write-Host

Write-Host "\n-- Application: .NET Runtime --"
Get-WinEvent -FilterHashtable @{ LogName='Application'; ProviderName='.NET Runtime'; StartTime=$start } -MaxEvents 50 |
  Select-Object TimeCreated, Id, LevelDisplayName, Message |
  Format-List |
  Out-String | Write-Host

try {
  Stop-Transcript | Out-Null
  Write-Host "\nWrote: $outPath"
} catch {}
