## 1. Audit and regressions
- [x] Compare the reported Desktop sequence and mobile projection read-only.
- [x] Audit native queue operations and record the missing verified Desktop refresh/claim path.
- [x] Add failing synthetic chronology and shared-queue behavioral checks.

## 2. Implement
- [x] Add bounded ordered timeline paging and addressable activity details.
- [x] Render inline named subagent events and the current command.
- [x] Integrate the source queue with safe legacy journal handling.
- [x] Add Mobile queued-item Send now with durable identity and pause preservation.
- [x] Enable native queued-item Send now and Desktop refresh/conflict recovery.
- [x] Replace the queue header/cards with traced compact pills and preserve fallback recovery controls.
- [x] Prepare an explicit common-daemon transport with access controls and no observation resume.
- [x] Prove common-daemon native queue IDs/change notifications with two clients in the Luna test chat.
- [x] Supersede the special-launch proposal with the authorized existing-peer path; verify real Desktop cache/claim actions without restart or chat navigation.

## 3. Verify and deliver
- [x] Run backend, JVM, OpenSpec and Android UI checks.
- [x] Validate Mobile Send now, retry deduplication and paused neighbors in the Luna test chat.
- [x] Validate the shared native queue in both clients without Desktop navigation.
- [x] Verify signed upgrade and preserve pairing, drafts and pending operations.
- [x] Update contracts, decisions and handoff for the previously published Mobile queue baseline.
- [x] Publish the shared-queue APK after the real Desktop gate and signed upgrade pass (0.11.2; downloaded asset hash matches).
