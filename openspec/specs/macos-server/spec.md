# macos-server Specification

## Purpose

Package the mobile API as a console preview for Apple silicon and let Android
pair it as an additional server through the existing HTTPS API.

## Requirements

### Requirement: Self-contained Apple silicon package

The preview archive SHALL include the current C# server, pinned .NET runtime,
executable launcher, operator guide and an adjacent SHA-256 checksum. The
launcher SHALL use private state outside the extracted package.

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
