# Install Codex Mobile with an agent

You can ask a coding agent working on the target computer to install Codex
Mobile and help connect Android. Give it this guide, the installer and its
matching `.sha256` file. The Windows links below provide both files. Use the
Codex profile owned by the account that will run the server.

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

## Before installing

Identify the target OS and architecture, signed-in Codex user, existing
installation and active work. Verify the selected installer against the
checksum for that exact release or owner-provided preview. Check runtime
prerequisites and use the fresh install or update flow for the target OS.
Keep the current server state and the owner's HTTPS and startup settings
through a routine update.

### If you have a repository checkout

For a release installation, start with the installer, its checksum and this
guide. Use the checkout for the following checks when it is already available
or the owner asks for a build from source.

- Confirm the repository and checkout with `git remote -v`,
  `git status --short --branch` and `git rev-parse HEAD`. Resolve the selected
  release tag to its commit or use the preview's recorded source. Read the
  instructions from that revision and check the publisher, release and asset
  checksum against the installer you have.
- For Windows, read `docs/windows-installer.md` for prerequisites and command
  dispatch. Use `config/app-server-compatibility.json` for the tested managed
  App Server pin and `compatibility/windows-shared.json` for the tested shared
  Desktop combinations. Compare them with the versions observed on the target
  computer. For an update, read the Windows Setup procedure in
  `docs/pc-server-lifecycle.md` and check who owns any active work.
- For macOS, read `docs/macos-server.md` and `openspec/specs/macos-server/spec.md`.
  Compare the installed receipt `dev.codex.mobile.server` and the installed
  `build.json` with the selected preview. That manifest records the build
  version, source commit, target architecture and required frameworks.
- For a build from source, follow `AGENTS.md` and `docs/test-validation.md`.
  Run `node scripts/mobile.mjs validation plan --summary --base <baseline-commit>` with
  the confirmed baseline. Review the selected checks and verify the resulting
  installer and checksum before handing them over or installing them.

## Windows x64

