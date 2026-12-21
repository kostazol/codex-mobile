$ErrorActionPreference = 'Stop'
$setup = Join-Path (Split-Path -Parent $PSScriptRoot) 'scripts/windows-installer'

foreach ($file in 'install.ps1', 'prerequisites.ps1', 'firewall.ps1', 'desktop.ps1', 'pair.ps1') {
    $tokens = $null
    $errors = $null
    [void][Management.Automation.Language.Parser]::ParseFile((Join-Path $setup $file), [ref]$tokens, [ref]$errors)
    if ($errors.Count) { throw "$file did not parse: $errors" }
}
. (Join-Path $setup 'install.ps1')

function Test-SetupUpdateStartupReadback {
    . (Join-Path $setup 'install.ps1') -Update -NonInteractive
    . (Join-Path $setup 'update.ps1')
    $fixture = Join-Path ([IO.Path]::GetTempPath()) ('CodexMobileUpdateStartup-' + [guid]::NewGuid().ToString('N'))
    $bridgeLink = Join-Path $fixture 'Bridge.lnk'
    $desktopLink = Join-Path $fixture 'Shared Desktop.lnk'
    $installRoot = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'CodexMobile\Windows'
    $currentUserStartup = [Environment]::GetFolderPath('Startup')
    $adoptedState = Join-Path $fixture 'adopted-state'
    $scope = (Get-UpdateTextDigest ($adoptedState.ToUpperInvariant())).ToLowerInvariant()
    $ownedLink = Join-Path $currentUserStartup "CodexMobileBridge-$scope.lnk"
    $readHash = (Get-Command Get-UpdateHash -CommandType Function).ScriptBlock
    $boundaryReached = [InvalidOperationException]::new('Fixture reached Setup update startup readback.')

    # Resolve the production paths in Setup, then intercept their reads before acquiring
    # the update lock or accessing an installed profile.
    function Assert-SetupPayload {}
    function Assert-SafePath([string]$Path) {
        if ($Path -notin $installRoot, $currentUserStartup) { throw 'Setup did not bind the current-user Startup folder.' }
    }
    function Test-Path([string]$LiteralPath) {
        if ($LiteralPath -ieq $installRoot) { return $true }
        if ($LiteralPath -ine $ownedLink) { throw 'Setup inspected a path outside the update fixture.' }
        return [IO.File]::Exists($bridgeLink)
    }
    function Get-UpdateHash([string]$Path) {
        if ($Path -ine $ownedLink) { throw 'Setup hashed a shortcut outside the update fixture.' }
        return & $readHash $bridgeLink
    }
    function Invoke-RequestedSetupUpdate([switch]$ExistingBridge, [switch]$Bridge, [string]$PreparedDirectory) {
        if (-not $ExistingBridge -or -not $Bridge -or $PreparedDirectory) { throw 'Setup dispatched the wrong update action.' }
        $state = $adoptedState
        if ((Read-UpdateStartupShortcutHash) -cne $expectedHash) { throw 'Setup reported the wrong startup shortcut hash.' }
        throw $boundaryReached
    }

    try {
        [void][IO.Directory]::CreateDirectory($fixture)
        [IO.File]::WriteAllText($bridgeLink, 'Existing Bridge logon shortcut')
        [IO.File]::WriteAllText($desktopLink, 'Existing shared Desktop logon shortcut')
        $bridgeHash = & $readHash $bridgeLink
        $desktopHash = & $readHash $desktopLink
        foreach ($expectedHash in @($bridgeHash, $null)) {
            if ($null -eq $expectedHash) { [IO.File]::Delete($bridgeLink) }
            try {
                Install-WindowsBridge
                throw 'Setup did not reach the existing Bridge update boundary.'
            }
            catch {
                if (-not [object]::ReferenceEquals($_.Exception, $boundaryReached)) { throw }
            }
            if ((& $readHash $desktopLink) -cne $desktopHash -or
                ($null -eq $expectedHash -and [IO.File]::Exists($bridgeLink)) -or
                ($null -ne $expectedHash -and (& $readHash $bridgeLink) -cne $bridgeHash)) {
                throw 'Setup changed a Startup shortcut during readback.'
            }
        }
    }
    finally {
        [IO.File]::Delete($bridgeLink)
        [IO.File]::Delete($desktopLink)
        if ([IO.Directory]::Exists($fixture)) { [IO.Directory]::Delete($fixture) }
    }
}

Test-SetupUpdateStartupReadback

try { throw [InvalidOperationException]::new('Fixture Setup failed.', [IO.IOException]::new('private fixture detail')) }
catch { $diagnostic = (Write-SetupFailureDetails $_ 6>&1) -join "`n" }
if ($diagnostic -notmatch 'Fixture Setup failed\.' -or $diagnostic -notmatch 'System\.InvalidOperationException' -or
    $diagnostic -notmatch 'System\.IO\.IOException' -or $diagnostic -notmatch 'windows-installer-setup\.test\.ps1' -or
    $diagnostic -match 'private fixture detail') { throw 'Setup failure details missed the error or exposed a private inner message.' }

function Require-Refusal([scriptblock]$Action, [string]$Message) {
    try { & $Action | Out-Null }
    catch { return }
    throw $Message
}

