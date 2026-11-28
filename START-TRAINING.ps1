# Starts a PRACTICE copy of the app with its own practice database and sample households.
# Your real data is never touched. Run it, then give the practice link to the people who will practise.
#   cd C:\sotokoi-water
#   .\START-TRAINING.ps1
$root = $PSScriptRoot
Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force
Write-Host ""
Write-Host "=== PRACTICE version ===" -ForegroundColor Cyan

$pgBin = Get-ChildItem "C:\Program Files\PostgreSQL" -Directory -ErrorAction SilentlyContinue |
    Sort-Object Name -Descending |
    ForEach-Object { Join-Path $_.FullName "bin" } |
    Where-Object { Test-Path (Join-Path $_ "psql.exe") } | Select-Object -First 1
if (-not $pgBin) { Write-Host "PostgreSQL was not found. Run SETUP.ps1 first." -ForegroundColor Red; exit 1 }
$env:Path += ";$pgBin"

$sec = Read-Host "PostgreSQL password" -AsSecureString
$pw = [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($sec))
$env:PGPASSWORD = $pw
if ("$(& psql -U postgres -d postgres -tAc 'SELECT 1' 2>&1)".Trim() -ne "1") {
    Write-Host "Could not log in to PostgreSQL. Wrong password?" -ForegroundColor Red; exit 1 }

$exists = (& psql -U postgres -d postgres -tAc "SELECT 1 FROM pg_database WHERE datname='sotokoi_training'").Trim()
$build = $true
if ($exists -eq "1") {
    $ans = Read-Host "A practice copy already exists. Start it FRESH with new sample data? (Y = fresh, N = keep what people practised)"
    if ($ans -notmatch '^[Yy]') { $build = $false } else { & dropdb -U postgres sotokoi_training }
}
if ($build) {
    & createdb -U postgres sotokoi_training
    foreach ($f in "001_schema","002_letterhead","003_deleted_records","004_security","005_suspension","006_access","007_phone_changes","008_email","training_seed") {
        & psql -U postgres -d sotokoi_training -v ON_ERROR_STOP=1 -q -f "$root\database\$f.sql" 2>&1 | Where-Object { $_ -notmatch "NOTICE" }
        if ($LASTEXITCODE -ne 0) { Write-Host "$f failed. Send the red text to Claude." -ForegroundColor Red; exit 1 }
    }
    Write-Host "Practice database ready with sample households." -ForegroundColor Green
}

Write-Host ""
Write-Host "Practice logins (password for all: Practice2026):" -ForegroundColor Yellow
& psql -U postgres -d sotokoi_training -c "SELECT full_name AS name, role, phone, member_code AS member_id FROM users ORDER BY user_id"

# Practice API on port 5001 and practice web page on port 5174, using the practice database
$conn = "Host=localhost;Database=sotokoi_training;Username=postgres;Password=$pw"
$apiCmd = "`$env:ConnectionStrings__Sotokoi='$conn'; `$env:ASPNETCORE_ENVIRONMENT='Development'; `$env:ASPNETCORE_URLS='http://localhost:5001'; cd '$root\api'; dotnet run --no-launch-profile"
Start-Process powershell -ArgumentList "-NoExit","-ExecutionPolicy","Bypass","-Command",$apiCmd
Start-Sleep -Seconds 8
$webCmd = "`$env:API_URL='http://localhost:5001'; `$env:VITE_TRAINING='1'; cd '$root\web'; npm run dev -- --port 5174 --strictPort"
Start-Process powershell -ArgumentList "-NoExit","-ExecutionPolicy","Bypass","-Command",$webCmd
Start-Sleep -Seconds 8
Start-Process "http://localhost:5174"

# A temporary public link, so someone far away can practise at the same time
Write-Host ""
$cf = Get-Command cloudflared -ErrorAction SilentlyContinue
if (-not $cf) {
    Write-Host "Practice is running on THIS computer: http://localhost:5174" -ForegroundColor Green
    Write-Host "To let people in other places join, install the free link tool once, then run this script again:"
    Write-Host "    winget install Cloudflare.cloudflared" -ForegroundColor Yellow
} else {
    $log = Join-Path $env:TEMP "practice-link.log"
    Remove-Item $log -ErrorAction SilentlyContinue
    Start-Process cloudflared -ArgumentList "tunnel","--url","http://localhost:5174" -WindowStyle Minimized -RedirectStandardError $log
    $link = $null
    for ($i = 0; $i -lt 30 -and -not $link; $i++) {
        Start-Sleep -Seconds 2
        if (Test-Path $log) { $m = Select-String -Path $log -Pattern 'https://[a-z0-9-]+\.trycloudflare\.com' | Select-Object -First 1; if ($m) { $link = $m.Matches[0].Value } }
    }
    if ($link) {
        Write-Host "Send this practice link to the people practising:" -ForegroundColor Green
        Write-Host "    $link" -ForegroundColor Yellow
        Write-Host "It works only while this computer is on and the windows stay open."
    } else { Write-Host "The practice link did not appear. Close the small cloudflared window and run this script again." -ForegroundColor Red }
}
Write-Host ""
Write-Host "When practice is finished, close the PowerShell windows. Real data was never touched."
