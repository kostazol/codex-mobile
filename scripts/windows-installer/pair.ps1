[CmdletBinding()]
param(
    [string]$Settings,
    [string]$Cli,
    [string]$Origin
)

function ConvertTo-CodexMobilePairOrigin([string]$Value) {
    $valueToParse = $Value.Trim()
    $uri = $null
    if ($valueToParse -notmatch '^https://[^/\s?#@\\]+/?$' -or
        -not [Uri]::TryCreate($valueToParse, [UriKind]::Absolute, [ref]$uri) -or
        -not $uri.IsWellFormedOriginalString() -or $uri.UserInfo -or -not $uri.Host -or $uri.Port -eq 0) {
        throw 'Enter a trusted HTTPS server origin such as https://mobile.example.com.'
    }
    return $uri.GetLeftPart([UriPartial]::Authority)
}

function ConvertFrom-CodexMobilePairJson([string]$Value, [string]$Failure) {
    try { return ConvertFrom-Json -InputObject $Value -ErrorAction Stop }
    catch { throw $Failure }
}

function Read-CodexMobilePairFile([string]$Path, [int]$MaxBytes, [string]$Failure) {
    try {
        $file = Get-Item -LiteralPath $Path -ErrorAction Stop
        if ($file.PSIsContainer -or $file.Length -gt $MaxBytes -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw $Failure
        }
        return ConvertFrom-Json -InputObject ([IO.File]::ReadAllText($file.FullName)) -ErrorAction Stop
    } catch { throw $Failure }
}

function New-CodexMobilePairClient([bool]$UseProxy) {
    Add-Type -AssemblyName System.Net.Http
    $handler = [Net.Http.HttpClientHandler]::new()
    $handler.AllowAutoRedirect = $false
    $handler.UseCookies = $false
    $handler.UseProxy = $UseProxy
    $client = [Net.Http.HttpClient]::new($handler)
    $client.Timeout = [TimeSpan]::FromSeconds(8)
    $client.MaxResponseContentBufferSize = 8192
    return $client
}

function Invoke-CodexMobilePairRequest($Client, [string]$Method, [string]$Address, [string]$AdminToken = '') {
    $request = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::new($Method), $Address)
    try {
        if ($AdminToken) { $request.Headers.Add('X-PC-Admin', $AdminToken) }
        $response = $Client.SendAsync($request).GetAwaiter().GetResult()
        try {
            return [pscustomobject]@{
                Status = [int]$response.StatusCode
                Body = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
            }
        } finally { $response.Dispose() }
    } finally { $request.Dispose() }
}

function Confirm-CodexMobilePairIngress($Client, [string]$Origin) {
    try {
        $health = Invoke-CodexMobilePairRequest $Client GET "$Origin/healthz"
        $session = Invoke-CodexMobilePairRequest $Client GET "$Origin/v1/session"
        $internal = Invoke-CodexMobilePairRequest $Client GET "$Origin/internal/readiness"
    } catch { throw 'The HTTPS origin is unreachable or its certificate is untrusted in Windows.' }
    if ($health.Status -ne 200 -or $session.Status -ne 401) {
        throw 'Forward /healthz and /v1/ from this HTTPS origin to your Bridge before pairing.'
    }
    if ($internal.Status -notin 403, 404) { throw 'Block /internal/ at the HTTPS edge before pairing.' }
    $healthBody = ConvertFrom-CodexMobilePairJson $health.Body 'The HTTPS route does not report Codex Mobile API health.'
    $sessionBody = ConvertFrom-CodexMobilePairJson $session.Body 'The HTTPS route does not report Codex Mobile API authentication.'
    if ($healthBody.ok -isnot [bool] -or -not $healthBody.ok -or $healthBody.apiVersion -ne 1 -or
        $sessionBody.error -cne 'unauthorized') {
        throw 'The HTTPS routes do not report Codex Mobile API health and authentication.'
    }
}

