# Dot-source to point the host and the driver at a workspace: . scripts/env.ps1 -Workspace D:\scratch\poc
param([Parameter(Mandatory)] [string] $Workspace)

$proto = Split-Path -Parent $PSScriptRoot
$env:POC_WORKSPACE = (Resolve-Path $Workspace).Path
$env:POC_TOKEN = Get-Content -Raw "$Workspace/.poc/token"
$env:POC_URL = 'http://127.0.0.1:5480'
$env:POC_DEFINITIONS = Join-Path $proto 'definitions'
$env:Poc__StoreRoot = Join-Path $env:POC_WORKSPACE 'store'
$env:Poc__HoshinRoot = (Resolve-Path (Join-Path $proto '../..')).Path
$env:Poc__Url = $env:POC_URL
if (-not $env:POC_MODEL) { $env:POC_MODEL = 'sonnet' }

function global:poc { & dotnet (Join-Path $proto 'Poc.Driver/bin/Debug/net10.0/poc.dll') @args }
