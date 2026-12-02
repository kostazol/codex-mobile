# Public mobile ingress latency investigation

This investigated the intermediary proxy before the later approved switch to
[direct C# ingress](direct-mobile-ingress-20261107.md). That switch has since
removed the mobile PC Nginx and portproxy. The measurements below retain their
original scope and do not certify the later physical-phone recovery behavior.

The owner reported delayed refresh through the Netcraze origin after returning
to the APK, a saved-looking conversation followed by Retry, and no eventual
automatic recovery. This note separates the deployed proxy correction from the
remaining physical-phone observation.

## Confirmed correction

The gateway's static `host.docker.internal` resolution included both the Docker
Desktop IPv4 address and an IPv6 address without a reachable route. Nginx logged
repeated `connect() ... failed (101: Network unreachable)` for the latter. A
successful HTTP check alone did not detect that fallback path.

Only the dedicated mobile server was changed to use Docker's embedded DNS
resolver127.0.0.11, `valid=30s ipv6=off`, `resolver_timeout 3s`, and a variable
upstream preserving the entire original request URI/query. The Docker hostname
remains dynamic; its current numerical address is not hardcoded. Other gateway
applications, BFF/Bridge ownership, state, phone credentials and Windows mapping
were not changed. The existing Nginx process was reloaded without recreating the
container or restarting BFF.

This follows the documented [resolver address-family setting](https://nginx.org/en/docs/http/ngx_http_core_module.html#resolver)
and [variable proxy_pass resolution](https://nginx.org/en/docs/http/ngx_http_proxy_module.html#proxy_pass).
The failing IPv6 attempts were real, but their immediate failures and successful
fallbacks do **not** prove that they explain every reported phone timeout.

## Measurements

The local test used a temporary device, revoked in `finally`, and sequential plus
five-connection parallel HTTP reads of session, catalog, projects, current
Desktop-projected history, compact activity, questions, queue, composer and
status. Conditional304 responses were included. Each origin had27 reads per run.

| Origin | Before median / maximum | After median / maximum |
| --- | --- | --- |
| Public HTTPS |92ms /1488ms |91ms /887ms |
| Existing internal HTTPS |74ms /620ms |71ms /533ms |
| Direct loopback BFF |49ms /522ms |53ms /607ms |

Both runs completed without an HTTP or transport error. The order/cache state
was not randomized, so these samples establish bounded operation, not a
statistically controlled performance improvement. Actual ALPN negotiation was
HTTP/1.1 for the router's public TLS listener and HTTP/2 for the existing internal
Nginx listener. That is a verified transport difference; it does not establish
the router's cloud/direct access mode or the physical phone's network quality.

A separate external VM downloaded ten generated non-private98352-byte responses,
up to five in parallel. Every status was200 and every SHA-256 matched the original
generated data. Total request durations were1406–2125ms from that remote vantage.
The temporary random route and file were removed. No private history or bearer
credential was sent to that VM, and its services/configuration were not changed.

A temporary token-free mobile access log recorded439 completed requests:
121 status200 and318 status304, with no HTTP error or unfinished gateway response.
Its maximum2.816s includes the synthetic test. It recorded only time, method,
route category, byte count, status and upstream timings; no query strings,
Authorization, cookies, device identifiers or message bodies. Logging was then
disabled again and the container's temporary log removed. These completion
records prove delivery to the router-facing peer, not receipt/rendering on the
phone. They are not proof that the whole Internet path never loses a connection.

Finally, actual public responses for current history, compact activity,
questions, queue and composer were decoded locally with the already compiled
Android serializers and the corresponding history/timeline/attachment/queue
validators. All five passed, within the current byte limits. This is decoder
evidence, not a physical-phone UI or idle-connection acceptance result.

Private evidence is in `.local/public-codex-ingress/`: `latency-baseline.json`,
`latency-ipv4-only.json`, `synthetic-external-result.json`,
`proxy-timing-summary.json`, `proxy-timing-rows.json`,
`native-decoding-result.txt` and the updated final configuration hashes in
`performance-plan.json` / `dedicated-plan.json`. Captured wire bodies remain
ignored local material and must not be copied to source, CI or cloud storage.

## Remaining phone diagnosis

The owner still observed Retry during the investigation. The supplied text,
“Не удалось обновить чат”, is the generic `ConversationProblems` heading, not
the actual exception. Tapping that heading opens the existing details dialog;
the detailed message has been requested. Do not mark the phone issue fully
resolved from the network/decoder checks above.

The current APK deliberately stops its main read scheduler after three failed
attempts; some feature observers have the same exhaustion guard. Thus an already
exhausted observer requires the existing read-only Retry or another foreground
cycle even after the network improves. This is a source-confirmed explanation
for that recovery behavior, not proof of the original error's cause. No APK retry
policy, message dispatch, queue operation or delivery journal was changed during
this proxy diagnosis. Do not enable transport replay for mutations to mask an
unidentified read failure, weaken byte/validation limits, or add UI polling
indicators to infer freshness from an HTTP response alone.
