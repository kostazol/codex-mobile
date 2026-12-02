# One top boundary for history paging

Per-turn event controls let earlier summary turns appear above unloaded source
intervals. Paging then inserts events in the middle of the visible conversation.
The user requests one top boundary, explicit loading feedback, a load-earlier
button and paging from an actual upward-history gesture.

Render a contiguous source window ending at the current tail. Complete its nearest
event gap before exposing older turns, then request older turn metadata. Keep the
existing authenticated bounded read APIs, source identities and native APK UI.
