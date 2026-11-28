# Emergency recovery: sets a new temporary password for an administrator who has forgotten theirs.
# Run it on the computer that holds the database. It needs the PostgreSQL password, so only the person
# who looks after that computer can use it. The administrator must choose their own password at the next login.
#   cd C:\sotokoi-water
#   .\RESET-ADMIN-PASSWORD.ps1
Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force

$pgBin = Get-ChildItem "C:\Program Files\PostgreSQL" -Directory -ErrorAction SilentlyContinue |
    Sort-Object Name -Descending |
    ForEach-Object { Join-Path $_.FullName "bin" } |
    Where-Object { Test-Path (Join-Path $_ "psql.exe") } | Select-Object -First 1
if (-not $pgBin) { Write-Host "PostgreSQL was not found. Install it first." -ForegroundColor Red; exit 1 }
$env:Path += ";$pgBin"

function Read-Hidden($prompt) {
    $s = Read-Host $prompt -AsSecureString
    [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($s))
}

Write-Host ""
Write-Host "=== Reset an administrator password ===" -ForegroundColor Cyan
$env:PGPASSWORD = Read-Hidden "PostgreSQL password"
$ok = (& psql -U postgres -d sotokoi -tAc "SELECT 1" 2>&1)
if ("$ok".Trim() -ne "1") { Write-Host "Could not log in to the database. Wrong PostgreSQL password?" -ForegroundColor Red; exit 1 }

Write-Host ""
Write-Host "Administrator accounts:"
& psql -U postgres -d sotokoi -c "SELECT full_name AS name, phone, member_code AS member_id, CASE WHEN active THEN 'active' ELSE 'removed' END AS status FROM users WHERE role='admin' ORDER BY full_name"

$phone = (Read-Host "Type the phone number of the administrator to reset (exactly as shown above)").Trim()
$new1 = Read-Hidden "New temporary password (at least 8 characters)"
$new2 = Read-Hidden "Type it again"
if ($new1 -ne $new2) { Write-Host "The two passwords are different. Nothing was changed." -ForegroundColor Red; exit 1 }
if ($new1.Length -lt 8) { Write-Host "Too short. Use at least 8 characters. Nothing was changed." -ForegroundColor Red; exit 1 }

$sql = @'
CREATE EXTENSION IF NOT EXISTS pgcrypto;
UPDATE users
SET password_hash = crypt(:'newpw', gen_salt('bf', 11)),
    must_change_password = TRUE, failed_logins = 0, locked_until = NULL
WHERE phone = :'phone' AND role = 'admin' AND active
RETURNING full_name || ' (' || member_code || ')';
DELETE FROM password_resets WHERE user_id IN (SELECT user_id FROM users WHERE phone = :'phone');
'@
$result = $sql | & psql -U postgres -d sotokoi -v ON_ERROR_STOP=1 -At -v "newpw=$new1" -v "phone=$phone" 2>&1
$line = ($result | Where-Object { $_ -match "\(M-" }) | Select-Object -First 1
if ($line) {
    Write-Host ""
    Write-Host "Done. New temporary password set for $line." -ForegroundColor Green
    Write-Host "They log in with phone + Member ID + this temporary password, and the app asks them to choose their own."
} else {
    Write-Host "No active administrator has that phone number. Nothing was changed." -ForegroundColor Red
}
Remove-Item Env:PGPASSWORD
