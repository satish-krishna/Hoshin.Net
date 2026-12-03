# Pass condition 5: waits until a change enters a state (judgeGreen by default), kills Poc.Host with its child processes while the judge
# runs, and starts it again. Run with env.ps1 sourced and the driver running separately.
# Usage: scripts/kill-host-in-state.ps1 -Change b-two [-State judgeGreen] [-DelayMs 1500]
param([Parameter(Mandatory)] [string] $Change, [string] $State = 'judgeGreen', [int] $DelayMs = 1500)
$ErrorActionPreference = 'Stop'
$headers = @{ Authorization = "Bearer $env:POC_TOKEN" }

while ($true) {
    try { $e = Invoke-RestMethod -Headers $headers "$env:POC_URL/v1/entities/$Change" } catch { Start-Sleep -Milliseconds 200; continue }
    if ($e.state -eq $State) { break }
    if ($e.state -in 'done', 'stuck') { throw "$Change reached $($e.state) without entering $State." }
    Start-Sleep -Milliseconds 150
}
Write-Host "$(Get-Date -Format HH:mm:ss.fff) $Change is in $State (seq $($e.seq)); killing the host in $DelayMs ms"
Start-Sleep -Milliseconds $DelayMs
& "$PSScriptRoot/host.ps1" stop
Write-Host "$(Get-Date -Format HH:mm:ss.fff) host killed"
Start-Sleep -Seconds 2
& "$PSScriptRoot/host.ps1" start
Write-Host "$(Get-Date -Format HH:mm:ss.fff) host restarted"
