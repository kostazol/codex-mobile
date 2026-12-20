# Codex Mobile

[Читать по-русски](README.ru.md)

**Open your Windows Codex chats on Android.** Follow a running task, read its answers, send a follow-up, or save a file from the chat. The same conversation is available on your PC.

[Download the Android APK](https://github.com/kostazol/codex-mobile/releases/download/v0.11.117-preview.1/codex-mobile-0.11.117.apk) · [Download Windows Bridge Setup](https://github.com/kostazol/codex-mobile/releases/download/v0.11.97-preview.1/CodexMobileSetup.exe) · [All releases](https://github.com/kostazol/codex-mobile/releases)

## How it works

Your phone connects straight to **Windows Bridge on your PC** over HTTPS. This connection needs no OpenAI relay. The PC runs Codex and sends model requests to the provider you configured there. Your PC needs to stay on while you use the app.

On your local network or VPN, use the PC's trusted HTTPS address. To connect over the internet, make the PC reachable through a public IP and set up HTTPS on your router or reverse proxy. If the public IP changes, a DDNS hostname gives your phone a stable address. [HTTPS setup](docs/windows-installer.md#https-for-the-phone)

## Get started

You need a Windows x64 PC with Codex Desktop and the .NET 10 runtimes. [Check the requirements](docs/windows-installer.md#install-prerequisites-separately)

1. **On Windows**, run `CodexMobileSetup.exe`. It installs Bridge and adds it to the Start menu. Open **Codex Mobile Bridge** and choose **Start in shared mode**. If Codex Desktop is already open in ordinary mode, save your work before using **Restart in shared mode**. [Requirements and Windows setup](docs/windows-installer.md)
2. **In Bridge**, open **Phones → Add**, check your HTTPS address and copy the one-time pairing link.
3. **On Android**, install the APK. Open Codex Mobile, choose **Paste link** and confirm. Open a chat from your PC.

## See it in action

- [Windows Bridge walkthrough (MP4)](docs/demo/windows-bridge.mp4) shows the Bridge window and the Add Phone dialog with example settings.
- [Android demo (MP4)](docs/demo/android.mp4) shows the pairing screen and a chat opening on an Android emulator.

Both demos use test data.

## Accounts, API access and chat history

**A paid ChatGPT subscription is optional.** Codex on your PC can use its ChatGPT sign-in or a supported API setup. For example, Bridge supports an already configured `codex-lb` API provider without a ChatGPT sign-in. Set up the provider on the PC and pair the phone as usual. API access and billing depend on the provider. [API setup for Bridge](docs/windows-installer.md#install-prerequisites-separately) · [OpenAI API billing](https://help.openai.com/en/articles/9039756-managing-billing-for-chatgpt-and-the-api-platform)

**Changing your Codex sign-in keeps the phone paired.** The Bridge address and router forwarding belong to the PC, so you can keep using the same connection. Changing the sign-in leaves saved Codex history on the PC. The active profile and provider determine which chats you can open. [Pairing and account changes](docs/operations.md#signing-updates-and-rollback)

Background notifications are optional. If you want them, you can configure a Push relay separately. [Notification setup](docs/push-service.md#ask-an-agent-to-set-up-push)

## Project documentation

- [Operations](docs/operations.md) covers pairing, networking, updates and recovery.
- [Windows compatibility](docs/desktop-compatibility.md) lists tested Desktop and App Server combinations.
- [Capabilities](openspec/specs/) and the [API contract](contracts/README.md) describe what the Android app and Bridge support.

## Develop locally

Android uses Kotlin and Compose. Windows Bridge runs the C#/.NET server. The frozen TypeScript reference is used by tests. [Tool setup](docs/tooling.md) · [Validation and delivery](docs/test-validation.md)

```powershell
.\scripts\mobile.ps1 bootstrap
.\scripts\mobile.ps1 doctor
.\scripts\mobile.ps1 validation run --functional-only
```

On Linux, use `bash scripts/mobile.sh` with the same commands. See [AGENTS.md](AGENTS.md) for checkout, build and verification rules.
