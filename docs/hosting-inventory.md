# Hosting and local configuration

Codex Mobile uses the Windows Bridge and the local C# server for chat access.
Choose your own HTTPS origin for connecting a phone. Keep private addresses,
device credentials, relay keys and deployment receipts under local operator control.

## Configuration locations

| Component | Configuration |
| --- | --- |
| Windows Bridge | The installation's private settings and launch descriptor |
| Phone connection | The HTTPS origin and one-use enrollment issued by the installed Bridge |
| Public source builds | Neutral defaults in `config/push-public.json` and `config/delivery.json` |
| Site-specific Push | The installed Bridge client configuration and the relay's sender credentials. The ignored `.local/push-public.json` is an operator input. |
| Release channel | A separately selected configuration supplied by `CODEX_MOBILE_DELIVERY_CONFIG` |

An installation can use chat features without provisioning a Push relay.
Keep site-specific builds and release artifacts on their configured access policy.
See [Windows setup](windows-installer.md) and [Push setup](push-service.md).
