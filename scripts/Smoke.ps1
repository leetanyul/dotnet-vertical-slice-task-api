#requires -Version 7
$ErrorActionPreference = 'Stop'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$port = if ($env:API_PORT) { [int]$env:API_PORT } else { 18083 }
$base = "http://127.0.0.1:$port"
$north = '/api/v1/organizations/30000000-0000-4000-8000-000000000001/projects/40000000-0000-4000-8000-000000000001'
$south = '/api/v1/organizations/30000000-0000-4000-8000-000000000002/projects/40000000-0000-4000-8000-000000000002'

function Get-DemoHeaders([string]$UserName) {
    $token = dotnet run --file "$PSScriptRoot/Login.cs" $UserName
    if ($LASTEXITCODE -ne 0 -or $token -isnot [string]) { throw "Login failed for $UserName" }
    return @{ Authorization = "Bearer $token" }
}

function Test-ApiResponse([string]$Path, [hashtable]$Headers, [int]$Expected) {
    $response = Invoke-WebRequest -Uri "$base$Path" -Headers $Headers -SkipHttpErrorCheck -MaximumRedirection 0
    if ($response.StatusCode -ne $Expected) { throw "$Path returned $($response.StatusCode), expected $Expected" }
    if ($Expected -ge 400) {
        $content = $response.Content
        if ($content -is [byte[]]) { $content = [Text.Encoding]::UTF8.GetString($content) }
        $problem = $content | ConvertFrom-Json
        if (-not $problem.code -or $problem.traceId -ne $response.Headers['X-Trace-Id'][0]) { throw 'Missing problem details' }
    }
    Write-Output "PASS $Expected $Path"
}

Test-ApiResponse '/health/ready' @{} 200
Test-ApiResponse "$north/tasks" @{} 401
$alice = Get-DemoHeaders 'alice'
$eve = Get-DemoHeaders 'eve'
$guest = Get-DemoHeaders 'guest'
Test-ApiResponse "$north/tasks" $alice 200
Test-ApiResponse "$south/tasks" $eve 200
Test-ApiResponse "$north/tasks" $guest 403
Test-ApiResponse "$south/tasks" $alice 404
Test-ApiResponse "$north/statistics" $eve 404