The example below uses stable release **Codex Mobile Setup 0.11.162**.
Setup is unsigned. For another version, download its matching release assets
and use its setup instructions.
[Setup EXE](https://github.com/kostazol/codex-mobile/releases/download/v0.11.162/CodexMobileSetup.exe) ·
[SHA-256 file](https://github.com/kostazol/codex-mobile/releases/download/v0.11.162/CodexMobileSetup.exe.sha256) ·
[Release manifest](https://github.com/kostazol/codex-mobile/releases/download/v0.11.162/bridge-release.json)

The SHA-256 for Setup 0.11.162 is
`7b4ac1f74f9859c77302a17fe40cbed789f3b29be91d534e40d4ee059be22cbc`.
In the download directory, verify the SHA-256 in standard-user PowerShell.

```powershell
$setup = (Resolve-Path .\CodexMobileSetup.exe).Path
$checksum = (Get-Content -LiteralPath .\CodexMobileSetup.exe.sha256 -Raw).Trim()
$match = [regex]::Match($checksum, '\A([a-fA-F0-9]{64})[ \t]+CodexMobileSetup\.exe\z')
if (-not $match.Success) { throw 'Invalid Windows Setup SHA-256 file.' }
$expected = $match.Groups[1].Value
if ((Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash -ine $expected) {
    throw 'Windows Setup SHA-256 mismatch.'
}
```

Check for **.NET Desktop Runtime 10 x64** and **ASP.NET Core Runtime 10 x64**.
Install any missing prerequisites, then validate the verified package in the
same PowerShell session. [Windows prerequisites](https://github.com/kostazol/codex-mobile/blob/v0.11.162/docs/windows-installer.md#install-prerequisites-separately)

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
restart. [Windows setup](https://github.com/kostazol/codex-mobile/blob/v0.11.162/docs/windows-installer.md) ·
[Update and recovery](https://github.com/kostazol/codex-mobile/blob/v0.11.162/docs/pc-server-lifecycle.md#windows-setup-update)

For a standard installation, read status through the installed Bridge CLI
and its recorded settings. Use the status result for local diagnostics and
report the outcome without copying the launch descriptor or settings file.

```powershell
$installRoot = Join-Path $env:LOCALAPPDATA 'CodexMobile\Windows'
$launch = Get-Content -LiteralPath (Join-Path $installRoot 'launch.json') -Raw | ConvertFrom-Json
& $launch.cli --settings $launch.settings status
if ($LASTEXITCODE -ne 0) { throw 'Installed Bridge status check failed.' }
Get-Content -LiteralPath (Join-Path $installRoot 'app\bridge-release.version')
```

Check the shared Desktop connection if requested. Use **Phones → Add** in
Bridge to open the local enrollment UI for a new pairing.
[Windows HTTPS setup](https://github.com/kostazol/codex-mobile/blob/v0.11.162/docs/windows-installer.md#https-for-the-phone) ·
[Shared Desktop acceptance checks](https://github.com/kostazol/codex-mobile/blob/v0.11.162/docs/desktop-compatibility.md#ordered-acceptance-after-a-relevant-update)

## macOS Apple silicon

After installing the package, open **Applications → Codex Mobile** and
click **Start**. Follow the [Mac window guide](macos-server.md)
for portable installs, prerequisites and the Finder fallback. Keep the
terminal commands below for older packages and command-line operation.

Use **Codex Mobile Server 0.11.162** on a native Arm64
terminal on macOS 15 or later. This is a local installer preview without
Apple Developer ID signing or notarization. Confirm the attached checksum
matches in the download directory. `pkgutil --check-signature` reports the
expected unsigned status for this specific preview. Report any installer
policy refusal to the owner and leave the Mac's policy in place.
[Apple installer signing checks](https://developer.apple.com/documentation/security/resolving-common-notarization-issues)

[Installer](https://github.com/kostazol/codex-mobile/releases/download/v0.11.162/codex-mobile-server-0.11.162-macos-arm64.pkg) ·
[Installer checksum](https://github.com/kostazol/codex-mobile/releases/download/v0.11.162/codex-mobile-server-0.11.162-macos-arm64.pkg.sha256) ·
[Portable archive](https://github.com/kostazol/codex-mobile/releases/download/v0.11.162/codex-mobile-server-0.11.162-macos-arm64.tar.gz) ·
[Archive checksum](https://github.com/kostazol/codex-mobile/releases/download/v0.11.162/codex-mobile-server-0.11.162-macos-arm64.tar.gz.sha256)

```bash
pkg=codex-mobile-server-0.11.162-macos-arm64.pkg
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

For this preview, expect receipt version `0.11.162`. Check
`/usr/local/libexec/codex-mobile/build.json` for the installed build identity.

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

The current stable Android release is **0.11.155** (versionCode 163).
[Android APK](https://github.com/kostazol/codex-mobile/releases/download/v0.11.155/codex-mobile-0.11.155.apk) ·
[SHA-256 file](https://github.com/kostazol/codex-mobile/releases/download/v0.11.155/codex-mobile-0.11.155.apk.sha256).
Verify the APK against its matching SHA-256 file before installing. Android
requires user confirmation when installing a signed update over an existing
app. Update Windows computers to Bridge 0.11.162 and Apple silicon computers
to server 0.11.162. Open **Status and limits**. Shared Windows profiles
using Codex LB show any key limits and available pool quota there.
Look under **Model and speed** for the current or last reply and the
speed selected for the next reply. **Last known for this model** is a hint.
Missing values appear as **No data**. In a shared Windows Desktop chat, use
the model menu to choose **Speed**. Selecting a speed leaves the current
reply and draft intact. System downloads of private chat attachments require
Android 10 or newer.

From the phone's network, verify trusted HTTPS to the target computer.
`GET /healthz` should return 200. Unauthenticated `GET /v1/session` should
return 401. `GET /internal/readiness` should return 403 or 404 through the
proxy. Keep the internal listener private.

For a new connection, install the phone app before issuing the five-minute
invitation. With the new UI, open **Settings → Computers → Add computer** or
use the initial pairing page. Open **Phones → Add** on Windows. On Windows or
Mac, check the address and choose **Create QR code**. Scan it on the phone
and confirm the HTTPS address. On Windows, **Connect without a camera**
below the QR code reveals the link and manual code. For Android 0.11.134
or without camera access, paste the link or use **Manually** to enter the
address and code. For an update, open the
existing saved connection. Open its chat list and one chat, then confirm
the previously saved Windows or Mac connection is still present. Report
hostname, version and check outcomes without including secrets or chat
contents.
