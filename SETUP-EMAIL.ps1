# Connects the app to the committee's Gmail so reset links and receipts are really emailed.
# You need a Gmail "app password" first (see the steps in README or ask Claude):
#   Google Account > Security > turn on 2-Step Verification > App passwords > create one named "Water app".
#   cd C:\sotokoi-water
#   .\SETUP-EMAIL.ps1
$root = $PSScriptRoot
Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force

function Read-Hidden($prompt) {
    $s = Read-Host $prompt -AsSecureString
    [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($s))
}

Write-Host ""
Write-Host "=== Email setup ===" -ForegroundColor Cyan
$from = (Read-Host "Gmail address the app will send from (for example committee@gmail.com)").Trim()
$pass = (Read-Hidden "Gmail APP password (16 letters, shown hidden)") -replace "\s", ""

Write-Host "Sending a test email to $from ..."
try {
    $smtp = New-Object System.Net.Mail.SmtpClient("smtp.gmail.com", 587)
    $smtp.EnableSsl = $true
    $smtp.Credentials = New-Object System.Net.NetworkCredential($from, $pass)
    $smtp.Send($from, $from, "Sotokoi Water Collection App - email test", "If you can read this, email is working.")
} catch {
    Write-Host "The test email failed: $($_.Exception.Message)" -ForegroundColor Red
    if ($_.Exception.InnerException) { Write-Host $_.Exception.InnerException.Message -ForegroundColor Red }
    Write-Host "Check that the address is right, 2-Step Verification is on, and you typed the APP password (not your normal Gmail password). Nothing was saved."
    exit 1
}

Push-Location "$root\api"
& dotnet user-secrets set "Smtp:From" $from | Out-Null
& dotnet user-secrets set "Smtp:Password" $pass | Out-Null
$url = & dotnet user-secrets list 2>&1 | Where-Object { $_ -match "^App:PublicUrl" }
if (-not $url) { & dotnet user-secrets set "App:PublicUrl" "http://localhost:5173" | Out-Null }
Pop-Location

Write-Host ""
Write-Host "Email works and is saved. Check your inbox for the test message." -ForegroundColor Green
Write-Host "Close the API window and run .\START.ps1 again so the app picks up the new settings."
