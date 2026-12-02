# Desktop writer handoff

The reported chat was created through the installed Bridge. The managed Codex
daemon owned the writer while Desktop could read the saved history. Desktop's
`thread/resume` reported `already has an active writer`. A catalog entry and
project assignment therefore establish visibility independently of execution.

In Desktop observation mode, supported mobile commands prefer a current Desktop
coordinator. The fallback still handles chats without a coordinator and uses the
managed Codex daemon's usual inactivity delay, which defaults to 60 seconds.
The Bridge releases only its own subscription on the native connection generation that
opened it. Same-chat command holds defer release. A fresh runtime and latest
turn check, complete empty native queue, inactive goal check and final idle
read precede unsubscribe. A run with a terminal turn retains a 45-second grace
for completion Push observation and durable admission. A new fork can yield
without waiting for Push from history it inherited.

Two isolated Codex CLI 0.169.0 processes reproduced the refusal, then resumed
the same saved chat after the owning connection unsubscribed. A foreign
unsubscribe left the first writer in place. Loopback fixture tests also
reproduced missed interactive tool requests and an acknowledged queued item
missing after premature unsubscribe. The native API has no atomic queue
read-and-unload call. Other native clients can retain subscriptions. Preserving
the daemon delay gives existing clients the usual reconnect window after a proxy
disconnect, which also removes the connection's subscriptions.

An installed Bridge from before this change can release an existing chat after
the native run settles. Check the live queue and other daemon activity, stop
only the installed Bridge backend, wait until the existing daemon has unloaded
the chat, then open the same ID in Desktop. Start the Bridge with its existing
settings and confirm Desktop ownership and backend readiness.
