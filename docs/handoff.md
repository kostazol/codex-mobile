# Local operation

This tree defaults to the public GitHub release channel and neutral Push
configuration. It includes a verified snapshot of the pinned compatibility test
source for clean clones. Configure private deployments in the local operator
workspace and bind build artifacts to that configuration. See the
[tool registry](tooling.md) and [validation](test-validation.md).

## Release transition

Use an explicit release channel configuration for packaging. Builds that need an
operator's existing Push subscription may use the ignored `.local/push-public.json`
configuration on their private channel. Public release plans require neutral Push
configuration and public-safe Windows source metadata.

For a Windows release with a qualified native package, review the exact version
and binary digest in `config/app-server-compatibility.json`. Setup embeds that
pin and delivery publishes it alongside the Windows release manifest. Check the
bound update paths with the [Windows installer guide](windows-installer.md).

Keep the legacy release channel available while checking installed updater
compatibility. Establish anonymous release reads, signed upgrades and deployment
configuration continuity before moving an existing installation to a public
channel. Inspect the exact repository and attached packages before publication.
