param([switch] $Standalone)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$local = Join-Path $root '.local'
$pgControl = Join-Path $local 'pgsql\bin\pg_ctl.exe'
$data = Join-Path $local 'pgdata'
$server = Join-Path $local 'server.ps1'
$keycloakMarker = Join-Path $local 'debug-keycloak.json'

function Test-ListeningPort([int] $Port) {
    $network = [System.Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties()
    return $network.GetActiveTcpListeners().Port -contains $Port
}

function Test-TaskRealm {
    try {
        $issuer = 'http://localhost:18183/realms/tasks'
        $metadata = $http.GetStringAsync('http://127.0.0.1:18183/realms/tasks/.well-known/openid-configuration').GetAwaiter().GetResult() |
            ConvertFrom-Json
        return $metadata.issuer -ceq $issuer -and
            $metadata.authorization_endpoint -ceq "$issuer/protocol/openid-connect/auth" -and
            $metadata.token_endpoint -ceq "$issuer/protocol/openid-connect/token"
    }
    catch { return $false }
}

function Get-StartingKeycloak {
    if (!(Test-Path -LiteralPath $keycloakMarker)) { return }
    $marker = Get-Content -Raw -LiteralPath $keycloakMarker | ConvertFrom-Json
    $launcher = Get-Process -Id $marker.processId -ErrorAction SilentlyContinue
    if ($launcher -and $launcher.StartTime.ToUniversalTime().Ticks.ToString() -eq $marker.started) {
        return $launcher
    }
}

function Start-StandaloneDatabase {
    & $pgControl status -D $data *> $null
    if ($LASTEXITCODE -eq 3) {
        if (Test-ListeningPort 15483) { throw 'PostgreSQL port in use' }
        $control = Start-Process -FilePath $pgControl -WindowStyle Hidden -PassThru -WorkingDirectory $root -ArgumentList (
            '-D .local\pgdata -l .local\postgres.log -o "-p 15483 -h 127.0.0.1" -w -t 30 start'
        )
        if (!$control.WaitForExit(35000) -or $control.ExitCode -ne 0) { throw 'PostgreSQL startup failed' }
        $postmaster = Get-Process -Id (Get-Content -LiteralPath (Join-Path $data 'postmaster.pid') -TotalCount 1)
        @{ processId = $postmaster.Id; started = $postmaster.StartTime.ToUniversalTime().Ticks.ToString() } |
            ConvertTo-Json | Set-Content -LiteralPath (Join-Path $local 'debug-postgres.json') -Encoding Ascii
    } elseif ($LASTEXITCODE -ne 0) {
        throw 'PostgreSQL cluster not available'
    }
    if (!(Test-ListeningPort 15483) -or (Get-Content -LiteralPath (Join-Path $data 'postmaster.pid'))[3] -ne '15483') {
        throw 'PostgreSQL not ready'
    }

}

try {
    $lock = [IO.File]::Open((Join-Path $local 'debug-start.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
    if (Test-ListeningPort 18083) { throw 'API port in use' }
    if ($Standalone) { Start-StandaloneDatabase }

    Add-Type -AssemblyName System.Net.Http
    $handler = [System.Net.Http.HttpClientHandler]::new()
    $handler.UseProxy = $false
    $handler.AllowAutoRedirect = $false
    $http = [System.Net.Http.HttpClient]::new($handler)
    $http.DefaultRequestHeaders.Host = 'localhost:18183'
    $http.Timeout = [TimeSpan]::FromSeconds(5)
    $keycloak = Get-StartingKeycloak
    if (!$keycloak -and !(Test-ListeningPort 18183)) {
        if ((Test-ListeningPort 19183) -or !(Test-Path -LiteralPath $server)) { throw 'Keycloak unavailable' }
        $keycloak = Start-Process -FilePath (Join-Path $PSHOME 'powershell.exe') -WindowStyle Hidden -PassThru -WorkingDirectory $root -ArgumentList @(
            '-NoProfile', '-NonInteractive', '-File', '.local\server.ps1'
        )
        @{ processId = $keycloak.Id; started = $keycloak.StartTime.ToUniversalTime().Ticks.ToString() } |
            ConvertTo-Json | Set-Content -LiteralPath $keycloakMarker -Encoding Ascii
    }
    $deadline = [DateTime]::UtcNow.AddSeconds(90)
    while (!(Test-TaskRealm)) {
        if (($keycloak -and $keycloak.HasExited) -or [DateTime]::UtcNow -ge $deadline) { throw 'Keycloak not ready' }
        Start-Sleep -Milliseconds 500
    }
}
catch {
    $reason = if ($_.Exception.Message -in @('API port in use', 'PostgreSQL port in use', 'PostgreSQL startup failed',
        'PostgreSQL cluster not available', 'PostgreSQL not ready', 'Keycloak unavailable', 'Keycloak not ready')) {
        $_.Exception.Message
    } else { 'Check local tools, startup lock and private settings' }
    [Console]::Error.WriteLine("$reason. See docs/visual-studio.md.")
    exit 1
}
finally {
    if ($http) { $http.Dispose() }
    if ($lock) { $lock.Dispose() }
}
exit 0
