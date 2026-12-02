# Preserve existing user journeys across implementation changes

Queue Edit disappeared when the Desktop adapter narrowed supported rich input.
Tests validated text-only or independently fabricated UI capability flags, and
one assertion codified the loss. Introduce an independent accepted-feature
baseline, actual executed-case gates, production-adapter queue contract fixtures
consumed by native tests, and CI coverage of the production source and scoped
features. Do not change the shipped APK or production service for this test task.
