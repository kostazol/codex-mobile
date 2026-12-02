## ADDED Requirements

### Requirement: Reviewed public dependency admission
Runtime dependency updates SHALL pin reviewed versions with registry integrity,
retain unrelated lock entries and existing contracts, and remove obsolete advisory
exceptions. Fresh checks SHALL disclose only public package coordinates and fail
closed on incomplete results. Reviewed version matches are not proof of an exploit.

#### Scenario: Replace reviewed vulnerable versions
- **WHEN** Ajv and the raw tokenizer are updated to reviewed fixed versions
- **THEN** the four obsolete exact advisory entries are removed, unrelated secret exceptions remain unchanged and fresh public package checks report no matching advisories.

#### Scenario: Upgrade a dependency API
- **WHEN** a new tokenizer factory changes its Node stream API
- **THEN** the adapter preserves byte-mode writes, original projection bounds and existing serialized rich-input/Android journeys before delivery.
