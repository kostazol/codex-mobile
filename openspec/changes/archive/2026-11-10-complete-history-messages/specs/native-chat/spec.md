## ADDED Requirements

### Requirement: Complete conversation message text
Agent and user message text SHALL remain complete in summary, ordered and grouped
history reads. Final agent answers SHALL NOT be shortened to a preview. Page
budgets SHALL paginate between whole events; an individual large message SHALL
remain whole. Hard source/transport admission failures SHALL be explicit errors
rather than successful shortened messages. Closed group bodies SHALL still load
only on expansion, with top continuation and exact source identity retained.

#### Scenario: A final answer exceeds the former text and page preview limits
- **WHEN** a final answer contains a long Markdown table, Unicode text or links
- **THEN** its complete ending reaches Android, renders and copies without loss,
  including through grouped history and explicit group disclosure.

#### Scenario: A structured reply exceeds its existing card limits
- **WHEN** its complete source envelope cannot fit the structured history card
- **THEN** the ordinary message retains the complete envelope rather than hiding
  its remainder behind an unavailable PC-only preview.

#### Scenario: Upgrade from a shortened cached projection
- **WHEN** Android revalidates an older history or timeline projection
- **THEN** it performs a full read instead of reusing that projection through 304.

