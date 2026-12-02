# Draft: authenticated goal control through the current Desktop owner

Not submitted. Preferred destination: a technical comment on
[openai/codex#41766](https://github.com/openai/codex/issues/41766), rather than a
duplicate request. The following text is sanitized for public review.

---

I would like to add a concrete remote/mobile use case for the owner-synchronized
goal control requested here.

An authenticated companion client should be able to pause or resume an existing
Desktop-owned goal through a supported interface, with the same semantics as
the Desktop button. Returning to the PC is disruptive when a goal's missing
input or external dependency can be resolved from a phone.

`thread/goal/set` already exists. The missing piece in our setup is safe access
to the running owner's command path, rather than a new goal setter or removal
of single-writer protection.

### Tested environment and reproduction

- Windows Desktop package 26.1027.3384.0, embedded app 26.1027.30824, bundled
  CLI 0.166.0-alpha.5.1.
- Separately managed App Server daemon 0.166.0 via `codex app-server proxy`.
- Investigation on 2026-11-01; dedicated synthetic threads for mutations.

Two connections to the same managed daemon can update a goal's status. With
independent servers sharing the same Codex home, the original server retains
the writer and the second rejects explicit user-origin changes, including a
status-only update, with:

```text
-32603 failed to record goal instruction: thread <synthetic-id> already has an active writer
```

The separately tested `thread/resume`, goal clear and same-objective replacement
do not provide an ownership-preserving workaround. No working conversation was
deleted, no owner was killed/restarted, and no model generation was launched.
These probes are not end-to-end mobile resume acceptance.

This Desktop installation uses its own stdio App Server processes; a separately
connected managed-daemon client does not join those owners. The Desktop-local
peer surface we inspected has no typed goal mutation handler. The public
App Server schema has no owner-forwarding parameter.

### Desired supported contract

1. An authenticated, explicitly user-authorized caller can address the existing
   thread and ask its current owner to apply a goal status change.
2. Resume preserves thread, objective, goal identity, usage, token budget, pending
   input, approvals and in-memory state. No fork, recreation or forced takeover.
3. Acknowledgement means the owner applied the transition; updates reach other
   clients. Unsupported capability and stale-goal cases return explicit errors.
   Native continuation evidence remains separate from status acknowledgement.
4. Goal identity/revision preconditions prevent a delayed resume from overwriting
   a newer user pause, replacement or completion. Related: #56148.
5. Existing permission, quota and safety boundaries remain effective. Resuming
   must not approve outstanding requests or reset an exhausted budget.

The mobile symptom is also reported in #33954 and #57637. Those reports do not
prove the API root cause or universal absence of controls. The original Android
build we inspected contains conditional Pause/Resume UI and a goal-set request
implementation; runtime availability on each host was not verified. This
request concerns a supported owner-routed integration contract. Related
transport discussion: #54683.

If an equivalent supported interface already exists, please point us to its
authentication, capability and ownership contract so we can validate it without
bypassing the current Desktop writer.
