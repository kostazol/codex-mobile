# Codex Mobile

[Читать по-русски](README.ru.md) · [Wiki](https://github.com/kostazol/codex-mobile/wiki) · [License](LICENSE.md)

**Step away from your desk and keep working in the same Codex chat.** On Android you can see what the agent is doing, answer a question, send a follow-up, or save its result.

- **Connect directly to your PC.** Use your Wi‑Fi, VPN, or your own HTTPS address. The phone connection needs no OpenAI relay.
- **Open a native Android app.** The APK includes all its screens. When you return to a chat, a recent saved copy can appear while the app reconnects to your PC. [Compared with codex-web](https://github.com/kostazol/codex-mobile/wiki/Why-Codex-Mobile#how-it-differs-from-codex-web)
- **Pair the phone once.** Changing the Codex account keeps the PC connection and your saved local history.
- **Choose how Codex reaches the model.** Use ChatGPT sign-in or a supported API provider on the PC. A paid ChatGPT subscription is optional in API mode.

**Stable releases.** [Download Android APK 0.11.175](https://github.com/kostazol/codex-mobile/releases/download/v0.11.175/codex-mobile-0.11.175.apk) · [Download Windows Bridge Setup 0.11.175](https://github.com/kostazol/codex-mobile/releases/download/v0.11.175/CodexMobileSetup.exe) · [Release notes](https://github.com/kostazol/codex-mobile/releases/tag/v0.11.175) · [All releases](https://github.com/kostazol/codex-mobile/releases)

## How it works

Your phone connects straight to **Windows Bridge on your PC** over HTTPS. This connection needs no OpenAI relay. The PC runs Codex and sends model requests to the provider you configured there. Your PC needs to stay on while you use the app.

On your local network or VPN, use the PC's trusted HTTPS address. To connect over the internet, make the PC reachable through a public IP and set up HTTPS on your router or reverse proxy. If the public IP changes, a DDNS hostname gives your phone a stable address. [HTTPS setup](docs/windows-installer.md#https-for-the-phone)

## Get started

You can ask a coding agent on your computer to install Codex Mobile and help connect your Android phone. Give it the installer and the [installation guide for agents](docs/install-with-agent.md).

You need a Windows x64 PC with Codex Desktop and the .NET 10 runtimes. [Check the requirements](docs/windows-installer.md#install-prerequisites-separately)

1. **On Windows**, run `CodexMobileSetup.exe`. It installs Bridge and adds it to the Start menu. Open **Codex Mobile Bridge** and choose **Start in shared mode**. If Codex Desktop is already open in ordinary mode, save your work before using **Restart in shared mode**. [Requirements and Windows setup](docs/windows-installer.md)
2. Install the APK and open Codex Mobile on your phone. In Bridge, open **Phones → Add** and check the HTTPS address your phone can reach.
3. Choose **Create QR code**. On your phone, tap **Scan QR code**, scan it and confirm the address within five minutes. To use a link or enter the code manually, choose **Connect without a camera** in Bridge.

## See it in action

- [Windows Bridge walkthrough (MP4)](docs/demo/windows-bridge.mp4) shows the Bridge window and the Add Phone dialog with example settings.
- [Android demo (MP4)](docs/demo/android.mp4) shows the pairing screen and a chat opening on an Android emulator.

Both demos use test data.

## Accounts, API access and chat history

**A paid ChatGPT subscription is optional.** Codex on your PC can use its ChatGPT sign-in or a supported API setup. For example, Bridge supports an already configured `codex-lb` API provider without a ChatGPT sign-in. Set up the provider on the PC and pair the phone as usual. API access and billing depend on the provider. [API setup for Bridge](docs/windows-installer.md#install-prerequisites-separately) · [OpenAI API billing](https://help.openai.com/en/articles/9039756-managing-billing-for-chatgpt-and-the-api-platform)

**Changing your Codex sign-in keeps the phone paired.** The Bridge address and router forwarding belong to the PC, so you can keep using the same connection. Changing the sign-in leaves saved Codex history on the PC. The active profile and provider determine which chats you can open. [Pairing and account changes](docs/operations.md#signing-updates-and-rollback)

## Background notifications

Get an Android notification when Codex finishes or needs your input, even with the chat closed. The Windows installer above supports Push with the current APK. Connect Bridge to a compatible Push relay, then turn on notifications for your PC in the app and allow them in Android. An agent can set up a relay using the free Cloudflare and Firebase plans. [How Push works and how to set it up](https://github.com/kostazol/codex-mobile/wiki/Push-Notifications#english)

## Project documentation

- [Wiki sources](docs/wiki/Home.md) contain the quick start, benefits, architecture, troubleshooting, and related projects.
- [Operations](docs/operations.md) covers pairing, networking, updates and recovery.
- [Windows compatibility](docs/desktop-compatibility.md) lists tested Desktop and App Server combinations.
- [macOS preview](docs/macos-server.md) covers starting the Apple silicon server and pairing Android over HTTPS.
- [Capabilities](openspec/specs/) and the [API contract](contracts/README.md) describe what the Android app and Bridge support.

## Develop locally

Android uses Kotlin and Compose. Windows Bridge runs the C#/.NET server. The frozen TypeScript reference is used by tests. [Tool setup](docs/tooling.md) · [Validation and delivery](docs/test-validation.md)

```powershell
.\scripts\mobile.ps1 bootstrap
.\scripts\mobile.ps1 doctor
.\scripts\mobile.ps1 validation run --functional-only --summary
```

On Linux, use `bash scripts/mobile.sh` with the same commands.

With Codex or Antigravity, open the repository root and describe the task. Both load [AGENTS.md](AGENTS.md) automatically. It tells the agent how to set up tools, select checks and handle delivery. [Agent development guide](docs/wiki/Development.md)

## About and contributions

Codex Mobile was developed by an AI agent. The source is available for noncommercial use and is provided as is, without warranties. Commercial use requires the project owner's prior written permission. Ideas, reports, and pull requests are welcome. [License](LICENSE.md) · [Contact the project owner](https://github.com/kostazol) · [Project history and credits](docs/wiki/Project.md) · [Third-party notices](THIRD_PARTY_NOTICES.md)
