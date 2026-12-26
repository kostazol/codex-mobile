# macos-server Specification

## Purpose

Package the mobile API with a graphical app and CLI for Apple silicon and let Android
pair it as an additional server through the existing HTTPS API.

## Requirements

### Requirement: Native installer and portable archive for Apple silicon

The macOS preview SHALL ship a native `.pkg` and a portable archive with the
same C# server, executable launcher and operator guide. Each file SHALL have
an adjacent SHA-256 checksum. The Installer SHALL target Apple silicon and
macOS 15 or later. Private state SHALL reside outside the installed files.
The installer SHALL install program files without starting the server or
changing the Codex daemon's ownership or startup settings.

#### Scenario: The host lacks a compatible runtime

- **WHEN** the owner runs the launcher without both Arm64 .NET and ASP.NET Core 10 in one installation
- **THEN** the launcher stops before starting the server and prints Microsoft's runtime download URL.

#### Scenario: The required runtime is installed separately

- **WHEN** the launcher finds both supported frameworks in one Arm64 installation
- **THEN** it starts the packaged server using that installation.

#### Scenario: An existing Mac connection receives a new preview

- **WHEN** the owner extracts the new archive and starts it using the same state directory
- **THEN** the server retains stored devices, attachment data and operation receipts.

### Requirement: Loopback hosting and existing Codex authority

The launcher SHALL use the session observation mode with an existing Codex
profile and daemon, keeping server administration on loopback. The phone
SHALL use trusted HTTPS and the same one-time enrollment API as Windows.

#### Scenario: A phone is added through the Mac's HTTPS proxy

- **WHEN** the local launcher issues an enrollment code for a ready native source
- **THEN** the phone can enroll over the existing mobile API and access that source
- **AND** the proxy keeps local administration routes private.

### Requirement: Graphical server and phone controls

Both distributions SHALL include the same English and Russian Mac application
alongside the existing launcher. Installation on the current startup volume
SHALL offer a shortcut in Applications without replacing an existing entry.

#### Scenario: An owner starts or inspects the server

- **WHEN** the owner opens the app
- **THEN** it checks the existing listener and distinguishes native source and
  storage readiness from production admission
- **AND** only an explicit start launches a server. Closing the window keeps
  its server running. Stop requires confirmation and only targets the process
  started by this window.

#### Scenario: A phone connects from a QR code

- **WHEN** the operator provides a trusted HTTPS origin and the route checks
  and local readiness succeed
- **THEN** the app renders a QR code locally and can copy the same one-use
  Android invitation as Windows, valid for at most five minutes
- **AND** it removes expired invitations from the window and clears its own
  unchanged clipboard entry. Secrets stay out of process arguments and logs.

#### Scenario: The owner revokes a specific phone

- **WHEN** the owner confirms the selected phone's name and ID
- **THEN** the app checks that ID against the current local list and submits
  one revoke request. It reports success only after acknowledgement and a
  fresh list without that ID. An uncertain outcome prompts a list refresh.
