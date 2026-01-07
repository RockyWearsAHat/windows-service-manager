$ErrorActionPreference = 'Continue'

$cfg = 'C:\ProgramData\ServiceManager\services.json'
Write-Host '=== services.json ==='
if (Test-Path $cfg) {
  Get-Content -Raw $cfg | Write-Host
} else {
  Write-Host '(missing)'
}

Write-Host "`n=== ServiceManager-hosted services (PathName contains --service) ==="
Get-CimInstance Win32_Service |
  Where-Object { $_.PathName -and $_.PathName -like '*--service*' } |
  Select-Object Name, DisplayName, State, StartMode, PathName |
  Format-Table -AutoSize |
  Out-String -Width 500 |
  Write-Host

Write-Host "`n=== Clash services (name/display/path contains clash|royale|bot) ==="
Get-CimInstance Win32_Service |
  Where-Object { ($_.Name -match 'clash|royale|bot') -or ($_.DisplayName -match 'clash|royale|bot') -or ($_.PathName -match 'clash|royale|bot') } |
  Select-Object Name, DisplayName, State, StartMode, PathName |
  Format-Table -AutoSize |
  Out-String -Width 500 |
  Write-Host

$logDir = 'C:\ProgramData\ServiceManager\logs'
Write-Host "`n=== Recent logs ($logDir) ==="
if (Test-Path $logDir) {
  Get-ChildItem $logDir -File |
    Sort-Object LastWriteTime -Descending |
    Select-Object -First 20 Name, LastWriteTime, Length |
    Format-Table -AutoSize |
    Out-String -Width 200 |
    Write-Host
} else {
  Write-Host '(no log dir)'
}

$hostLog = Join-Path $logDir '_service-host.log'
Write-Host "`n=== _service-host.log (tail) ==="
if (Test-Path $hostLog) {
  Get-Content $hostLog -Tail 200 | Out-String -Width 300 | Write-Host
} else {
  Write-Host '(no _service-host.log)'
}
