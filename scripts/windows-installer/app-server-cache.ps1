function Resolve-PreparedAppServerDirectory([string]$Path) {
    if ($Path -notmatch '^[A-Za-z]:\\') { throw 'The App Server preparation directory must be an absolute local path.' }
    $directory = [IO.Path]::GetFullPath($Path)
    $verified = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'CodexMobile\Updates\verified'
    $entry = Split-Path -Parent $directory
    if ((Split-Path -Leaf $directory) -cne 'AppServer' -or
        (Split-Path -Leaf $entry) -cnotmatch '\A[a-f0-9]{64}\z' -or
        (Split-Path -Parent $entry) -ine $verified) {
        throw 'Use the App Server preparation directory beside the verified Bridge Setup.'
    }
    Assert-SafePath $directory
    return $directory
}

function Get-PreparedAppServerFiles([string]$Directory) {
    Assert-SafePath $Directory
    $pending = [Collections.Generic.Stack[string]]::new()
    $pending.Push($Directory)
    $count = 0
    $bytes = 0L
    while ($pending.Count -gt 0) {
        $folder = $pending.Pop()
        Assert-SafePath $folder
        foreach ($entry in Get-ChildItem -LiteralPath $folder -Force) {
            $count++
            if ($count -gt 2048 -or ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw 'The prepared App Server contains linked entries or too many files.'
            }
            if ($entry.PSIsContainer) { $pending.Push($entry.FullName); continue }
            $bytes += $entry.Length
            if ($bytes -gt 2GB) { throw 'The prepared App Server exceeds the local cache size limit.' }
            $entry
        }
    }
}

function Get-PreparedAppServerInventory([string]$Directory, $Pin) {
    $files = @(Get-PreparedAppServerFiles $Directory)
    $relative = $files | ForEach-Object { $_.FullName.Substring($Directory.Length + 1) }
    $required = @('codex-package.json', 'bin\codex.exe', 'bin\codex-code-mode-host.exe', 'codex-path\rg.exe',
        'codex-resources\codex-command-runner.exe', 'codex-resources\codex-windows-sandbox-setup.exe')
    foreach ($name in $required) {
        if ($relative -cnotcontains $name) { throw 'The prepared App Server package is incomplete.' }
    }
    $metadata = Join-Path $Directory 'codex-package.json'
    Assert-SafeFile $metadata
    if ((Get-Item -LiteralPath $metadata).Length -gt 64KB) { throw 'The App Server package metadata is too large.' }
    if ([regex]::IsMatch([IO.File]::ReadAllText($metadata), '"execServer"\s*:') -and
        $relative -cnotcontains 'bin\codex-exec-server.exe') {
        throw 'The prepared App Server package is missing its execution server.'
    }
    $binary = Join-Path $Directory 'bin\codex.exe'
    Assert-SafePath (Split-Path -Parent $binary)
    if ((Get-UpdateHash $binary) -ine $Pin.sha256) { throw 'The prepared App Server does not match the pinned executable.' }
    $entries = $files | ForEach-Object {
        Assert-SafePath $_.DirectoryName
        "$(Get-UpdateHash $_.FullName) $($_.FullName.Substring($Directory.Length + 1))"
    }
    return Get-UpdateTextDigest (($entries | Sort-Object -CaseSensitive) -join "`n")
}

function Read-PreparedAppServer([string]$Directory, $Pin) {
    if (-not (Test-Path -LiteralPath $Directory)) { return $null }
    try {
        Assert-SafePath $Directory
        $receipt = Read-UpdateJson (Join-Path $Directory 'prepared.json') 4096
        if ($receipt.schema -ne 1 -or $receipt.version -cne $Pin.version -or $receipt.sha256 -cne $Pin.sha256 -or
            $receipt.inventory -cnotmatch '\A[A-F0-9]{64}\z') { return $null }
        $installer = Join-Path $Directory 'openai-install.ps1'
        $release = Join-Path $Directory 'release'
        Assert-QualifiedAppServerInstaller $installer
        if ((Get-PreparedAppServerInventory $release $Pin) -cne $receipt.inventory) { return $null }
        return @{ installer = $installer; release = $release; inventory = $receipt.inventory }
    }
    catch { return $null }
}

function Remove-PreparedAppServerTree([string]$Path, [string]$Parent, [string]$Name) {
    $full = [IO.Path]::GetFullPath($Path)
    if ((Split-Path -Parent $full) -ine $Parent -or (Split-Path -Leaf $full) -cne $Name) {
        throw 'The App Server preparation cleanup path is outside its cache entry.'
    }
    if (-not (Test-Path -LiteralPath $Path)) { return }
    Assert-SafePath $Path
    if ($Name -cmatch '\AAppServer\.preparing-[a-f0-9]{32}\z') {
        $installLock = Join-Path $Path 'home\packages\app-server-daemon\install.lock'
        if (Test-Path -LiteralPath $installLock) {
            Assert-SafePath (Split-Path -Parent $installLock)
            Assert-SafeFile $installLock
            # A timed-out vendor subprocess may still own the isolated home.
            [IO.File]::Open($installLock, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None).Dispose()
        }
        $selection = Join-Path $Path 'home\packages\app-server-daemon\.migration-current'
        $junction = Get-Item -LiteralPath $selection -Force -ErrorAction SilentlyContinue
        if ($junction) {
            Assert-SafePath (Split-Path -Parent $selection)
            if ($junction.LinkType -cne 'Junction') { throw 'The temporary App Server selection is not an installer junction.' }
            [IO.Directory]::Delete($selection, $false)
        }
    }
    $null = @(Get-PreparedAppServerFiles $Path)
    [IO.Directory]::Delete($Path, $true)
}