if ((Get-PhoneOrigin 'https://pc2.example.com:8443/') -ne 'https://pc2.example.com:8443') {
    throw 'The HTTPS port should be retained in the phone origin.'
}
Require-Refusal { Get-PhoneOrigin 'http://pc2.example.com' } 'HTTP was accepted.'
Require-Refusal { Get-PhoneOrigin 'https://pc2.example.com/v1' } 'A non-origin URL was accepted.'
Require-Refusal { Get-PhoneOrigin 'https://user@pc2.example.com' } 'Embedded credentials were accepted.'
Require-Refusal { Get-PhoneOrigin 'https://pc2.example.com:0' } 'Port zero was accepted.'

$listener = Get-ProxyListener '192.168.1.20' '192.168.1.1, 192.168.1.10'
if ($listener.address -ne '192.168.1.20' -or $listener.allowedPeers.Count -ne 2) {
    throw 'Explicit router peers were not retained.'
}
$same = Get-ProxyListener '192.168.1.20' '192.168.1.10,192.168.1.1'
if (-not (Test-MatchingListener $same $listener)) { throw 'Equivalent listener repair was rejected.' }
if (Test-MatchingListener (Get-ProxyListener '192.168.1.20' '192.168.1.100') $listener) {
    throw 'A listener with a different peer passed repair comparison.'
}
Require-Refusal { Get-ProxyListener '0.0.0.0' '192.168.1.1' } 'A wildcard listener was accepted.'
Require-Refusal { Get-ProxyListener '192.168.1.20' '127.0.0.1' } 'A loopback peer was accepted.'
Require-Refusal { Get-ProxyListener '192.168.1.20' '::ffff:192.168.1.1,192.168.1.1' } 'Mapped duplicate peers were accepted.'

$conflict = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
try {
    $conflict.ExclusiveAddressUse = $true
    $conflict.Start()
    $port = $conflict.LocalEndpoint.Port
    Require-Refusal { Assert-FreePort $port $null } 'The existing port owner was not protected.'
    if ($conflict.LocalEndpoint.Port -ne $port) { throw 'The existing listener changed.' }
}
finally { $conflict.Stop() }

