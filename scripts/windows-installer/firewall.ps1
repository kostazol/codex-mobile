[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Program,
    [ValidateRange(1024, 65535)][int]$Port,
    [Parameter(Mandatory)][string]$Address,
    [Parameter(Mandatory)][string[]]$Peer
)

$ErrorActionPreference = 'Stop'
try {
    if (-not [IO.Path]::IsPathRooted($Program) -or [IO.Path]::GetFullPath($Program) -ne $Program -or
        -not $Program.EndsWith('\CodexMobile\Windows\runtime\CodexMobile.Server.exe', [StringComparison]::OrdinalIgnoreCase) -or
        -not (Test-Path -LiteralPath $Program -PathType Leaf)) {
        throw 'The installed Bridge proxy listener could not be confirmed.'
    }
    function Get-ExactAddress([string]$Value) {
        $ip = $null
        if ($Value.Contains('%') -or -not [Net.IPAddress]::TryParse($Value, [ref]$ip) -or
            [Net.IPAddress]::IsLoopback($ip) -or $ip.Equals([Net.IPAddress]::Any) -or $ip.Equals([Net.IPAddress]::IPv6Any) -or
            $ip.IsIPv4MappedToIPv6 -or $ip.IsIPv6Multicast -or
            ($ip.AddressFamily -eq [Net.Sockets.AddressFamily]::InterNetwork -and
                ($ip.GetAddressBytes()[0] -eq 0 -or $ip.GetAddressBytes()[0] -ge 224))) {
            throw 'Firewall setup accepts only concrete unicast IP addresses.'
        }
        return $ip.ToString()
    }
    $address = Get-ExactAddress $Address
    $peers = @($Peer | ForEach-Object { Get-ExactAddress $_ })
    if ($peers.Count -lt 1 -or $peers.Count -gt 16) { throw 'The HTTPS peer list is invalid.' }
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $id = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($program.ToUpperInvariant()))).Replace('-', '').Substring(0, 16) }
    finally { $sha.Dispose() }
    $name = "CodexMobileBridge-Setup-$id"
    $rule = Get-NetFirewallRule -Name $name -PolicyStore PersistentStore -ErrorAction SilentlyContinue
    if (-not $rule) {
        New-NetFirewallRule -Name $name -DisplayName 'Codex Mobile Bridge (selected HTTPS proxy)' -PolicyStore PersistentStore `
            -Program $program -Direction Inbound -Action Allow -Enabled True -Profile Any `
            -Protocol TCP -LocalAddress $address -RemoteAddress $peers -LocalPort $port -EdgeTraversalPolicy Block | Out-Null
        $rule = Get-NetFirewallRule -Name $name -PolicyStore PersistentStore
    }
    $ports = $rule | Get-NetFirewallPortFilter
    $addresses = $rule | Get-NetFirewallAddressFilter
    $application = $rule | Get-NetFirewallApplicationFilter
    $local = @($addresses.LocalAddress | ForEach-Object { Get-ExactAddress ($_ -replace '/(32|128)$', '') })
    $remote = @($addresses.RemoteAddress | ForEach-Object { Get-ExactAddress ($_ -replace '/(32|128)$', '') })
    if ($rule.Direction -ne 'Inbound' -or $rule.Action -ne 'Allow' -or $rule.Enabled -ne 'True' -or $rule.Profile -ne 'Any' -or
        $rule.EdgeTraversalPolicy -ne 'Block' -or $ports.Protocol -ne 'TCP' -or
        ($ports.LocalPort -join ',') -ne "$port" -or $application.Program -ne $program -or
        ($local -join ',') -ne $address -or (($remote | Sort-Object) -join ',') -ne (($peers | Sort-Object) -join ',')) {
        throw 'Another firewall policy uses the Setup rule name. Inspect it in Windows Firewall.'
    }
    exit 0
} catch {
    Write-Error $_.Exception.Message -ErrorAction Continue
    exit 1
}
