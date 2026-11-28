# Deletes ALL test records (households, taps, readings, payments, users) and keeps only the
# Kabilos, prices and letterhead. Run once, just before the community starts using the system.
$root = $PSScriptRoot
$pgBin = Get-ChildItem "C:\Program Files\PostgreSQL" -Directory | Sort-Object Name -Descending |
    ForEach-Object { Join-Path $_.FullName "bin" } | Where-Object { Test-Path (Join-Path $_ "psql.exe") } | Select-Object -First 1
$env:Path += ";$pgBin"
Write-Host "This permanently deletes every test record." -ForegroundColor Yellow
if ((Read-Host "Type YES to continue") -ne "YES") { Write-Host "Cancelled."; exit }
$sec = Read-Host "PostgreSQL password" -AsSecureString
$env:PGPASSWORD = [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($sec))
& psql -U postgres -d sotokoi -v confirm=YES -f "$root\database\reset_for_go_live.sql"
Write-Host "Done. Open the app and use First-time setup to create the real administrator."
