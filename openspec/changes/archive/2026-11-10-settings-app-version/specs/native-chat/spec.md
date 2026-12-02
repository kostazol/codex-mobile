## ADDED Requirements

### Requirement: Installed app version in Settings
Native Settings SHALL display the installed APK version name and build number
immediately on opening, independently of server availability or server version.
The label SHALL use the current application locale and remain readable in each theme.

#### Scenario: Identify an installed update
- **WHEN** the user opens Settings after installing an APK
- **THEN** the visible version name and build number match Android package metadata
- **AND** opening Settings or changing theme preserves pairing, the selected chat and drafts.
