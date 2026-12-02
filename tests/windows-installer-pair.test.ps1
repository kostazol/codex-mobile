$ErrorActionPreference = 'Stop'
. (Join-Path (Split-Path -Parent $PSScriptRoot) 'scripts/windows-installer/pair.ps1')

function Assert-Pair([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
}

function Assert-PairRefusal([scriptblock]$Action, [string]$Expected) {
    try { $null = & $Action }
    catch {
        Assert-Pair ($_.Exception.Message -like "*$Expected*") "Unexpected pairing error for $Expected."
        return
    }
    throw "The expected pairing refusal did not occur for $Expected."
}

$testOrigin = 'https://mobile.example.com:8443'
Assert-Pair ((ConvertTo-CodexMobilePairOrigin ' HTTPS://MOBILE.example.com:8443/ ') -ceq $testOrigin) 'Valid HTTPS origin was not normalized.'
foreach ($invalid in @('http://192.168.1.8:8787', 'https://mobile.example.com/v1', 'https://mobile.example.com/?code=fixture',
    'https://mobile.example.com#fixture', 'https://user:password@mobile.example.com', 'https://@mobile.example.com',
    'https://mobile.example.com\v1')) {
    Assert-PairRefusal { ConvertTo-CodexMobilePairOrigin $invalid } 'trusted HTTPS server origin'
}

$pairRequests = [Collections.Generic.List[object]]::new()
$remoteHealth = '{"ok":true,"apiVersion":1}'
$remoteSession = '{"error":"unauthorized"}'
$remoteInternalStatus = 404
$localHealth = '{"source":"ready","storage":"ready"}'
$fixtureToken = 'a' * 64
$fixtureSecret = 'b' * 43
$fixturePort = 8794
$fixturePid = 43210
$fixtureAdminPid = $fixturePid
$fixturePhase = 'ready'
$fixtureRuntime = 'C:\fixture\server'

function Invoke-CodexMobilePairRequest($Client, [string]$Method, [string]$Address, [string]$AdminToken = '') {
    $pairRequests.Add([pscustomobject]@{ Method = $Method; Address = $Address; HasAdmin = [bool]$AdminToken })
    switch ($Address) {
        "$testOrigin/healthz" { return [pscustomobject]@{ Status = 200; Body = $remoteHealth } }
        "$testOrigin/v1/session" { return [pscustomobject]@{ Status = 401; Body = $remoteSession } }
        "$testOrigin/internal/readiness" { return [pscustomobject]@{ Status = $remoteInternalStatus; Body = '' } }
        "http://127.0.0.1:$fixturePort/internal/readiness" {
            Assert-Pair ($Method -eq 'GET' -and $AdminToken -ceq $fixtureToken) 'Incorrect private readiness request.'
            return [pscustomobject]@{ Status = 200; Body = $localHealth }
        }
        "http://127.0.0.1:$fixturePort/internal/pair" {
            Assert-Pair ($Method -eq 'POST' -and $AdminToken -ceq $fixtureToken) 'Incorrect private enrollment request.'
            $expiry = [DateTimeOffset]::UtcNow.AddMinutes(5).ToUnixTimeMilliseconds()
            return [pscustomobject]@{ Status = 200; Body = (@{ secret = $fixtureSecret; expiresAt = $expiry } | ConvertTo-Json -Compress) }
        }
        default { throw 'Unexpected installer pairing request.' }
    }
}

Confirm-CodexMobilePairIngress $null $testOrigin
Assert-Pair ($pairRequests.Count -eq 3 -and @($pairRequests | Where-Object HasAdmin).Count -eq 0) 'Public ingress checks sent an admin credential or used unexpected requests.'
$remoteInternalStatus = 401
Assert-PairRefusal { Confirm-CodexMobilePairIngress $null $testOrigin } 'Block /internal/'
$remoteInternalStatus = 404
$remoteHealth = '{"ok":true}'
Assert-PairRefusal { Confirm-CodexMobilePairIngress $null $testOrigin } 'API health and authentication'
$remoteHealth = '{"ok":true,"apiVersion":1}'
$remoteSession = '{"error":"proxy_login"}'
Assert-PairRefusal { Confirm-CodexMobilePairIngress $null $testOrigin } 'API health and authentication'

function Read-CodexMobilePairFile([string]$Path, [int]$MaxBytes, [string]$Failure) {
    if ($Path -eq 'settings-fixture') {
        return [pscustomobject]@{ schema = 2; port = $fixturePort; stateDirectory = 'C:\fixture\state'; runtimeDirectory = $fixtureRuntime }
    }
    Assert-Pair ($Path -eq 'C:\fixture\state\admin.json' -and $MaxBytes -eq 4096) 'Unexpected private control record path or budget.'
    return [pscustomobject]@{ pid = $fixtureAdminPid; port = $fixturePort; token = $fixtureToken }
}

function Test-Path([string]$LiteralPath, [string]$PathType) {
    return $LiteralPath -eq 'Get-PairFixtureBridgeStatus' -and $PathType -eq 'Leaf'
}

function Get-PairFixtureBridgeStatus {
    $global:LASTEXITCODE = 0
    return (@{ error = $null; status = @{
        address = "http://127.0.0.1:$fixturePort"
        backend = @{ processId = $fixturePid; phase = $fixturePhase }
    } } | ConvertTo-Json -Depth 4 -Compress)
}

function Get-Process([int]$Id, [string]$ErrorAction) {
    Assert-Pair ($Id -eq $fixturePid) 'Unexpected process checked for pairing.'
    return [pscustomobject]@{ Path = "$fixtureRuntime\CodexMobile.Server.exe" } | Add-Member -MemberType ScriptMethod -Name Dispose -Value {} -PassThru
}

$pairRequests.Clear()
$enrollment = New-CodexMobileEnrollment $null 'settings-fixture' 'Get-PairFixtureBridgeStatus'
Assert-Pair ($enrollment.secret -ceq $fixtureSecret -and $pairRequests.Count -eq 2 -and $pairRequests[1].Method -eq 'POST') 'Bridge enrollment did not return the expected code.'
$pairRequests.Clear()
$fixtureAdminPid = $fixturePid + 1
Assert-PairRefusal { New-CodexMobileEnrollment $null 'settings-fixture' 'Get-PairFixtureBridgeStatus' } 'Bridge control record changed'
Assert-Pair ($pairRequests.Count -eq 0) 'Stale control token was used.'
$fixtureAdminPid = $fixturePid
$fixturePhase = 'waitingForCodex'
Assert-PairRefusal { New-CodexMobileEnrollment $null 'settings-fixture' 'Get-PairFixtureBridgeStatus' } 'Wait for the Bridge to show Ready'
Assert-Pair ($pairRequests.Count -eq 0) 'Pairing used a Bridge without a ready Codex source.'
$fixturePhase = 'ready'
$localHealth = '{"source":"ready","storage":"unavailable"}'
Assert-PairRefusal { New-CodexMobileEnrollment $null 'settings-fixture' 'Get-PairFixtureBridgeStatus' } 'Wait for the Bridge to show Ready'
Assert-Pair ($pairRequests.Count -eq 1 -and $pairRequests[0].Method -eq 'GET') 'Pairing mutated a Bridge with unavailable storage.'
Write-Output '{"passed":true,"originValidation":true,"publicRouteBoundaries":true,"localOwnerReadiness":true,"pairingCode":true}'
