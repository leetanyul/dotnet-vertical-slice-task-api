#requires -Version 7.4
[CmdletBinding()]
param(
    [string] $PostgresRoot,
    [string] $KeycloakRoot,
    [string] $JavaHome,
    [SecureString] $DemoPassword,
    [switch] $CheckOnly
)

$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'Windows is required for this profile. See docs/visual-studio.md.' }
$root = Split-Path -Parent $PSScriptRoot
$local = Join-Path $root '.local'
$project = Join-Path $root 'src/TaskApi/TaskApi.csproj'
$id = ([xml](Get-Content $project -Raw)).Project.PropertyGroup.UserSecretsId
$secrets = Join-Path $env:APPDATA "Microsoft/UserSecrets/$id/secrets.json"
$pgControl = Join-Path $local 'pgsql/bin/pg_ctl.exe'
$started = $false
$owner = $null
$previous = @{}
foreach ($name in 'PGUSER','PGPASSWORD','PGHOST','PGPORT','IDE_ROLE','IDE_PASSWORD') {
    $previous[$name] = [Environment]::GetEnvironmentVariable($name)
}

function Test-DebugPrerequisites {
    if (!(Get-Command py.exe -ErrorAction SilentlyContinue)) { throw 'Install Python 3.10 or later with py.exe for shutdown.' }
    py -3 -c 'import sys; sys.exit(sys.version_info < (3, 10))'
    if ($LASTEXITCODE) { throw 'Python 3.10 or later is required.' }
    if (!(Get-Command dotnet.exe -ErrorAction SilentlyContinue) -or (dotnet --version) -notmatch '^10\.0\.4\d\d$') {
        throw 'Install the SDK selected by global.json.'
    }
    if (!$PostgresRoot -or !(Test-Path "$PostgresRoot/bin/initdb.exe") -or
        (& "$PostgresRoot/bin/postgres.exe" --version) -notmatch ' 17\.12\b') { throw 'Supply PostgreSQL 17.12 via -PostgresRoot.' }
    if (!$KeycloakRoot -or !(Test-Path "$KeycloakRoot/lib/lib/main/org.keycloak.keycloak-core-26.8.4.jar")) {
        throw 'Supply Keycloak 26.8.4 via -KeycloakRoot.'
    }
    if (!$JavaHome -or !(Test-Path "$JavaHome/bin/java.exe") -or
        ((& "$JavaHome/bin/java.exe" -version 2>&1 | Out-String) -notmatch 'version "21\.')) { throw 'Supply Java 21 via -JavaHome.' }
    if ((Get-ExecutionPolicy) -in 'Restricted','AllSigned') { throw 'The local script policy requires review. Do not bypass it.' }
}

function Invoke-DatabaseTool([string]$Tool, [string[]]$Options) {
    & "$local/pgsql/bin/$Tool.exe" @Options *> $null
    if ($LASTEXITCODE) { throw "Local $Tool failed. Existing data will not be overwritten." }
}

Push-Location $root
try {
    Test-DebugPrerequisites
    $ports = [Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners().Port
    $busy = @(15483, 18083, 18183, 19183 | Where-Object { $_ -in $ports })
    if ($busy) { Write-Warning "Ports already in use: $($busy -join ', ')" }
    if ($CheckOnly) {
        "Tool versions OK. User Secrets present: $(Test-Path $secrets). Local launcher present: $(Test-Path "$local/server.ps1")."
        return
    }
    if ($busy) { throw 'Check running IDE or Compose services before provisioning.' }
    if ((Test-Path $secrets) -or (Test-Path $local)) {
        throw 'Fresh checkouts only. Existing .local or User Secrets detected. Use -CheckOnly and docs/visual-studio.md.'
    }
    $demo = if ($DemoPassword) { $DemoPassword } else { Read-Host 'Choose a local demo password' -AsSecureString }
    if ($demo.Length -lt 12) { throw 'Use at least 12 characters.' }
    New-Item -ItemType Directory -Path "$local/keycloak/data/import" -Force | Out-Null
    Copy-Item -LiteralPath $PostgresRoot -Destination "$local/pgsql" -Recurse
    foreach ($dir in 'bin','conf','lib','providers','themes') {
        Copy-Item -LiteralPath "$KeycloakRoot/$dir" -Destination "$local/keycloak" -Recurse
    }
    Copy-Item -LiteralPath "$PSScriptRoot/Start-DebugRealm.ps1" -Destination "$local/server.ps1"
    $demo | ConvertFrom-SecureString | Set-Content "$local/realm.pw" -Encoding ascii
    (Resolve-Path -LiteralPath $JavaHome).Path | Set-Content "$local/java.home" -Encoding utf8BOM

    $env:PGUSER = 'db_' + [guid]::NewGuid().ToString('N')
    $env:PGPASSWORD = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    $env:PGHOST = '127.0.0.1'
    $env:PGPORT = '15483'
    $env:IDE_ROLE = 'dev_' + [guid]::NewGuid().ToString('N')
    $env:IDE_PASSWORD = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    $owner = [pscredential]::new($env:PGUSER, (ConvertTo-SecureString $env:PGPASSWORD -AsPlainText -Force))
    $owner | Export-Clixml "$local/owner.xml"
    $env:PGPASSWORD | Set-Content "$local/init.pw" -Encoding ascii
    Invoke-DatabaseTool 'initdb' @('-D', "$local/pgdata", '-E', 'UTF8', '--locale=C', '--auth=scram-sha-256',
        '-U', $env:PGUSER, "--pwfile=$local/init.pw")
    $control = Start-Process -FilePath $pgControl -WindowStyle Hidden -PassThru -WorkingDirectory $root -ArgumentList (
        '-D .local\pgdata -l .local\postgres.log -o "-p 15483 -h 127.0.0.1" -w -t 30 start'
    )
    if (!$control.WaitForExit(35000) -or $control.ExitCode -ne 0) { throw 'Local PostgreSQL failed to start.' }
    $started = $true
    $sql = @(
        '\getenv appname IDE_ROLE'
        '\getenv generated IDE_PASSWORD'
        'CREATE ROLE :"appname" LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT PASSWORD :''generated'';'
        'CREATE DATABASE sandbox_task_dev OWNER :"appname";'
    )
    $sql | & "$local/pgsql/bin/psql.exe" -X -v ON_ERROR_STOP=1 -d postgres *> $null
    if ($LASTEXITCODE) { throw 'Could not create the dedicated database.' }
    $config = @{
        'TaskApiLocal:ConnectionStrings:Tasks' = "Host=127.0.0.1;Port=15483;Database=sandbox_task_dev;Username=$env:IDE_ROLE;Password=$env:IDE_PASSWORD;Timeout=3"
        'TaskApiLocal:ManageServices' = 'true'
        'TaskApiLocal:Apm:Enabled' = 'false'
    }
    $config | ConvertTo-Json -Compress | dotnet user-secrets set --id $id *> $null
    if ($LASTEXITCODE) { throw 'Unable to write User Secrets.' }
    'Local tools and standalone demo ready. See docs/visual-studio.md for shared F5 prerequisites and standalone launch.'
}
finally {
    foreach ($name in $previous.Keys) {
        if ($null -eq $previous[$name]) { Remove-Item -LiteralPath "Env:$name" -ErrorAction SilentlyContinue }
        else { [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process') }
    }
    if ($started) { & $pgControl -D "$local/pgdata" -m smart -w -t 10 stop }
    if ($owner -and (Test-Path "$local/init.pw")) { Remove-Item -LiteralPath "$local/init.pw" }
    Pop-Location
}
