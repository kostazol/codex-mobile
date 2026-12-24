# Install Codex Mobile with an agent

Give an agent working on the target computer this file and the matching
installer. For the macOS preview, send the `.pkg` and its matching `.sha256`
file from the same build. The Windows Setup download includes its own checksum
file. Install and run Codex in the account that owns the desired Codex profile.

## Prompt to give the agent

> Install the supplied Codex Mobile server on this computer so I can add it
> to Android as a separate server. Use this runbook to verify the installer,
> identify the local Codex owner, check whether this is a fresh install or
> an update, and choose the matching steps. Preserve existing settings,
> pairings, uploads and active Codex work. Use my approved HTTPS hostname
> and currently authorized proxy settings. Keep credentials and enrollment
> codes in the local pairing UI or Terminal. Tell me the installed version,
> which readiness and HTTPS checks passed, and whether Android could open
> this computer's chats. If a necessary approval or prerequisite is missing,
> give me the exact blocker.

## Windows x64

Use **Codex Mobile Setup 0.11.121-preview.1**. The public EXE was read back
against its published checksum. Its Authenticode status is unsigned.
[Setup EXE](https://github.com/kostazol/codex-mobile/releases/download/v0.11.121-preview.1/CodexMobileSetup.exe) ·
[SHA-256 file](https://github.com/kostazol/codex-mobile/releases/download/v0.11.121-preview.1/CodexMobileSetup.exe.sha256)

In the download directory, verify the SHA-256 in standard-user PowerShell.

```powershell
$setup = (Resolve-Path .\CodexMobileSetup.exe).Path
$expected = 'e9a21357b89fa568ef3874bf23ec56796877f63fdf2950f535971b458519cd23'
if ((Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash -ine $expected) {
    throw 'Windows Setup SHA-256 mismatch.'
}
```

Check for **.NET Desktop Runtime 10 x64** and **ASP.NET Core Runtime 10 x64**.
Install any missing prerequisites, then validate the verified package in the
same PowerShell session. [Windows prerequisites](https://github.com/kostazol/codex-mobile/blob/v0.11.121-preview.1/docs/windows-installer.md#install-prerequisites-separately)

```powershell
$validation = Start-Process -FilePath $setup -ArgumentList '-ValidateOnly' -Wait -PassThru
if ($validation.ExitCode -ne 0) { throw 'Windows Setup validation failed.' }
```

Run Setup as the signed-in Windows user. On a fresh installation with the
managed App Server in place, either run Setup
interactively or use `-NonInteractive -Origin https://pc.example.com` with
the owner's hostname. The interactive **Install Bridge and App Server**
action can prepare a missing managed App Server. An existing installation
uses the guarded **Update Bridge** flow or `-Update -NonInteractive` for an
authorized compatible update. Use the existing installation's version and
ownership checks before updating. Keep its saved state, pairing and startup
settings. Let active Desktop work finish before any required shared-mode
restart. [Windows setup](https://github.com/kostazol/codex-mobile/blob/v0.11.121-preview.1/docs/windows-installer.md) ·
[Update and recovery](https://github.com/kostazol/codex-mobile/blob/v0.11.121-preview.1/docs/pc-server-lifecycle.md#windows-setup-update)

Read status through the installed Bridge CLI and its recorded settings.
Check the shared Desktop connection, if requested, and use **Phones → Add**
in Bridge to open the local enrollment UI for a new Android pairing.
[Bridge status CLI](https://github.com/kostazol/codex-mobile/blob/v0.11.121-preview.1/docs/windows-tray.md#cli-for-operational-checks) ·
[Windows HTTPS setup](https://github.com/kostazol/codex-mobile/blob/v0.11.121-preview.1/docs/windows-installer.md#https-for-the-phone)

## macOS Apple silicon

Use **Codex Mobile Server 0.11.121-macos-preview.2** on a native Arm64
terminal on macOS 15 or later. This is a local installer preview without
Apple Developer ID signing or notarization. Confirm the attached checksum
matches in the download directory. `pkgutil --check-signature` reports the
expected unsigned status for this specific preview. Report any installer
policy refusal to the owner and leave the Mac's policy in place.
[Apple installer signing checks](https://developer.apple.com/documentation/security/resolving-common-notarization-issues)

```bash
pkg=codex-mobile-server-0.11.121-macos-preview.2-macos-arm64.pkg
shasum -a 256 -c "$pkg.sha256"
pkgutil --check-signature "$pkg"
```

Confirm that the same Arm64 `dotnet` installation has stable 10.0 versions
of both `Microsoft.NETCore.App` and `Microsoft.AspNetCore.App`. For a
per-user installation, download the **macOS Arm64** binary archives from
both the .NET Runtime and ASP.NET Core Runtime sections. Verify their
published checksums and extract both into the same `~/.dotnet` directory.
The launcher discovers that directory automatically. [Microsoft .NET 10 downloads](https://dotnet.microsoft.com/download/dotnet/10.0)

With authorization for installation on this Mac, open the `.pkg` in
Installer or run this command from the download directory.

```bash
sudo /usr/sbin/installer -pkg "$pkg" -target /
pkgutil --pkg-info dev.codex.mobile.server
```

Run the installed launcher as the ordinary user who owns the signed-in
Codex profile. Confirm the selected daemon with `codex app-server daemon version`.
If the owner wants a separate profile, use an explicit `CODEX_HOME` and follow
the Codex daemon setup in that profile. Keep the same
state directory and port when replacing the preview. Stop only the old
Codex Mobile listener gracefully before replacing it. The default private
state is `~/Library/Application Support/Codex Mobile/server-state`.
[Codex App Server daemon](https://github.com/openai/codex/blob/rust-v0.179.0/codex-rs/app-server-daemon/README.md)

```bash
/usr/local/libexec/codex-mobile/start.sh run
# In a second terminal under the same user and with the same configuration:
/usr/local/libexec/codex-mobile/start.sh status
```

Wait for `source` and `storage` to report `ready`. Record Installer receipt
and service readiness separately. Installation, launch and Android pairing
still need verification on a Mac. Shared use with ordinary Codex Desktop
remains unverified on macOS. The launcher binds to `127.0.0.1:8790` by default.
Configure the approved HTTPS proxy to forward `/healthz` and `/v1/` unchanged,
remove any client `X-PC-Admin` header, and keep `/internal/` private. Connect
through that HTTPS origin and run
`/usr/local/libexec/codex-mobile/start.sh pair https://mac.example.com`
locally for a new connection. The installed `/usr/local/libexec/codex-mobile/README.md`
also includes a reverse proxy example.

## Read back the Android connection

From the phone's network, verify trusted HTTPS to the target computer.
`GET /healthz` should return 200. Unauthenticated `GET /v1/session` should
return 401. `GET /internal/readiness` should return 403 or 404 through the
proxy. Keep the internal listener private.

For a new connection, open **Settings → Add server** on Android and use the
link or manual code shown by the selected server. For an update, open the
existing saved connection. Open its chat list and one chat, then confirm
the previously saved Windows or Mac connection is still present. Report
hostname, version and check outcomes without including secrets or chat
contents.
