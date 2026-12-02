# Local operation

This tree has neutral defaults for release and Push configuration. It includes a
verified snapshot of the pinned compatibility test source for clean clones.
Configure deployments in the local operator workspace and bind build artifacts to
that configuration. See the [tool registry](tooling.md) and [validation](test-validation.md).

## Release transition

Use an explicit release channel configuration for packaging. Builds that need an
operator's existing Push subscription may use the ignored `.local/push-public.json`
configuration on their private channel. Public release plans require neutral Push
configuration and public-safe Windows source metadata.

Keep the legacy release channel available while checking installed updater
compatibility. Establish anonymous release reads, signed upgrades and deployment
configuration continuity before moving an existing installation to a public
channel. Inspect the exact repository and attached packages before publication.
