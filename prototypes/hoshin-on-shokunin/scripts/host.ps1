# Starts or stops Poc.Host for the workspace that env.ps1 selected. Each start logs to <workspace>/.poc/host-<timestamp>.log.
# Usage: scripts/host.ps1 start | stop
param([ValidateSet('start', 'stop')] [string] $Action = 'start')
$ErrorActionPreference = 'Stop'
$proto = Split-Path -Parent $PSScriptRoot

function Get-HostProcess {
    Get-CimInstance Win32_Process -Filter "Name='dotnet.exe'" | Where-Object { $_.CommandLine -like '*Poc.Host.dll*' }
}

if ($Action -eq 'stop') {
    # Kills the host and its child processes (a judge's dotnet test), the way a crash of the whole host would.
    Get-HostProcess | ForEach-Object { & taskkill /PID $_.ProcessId /T /F | Out-Null }
    return
}

if (Get-HostProcess) { throw 'Poc.Host is already running.' }
$log = Join-Path $env:POC_WORKSPACE ".poc/host-$(Get-Date -Format 'yyyyMMdd-HHmmss').log"
$dll = Join-Path $proto 'Poc.Host/bin/Debug/net10.0/Poc.Host.dll'
Start-Process -FilePath dotnet -ArgumentList "`"$dll`"" -RedirectStandardOutput $log -RedirectStandardError "$log.err" -WindowStyle Hidden | Out-Null
for ($i = 0; $i -lt 60; $i++) {
    try { if ((Invoke-WebRequest -UseBasicParsing "$env:POC_URL/health/live").StatusCode -eq 200) { Write-Host 'host up'; return } } catch { }
    Start-Sleep -Milliseconds 500
}
throw "Poc.Host did not come up; see $log"