$folder = Join-Path ([IO.Path]::GetTempPath()) ('CodexMobileSetupTests-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($folder) | Out-Null
$json = Join-Path $folder 'bridge.settings.json'
try {
    Write-NewJson $json @{ profileId = 'windows-install'; mobileListener = $listener }
    $original = [IO.File]::ReadAllText($json)
    Require-Refusal { Write-NewJson $json @{ profileId = 'other' } } 'Settings permitted overwrite.'
    if ($original -cne [IO.File]::ReadAllText($json)) { throw 'Existing settings changed.' }
}
finally {
    [IO.File]::Delete($json)
    [IO.Directory]::Delete($folder)
}
function Test-PairingOriginUpdate {
    $root = Join-Path ([IO.Path]::GetTempPath()) ('CodexMobileOriginTests-' + [guid]::NewGuid().ToString('N'))
    $base = $root
    $installPath = Join-Path $root 'Windows Install'
    $desktopFolder = Join-Path $root 'Desktop'
    $state = Join-Path $installPath 'bff'
    $settingsPath = Join-Path $installPath 'bridge.settings.json'
    $descriptor = Join-Path $installPath 'launch.json'
    $cli = Join-Path $installPath 'CodexMobileBridge.Cli.exe'
    $pairScript = Join-Path $installPath 'pair.ps1'
    $lockPath = Join-Path $base 'WindowsSetup.lock'
    $codexHome = Join-Path $root 'Codex Home'
    $nativeExecutable = Join-Path $codexHome 'codex.exe'
    $linkPath = Join-Path $desktopFolder 'Pair Codex Mobile.lnk'
    $pairingState = Join-Path $state 'devices.json'
    $target = Join-Path $PSHOME 'powershell.exe'
    $oldOrigin = 'https://pc2.example.ai:17208'
    $newOrigin = Get-PhoneOrigin 'https://pc2.example.ru:17208/'
    $phoneOrigin = $oldOrigin
    $Origin = ''
    $originWasSpecified = $false
    [void][IO.Directory]::CreateDirectory($desktopFolder)
    [void][IO.Directory]::CreateDirectory($state)
    $shell = New-Object -ComObject WScript.Shell
    try {
        Write-NewJson $settingsPath @{
            profileId = 'windows-install'; port = 8787; stateDirectory = $state; preview = $false
            runtimeDirectory = Join-Path $installPath 'runtime'; codexHome = $codexHome; codexExecutable = $nativeExecutable
        }
        [IO.File]::WriteAllText($cli, 'test CLI placeholder')
        [IO.File]::WriteAllText($pairScript, 'test pairing script placeholder')
        Write-NewJson $pairingState @{ devices = @(@{ id = 'test-device' }) }
        Write-NewJson $descriptor ([ordered]@{
            schema = 1; cli = $cli; settings = $settingsPath; stateDirectory = $state; origin = $oldOrigin
        })
        $originalDescriptor = [IO.File]::ReadAllText($descriptor)
        $settingsHash = (Get-FileHash -LiteralPath $settingsPath).Hash
        $pairingStateHash = (Get-FileHash -LiteralPath $pairingState).Hash
        Set-PairingShortcut | Out-Null
        $oldLink = $shell.CreateShortcut($linkPath)
        $oldArguments = $oldLink.Arguments
        [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($oldLink)
        if (-not $oldArguments.EndsWith((' -Origin "' + $oldOrigin + '"'), [StringComparison]::Ordinal)) {
            throw 'The initial pairing shortcut did not contain the old origin.'
        }
        $oldLinkHash = (Get-FileHash -LiteralPath $linkPath).Hash
        $saved = $originalDescriptor | ConvertFrom-Json
        $expectedArguments = $oldArguments.Replace($oldOrigin, $newOrigin)

        $answers = [Collections.Generic.Queue[string]]::new()
        function Read-Host([string]$Prompt) {
            if (-not $answers.Count) { throw "Unexpected prompt $Prompt" }
            return $answers.Dequeue()
        }
        $answers.Enqueue('')
        if (Invoke-ExistingPairingChoice) { throw 'The default Setup choice did not select repair.' }
        $answers.Enqueue('2')
        $answers.Enqueue('')
        if (-not (Invoke-ExistingPairingChoice) -or $answers.Count -ne 0 -or
            (Get-FileHash -LiteralPath $linkPath).Hash -cne $oldLinkHash -or
            [IO.File]::ReadAllText($descriptor) -cne $originalDescriptor) {
            throw 'Cancelling the interactive origin edit changed the existing shortcut or descriptor.'
        }

        $lock = [IO.File]::Open($descriptor, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
        try {
            Require-Refusal { Update-PairingOrigin $saved $newOrigin } 'Setup reported an update while the descriptor was locked.'
        }
        finally { $lock.Dispose() }
        if ((Get-FileHash -LiteralPath $linkPath).Hash -cne $oldLinkHash -or
            [IO.File]::ReadAllText($descriptor) -cne $originalDescriptor) {
            throw 'A failed update did not restore the original pairing link and descriptor.'
        }

        Update-PairingOrigin ($originalDescriptor | ConvertFrom-Json) $newOrigin | Out-Null
        $saved = Get-Content -Raw -LiteralPath $descriptor | ConvertFrom-Json
        $updatedLink = $shell.CreateShortcut($linkPath)
        try {
            if ($saved.origin -cne $newOrigin -or $saved.cli -cne $cli -or $saved.settings -cne $settingsPath -or
                $saved.stateDirectory -cne $state -or $saved.schema -ne 1 -or $updatedLink.Arguments -cne $expectedArguments -or
                $updatedLink.TargetPath -ine $target -or $updatedLink.WorkingDirectory -ine $installPath) {
                throw 'Setup did not update the origin and preserve the other launch settings.'
            }
        }
        finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($updatedLink) }
        $newLinkHash = (Get-FileHash -LiteralPath $linkPath).Hash
        $newDescriptorHash = (Get-FileHash -LiteralPath $descriptor).Hash

        Update-PairingOrigin $saved $newOrigin | Out-Null
        if ((Get-FileHash -LiteralPath $linkPath).Hash -cne $newLinkHash -or
            (Get-FileHash -LiteralPath $descriptor).Hash -cne $newDescriptorHash) {
            throw 'Repeating the same origin changed the existing shortcut or descriptor.'
        }

        [IO.File]::WriteAllText($descriptor, $originalDescriptor)
        Update-PairingOrigin ($originalDescriptor | ConvertFrom-Json) $newOrigin | Out-Null
        if ((Get-FileHash -LiteralPath $linkPath).Hash -cne $newLinkHash -or
            (Get-Content -Raw -LiteralPath $descriptor | ConvertFrom-Json).origin -cne $newOrigin) {
            throw 'Setup did not recover an interrupted origin update with the desired shortcut already present.'
        }

        [IO.File]::Delete($linkPath)
        $saved = Get-Content -Raw -LiteralPath $descriptor | ConvertFrom-Json
        Update-PairingOrigin $saved $newOrigin | Out-Null
        if (-not [IO.File]::Exists($linkPath)) { throw 'Setup did not recreate the missing pairing shortcut.' }
        $foreignLink = $shell.CreateShortcut($linkPath)
        try {
            if ($foreignLink.Arguments -cne $expectedArguments) { throw 'The recreated shortcut has the wrong origin.' }
            $foreignLink.Arguments = '-NoProfile -NonInteractive'
            $foreignLink.Save()
        }
        finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($foreignLink) }
        $foreignHash = (Get-FileHash -LiteralPath $linkPath).Hash
        $descriptorHash = (Get-FileHash -LiteralPath $descriptor).Hash
        Require-Refusal { Update-PairingOrigin $saved $oldOrigin } 'Setup accepted an unrelated pairing shortcut.'
        if ((Get-FileHash -LiteralPath $linkPath).Hash -cne $foreignHash -or
            (Get-FileHash -LiteralPath $descriptor).Hash -cne $descriptorHash -or
            (Get-FileHash -LiteralPath $settingsPath).Hash -cne $settingsHash -or
            (Get-FileHash -LiteralPath $pairingState).Hash -cne $pairingStateHash) {
            throw 'The origin edit changed a foreign shortcut, settings or the pairing state.'
        }
    }
    finally {
        [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell)
        foreach ($file in $linkPath, $descriptor, $settingsPath, $pairingState, $cli, $pairScript, $lockPath) { [IO.File]::Delete($file) }
        foreach ($directory in $desktopFolder, $state, $installPath, $root) { [IO.Directory]::Delete($directory) }
    }
}

Test-PairingOriginUpdate

function Test-NativePairingShortcut {
    $root = Join-Path ([IO.Path]::GetTempPath()) ('CodexMobileNativePairTests-' + [guid]::NewGuid().ToString('N'))
    $installPath = Join-Path $root 'Windows Install'
    $desktopFolder = Join-Path $root 'Desktop'
    $app = Join-Path $installPath 'app'
    $runtime = Join-Path $installPath 'runtime'
    $state = Join-Path $installPath 'bff'
    $settingsPath = Join-Path $installPath 'bridge.settings.json'
    $descriptor = Join-Path $installPath 'launch.json'
    $cli = Join-Path $app 'CodexMobileBridge.Cli.exe'
    $gui = Join-Path $app 'CodexMobileBridge.exe'
    $marker = Join-Path $app 'add-phone.version'
    $codexHome = Join-Path $root 'Codex'
    $nativeExecutable = Join-Path $codexHome 'codex.exe'
    $linkPath = Join-Path $desktopFolder 'Pair Codex Mobile.lnk'
    $phoneOrigin = 'https://old.example.com:17208'
    $newOrigin = 'https://new.example.com:17208'
    foreach ($path in $desktopFolder, $app, $runtime, $state) { [void][IO.Directory]::CreateDirectory($path) }
    $shell = New-Object -ComObject WScript.Shell
    try {
        [IO.File]::WriteAllText($cli, 'test CLI placeholder')
        [IO.File]::WriteAllText($gui, 'test Bridge GUI placeholder')
        Write-NewJson $settingsPath @{
            profileId = 'windows-install'; port = 8787; stateDirectory = $state; preview = $false
            runtimeDirectory = $runtime; codexHome = $codexHome; codexExecutable = $nativeExecutable
        }
        Write-NewJson $descriptor @{ schema = 1; cli = $cli; settings = $settingsPath; stateDirectory = $state; origin = $phoneOrigin }
        Require-Refusal { Read-InstalledSetup } 'Setup accepted a legacy profile without its installed pairing script.'
        [IO.File]::WriteAllText($marker, '999')
        Require-Refusal { Test-NativePairingSupport $installPath } 'Setup accepted an unknown native pairing version.'
        [IO.File]::WriteAllText($marker, "1`r`n")
        $installed = Read-InstalledSetup
        if (-not $installed.nativePairing) { throw 'Setup did not recognize native pairing without a PowerShell asset.' }

        $null = Set-PairingShortcut -NativePairing
        $link = $shell.CreateShortcut($linkPath)
        try {
            if ($link.TargetPath -ine $gui -or $link.Arguments -cne "--add-phone --settings `"$settingsPath`"" -or
                $link.WorkingDirectory -ine $installPath) {
                throw 'Setup did not create the native Add phone shortcut.'
            }
        }
        finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($link) }
        $linkHash = (Get-FileHash -LiteralPath $linkPath).Hash
        Update-PairingOrigin $installed.launch $newOrigin | Out-Null
        if ((Get-FileHash -LiteralPath $linkPath).Hash -cne $linkHash -or (Read-InstalledSetup).launch.origin -cne $newOrigin) {
            throw 'A native origin edit must update only the launch descriptor.'
        }

        [IO.File]::Delete($linkPath)
        $phoneOrigin = $newOrigin
        $null = Set-PairingShortcut
        $oldLinkHash = (Get-FileHash -LiteralPath $linkPath).Hash
        $before = Read-InstalledSetup
        $lock = [IO.File]::Open($descriptor, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
        try {
            Require-Refusal { Update-PairingOrigin $before.launch 'https://next.example.com' } 'The descriptor lock did not stop native pairing migration.'
        }
        finally { $lock.Dispose() }
        if ((Get-FileHash -LiteralPath $linkPath).Hash -cne $oldLinkHash -or (Read-InstalledSetup).launch.origin -cne $newOrigin) {
            throw 'Failed migration did not restore the owned legacy shortcut.'
        }

        Set-PairingShortcut -NativePairing -PreviousOrigin $newOrigin -CheckOnly
        if ((Get-FileHash -LiteralPath $linkPath).Hash -cne $oldLinkHash) { throw 'Repair preflight modified the legacy shortcut.' }
        $migration = Set-PairingShortcut -NativePairing -PreviousOrigin $newOrigin
        $link = $shell.CreateShortcut($linkPath)
        try {
            if (!$migration.backup -or $link.TargetPath -ine $gui -or
                $link.Arguments -cne "--add-phone --settings `"$settingsPath`"" -or $link.WorkingDirectory -ine $installPath) {
                throw 'Repair did not migrate the owned legacy shortcut to the native Add phone action.'
            }
        }
        finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($link) }
        [IO.File]::Delete($migration.backup)
    }
    finally {
        [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell)
        foreach ($file in $linkPath, $descriptor, $settingsPath, $cli, $gui, $marker) { [IO.File]::Delete($file) }
        foreach ($directory in $desktopFolder, $app, $runtime, $state, $installPath, $root) { [IO.Directory]::Delete($directory) }
    }
}

