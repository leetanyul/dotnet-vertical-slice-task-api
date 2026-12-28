$ErrorActionPreference = 'Stop'
$local = Join-Path (Get-Location) '.local'
$env:JAVA_HOME = Get-Content -LiteralPath "$local/java.home" -TotalCount 1
$protected = Get-Content -LiteralPath "$local/realm.pw" -TotalCount 1 | ConvertTo-SecureString
$env:TASK_DEMO_PASSWORD = [Net.NetworkCredential]::new('', $protected).Password
$env:TASK_API_PORT = '18083'
$env:KC_HOSTNAME = 'http://localhost:18183'
$env:KC_HOSTNAME_BACKCHANNEL_DYNAMIC = 'true'
$env:KC_HTTP_MANAGEMENT_PORT = '19183'
$env:KC_HEALTH_ENABLED = 'true'
Copy-Item -LiteralPath 'infra/tasks-realm.json' -Destination "$local/keycloak/data/import/tasks-realm.json"
& "$local/keycloak/bin/kc.bat" start-dev --http-host=127.0.0.1 --http-port=18183 --import-realm --log-level=error
