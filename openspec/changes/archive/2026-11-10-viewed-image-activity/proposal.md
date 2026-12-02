# Show native viewed-image activity

The Desktop source emits imageView items, but Mobile drops them. Preserve them as
chronological activity with an opaque image descriptor. Render a compact native
disclosure, thumbnail below it and the existing explicit image preview. Preserve
unavailable rows, scoped authentication, media bounds, paging and private caches.
This follows the user's Desktop capture, not complete original mobile UI parity.
