# Sotokoi Water Collection App - one-time setup on this computer.
# Right-click this file > Run with PowerShell, or in PowerShell:  .\SETUP.ps1
# Safe to run again: it never deletes data.
$root = $PSScriptRoot
Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force

Write-Host ""
Write-Host "=== Sotokoi Water Collection App setup ===" -ForegroundColor Cyan

# 1. Find PostgreSQL
$pgBin = Get-ChildItem "C:\Program Files\PostgreSQL" -Directory -ErrorAction SilentlyContinue |
    Sort-Object Name -Descending |
    ForEach-Object { Join-Path $_.FullName "bin" } |
    Where-Object { Test-Path (Join-Path $_ "psql.exe") } | Select-Object -First 1
if (-not $pgBin) { Write-Host "PostgreSQL was not found in C:\Program Files\PostgreSQL. Install it first." -ForegroundColor Red; exit 1 }
$env:Path += ";$pgBin"
Write-Host "PostgreSQL found: $pgBin"

# 2. Ask for the postgres password (typed hidden, never saved in this file)
$sec = Read-Host "Type your PostgreSQL password (the one you chose when installing PostgreSQL)" -AsSecureString
$pw = [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($sec))
$env:PGPASSWORD = $pw
$test = & psql -U postgres -d postgres -tAc "SELECT 1" 2>&1
if ("$test".Trim() -ne "1") { Write-Host "Could not log in to PostgreSQL. Wrong password? Run this again." -ForegroundColor Red; exit 1 }

# 3. Create the database if it is missing
$exists = (& psql -U postgres -d postgres -tAc "SELECT 1 FROM pg_database WHERE datname='sotokoi'").Trim()
if ($exists -ne "1") { & createdb -U postgres sotokoi; Write-Host "Database 'sotokoi' created." }

# 4. Create the tables the first time, then apply every update (all are safe to repeat)
$hasUsers = (& psql -U postgres -d sotokoi -tAc "SELECT to_regclass('public.users') IS NOT NULL").Trim()
if ($hasUsers -ne "t") {
    & psql -U postgres -d sotokoi -v ON_ERROR_STOP=1 -q -f "$root\database\001_schema.sql"
    if ($LASTEXITCODE -ne 0) { Write-Host "The schema failed. Send the red text to Claude." -ForegroundColor Red; exit 1 }
    Write-Host "Tables created."
}
foreach ($f in "002_letterhead.sql","003_deleted_records.sql","004_security.sql","005_suspension.sql","006_access.sql","007_phone_changes.sql","008_email.sql") {
    & psql -U postgres -d sotokoi -v ON_ERROR_STOP=1 -q -f "$root\database\$f"
    if ($LASTEXITCODE -ne 0) { Write-Host "$f failed. Send the red text to Claude." -ForegroundColor Red; exit 1 }
    Write-Host "Applied $f"
}

# 5. Give the API its database address and a secret login key
Push-Location "$root\api"
$secrets = (& dotnet user-secrets list 2>&1) -join "`n"
$conn = "Host=localhost;Database=sotokoi;Username=postgres;Password=$pw"
& dotnet user-secrets set "ConnectionStrings:Sotokoi" $conn | Out-Null
if ($secrets -notmatch "Jwt:Key") {
    $bytes = New-Object byte[] 48
    [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    & dotnet user-secrets set "Jwt:Key" ([Convert]::ToBase64String($bytes)) | Out-Null
}
Pop-Location
Write-Host "API settings saved."

# 6. Install the web app's packages
Push-Location "$root\web"
& npm install --no-audit --no-fund
Pop-Location

Write-Host ""
Write-Host "Setup finished. Now run  .\START.ps1  to start the app." -ForegroundColor Green
