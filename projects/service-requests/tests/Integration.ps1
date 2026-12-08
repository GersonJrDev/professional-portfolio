param([int] $Port = 5088)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Net.Http
$repository = Split-Path -Parent $PSScriptRoot
$assembly = Join-Path $repository 'bin/Debug/net10.0/ServiceRequests.dll'
$database = Join-Path $repository ("integration-{0}.db" -f [guid]::NewGuid())
$baseUrl = "http://127.0.0.1:$Port"
$client = [System.Net.Http.HttpClient]::new()
$client.Timeout = [TimeSpan]::FromSeconds(5)

function Start-Api {
    Start-Process dotnet -ArgumentList ('"{0}" --urls {1} --DatabasePath "{2}"' -f $assembly, $baseUrl, $database) `
        -WorkingDirectory $repository -WindowStyle Hidden -PassThru
}

function Wait-Api($Process) {
    for ($attempt = 0; $attempt -lt 50; $attempt++) {
        if ($Process.HasExited) { throw "API exited with code $($Process.ExitCode)." }
        try {
            Invoke-Api GET '/openapi/v1.json' 200 | Out-Null
            return
        } catch {
            Start-Sleep -Milliseconds 200
        }
    }
    throw 'API did not start or OpenAPI could not be generated.'
}

function Invoke-Api($Method, $Path, $Expected, $Body) {
    $message = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::new($Method), "$baseUrl$Path")
    try {
        if ($null -ne $Body) {
            $message.Content = [System.Net.Http.StringContent]::new(
                ($Body | ConvertTo-Json -Compress), [Text.Encoding]::UTF8, 'application/json')
        }
        $response = $client.SendAsync($message).GetAwaiter().GetResult()
        try {
            $content = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
            if ([int]$response.StatusCode -ne $Expected) {
                throw "$Method $Path expected $Expected, got $([int]$response.StatusCode). $content"
            }
            if ($content) { ConvertFrom-Json -InputObject $content }
        } finally { $response.Dispose() }
    } finally { $message.Dispose() }
}

$process = $null
try {
    $process = Start-Api
    Wait-Api $process
    $spec = Invoke-Api GET '/openapi/v1.json' 200
    if (-not $spec.paths.'/requests/{id}/status'.patch) { throw 'Missing OpenAPI status endpoint.' }

    Invoke-Api POST '/requests' 400 @{ title = ' '; description = 'Synthetic example' } | Out-Null
    $created = Invoke-Api POST '/requests' 201 @{ title = ' Replace desk lamp '; description = 'Synthetic example' }
    if ($created.title -ne 'Replace desk lamp' -or $created.status -ne 'Open') { throw 'Unexpected new request.' }
    $path = "/requests/$($created.id)"
    $list = @(Invoke-Api GET '/requests' 200)
    if ($list.Count -ne 1 -or $list[0].id -ne $created.id) { throw 'New request missing from list.' }
    Invoke-Api PUT $path 400 @{ title = ' '; description = 'Synthetic update' } | Out-Null
    Invoke-Api PUT $path 204 @{ title = 'Replace LED lamp'; description = 'Synthetic update' }
    Invoke-Api PATCH "$path/status" 400 @{} | Out-Null
    Invoke-Api PATCH "$path/status" 409 @{ status = 'Resolved' } | Out-Null
    Invoke-Api PATCH "$path/status" 204 @{ status = 'InProgress' }
    Invoke-Api PATCH "$path/status" 204 @{ status = 'Resolved' }
    Invoke-Api PATCH "$path/status" 204 @{ status = 'Resolved' }

    Stop-Process -Id $process.Id
    $process.WaitForExit()
    $process = Start-Api
    Wait-Api $process
    $stored = Invoke-Api GET $path 200
    if ($stored.status -ne 'Resolved' -or $stored.title -ne 'Replace LED lamp') {
        throw 'Updated request did not survive restart.'
    }

    Invoke-Api DELETE $path 204
    Invoke-Api GET $path 404 | Out-Null
    Write-Output 'Integration checks passed: OpenAPI, CRUD, validation, status transitions, and persistence after restart.'
} finally {
    if ($process -and -not $process.HasExited) {
        Stop-Process -Id $process.Id
        $process.WaitForExit()
    }
    $client.Dispose()
    foreach ($file in @($database, "$database-shm", "$database-wal", "$database-journal")) {
        if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file }
    }
}

