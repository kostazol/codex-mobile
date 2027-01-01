# Codex Mobile server for macOS

This preview includes a Mac window and a command-line launcher. It targets
Apple silicon Macs with macOS 15 or later. The installer and app are unsigned
and have no Apple notarization. Installation, the window, QR scanning and
native launch still need verification on a Mac. Keep the Mac's existing
security policy in place if installation or launch is refused.

The server uses an existing local Codex App Server daemon and a signed-in
Codex CLI profile. Shared operation with an ordinary Codex Desktop session
remains unverified on macOS.

## Open Codex Mobile

1. Install the two runtimes below and check the existing signed-in Codex
   profile and daemon. Install the Android APK before creating an invitation.
2. Open the `.pkg` in Installer, then open **Applications → Codex Mobile**.
   The installer adds a shortcut only if the name is free on the current
   startup volume. If the name is taken or the shortcut is missing, press
   **Shift-Command-G** in Finder, enter `/usr/local/libexec/codex-mobile`
   and open **Codex Mobile.app** there. For portable use, extract the entire
   `.tar.gz` into its own folder and open the app in that folder. Keep it
   next to `start.sh`. Drag it to the Dock for easy access.
3. Click **Start** and wait for **Mac is ready**. The window uses the
   current macOS account and the same settings as the launcher. Finder
   does not inherit custom Terminal variables. For a custom profile, run
   `"./Codex Mobile.app/Contents/MacOS/CodexMobile"` in the
   directory containing `start.sh`.
4. Configure the [phone address](#connect-android) if needed. Enter it
   and click **Create QR code**. On Android tap **Scan QR code** in Codex Mobile,
   check the address and confirm. Alternatively, click **Copy link** and
   transfer it privately to the phone. On an already paired phone use
   **Settings → Computers → Add a computer**. Check the Mac's chats load.
   Do not include the invitation in screenshots, messages to support or logs.
5. Click **Refresh** to see paired phones. To remove one, choose the phone
   by name and ID, then confirm **Revoke access**. A new invitation is
   required to reconnect it. If the result is unclear, refresh the list.

The one-use link expires within five minutes. **Hide code** removes it from
the window and clears the app's copy from the local clipboard if unchanged.
Hiding does not invalidate a link that has already been copied elsewhere.
The app renders QR codes locally using Core Image and uses the system's
JavaScript for Automation and AppKit. No extra GUI SDK is needed.

Keep the Mac awake while using the phone. Closing the window while its
server runs minimizes it to the Dock. Finish mobile work before choosing
**Stop**, then quit the app. A server started in Terminal stays under
Terminal's control. The window can show its status and manage phones but
cannot stop that process. Installing the app does not set up login items,
start a listener or change the Codex daemon.

## Install the runtime

Install the Arm64 **ASP.NET Core Runtime 10.0** and **.NET Runtime 10.0** for
macOS into the same .NET installation. An existing Arm64 installation with
both stable 10.0 runtimes works. The SDK is optional.
[Microsoft .NET 10 downloads](https://dotnet.microsoft.com/download/dotnet/10.0)

For a per-user installation, download the **macOS Arm64 (Apple Silicon)**
binary archives from both runtime sections and extract them into `~/.dotnet`.
Replace `PATCH` below with the patch number in the files you downloaded.

```bash
mkdir -p "$HOME/.dotnet"
tar -xzf "$HOME/Downloads/dotnet-runtime-10.0.PATCH-osx-arm64.tar.gz" -C "$HOME/.dotnet"
tar -xzf "$HOME/Downloads/aspnetcore-runtime-10.0.PATCH-osx-arm64.tar.gz" -C "$HOME/.dotnet"
```

The launcher checks the standard installation, `~/.dotnet`, the Apple silicon
Homebrew location, and the `dotnet` on your PATH. Set `CODEX_MOBILE_DOTNET` to
the absolute `dotnet` executable path for a different installation.

## Start the server

Open your regular Terminal and run as the macOS user who owns the selected
Codex profile. Sign in with ChatGPT in the Codex CLI and use
`codex app-server daemon version` to check that the daemon in that profile is
running. If you need a separate daemon for mobile use, initialize and sign in
to a dedicated profile with these commands.

```bash
export CODEX_HOME="$HOME/.codex-mobile-codex"
mkdir -m 700 -p "$CODEX_HOME"
codex login
codex app-server daemon bootstrap
```

The Codex Mobile server uses the local proxy and requires no Codex Remote
Control enrollment. [Codex App Server daemon](https://github.com/openai/codex/blob/rust-v0.179.0/codex-rs/app-server-daemon/README.md)

Start the listener from the installed directory, or from the extracted
directory when using the portable archive.

```bash
cd /usr/local/libexec/codex-mobile
./start.sh run
```

Use a second Terminal in the same directory for `./start.sh status`. Wait for
`"source":"ready"` and `"storage":"ready"` before pairing. The aggregate
`ready` field continues to represent production admission and is false for
the console preview. `Control-C` stops the Codex Mobile listener gracefully.

By default the launcher uses `$HOME/.codex` or the current `CODEX_HOME`. It
prefers the managed Codex executable and otherwise uses `codex` from your PATH.
Set `CODEX_MOBILE_CODEX` to an absolute executable path if needed. The listener
binds to `127.0.0.1:8790`. `CODEX_MOBILE_PORT` can select another preview port.
Set the same port for `run`, `status`, and `pair`.

## Connect Android

Use a distinct HTTPS address that your phone can reach and whose certificate
Android trusts. Configure your existing HTTPS proxy to forward `/healthz` and
`/v1/` unchanged to the Mac listener and return 403 or 404 for `/internal/`.
When the proxy runs on this Mac, its upstream is `http://127.0.0.1:8790` by
default. Preserve streaming for `/v1/events/stream`. For example, an existing
Caddy server on the Mac can use this site block with your own hostname.

```caddyfile
mac.example.com {
    @mobile path /healthz /v1/*
    handle @mobile {
        reverse_proxy 127.0.0.1:8790 {
            header_up -X-PC-Admin
            header_up -Cookie
        }
    }
    handle {
        respond 404
    }
}
```

Confirm that the origin routes to this Mac before generating a pairing code.

```bash
./start.sh pair https://mac.example.com
```

On Android open **Settings → Computers → Add a computer → Manually**, then enter the HTTPS
address and the one-use code within five minutes. Open the Mac connection and
check that its chats load. Keep the enrollment code out of screenshots and
support logs.

To move an existing pairing to a new address, start the updated server with
`CODEX_MOBILE_PUBLIC_ORIGIN=https://mac.example.com ./start.sh run`, using
your new HTTPS origin. On Android 0.11.173 or later, open **Settings →
Computers → the saved Mac → Change address** and enter that same address.
The app verifies it with the existing pairing.

## Updates

Keep `~/Library/Application Support/Codex Mobile/server-state` across updates
to preserve pairings, uploads and command receipts. Use `CODEX_MOBILE_STATE` to
set a separate absolute directory on a local disk when needed. Use the same
directory for launcher and administration commands. Extract an update into a
separate directory, stop the old listener gracefully, and run the new launcher
with the same state and port.
