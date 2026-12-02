# Direct C# mobile ingress

Remove the PC-only Nginx and Windows portproxy hops from the owner's public
mobile ingress while preserving the existing router HTTPS origin, mobile API,
state, queues, pairing and thin Bridge supervision. Expose an optional explicit
C# unicast listener restricted to configured immediate peers and mobile routes.
Keep all private PC administration on loopback and all other hosted applications
unchanged. Do not infer Android read-recovery acceptance from this hosting change.