Test-NativePairingShortcut

function Test-InstalledRepairCompatibility {
    $installPath = Join-Path ([IO.Path]::GetTempPath()) ('CodexMobileRepairTests-' + [guid]::NewGuid().ToString('N'))
    $launcherFolder = Join-Path $installPath 'shared-launcher'
    $descriptor = Join-Path $installPath 'launch.json'
    $state = Join-Path $installPath 'bff'
    $runtimeChecks = [Collections.Generic.List[string]]::new()
    function Assert-WindowsRuntimePrerequisites([string]$PayloadDirectory) {
        $runtimeChecks.Add($PayloadDirectory)
    }

    $components = @{
        'app\CodexMobileBridge' = 'Microsoft.WindowsDesktop.App'
        'app\CodexMobileBridge.Cli' = 'Microsoft.NETCore.App'
        'runtime\CodexMobile.Server' = 'Microsoft.AspNetCore.App'
        'shared-launcher\SharedDesktopLauncher' = 'Microsoft.NETCore.App'
    }
    $directories = @('app', 'runtime', 'shared-launcher', 'bff' | ForEach-Object { Join-Path $installPath $_ })
    $files = [Collections.Generic.List[string]]::new()
    try {
        foreach ($directory in $directories) { [void][IO.Directory]::CreateDirectory($directory) }
        foreach ($component in $components.Keys) {
            foreach ($suffix in '.exe', '.dll', '.runtimeconfig.json') {
                $file = Join-Path $installPath ($component + $suffix)
                $files.Add($file)
                if ($suffix -eq '.runtimeconfig.json') {
                    Write-NewJson $file @{ runtimeOptions = @{ framework = @{ name = $components[$component]; version = '10.0.0' } } }
                } else { [IO.File]::WriteAllText($file, "Earlier compatible Setup bytes for $component$suffix") }
            }
        }
        $launcherConfig = Join-Path $launcherFolder 'launcher.json'
        $files.Add($launcherConfig)
        $qualification = [pscustomobject]@{
            descriptorPath = $descriptor; desktopVersion = '26.1120.6357.0'; nativeSha256 = 'a' * 64
        }
        Write-NewJson $launcherConfig $qualification
        $settings = [pscustomobject]@{
            schema = 2; preview = $false; profileId = 'windows-install'; port = 8787; protectedPort = 8787
            stateDirectory = $state; protectedStateDirectory = $state
            protectedStateDirectories = @((Join-Path $installPath 'legacy-bff'))
            nativeEnabled = $true; startDaemon = $true; nativeObservationMode = 'shared'
        }
        $before = (Get-FileHash -LiteralPath $files.ToArray()).Hash -join ','
        Assert-InstalledRepairCompatibility $settings $qualification
        if ($runtimeChecks.Count -ne 1 -or $runtimeChecks[0] -cne $installPath -or
            ((Get-FileHash -LiteralPath $files.ToArray()).Hash -join ',') -cne $before) {
            throw 'Repair did not check and preserve the earlier installed package.'
        }

        $newerQualification = $qualification.PSObject.Copy()
        $newerQualification.desktopVersion = '26.1204.1000.0'
        Assert-InstalledRepairCompatibility $settings $newerQualification
        if (((Get-FileHash -LiteralPath $files.ToArray()).Hash -join ',') -cne $before) {
            throw 'Repair changed the existing Desktop baseline while preserving the installed package.'
        }

        $originalConfig = [IO.File]::ReadAllBytes($launcherConfig)
        $invalid = $qualification.PSObject.Copy()
        $invalid.desktopVersion = 'not-tested'
        [IO.File]::WriteAllText($launcherConfig, ($invalid | ConvertTo-Json -Compress))
        Require-Refusal { Assert-InstalledRepairCompatibility $settings $newerQualification } 'Repair accepted an invalid installed Desktop baseline.'
        $invalid.desktopVersion = $qualification.desktopVersion
        $invalid.descriptorPath = Join-Path $installPath 'different-launch.json'
        [IO.File]::WriteAllText($launcherConfig, ($invalid | ConvertTo-Json -Compress))
        Require-Refusal { Assert-InstalledRepairCompatibility $settings $newerQualification } 'Repair accepted a different launcher descriptor.'
        [IO.File]::WriteAllBytes($launcherConfig, $originalConfig)

        $changed = $qualification.PSObject.Copy()
        $changed.nativeSha256 = 'b' * 64
        Require-Refusal { Assert-InstalledRepairCompatibility $settings $changed } 'Repair accepted a mismatched shared App Server fingerprint.'
        $settings.schema = 99
        Require-Refusal { Assert-InstalledRepairCompatibility $settings $qualification } 'Repair accepted an unknown settings schema.'
        $settings.schema = 2
        [IO.File]::Delete((Join-Path $installPath 'runtime\CodexMobile.Server.exe'))
        Require-Refusal { Assert-InstalledRepairCompatibility $settings $qualification } 'Repair accepted a missing installed server executable.'
    }
    finally {
        foreach ($file in $files) { [IO.File]::Delete($file) }
        foreach ($directory in $directories + $installPath) { [IO.Directory]::Delete($directory) }
    }
}