function New-CodexMobileEnrollment($Client, [string]$SettingsFile, [string]$CliFile) {
    $config = Read-CodexMobilePairFile $SettingsFile 32768 'The installed Bridge settings are unreadable.'
    if ($config.schema -ne 2 -or $config.port -isnot [int] -or $config.port -lt 1024 -or $config.port -gt 65535 -or
        -not $config.stateDirectory -or -not $config.runtimeDirectory) {
        throw 'The installed Bridge settings are invalid.'
    }
    if (-not (Test-Path -LiteralPath $CliFile -PathType Leaf)) { throw 'The installed Bridge CLI is missing.' }
    $bridgeStatus = & $CliFile --settings $SettingsFile status
    if ($LASTEXITCODE -ne 0) { throw 'Start Codex Mobile Bridge before pairing.' }
    $bridge = ConvertFrom-CodexMobilePairJson ($bridgeStatus -join "`n") 'The Bridge status was unreadable.'
    if ($bridge.error -or $bridge.status.address -cne "http://127.0.0.1:$($config.port)" -or
        [int]$bridge.status.backend.processId -le 0) { throw 'Start Codex Mobile Bridge before pairing.' }
    if ($bridge.status.backend.phase -cne 'ready') { throw 'Wait for the Bridge to show Ready. Sign in to Codex Desktop if needed.' }

    $process = Get-Process -Id $bridge.status.backend.processId -ErrorAction SilentlyContinue
    $expected = Join-Path $config.runtimeDirectory 'CodexMobile.Server.exe'
    try { $ownsBackend = $null -ne $process -and $process.Path -eq $expected }
    finally { if ($process) { $process.Dispose() } }
    if (-not $ownsBackend) { throw 'The installed Bridge backend changed. Check its status and reopen pairing.' }
    $admin = Read-CodexMobilePairFile (Join-Path $config.stateDirectory 'admin.json') 4096 'The Bridge control record is unavailable.'
    if ($admin.pid -ne $bridge.status.backend.processId -or $admin.port -ne $config.port -or
        $admin.token -cnotmatch '^[a-f0-9]{64}$') { throw 'The Bridge control record changed. Check its status and reopen pairing.' }
    try {
        $readiness = Invoke-CodexMobilePairRequest $Client GET "$($bridge.status.address)/internal/readiness" $admin.token
    } catch { throw 'The local Bridge did not respond. Check its status and reopen pairing.' }
    $health = ConvertFrom-CodexMobilePairJson $readiness.Body 'The Bridge readiness report was unreadable.'
    if ($readiness.Status -notin 200, 503 -or $health.source -cne 'ready' -or $health.storage -cne 'ready') {
        throw 'Wait for the Bridge to show Ready. Sign in to Codex Desktop if needed.'
    }
    try {
        $enrollment = Invoke-CodexMobilePairRequest $Client POST "$($bridge.status.address)/internal/pair" $admin.token
    } catch { throw 'The local Bridge did not respond. Check its status and reopen pairing.' }
    if ($enrollment.Status -ne 200) { throw 'The Bridge could not issue a pairing code. Check its status and reopen pairing.' }
    $result = ConvertFrom-CodexMobilePairJson $enrollment.Body 'The Bridge returned an unreadable pairing result.'
    $now = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
    if ($result.secret -cnotmatch '^[a-zA-Z0-9_-]{43}$' -or $result.expiresAt -isnot [long] -or
        $result.expiresAt -le $now -or $result.expiresAt -gt $now + 300000) {
        throw 'The Bridge returned an invalid or expired pairing code.'
    }
    return $result
}

function Show-CodexMobileEnrollment([string]$Origin, $Enrollment) {
    $expires = [DateTimeOffset]::FromUnixTimeMilliseconds($Enrollment.expiresAt).ToLocalTime().ToString('T')
    $form = [Windows.Forms.Form]::new()
    try {
        $form.Text = 'Pair Codex Mobile'
        $form.StartPosition = 'CenterScreen'
        $form.FormBorderStyle = 'FixedDialog'
        $form.MaximizeBox = $false
        $form.MinimizeBox = $false
        $form.ClientSize = [Drawing.Size]::new(510, 224)
        $instructions = [Windows.Forms.Label]::new()
        $instructions.SetBounds(16, 16, 478, 45)
        $instructions.Text = 'Confirm that this HTTPS address forwards to this PC. Then enter the address and one-use code in Codex Mobile.'
        $form.Controls.Add($instructions)
        $top = 70
        foreach ($field in @(@{Label = 'HTTPS server address'; Value = $Origin}, @{Label = "Pairing code expires at $expires"; Value = $Enrollment.secret})) {
            $label = [Windows.Forms.Label]::new()
            $label.SetBounds(16, $top, 478, 20)
            $label.Text = $field.Label
            $entry = [Windows.Forms.TextBox]::new()
            $entry.SetBounds(16, $top + 21, 478, 25)
            $entry.ReadOnly = $true
            $entry.Text = $field.Value
            $form.Controls.Add($label)
            $form.Controls.Add($entry)
            $top += 55
        }
        $close = [Windows.Forms.Button]::new()
        $close.SetBounds(396, 186, 98, 26)
        $close.Text = 'Close'
        $close.DialogResult = 'OK'
        $form.CancelButton = $close
        $form.Controls.Add($close)
        [void]$form.ShowDialog()
    } finally { $form.Dispose() }
}

if ($MyInvocation.InvocationName -ne '.') {
    $ErrorActionPreference = 'Stop'
    Add-Type -AssemblyName System.Windows.Forms
    try {
        if (-not $Settings -or -not $Cli) { throw 'Use the installed Pair Codex Mobile shortcut or specify -Settings and -Cli.' }
        if (-not $Origin) {
            Add-Type -AssemblyName Microsoft.VisualBasic
            $Origin = [Microsoft.VisualBasic.Interaction]::InputBox('Enter the trusted HTTPS address that forwards requests to this PC.', 'Pair Codex Mobile')
            if (-not $Origin) { return }
        }
        $pairOrigin = ConvertTo-CodexMobilePairOrigin $Origin
        $remote = New-CodexMobilePairClient $true
        try { Confirm-CodexMobilePairIngress $remote $pairOrigin }
        finally { $remote.Dispose() }
        $local = New-CodexMobilePairClient $false
        try { $enrollment = New-CodexMobileEnrollment $local $Settings $Cli }
        finally { $local.Dispose() }
        Show-CodexMobileEnrollment $pairOrigin $enrollment
    } catch {
        [void][Windows.Forms.MessageBox]::Show($_.Exception.Message, 'Pair Codex Mobile', 'OK', 'Error')
        exit 1
    }
}
