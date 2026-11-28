# Puts the database tables on the ONLINE (Neon) database. Run once before the first deployment,
# and again after any update that adds a new file to the database folder (it skips what is already done).
#   cd C:\sotokoi-water
#   .\DEPLOY-DATABASE.ps1
# You need the Neon DIRECT connection string (starts with postgresql://). Do not paste it anywhere else.
$root = $PSScriptRoot
Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force
$pgBin = Get-ChildItem "C:\Program Files\PostgreSQL" -Directory -ErrorAction SilentlyContinue |
    Sort-Object Name -Descending | ForEach-Object { Join-Path $_.FullName "bin" } |
    Where-Object { Test-Path (Join-Path $_ "psql.exe") } | Select-Object -First 1
if (-not $pgBin) { Write-Host "PostgreSQL tools were not found. Install PostgreSQL first." -ForegroundColor Red; exit 1 }
$env:Path += ";$pgBin"

Write-Host ""
Write-Host "=== Put the tables on the online database ===" -ForegroundColor Cyan
$sec = Read-Host "Paste the Neon connection string (it stays hidden)" -AsSecureString
$url = [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($sec)).Trim()
if ($url -notmatch '^postgres(ql)?://') { Write-Host "That does not look like a Neon connection string (it should start with postgresql://)." -ForegroundColor Red; exit 1 }
if ("$(& psql $url -tAc 'SELECT 1' 2>&1)".Trim() -ne "1") { Write-Host "Could not connect. Copy the string again from Neon > Connect (Direct connection, not pooled)." -ForegroundColor Red; exit 1 }

$hasUsers = (& psql $url -tAc "SELECT to_regclass('public.users') IS NOT NULL").Trim()
$files = @("001_schema","002_letterhead","003_deleted_records","004_security","005_suspension","006_access","007_phone_changes","008_email")
if ($hasUsers -eq "t") {
    Write-Host "The tables are already there. Applying only the newer database files (safe to repeat)." -ForegroundColor Yellow
    $files = $files | Where-Object { $_ -ne "001_schema" }
}
foreach ($f in $files) {
    Write-Host "  $f ..."
    & psql $url -v ON_ERROR_STOP=1 -q -f "$root\database\$f.sql" 2>&1 | Where-Object { $_ -notmatch "NOTICE" }
    if ($LASTEXITCODE -ne 0) { Write-Host "$f failed. Send the red text to Claude." -ForegroundColor Red; exit 1 }
}
Write-Host ""
Write-Host "Done. The online database is ready. Open the app later and use First-time setup to create the real administrator." -ForegroundColor Green