Test-InstalledRepairCompatibility

function Test-AdoptedStateProfile {
    $root = Join-Path ([IO.Path]::GetTempPath()) ('CodexMobileAdoptionTest-' + [guid]::NewGuid().ToString('N'))
    $installPath = Join-Path $root 'Windows'
    $state = Join-Path $installPath 'bff'
    $checkout = Join-Path $root 'Existing Checkout'
    $external = Join-Path $checkout '.local\bff'
    $overlap = Join-Path $installPath '.local\bff'
    $aliasRoot = Join-Path $root 'Linked Checkout'
    $settingsPath = Join-Path $installPath 'bridge.settings.json'
    $descriptor = Join-Path $installPath 'launch.json'
    $cli = Join-Path $installPath 'app\CodexMobileBridge.Cli.exe'
    $codexHome = Join-Path $root 'codex-home'
    $nativeExecutable = Join-Path $codexHome 'packages\app-server-daemon\current\bin\codex.exe'
    $launch = @{ schema = 1; cli = $cli; settings = $settingsPath; stateDirectory = $state }
    $configuration = @{
        schema = 2; profileId = 'windows-install'; preview = $false; stateDirectory = $state; protectedStateDirectory = $state
        runtimeDirectory = Join-Path $installPath 'runtime'; codexHome = $codexHome; codexExecutable = $nativeExecutable
    }
    function Save-AdoptionProfile($Directory) {
        $launch.stateDirectory = $configuration.stateDirectory = $configuration.protectedStateDirectory = $Directory
        Save-AdoptionRecords
    }
    function Save-AdoptionRecords {
        [IO.File]::WriteAllText($descriptor, ($launch | ConvertTo-Json))
        [IO.File]::WriteAllText($settingsPath, ($configuration | ConvertTo-Json))
    }
    try {
        foreach ($directory in $state, $external, $overlap) { [void][IO.Directory]::CreateDirectory($directory) }
        Save-AdoptionRecords
        if ((Read-InstalledSetupProfile).stateDirectory -cne $state) { throw 'The regular installed state directory changed.' }

        Save-AdoptionProfile $external
        Require-Refusal { Read-InstalledSetupProfile -ResolveStateDirectory } 'Setup adopted external state without a marker.'
        $launch.adoptedState = 'true'
        Save-AdoptionRecords
        Require-Refusal { Read-InstalledSetupProfile -ResolveStateDirectory } 'Setup accepted an untyped adoption marker.'

        $launch.adoptedState = $true
        Save-AdoptionRecords
        if ((Read-InstalledSetupProfile -ResolveStateDirectory).stateDirectory -cne $external) { throw 'Setup did not bind the existing state.' }
        Require-Refusal { Read-InstalledSetupProfile } 'Setup silently changed an already bound state directory.'
        $state = $external
        $bound = Read-InstalledSetupProfile
        if ($bound.stateDirectory -cne $external -or $bound.launch.adoptedState -ne $true) { throw 'Setup lost its adopted state binding.' }

        $configuration.protectedStateDirectory = Join-Path $installPath 'bff'
        Save-AdoptionRecords
        Require-Refusal { Read-InstalledSetupProfile -ResolveStateDirectory } 'Setup accepted a different protected state directory.'
        $configuration.protectedStateDirectory = $true
        Save-AdoptionRecords
        Require-Refusal { Read-InstalledSetupProfile -ResolveStateDirectory } 'Setup accepted an untyped protected state directory.'

        foreach ($rejected in @('.local\bff', '\\example.invalid\share\.local\bff', "$checkout\..\Existing Checkout\.local\bff",
                ($external + '\'), $overlap, (Join-Path $root 'missing\.local\bff'))) {
            Save-AdoptionProfile $rejected
            Require-Refusal { Read-InstalledSetupProfile -ResolveStateDirectory } 'Setup accepted an invalid adopted state path.'
        }
        [void](New-Item -ItemType Junction -Path $aliasRoot -Target $checkout)
        Save-AdoptionProfile (Join-Path $aliasRoot '.local\bff')
        Require-Refusal { Read-InstalledSetupProfile -ResolveStateDirectory } 'Setup followed a linked adopted state ancestor.'
    }
    finally {
        if ([IO.Directory]::Exists($aliasRoot)) { [IO.Directory]::Delete($aliasRoot) }
        foreach ($file in $descriptor, $settingsPath) { [IO.File]::Delete($file) }
        foreach ($directory in $overlap, (Split-Path -Parent $overlap), (Join-Path $installPath 'bff'), $installPath,
                $external, (Split-Path -Parent $external), $checkout, $root) {
            if ([IO.Directory]::Exists($directory)) { [IO.Directory]::Delete($directory) }
        }
    }
}

Test-AdoptedStateProfile
Assert-CompatibleStartupReply ('{"startup":{"enabled":true,"mode":"startup-folder","autoRecovery":true},"supervision":{"state":"protected"}}' | ConvertFrom-Json)
Assert-CompatibleStartupReply ('{"startup":{"enabled":false,"mode":"disabled","autoRecovery":false},"supervision":{"state":"notRunning"}}' | ConvertFrom-Json)
Require-Refusal {
    Assert-CompatibleStartupReply ('{"startup":{"enabled":"true","mode":"startup-folder","autoRecovery":true},"supervision":{"state":"protected"}}' | ConvertFrom-Json)
} 'Repair accepted an untyped startup setting.'
Require-Refusal {
    Assert-CompatibleStartupReply ('{"startup":{"enabled":true,"mode":"startup-folder","autoRecovery":true},"supervision":{"state":"foreign"}}' | ConvertFrom-Json)
} 'Repair accepted an unknown supervisor state.'

. (Join-Path $setup 'desktop.ps1')

function Test-BridgeStartMenuShortcuts {
    $root = Join-Path ([IO.Path]::GetTempPath()) ('CodexMobileShortcutTests-' + [guid]::NewGuid().ToString('N'))
    $install = Join-Path $root 'Windows Install'
    $app = Join-Path $install 'app'
    $launcher = Join-Path $install 'shared-launcher'
    $helper = Join-Path $root 'OpenBridge'
    $programs = Join-Path $root 'Programs'
    $desktop = Join-Path $root 'Desktop'
    $startup = Join-Path $root 'Startup'
    $bridge = Join-Path $app 'CodexMobileBridge.exe'
    $settings = Join-Path $install 'bridge.settings.json'
    $shared = Join-Path $launcher 'SharedDesktopLauncher.exe'
    $oldHelper = Join-Path $helper 'OpenBridge.exe'
    $unrelated = Join-Path $root 'Other.exe'
    $menu = Join-Path $programs 'Codex Mobile Bridge.lnk'
    $fallback = Join-Path $programs 'Codex Mobile Bridge (Setup).lnk'
    $desktopShared = Join-Path $desktop 'Codex Desktop - Shared App Server.lnk'
    $startupShared = Join-Path $startup 'Codex Desktop - Shared App Server.lnk'
    $desktopBridge = Join-Path $desktop 'Codex Mobile Bridge.lnk'
    $pair = Join-Path $desktop 'Pair Codex Mobile.lnk'
    $supervisor = Join-Path $startup 'CodexMobileBridge-scope.lnk'
    $launchArgs = '--open --show --settings "{0}"' -f $settings
    $options = @{ InstallDirectory = $install; ProgramsFolder = $programs; DesktopFolder = $desktop }
    $shell = New-Object -ComObject WScript.Shell
    function Write-FixtureShortcut([string]$Path, [string]$Target, [string]$Directory, [string]$Arguments) {
        $link = $shell.CreateShortcut($Path)
        try {
            $link.TargetPath = $Target
            $link.WorkingDirectory = $Directory
            $link.Arguments = $Arguments
            $link.Save()
        }
        finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($link) }
    }
    function Assert-BridgeLaunchLink([string]$Path) {
        $link = Read-SetupShortcut $shell $Path
        if ($link.target -ine $bridge -or $link.directory -ine $install -or $link.arguments -cne $launchArgs) {
            throw 'The Start Menu shortcut did not launch the current Bridge profile.'
        }
    }
    try {
        foreach ($directory in $app, $launcher, $helper, $desktop, $startup) {
            [void][IO.Directory]::CreateDirectory($directory)
        }
        foreach ($file in $bridge, $settings, $shared, $oldHelper, $unrelated) {
            [IO.File]::WriteAllText($file, 'Shortcut fixture')
        }

        Install-BridgeStartMenuShortcut @options -CheckOnly
        if ([IO.Directory]::Exists($programs)) { throw 'Preflight changed the Start Menu.' }
        Install-BridgeStartMenuShortcut @options
        Assert-BridgeLaunchLink $menu
        if ([IO.File]::Exists($desktopShared) -or [IO.File]::Exists($startupShared)) { throw 'Fresh Setup created a shared Desktop shortcut.' }
        $initialHash = (Get-FileHash -LiteralPath $menu).Hash
        Install-BridgeStartMenuShortcut @options
        if ((Get-FileHash -LiteralPath $menu).Hash -cne $initialHash) { throw 'Repair rewrote a current shortcut.' }

        Write-FixtureShortcut $menu $oldHelper $helper ''
        Write-FixtureShortcut $desktopBridge $oldHelper $helper ''
        Write-FixtureShortcut $desktopShared $shared $launcher ''
        Write-FixtureShortcut $startupShared $shared $launcher '--logon'
        $startupSharedHash = (Get-FileHash -LiteralPath $startupShared).Hash
        Write-FixtureShortcut $pair $bridge $install ('--add-phone --settings "{0}"' -f $settings)
        Write-FixtureShortcut $supervisor $bridge $install ('--supervise --settings "{0}"' -f $settings)
        $otherShortcuts = @{}
        foreach ($path in $desktopBridge, $pair, $supervisor) {
            $otherShortcuts[$path] = (Get-FileHash -LiteralPath $path).Hash
        }
        Install-BridgeStartMenuShortcut @options -CheckOnly
        if (-not [IO.File]::Exists($desktopShared) -or -not [IO.File]::Exists($startupShared) -or
            (Read-SetupShortcut $shell $menu).target -ine $oldHelper) { throw 'Preflight migrated a shortcut.' }
        Install-BridgeStartMenuShortcut @options
        Assert-BridgeLaunchLink $menu
        if ([IO.File]::Exists($desktopShared)) { throw 'Setup retained the old shared Desktop icon.' }
        if (-not [IO.File]::Exists($startupShared) -or (Get-FileHash -LiteralPath $startupShared).Hash -cne $startupSharedHash) {
            throw 'Setup changed the shared Desktop startup shortcut.'
        }
        if (-not [IO.File]::Exists($oldHelper)) { throw 'Setup removed the legacy helper binary.' }
        foreach ($path in $otherShortcuts.Keys) {
            if ((Get-FileHash -LiteralPath $path).Hash -cne $otherShortcuts[$path]) { throw "Setup changed an unrelated shortcut at $path." }
        }

        Write-FixtureShortcut $menu $bridge $app ('--show --settings "{0}"' -f $settings)
        Install-BridgeStartMenuShortcut @options
        Assert-BridgeLaunchLink $menu

        Write-FixtureShortcut $menu $unrelated $root ''
        Write-FixtureShortcut $desktopShared $unrelated $root ''
        Write-FixtureShortcut $startupShared $shared $launcher '--manual'
        foreach ($path in $menu, $desktopShared, $startupShared) {
            $otherShortcuts[$path] = (Get-FileHash -LiteralPath $path).Hash
        }
        Install-BridgeStartMenuShortcut @options
        Assert-BridgeLaunchLink $fallback
        foreach ($path in $otherShortcuts.Keys) {
            if ((Get-FileHash -LiteralPath $path).Hash -cne $otherShortcuts[$path]) { throw "Setup changed an unrelated shortcut at $path." }
        }
        [IO.File]::Delete($menu)
        Install-BridgeStartMenuShortcut @options
        Assert-BridgeLaunchLink $fallback
        if ([IO.File]::Exists($menu)) { throw 'Repair duplicated the Setup shortcut.' }
    }
    finally {
        [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell)
        foreach ($path in $menu, $fallback, $desktopShared, $startupShared, $desktopBridge, $pair, $supervisor,
            $bridge, $settings, $shared, $oldHelper, $unrelated) { [IO.File]::Delete($path) }
        foreach ($directory in $programs, $startup, $desktop, $app, $launcher, $install, $helper, $root) {
            if ([IO.Directory]::Exists($directory)) { [IO.Directory]::Delete($directory) }
        }
    }
}

Test-BridgeStartMenuShortcuts

function Get-AppxPackage { param($Name, $ErrorAction) }
Require-Refusal { Get-SharedDesktopRegistration } 'Setup accepted uninstalled Codex Desktop.'

function Test-DesktopVersionQualification {
    $applicationDirectory = Join-Path ([IO.Path]::GetTempPath()) ('CodexMobileDesktopTest-' + [guid]::NewGuid().ToString('N'))
    $executableDirectory = Join-Path $applicationDirectory 'app'
    $executable = Join-Path $executableDirectory 'ChatGPT.exe'
    $manifestExecutable = 'app/ChatGPT.exe'
    function Get-AppxPackage {
        param($Name, $ErrorAction)
        return @{ PackageFamilyName = 'OpenAI.Codex_2p2nqsd0c76g0'; PackageFullName = 'DesktopFixture'
            Version = [Version]$version; InstallLocation = $applicationDirectory }
    }
    function Get-AppxPackageManifest {
        param($Package, $ErrorAction)
        return [xml]"<Package><Applications><Application Id='App' Executable='$manifestExecutable'><Extensions><Extension Category='windows.startupTask'><StartupTask TaskId='App' Enabled='true' /></Extension></Extensions></Application></Applications></Package>"
    }
    function Get-ItemProperty {
        throw 'Setup should not inspect the stock Desktop startup preference.'
    }
    try {
        [void][IO.Directory]::CreateDirectory($executableDirectory)
        [IO.File]::WriteAllText($executable, 'Desktop fixture')
        $nativePin = @{ version = '0.173.0'; sha256 = (Get-FileHash -LiteralPath $executable).Hash.ToLowerInvariant() }
        $testedVersion = '26.1209.5187.0'
        foreach ($version in $testedVersion, '26.1210.1.0', '26.1123.13983.0') {
            $result = @(Get-SharedDesktopQualification -DescriptorPath $json -NativeExecutable $executable -NativePin $nativePin 3>&1)
            if ($result.Count -ne 1 -or $result[0] -is [Management.Automation.WarningRecord]) {
                throw "Setup reported a warning while qualifying Desktop $version."
            }
            $qualification = $result[0]
            if ($qualification.desktopVersion -cne $testedVersion -or $qualification.desktopExecutable -ne $executable) {
                throw 'Setup did not preserve the tested Desktop baseline and registered executable.'
            }
        }
        $manifestExecutable = 'app/other.exe'
        Require-Refusal { Get-SharedDesktopRegistration 3>$null } 'Setup accepted an unexpected Desktop manifest executable.'
    }
    finally {
        [IO.File]::Delete($executable)
        [IO.Directory]::Delete($executableDirectory)
        [IO.Directory]::Delete($applicationDirectory)
    }
}
Test-DesktopVersionQualification

function Get-SharedDesktopRegistration {
    @{ testedDesktopVersion = '26.1120.6357.0'; desktopExecutable = 'test.exe' }
}
Require-Refusal {
    Get-SharedDesktopQualification -DescriptorPath $json -NativeExecutable (Join-Path $folder 'missing.exe')
} 'Setup accepted an uninstalled managed App Server.'
Require-Refusal {
    Get-SharedDesktopQualification -DescriptorPath $json -NativeExecutable (Join-Path $PSHOME 'powershell.exe')
} 'Setup accepted a managed App Server with an unqualified fingerprint.'
Write-Host 'Windows Setup checks passed.'
