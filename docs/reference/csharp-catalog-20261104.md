# C# project and chat catalog migration

This is a bounded read-only feature slice, not complete migration acceptance.
The existing Node deployments, stopped Windows service, proxy, phone pairing and
startup remain unchanged. Native tests below use synthetic transports and profile
files; no real Codex account, chat, model or profile was opened.

## Ownership and contract

Contracts owns ProjectPage/ThreadPage/ThreadFilter. Core CatalogQueries validates
inputs and limits each phone response to 64 KiB. NativeCatalog implements the feature
ports over the shared NativeSourceContext. NativeProjectIndex owns explicit
membership, source catalogs and filtered snapshots. ProjectStateReader reads the
existing Desktop state without creating or modifying that profile. Thin GET
/v1/projects and /v1/threads endpoints retain phone authentication, closed query
validation, conditional ETags and pre/post source and authorization checks.

Projects retain the explicit per-host legacy/native ID migration map; neither cwd
nor equal project names imply membership. Explicit projectless IDs override other
assignments. Search covers the complete bounded project catalog before paging.
Catalog admission is 400 projects / four pages; metadata admission is 1000 threads / ten
pages/eight MiB. Count/byte limits are checked before retaining each next row.
No partial filtered list is returned when a bound is exceeded.

Project and metadata caches retain the legacy 30 second lifetime, including failed
acquisition. Recent list replies use at most eight entries for two seconds and
eight coalesced pending queries; owned workers are bounded separately. Filtered
snapshots retain at most 16 entries for five minutes. Cursor kinds bind project,
projectless or normalized search and the exact snapshot revision. Source/account
changes and explicit invalidation fence stale worker publication. Canceled callers
leave other waiters intact. Shutdown cancels and drains owned work without an
owner mutation. Cached replies are copied before returning.

Legacy hashes depend on JSON property insertion order. Filtered rows therefore
retain codec-only order metadata; this never becomes an extra API field. JS full
lowercase also differs from .NET simple casing for dotted I and contextual sigma.
LegacyText uses a C# algorithm and checked-in integer tables derived by tooling
from the pinned legacy Node Unicode 16.0 behavior. The server never invokes Node
for search. A named structural test checks table freshness; UTF-16 unit fixture
encoding preserves unmatched surrogates for the compatibility test.

CreationProjectAsync is only a read-only, bounded root-resolution helper for the
later journaled create use case. It does not implement POST thread creation or
authorize any filesystem write. NativeCatalog is composed only when the existing
native opt-in configuration is enabled. Default preview remains disconnected and
readiness still explicitly reports migration incomplete.

## Acceptance and limits

The unchanged DesktopProjects and HistoryCodex list implementation generate 17
synthetic cases / 46 actions with actual project/recent/filtered pages, search,
revisions, cursors, membership migration, paging/expiry, failures and creation
root lookup. Complete serialized outputs are compared against the production C#
source through NativeRpc. Another 1473 actual JS lowercase vectors cover all scalar
lowercase changes and contextual cases. These oracles do not duplicate the new
implementation's projection in a fake positive source.

Separate behavioral checks cover authenticated HTTP/304, invalid closed queries,
an account switch after the handler before the final source check, coalescing,
caller cancellation, delayed old-source completion, independent reply copies,
eight-entry/pending and 16 snapshot bounds, failure expiry, early oversized-page
rejection, metadata byte limits, unchanged profile bytes and shared disposal.
All 146 C# checks and the existing bidirectional 280 command / 280 fork receipt bridge
passed, requiring zero redispatch and only five known-destination readbacks.
Independent read-only implementation review found no outstanding actionable
findings after fixes for hash order, incremental bounds and Unicode casing.

Final aggregate/security receipts are separate:
.local/csharp-catalog-verify-final.log and .local/csharp-catalog-security-final.log.
Require their successful completion; test success alone is not a security receipt.
The manifest remains pending: native Android/Compose integration, actual profile
acceptance, other feature routes, full state, relay and tray migration are open.
