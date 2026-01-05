$exePath = Join-Path $PSScriptRoot "bin\Release\net6.0-windows\ServiceManager.exe"
Start-Process -FilePath $exePath -Verb RunAs
