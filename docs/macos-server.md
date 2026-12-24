# Codex Mobile server for macOS

This console preview targets Apple silicon Macs with macOS 15 or later. Open
the `.pkg` in macOS Installer. It places the launcher at
`/usr/local/libexec/codex-mobile/start.sh`. The locally built installer is
unsigned and has no Apple notarization. Installation and native launch on a
Mac remain unverified. For portable use, extract the `.tar.gz` into its own
directory and run `start.sh` there.

The server uses an existing local Codex App Server daemon and a signed-in
Codex CLI profile. Shared operation with an ordinary Codex Desktop session
remains unverified on macOS.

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

On Android open **Settings → Add server → Manually**, then enter the HTTPS
address and the one-use code within five minutes. Open the Mac connection and
check that its chats load. Keep the enrollment code out of screenshots and
support logs.

## Updates

Keep `~/Library/Application Support/Codex Mobile/server-state` across updates
to preserve pairings, uploads and command receipts. Use `CODEX_MOBILE_STATE` to
set a separate absolute directory on a local disk when needed. Use the same
directory for launcher and administration commands. Extract an update into a
separate directory, stop the old listener gracefully, and run the new launcher
with the same state and port.