function Prepare-SetupAppServer([string]$Directory, $Pin, [Threading.EventWaitHandle]$CancelEvent) {
    Assert-AppServerPreparationActive $CancelEvent
    if ([Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne 'X64') {
        throw 'This Setup qualifies the Windows x64 App Server.'
    }
    $parent = Split-Path -Parent $Directory
    $lockPath = Join-Path $parent 'AppServer.prepare.lock'
    if (Test-Path -LiteralPath $lockPath) { Assert-SafeFile $lockPath }
    $lock = [IO.File]::Open($lockPath, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::Write, [IO.FileShare]::None)
    try {
        if (Read-PreparedAppServer $Directory $Pin) {
            Write-Host "App Server $($Pin.version) is prepared."
            return
        }
        Assert-AppServerPreparationActive $CancelEvent
        $scratchName = 'AppServer.preparing-' + [guid]::NewGuid().ToString('N')
        $scratch = Join-Path $parent $scratchName
        $isolatedHome = Join-Path $scratch 'home'
        $output = Join-Path $scratch 'result'
        [void][IO.Directory]::CreateDirectory($isolatedHome)
        [void][IO.Directory]::CreateDirectory($output)
        $cleanup = $true
        try {
            $installer = Join-Path $output 'openai-install.ps1'
            Save-QualifiedAppServerInstaller $installer
            Assert-AppServerPreparationActive $CancelEvent
            Invoke-QualifiedAppServerInstall $installer $isolatedHome $Pin.version -PrepareOnly -CancelEvent $CancelEvent
            $installed = Join-Path $isolatedHome "packages\app-server-daemon\releases\$($Pin.version)-x86_64-pc-windows-msvc"
            $inventory = Get-PreparedAppServerInventory $installed $Pin
            Assert-AppServerPreparationActive $CancelEvent
            [IO.Directory]::Move($installed, (Join-Path $output 'release'))
            Write-NewJson (Join-Path $output 'prepared.json') @{
                schema = 1; version = $Pin.version; sha256 = $Pin.sha256; inventory = $inventory
            }
            Remove-PreparedAppServerTree $Directory $parent 'AppServer'
            [IO.Directory]::Move($output, $Directory)
            Write-Host "App Server $($Pin.version) is prepared."
        }
        catch {
            if ($_.Exception.Data['processPending']) { $cleanup = $false }
            throw
        }
        finally {
            if ($cleanup) { Remove-PreparedAppServerTree $scratch $parent $scratchName }
        }
    }
    finally { $lock.Dispose() }
}

function Import-PreparedAppServer($Prepared, [string]$CodexProfileDirectory, $Pin) {
    $packageRoot = Join-Path $CodexProfileDirectory 'packages\app-server-daemon'
    $releaseRoot = Join-Path $packageRoot 'releases'
    $release = Join-Path $releaseRoot "$($Pin.version)-x86_64-pc-windows-msvc"
    $lockPath = Join-Path $packageRoot 'install.lock'
    Assert-SafePath $releaseRoot
    [void][IO.Directory]::CreateDirectory($releaseRoot)
    if (Test-Path -LiteralPath $lockPath) { Assert-SafeFile $lockPath }
    # This is the same lock used by the pinned vendor installer and updater.
    $lock = [IO.File]::Open($lockPath, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    try {
        if (Test-Path -LiteralPath $release) { return }
        $name = '.bridge-app-server-'+[guid]::NewGuid().ToString('N')
        $stage = Join-Path $releaseRoot $name
        [void][IO.Directory]::CreateDirectory($stage)
        try {
            foreach ($file in Get-PreparedAppServerFiles $Prepared.release) {
                Assert-SafePath $file.DirectoryName
                Assert-SafeFile $file.FullName
                $relative = $file.FullName.Substring($Prepared.release.Length + 1)
                $destination = Join-Path $stage $relative
                [void][IO.Directory]::CreateDirectory((Split-Path -Parent $destination))
                [IO.File]::Copy($file.FullName, $destination)
            }
            if ((Get-PreparedAppServerInventory $stage $Pin) -cne $Prepared.inventory) {
                throw 'App Server cache bytes changed during staging.'
            }
            [IO.Directory]::Move($stage, $release)
            Write-Host "Using the prepared App Server $($Pin.version) package."
        }
        finally { Remove-PreparedAppServerTree $stage $releaseRoot $name }
    }
    finally { $lock.Dispose() }
}

function Prepare-AppServerUpdateInputs([string]$Directory, [string]$Installer, [string]$CodexProfileDirectory, $Pin) {
    if ($Directory) {
        $prepared = Read-PreparedAppServer $Directory $Pin
        if ($prepared) {
            try {
                Import-PreparedAppServer $prepared $CodexProfileDirectory $Pin
                [IO.File]::Copy($prepared.installer, $Installer)
                Assert-QualifiedAppServerInstaller $Installer
                return
            }
            catch {
                if ([IO.File]::Exists($Installer)) { [IO.File]::Delete($Installer) }
                Write-Warning 'The prepared App Server package could not be staged. Setup will use the normal installer.'
            }
        }
    }
    Save-QualifiedAppServerInstaller $Installer
}
