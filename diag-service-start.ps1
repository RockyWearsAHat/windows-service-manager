$ErrorActionPreference = 'Continue'

$serviceName = 'clash-royale-bot'
$hostDir = 'C:\ProgramData\ServiceManager\host'

Write-Output "=== Host directory ==="
Write-Output "HostDir exists: $(Test-Path $hostDir)"
if (Test-Path $hostDir) {
  Get-ChildItem -Force $hostDir | Select-Object Name, Length, LastWriteTime | Format-Table -AutoSize | Out-String -Width 200 | Write-Output
  $required = @('ServiceManager.dll','ServiceManager.runtimeconfig.json','ServiceManager.deps.json')
  foreach ($f in $required) {
    $p = Join-Path $hostDir $f
    Write-Output ("{0} : {1}" -f $f, (Test-Path $p))
  }
}

Write-Output "\n=== sc qc ==="
(sc.exe qc "$serviceName" 2>&1 | Out-String -Width 400) | Write-Output

Write-Output "\n=== sc start ==="
(sc.exe start "$serviceName" 2>&1 | Out-String -Width 400) | Write-Output
Start-Sleep -Seconds 2

Write-Output "\n=== sc queryex ==="
(sc.exe queryex "$serviceName" 2>&1 | Out-String -Width 400) | Write-Output

$since = (Get-Date).AddMinutes(-15)
Write-Output "\n=== Service Control Manager (System) last 15 min ==="
Get-WinEvent -FilterHashtable @{ LogName='System'; ProviderName='Service Control Manager'; StartTime=$since } -MaxEvents 30 |
  Select-Object TimeCreated, Id, LevelDisplayName, Message |
  Format-List | Out-String -Width 400 | Write-Output

Write-Output "\n=== .NET Runtime / Application Error (Application) last 15 min ==="
Get-WinEvent -FilterHashtable @{ LogName='Application'; StartTime=$since } -MaxEvents 200 |
  Where-Object { $_.ProviderName -in @('Application Error','.NET Runtime','Windows Error Reporting') } |
  Select-Object TimeCreated, ProviderName, Id, LevelDisplayName, Message |
  Format-List | Out-String -Width 400 | Write-Output
