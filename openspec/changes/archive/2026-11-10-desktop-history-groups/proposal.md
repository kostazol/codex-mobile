# Desktop conversation hierarchy

The user now selects Desktop as the history interaction reference: completed
requests expose the user message and final answer first, with intermediate work
below a disclosure, contiguous tool runs grouped inside it, and individual command
details below each tool row. Keep native UI and the existing source contracts.

Add nested, independently saved tool disclosures, localized action summaries and
source timestamps. Preserve top-only pagination, question/image/child boundaries,
read-only access and bounded command/output copy. No execution, diff undo or
Desktop navigation is introduced.
