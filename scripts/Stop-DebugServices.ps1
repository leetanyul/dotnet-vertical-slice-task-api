#requires -Version 7
$ErrorActionPreference = 'Stop'
$local = Join-Path (Split-Path -Parent $PSScriptRoot) '.local'

function Get-DebugOwner([string] $Name) {
    $path = Join-Path $local "debug-$Name.json"
    if (!(Test-Path -LiteralPath $path)) { return }
    $marker = Get-Content -Raw -LiteralPath $path | ConvertFrom-Json
    $instance = Get-Process -Id $marker.processId -ErrorAction SilentlyContinue
    if ($instance -and $instance.StartTime.ToUniversalTime().Ticks.ToString() -eq $marker.started) { return $instance }
}

if (!$IsWindows) { throw 'Windows only.' }
$lock = [IO.File]::Open((Join-Path $local 'debug-start.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
try {
    if ((Get-NetTCPConnection -LocalPort 18083 -State Listen -ErrorAction SilentlyContinue) -or
        (Get-NetTCPConnection -LocalPort 15483,18183,19183 -State Established -ErrorAction SilentlyContinue)) {
        throw 'Stop the API and close clients before stopping dependencies.'
    }
    $launcher = Get-DebugOwner 'keycloak'
    if ($launcher) {
        $shell = Get-CimInstance Win32_Process -Filter "ProcessId=$($launcher.Id)"
        $javaId = (Get-NetTCPConnection -LocalPort 18183 -State Listen).OwningProcess
        $java = Get-CimInstance Win32_Process -Filter "ProcessId=$javaId"
        $batch = Get-CimInstance Win32_Process -Filter "ProcessId=$($java.ParentProcessId)"
        if ($shell.CommandLine -notmatch '[.]local[\\/]server[.]ps1' -or $java.Name -ne 'java.exe' -or
            $batch.Name -ne 'cmd.exe' -or $batch.CommandLine -notmatch 'kc[.]bat' -or $batch.ParentProcessId -ne $launcher.Id) {
            throw 'Unrecognized Keycloak owner. No action taken.'
        }
        py -3 "$PSScriptRoot/stop_realm.py" $launcher.Id $batch.ProcessId $javaId
        if ($LASTEXITCODE -ne 0) { throw 'The Keycloak console is not isolated.' }
        $server = Get-Process -Id $javaId -ErrorAction SilentlyContinue
        if ($server -and !$server.WaitForExit(20000)) { throw 'Waiting for graceful Keycloak shutdown timed out.' }
        $prompt = Get-CimInstance Win32_Process -Filter "ProcessId=$($batch.ProcessId)"
        if ($prompt -and $prompt.CreationDate -eq $batch.CreationDate -and
            !(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($batch.ProcessId)")) {
            Stop-Process -Id $batch.ProcessId
        }
        'Keycloak stopped.'
    }
    $postgres = Get-DebugOwner 'postgres'
    if ($postgres) {
        $data = Join-Path $local 'pgdata'
        if ($postgres.Path -ne (Join-Path $local 'pgsql\bin\postgres.exe') -or
            $postgres.Id -ne (Get-Content "$data/postmaster.pid" -TotalCount 1)) { throw 'Unrecognized PostgreSQL owner.' }
        & "$local/pgsql/bin/pg_ctl.exe" -D $data -m smart -w -t 15 stop
        if ($LASTEXITCODE) { throw 'PostgreSQL is waiting for clients to close.' }
    }
}
finally { $lock.Dispose() }
