# Run this script as Administrator to fix shell integration warnings
$content = @'
if ($env:TERM_PROGRAM -eq "vscode") { . "$(code --locate-shell-integration-path pwsh)" }
'@

$profilePath = $PROFILE.AllUsersCurrentHost
$profileDir = Split-Path $profilePath -Parent

# Create directory if it doesn't exist
if (!(Test-Path $profileDir)) {
    New-Item -ItemType Directory -Path $profileDir -Force | Out-Null
}

# Write the profile
Set-Content -Path $profilePath -Value $content -Force

Write-Host "AllUsers PowerShell profile updated successfully at:" -ForegroundColor Green
Write-Host "  $profilePath" -ForegroundColor Cyan
Write-Host ""
Write-Host "You may need to close and reopen all terminals/VS Code for changes to take effect." -ForegroundColor Yellow
Write-Host ""
pause
