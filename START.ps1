# Starts the API and the web app in two windows, then opens the browser.
$root = $PSScriptRoot
Start-Process powershell -ArgumentList "-NoExit","-ExecutionPolicy","Bypass","-Command","cd '$root\api'; dotnet run"
Start-Sleep -Seconds 8
Start-Process powershell -ArgumentList "-NoExit","-ExecutionPolicy","Bypass","-Command","cd '$root\web'; npm run dev"
Start-Sleep -Seconds 8
Start-Process "http://localhost:5173"
Write-Host "Started. Close the two new windows (or press Ctrl+C in them) to stop the app."
