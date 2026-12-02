## ADDED Requirements

### Requirement: Reading snapshot persistence has separate failure feedback
A failed local save of already-observed history, event windows, activity or catalog
SHALL remain visible as local-storage recovery without claiming a source outage.
A later successful full-state commit SHALL clear only local-save feedback. Real
network errors SHALL remain recoverable independently. Commands, credentials and
attachment metadata SHALL retain their existing fail-closed durable commit rules.

#### Scenario: An upload and a history snapshot encounter the same disk refusal
- **WHEN** transfer bytes finish, attachment metadata and a concurrent reading
  snapshot cannot save, then explicit attachment retry commits the full state
- **THEN** the same file and independent draft become durable without another
  upload, no stale Offline fallback or Retry remains, and no message is dispatched.

#### Scenario: Storage repair happens during a real source outage
- **WHEN** an unrelated full-state save succeeds while history or catalog reads
  still have a real network failure
- **THEN** storage feedback clears while source recovery remains available; the
  successful save does not assert that the source reconnected.

#### Scenario: Catalog content is unchanged after local refusal
- **WHEN** explicit read recovery receives not-modified for a catalog whose
  earlier snapshot save failed
- **THEN** it retries that local save and clears the warning only after success,
  without adding writes to ordinary successful not-modified polls.

### Requirement: Application observation has an owned scheduler
Android SHALL give the application read loop its visibility, request lifetime,
first-read settlement and retry state. It SHALL retain parallel catalog/history
reads, five-second successful cadence, bounded transient/429 backoff and explicit
recovery without replaying commands or reading closed history bodies. Feature
readers SHALL retain their independent ownership and existing display policy.

#### Scenario: A loop is replaced before dispatch
- **WHEN** foreground, navigation, background or owner cancellation retires a loop
  before its first coroutine event runs
- **THEN** its first-read waiter settles and the current loop can progress without
  losing the independent draft or permanent pairing.

#### Scenario: Retired validation finishes late
- **WHEN** an obsolete identity read completes after a replacement loop starts
- **THEN** it cannot initialize features, report its failure into or clear that
  replacement, including after the old job actually completes.

#### Scenario: A read retires observation during private cleanup
- **WHEN** identity or a parallel catalog read retires the application loop
- **THEN** the originating read can finish suspending durable cleanup without
  cancellation of its ancestor; the retired loop admits no subsequent iteration.

### Requirement: Side observations and child navigation have feature owners
Android SHALL give activity polling, explicit command details and agent discovery
independent request, retry and volatile-cache ownership. Question cancellation
SHALL retain its own lifecycle marker. Child routes and reading-position storage
SHALL preserve existing source eligibility, ancestry, bounds and parent restoration.

#### Scenario: Progress or details complete after navigation
- **WHEN** a former reading owner completes while a new request is pending
- **THEN** it cannot publish into, revoke, clear or throttle the newer owner,
  including after its actual job finishes.

#### Scenario: Details or agent lists are not opened
- **WHEN** the user leaves those views closed
- **THEN** no detail/list body is requested; opened details revalidate their own
  four-entry minute cache without persisting output, and automatic agent refresh
  preserves loaded pages until explicit refresh.

#### Scenario: A child is opened and its parent restored
- **WHEN** an eligible direct child opens and the user returns
- **THEN** the parent keeps its independent draft, scoped windows and keyed
  reading position, with the existing ancestry and memory admission limits.

#### Scenario: A side read detects current revocation
- **WHEN** activity, details or discovery detects device revocation
- **THEN** retiring its owner does not cancel that read's durable private cleanup.

#### Scenario: Authorization refresh changes the supported activity view
- **WHEN** refresh publishes compact-history support before activity dispatch
- **THEN** that captured connection uses its current compact representation and
  does not fetch closed tool previews using a flag captured before authorization.

### Requirement: Primary and media reads retain independent lifetimes
Android SHALL isolate expected primary-read failures from sibling work, coalesce
current-page reads and retire obsolete requests without replaying old failures.
Media SHALL retain its two-read, eight-MiB per-file, sixteen-MiB cache and preview
pinning limits without persisting bytes. Parent windows SHALL retain existing
navigation identity, memory admission and restoration behavior.

#### Scenario: A primary read fails or is replaced
- **WHEN** a current-page request fails or a newer request replaces it
- **THEN** sibling work continues and obsolete replies or cleanup cannot replace
  the current page, credentials or draft.

#### Scenario: Media completes after navigation
- **WHEN** a former chat's bytes or error arrive after a different chat opens
- **THEN** its preview and independent draft remain intact, including after the
  old request actually finishes.

#### Scenario: Parent retention cannot admit a large child
- **WHEN** a child window exceeds the existing memory admission bounds
- **THEN** the previously retained parent remains available and route admission
  keeps its established explicit error behavior.

### Requirement: Event-window reads have independent owners
Android SHALL give event-window polling, lazy-body admission, caches and retry
state a feature owner. Retired reads SHALL NOT block or clean up a newer reading
window. A read reporting current revocation SHALL allow durable private cleanup
to finish before retiring. Existing disclosure, paging, draft and memory bounds
SHALL remain intact.

#### Scenario: An old group does not cancel promptly
- **WHEN** two former-selection group reads outlive cancellation
- **THEN** a newly selected chat can load an explicitly opened group independently
  and late former replies cannot replace its window or remove its pending job.

#### Scenario: Current history reports device revocation
- **WHEN** an event read receives explicit device_revoked
- **THEN** it can clear the current screen and persist the cleared credentials
  without its feature cancellation cancelling that same cleanup operation.

#### Scenario: An outline is observed without expansion
- **WHEN** closed descriptors are installed, refreshed or restored
- **THEN** no body read is admitted until expansion or an explicit body retry,
  and existing cached rows remain visible through a failed revalidation.

### Requirement: Native authentication belongs to its originating session
Android SHALL bind each authenticated operation, refresh and retry to its original
server/device session. Cancelled or replaced owners SHALL NOT publish into,
dispatch through or revoke a newer session. Pair/refresh credentials SHALL be
published after private-state commit. Permanent pairing, exact recovery IDs,
drafts and existing feature actions SHALL remain available.

#### Scenario: An old send returns unauthorized after a new pairing
- **WHEN** the former owner's request returns HTTP 401 after logout and re-pairing
- **THEN** it cannot retry its payload through the new API or alter the new draft.

#### Scenario: An old owner reports explicit revocation
- **WHEN** that delayed response arrives after a different host is paired
- **THEN** the newer key, saved state and screen remain intact.

#### Scenario: A new credential cannot be saved
- **WHEN** pairing or refresh returns a known result but its local commit fails
- **THEN** the previous durable session remains usable, the result/operation is
  retained for an exact retry and no unsaved credential is published.

#### Scenario: Refresh is still running for a former owner
- **WHEN** a new session is established while the former refresh cannot cancel
- **THEN** the new session has independent refresh admission and the late result
  cannot overwrite or block its authorized reads.
