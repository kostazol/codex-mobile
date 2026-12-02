# shared-https Specification

## Purpose
Let Android and the existing web companion share one trusted HTTPS origin while
keeping their routes, authentication and upstream availability independent.

## Requirements

### Requirement: Isolated login admission behind a proxy
Anonymous failed login attempts SHALL NOT consume valid device refresh or live
enrollment budgets, even when all clients share a socket peer. Invalid credentials
SHALL be throttled before native account reads. Valid logins SHALL have bounded
credential-scoped limits. Forwarded headers SHALL NOT establish peer identity or
grant PC administration. Permanent pairing and exact retry semantics SHALL remain.

#### Scenario: Another caller floods invalid credentials
- **WHEN** an anonymous caller exhausts failed-login admission behind a shared proxy
- **THEN** each paired phone can still refresh and a valid enrollment can pair,
  without rotating or discarding an existing phone credential.

#### Scenario: Forwarded address is forged
- **WHEN** a caller changes forwarding headers or claims a loopback address
- **THEN** the same socket peer retains its failed-login budget and a remote caller
  cannot gain PC administration.

### Requirement: Independent routing on a shared origin
The HTTPS proxy SHALL forward `/v1/` requests to the mobile BFF with their path
and query intact while retaining all existing web routes and network restrictions.

#### Scenario: Mobile and web requests
- **WHEN** Android requests `/v1/session` and a browser requests `/`
- **THEN** only the mobile request reaches the BFF and the root keeps its web upstream.

#### Scenario: BFF unavailable
- **WHEN** the BFF is stopped
- **THEN** its route fails independently without redirecting to the web application.

### Requirement: Preserve separate authentication boundaries
The shared proxy SHALL preserve mobile Bearer authentication, avoid forwarding web
cookies and the PC admin header to the BFF, and publish no BFF administrative route.

#### Scenario: Missing mobile session
- **WHEN** `/v1/session` is requested without a valid mobile token
- **THEN** the BFF returns HTTP 401 even if the caller has a web session cookie.

#### Scenario: Administrative path
- **WHEN** a caller requests `/internal/pair` through the shared HTTPS origin
- **THEN** the request is not forwarded to the BFF administrative handler.
