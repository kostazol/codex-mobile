$ErrorActionPreference = 'Stop'
$setup = Split-Path -Parent $PSScriptRoot
. (Join-Path $setup 'install.ps1')
. (Join-Path $setup 'desktop.ps1')
. (Join-Path $setup 'update.ps1')

function Require($Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
}

$temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$area = Join-Path $temp ('CodexMobileAppServerCacheTest-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($area)
$directory = Join-Path $area 'AppServer'
$releaseName = '0.175.0-x86_64-pc-windows-msvc'
$required = @('codex-package.json', 'bin\codex.exe', 'bin\codex-code-mode-host.exe', 'bin\codex-exec-server.exe', 'codex-path\rg.exe',
    'codex-resources\codex-command-runner.exe', 'codex-resources\codex-windows-sandbox-setup.exe')
$script:downloads = 0
$script:vendorRuns = 0
$script:cancelVendor = $false
function Save-QualifiedAppServerInstaller([string]$File) {
    $script:downloads++
    [IO.File]::WriteAllText($File, 'pinned vendor fixture')
}
function Assert-QualifiedAppServerInstaller([string]$File) {
    Assert-SafeFile $File
    Require ([IO.File]::ReadAllText($File) -ceq 'pinned vendor fixture') 'The official installer fixture changed.'
}
function Invoke-QualifiedAppServerInstall([string]$Script, [string]$CodexProfileDirectory, [string]$Version, [switch]$PrepareOnly, [Threading.EventWaitHandle]$CancelEvent) {
    $scratch = Split-Path -Parent $CodexProfileDirectory
    Require ($PrepareOnly -and $Version -ceq '0.175.0' -and
        (Split-Path -Parent $scratch) -ieq $area -and (Split-Path -Leaf $scratch) -cmatch '^AppServer\.preparing-[a-f0-9]{32}$' -and
        $CodexProfileDirectory -ieq (Join-Path $scratch 'home')) 'Preparation targeted a live profile.'
    $script:vendorRuns++
    $package = Join-Path $CodexProfileDirectory 'packages\app-server-daemon'
    $release = Join-Path $package "releases\$releaseName"
    foreach ($name in $required) {
        $file = Join-Path $release $name
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $file))
        [IO.File]::WriteAllText($file, "release file $name")
    }
    [IO.File]::WriteAllText((Join-Path $release 'codex-package.json'), '{"execServer":"bin/codex-exec-server.exe"}')
    [void](New-Item -ItemType Junction -Path (Join-Path $package '.migration-current') -Target $release)
    [IO.File]::WriteAllText((Join-Path $package 'install.lock'), '')
    if ($script:cancelVendor) {
        [void]$CancelEvent.Set()
        $failure = [OperationCanceledException]::new('Fixture canceled during preparation.')
        $failure.Data['processPending'] = $true
        throw $failure
    }
}
try {
    $probe = Join-Path $area 'vendor-env-fixture.ps1'
    [IO.File]::WriteAllText($probe, @'
[pscustomobject]@{
    home = $env:CODEX_HOME
    daemon = $env:CODEX_INSTALL_DAEMON_ONLY
    deferred = $env:CODEX_INSTALL_DEFER_SELECTION
    temp = $env:TEMP
    installDirectory = $env:CODEX_INSTALL_DIR
} | ConvertTo-Json -Compress
'@)
    $environmentHome = Join-Path $area 'environment-home'
    $powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $command = '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{0}"' -f $probe
    $beforePath = [Environment]::GetEnvironmentVariable('Path', 'User')
    $result = Invoke-ManagedAppServerCommand $powershell $environmentHome $command 20 -Installer -PrepareOnly
    $environment = $result.stdout | ConvertFrom-Json
    Require ($result.code -eq 0 -and $environment.home -ceq $environmentHome -and $environment.daemon -ceq '1' -and
        $environment.deferred -ceq '1' -and $environment.temp -ceq (Join-Path $environmentHome 'temp') -and
        -not $environment.installDirectory) 'The real child environment did not isolate daemon-only preparation.'
    Require ([Environment]::GetEnvironmentVariable('Path', 'User') -ceq $beforePath) 'Preparation altered persistent User PATH.'

    $cancelName = 'Local\CodexMobile.AppServerPrepare.' + [guid]::NewGuid().ToString('N')
    $signal = [Threading.EventWaitHandle]::new($true, [Threading.EventResetMode]::ManualReset, $cancelName)
    $listener = [Threading.EventWaitHandle]::OpenExisting($cancelName, [Security.AccessControl.EventWaitHandleRights]::Synchronize)
    try {
        $skippedHome = Join-Path $area 'pre-canceled-home'
        try {
            $null = Invoke-ManagedAppServerCommand $powershell $skippedHome $command 20 -Installer -PrepareOnly -CancelEvent $listener
            throw 'Preparation ignored cancellation before the process launch.'
        }
        catch [OperationCanceledException] {
            Require (-not (Test-Path -LiteralPath $skippedHome)) 'A canceled preparation started creating its home.'
        }
        [void]$signal.Reset()
        $cancelProbe = Join-Path $area 'vendor-cancel-fixture.ps1'
        [IO.File]::WriteAllText($cancelProbe, @'
param([string]$Name)
$signal = [Threading.EventWaitHandle]::OpenExisting($Name)
try { [void]$signal.Set(); Start-Sleep -Seconds 30 }
finally { $signal.Dispose() }
'@)
        $cancelCommand = '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{0}" "{1}"' -f $cancelProbe, $cancelName
        try {
            $null = Invoke-ManagedAppServerCommand $powershell $environmentHome $cancelCommand 5 -Installer -PrepareOnly -CancelEvent $listener
            throw 'Preparation ignored cancellation after launching its subprocess.'
        }
        catch [OperationCanceledException] {
            Require $_.Exception.Data['processPending'] 'Cancellation lost track of the possibly unfinished private scratch.'
        }
    }
    finally { $listener.Dispose(); $signal.Dispose() }

    $testBinary = Join-Path $area 'expected-binary'
    [IO.File]::WriteAllText($testBinary, 'release file bin\codex.exe')
    $pin = @{ version = '0.175.0'; sha256 = (Get-UpdateHash $testBinary).ToLowerInvariant() }

    Prepare-SetupAppServer $directory $pin
    Require ($script:vendorRuns -eq 1 -and $script:downloads -eq 1) 'The cache did not prepare exactly one official package.'
    Require (Read-PreparedAppServer $directory $pin) 'The first preparation did not produce a valid cache.'
    Require (-not (Get-ChildItem -LiteralPath $area -Directory -Filter 'AppServer.preparing-*')) 'Preparation left its private home behind.'
    Prepare-SetupAppServer $directory $pin
    Require ($script:vendorRuns -eq 1 -and $script:downloads -eq 1) 'Valid prepared bytes re-entered the download path.'

    $targetProfile = Join-Path $area 'confirmed-profile'
    $targetInstaller = Join-Path $area 'confirmed-installer.ps1'
    Prepare-AppServerUpdateInputs $directory $targetInstaller $targetProfile $pin
    Require ($script:downloads -eq 1) 'Setup re-downloaded the cached vendor installer.'
    Assert-QualifiedAppServerInstaller $targetInstaller
    $targetPackage = Join-Path $targetProfile 'packages\app-server-daemon'
    $targetRelease = Join-Path $targetPackage "releases\$releaseName"
    $cacheInventory = (Read-PreparedAppServer $directory $pin).inventory
    Require ((Get-PreparedAppServerInventory $targetRelease $pin) -ceq $cacheInventory) 'Confirmed staging changed the prepared release bytes.'
    Require (-not (Test-Path -LiteralPath (Join-Path $targetPackage 'current'))) 'Caching changed the selected App Server.'

    $neighbor = Join-Path $targetRelease 'leave-existing.txt'
    [IO.File]::WriteAllText($neighbor, 'previously installed')
    Import-PreparedAppServer (Read-PreparedAppServer $directory $pin) $targetProfile $pin
    Require (([IO.File]::ReadAllText($neighbor)) -ceq 'previously installed') 'Confirmed staging replaced an existing release.'

    $changed = Join-Path $directory 'release\bin\codex-code-mode-host.exe'
    [IO.File]::AppendAllText($changed, 'damaged')
    Require (-not (Read-PreparedAppServer $directory $pin)) 'Setup accepted corrupted native helper bytes.'
    $fallbackInstaller = Join-Path $area 'fallback-installer.ps1'
    $fallbackProfile = Join-Path $area 'fallback-profile'
    Prepare-AppServerUpdateInputs $directory $fallbackInstaller $fallbackProfile $pin
    Require ($script:downloads -eq 2) 'Corrupt cache did not fall back to the explicit update download.'
    Require (-not (Test-Path -LiteralPath $fallbackProfile)) 'Corrupt cache wrote to the target profile.'
    Assert-QualifiedAppServerInstaller $fallbackInstaller

    $cancel = [Threading.EventWaitHandle]::new($false, [Threading.EventResetMode]::ManualReset)
    try {
        $script:cancelVendor = $true
        try {
            Prepare-SetupAppServer $directory $pin $cancel
            throw 'The canceled attempt was published.'
        }
        catch [OperationCanceledException] { }
    }
    finally { $cancel.Dispose(); $script:cancelVendor = $false }
    $abandoned = @(Get-ChildItem -LiteralPath $area -Directory -Filter 'AppServer.preparing-*')
    Require ($abandoned.Count -eq 1) 'Cancellation removed private scratch that could still be active.'
    Prepare-SetupAppServer $directory $pin
    Require ($script:vendorRuns -eq 3 -and (Read-PreparedAppServer $directory $pin)) 'Preparation could not repair a damaged cache after cancellation.'
    Require (Test-Path -LiteralPath $abandoned[0].FullName) 'The next attempt interfered with the abandoned scratch.'
    Remove-PreparedAppServerTree $abandoned[0].FullName $area $abandoned[0].Name
    Write-Host 'App Server package staging, reuse, isolation and corruption recovery passed.'
}
finally {
    if ((Split-Path -Parent ([IO.Path]::GetFullPath($area))) -ieq $temp.TrimEnd('\')) {
        Assert-SafePath $area
        $null = @(Get-PreparedAppServerFiles $area)
        [IO.Directory]::Delete($area, $true)
    }
}
