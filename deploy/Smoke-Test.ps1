param([int]$Port = 15059)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if ($Port -lt 1024 -or $Port -gt 65535)
{
    throw 'Port must be between 1024 and 65535.'
}

$repository = Split-Path -Parent $PSScriptRoot
$suffix = [Guid]::NewGuid().ToString('N')
$schema = "smoke_$suffix"
$container = "macallocator-smoke-$suffix"
$temporaryConnection = Join-Path $repository ".secrets/smoke-$suffix"
$adminFile = Join-Path $repository '.secrets/Authentication__AdminApiKey'
$baseUrl = "http://127.0.0.1:$Port"
$createdSchema = $false
$createdContainer = $false

function Wait-Ready
{
    for ($attempt = 0; $attempt -lt 40; $attempt++)
    {
        try
        {
            $response = Invoke-WebRequest "$baseUrl/health/ready" -TimeoutSec 3
            if ($response.StatusCode -eq 200) { return }
        }
        catch { }
        Start-Sleep -Seconds 1
    }
    throw 'Temporary API failed to become ready.'
}

Push-Location $repository
try
{
    docker compose exec -T db psql -U postgres -d macallocator -v ON_ERROR_STOP=1 `
        -c "CREATE SCHEMA `"$schema`" AUTHORIZATION macallocator" | Out-Null
    $createdSchema = $true
    $connection = [IO.File]::ReadAllText((Join-Path $repository '.secrets/ConnectionStrings__MacAllocator'))
    [IO.File]::WriteAllText($temporaryConnection, "$connection;Search Path=$schema", [Text.UTF8Encoding]::new($false))
    if (-not $IsWindows) { chmod 0644 $temporaryConnection }

    $common = @(
        '--network', 'macallocator-wsl_backend', '--read-only', '--tmpfs', '/tmp',
        '--cap-drop', 'ALL', '--security-opt', 'no-new-privileges:true',
        '-e', 'ASPNETCORE_ENVIRONMENT=Production', '-e', 'Http__UseHttpsRedirection=false',
        '--mount', "type=bind,source=$temporaryConnection,target=/run/secrets/ConnectionStrings__MacAllocator,readonly",
        '--mount', "type=bind,source=$adminFile,target=/run/secrets/Authentication__AdminApiKey,readonly"
    )
    docker run --rm @common macallocator:local --migrate-db | Out-Null
    docker run --detach --name $container --publish "127.0.0.1:${Port}:8080" @common macallocator:local | Out-Null
    $createdContainer = $true
    Wait-Ready

    $unauthorized = Invoke-WebRequest "$baseUrl/api/v1/address-blocks" -SkipHttpErrorCheck
    if ($unauthorized.StatusCode -ne 401) { throw 'An unauthenticated request was not rejected.' }
    $openApi = Invoke-WebRequest "$baseUrl/openapi/v1.json" -SkipHttpErrorCheck
    if ($openApi.StatusCode -ne 404) { throw 'Production unexpectedly exposed OpenAPI.' }

    $headers = @{ 'X-Admin-Key' = [IO.File]::ReadAllText($adminFile).Trim() }
    $blockBody = @{ name = 'Isolated smoke test'; prefix = '00:11:22:00:00:00'; prefixLength = 24; registrationNumber = 'TEST-ONLY' } | ConvertTo-Json
    $block = Invoke-RestMethod "$baseUrl/api/v1/address-blocks" -Method Post -Headers $headers -ContentType 'application/json' -Body $blockBody
    $poolBody = @{ addressBlockId = $block.id; name = 'Smoke'; startAddress = '00:11:22:00:00:00'; endAddress = '00:11:22:00:00:01' } | ConvertTo-Json
    $pool = Invoke-RestMethod "$baseUrl/api/v1/mac-pools" -Method Post -Headers $headers -ContentType 'application/json' -Body $poolBody
    $allocationHeaders = @{ 'X-Admin-Key' = $headers['X-Admin-Key']; 'Idempotency-Key' = 'smoke-retry' }
    $body = @{
        poolId = $pool.id
        interfaces = @(@{ deviceSerial = 'SMOKE'; interfaceIndex = 0 }, @{ deviceSerial = 'SMOKE'; interfaceIndex = 1 })
    } | ConvertTo-Json -Depth 4
    $first = Invoke-RestMethod "$baseUrl/api/v1/allocations" -Method Post -Headers $allocationHeaders -ContentType 'application/json' -Body $body
    $replay = Invoke-RestMethod "$baseUrl/api/v1/allocations" -Method Post -Headers $allocationHeaders -ContentType 'application/json' -Body $body
    if (($first | ConvertTo-Json -Depth 8 -Compress) -ne ($replay | ConvertTo-Json -Depth 8 -Compress)) { throw 'Idempotency replay changed the result.' }
    if (($first.assignments.mac -join ',') -ne '00:11:22:00:00:00,00:11:22:00:00:01') { throw 'MAC sequence mismatch.' }
    $newHeaders = @{ 'X-Admin-Key' = $headers['X-Admin-Key']; 'Idempotency-Key' = 'smoke-exhausted' }
    $exhaustedBody = @{ poolId = $pool.id; interfaces = @(@{ deviceSerial = 'SMOKE-NEW'; interfaceIndex = 0 }) } | ConvertTo-Json -Depth 4
    $exhausted = Invoke-WebRequest "$baseUrl/api/v1/allocations" -Method Post -Headers $newHeaders -ContentType 'application/json' -Body $exhaustedBody -SkipHttpErrorCheck
    # PowerShell may treat application/problem+json as binary content.
    $exhaustedText = if ($exhausted.Content -is [byte[]]) { [Text.Encoding]::UTF8.GetString($exhausted.Content) } else { [string]$exhausted.Content }
    if ($exhausted.StatusCode -ne 409 -or ($exhaustedText | ConvertFrom-Json).code -ne 'mac_pool_exhausted')
    {
        throw "Exhaustion response mismatch: HTTP $($exhausted.StatusCode); body: $exhaustedText"
    }
    docker restart $container | Out-Null
    Wait-Ready
    $persisted = Invoke-RestMethod "$baseUrl/api/v1/allocations/$($first.allocationId)" -Headers $headers
    $after = Invoke-RestMethod "$baseUrl/api/v1/mac-pools/$($pool.id)" -Headers $headers
    if ($persisted.allocationId -ne $first.allocationId -or $after.allocatedCount -ne 2 -or $after.remainingCount -ne 0) { throw 'Persistent allocation or cursor check failed.' }
    [pscustomobject]@{ Passed = $true; Checks = 'Linux migrations, authentication, continuous MACs, idempotency, exhausted capacity, API restart persistence'; Isolation = 'Temporary schema; business tables untouched' }
}
catch
{
    if ($createdContainer) { docker logs --tail 50 $container | Out-Host }
    throw
}
finally
{
    try
    {
        if ($createdContainer) { docker rm --force $container | Out-Null }
    }
    finally
    {
        try
        {
            if ($createdSchema)
            {
                docker compose exec -T db psql -U postgres -d macallocator -v ON_ERROR_STOP=1 `
                    -c "DROP SCHEMA `"$schema`" CASCADE" | Out-Null
            }
        }
        finally
        {
            if (Test-Path -LiteralPath $temporaryConnection) { Remove-Item -LiteralPath $temporaryConnection }
            Pop-Location
        }
    }
}
