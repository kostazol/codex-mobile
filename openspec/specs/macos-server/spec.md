# macos-server Specification

## Purpose

Package the mobile API as a console preview for Apple silicon and let Android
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
