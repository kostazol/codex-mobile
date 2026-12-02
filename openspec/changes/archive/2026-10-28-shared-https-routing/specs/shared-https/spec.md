## ADDED Requirements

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
