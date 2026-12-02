# Complete system-language presentation and regression coverage

## Why

R09 found app-owned voice states, recovery actions and accessibility descriptions
that remain English. The existing direct-literal test passes because labels flow
through variables and conditional expressions. Existing menu/resource checks do
not exercise this behavior. Extraction exclusions and plural candidates also need
explicit review; current no-backup/cache placement is not an observed data leak.

## What changes

- Reproduce the mixed-language voice journey in shipped native components with
  English and unsupported-locale controls, preserving retry/input/send semantics.
- Use paired resources and structured app-owned error presentation without
  changing wire sentinels or source/user/model/plugin/transcript content.
- Strengthen label/accessibility, format/plural and no-forced-locale checks;
  preserve every accepted check and add meaningful dynamic-label mutation cases.
- Add explicit Android 12+ cloud/device extraction exclusions while retaining
  the private storage key, filenames, stable package and upgrade behavior.

## Scope

R09 only. R10 dependency updates and R08 release optimization follow separately.
No production restart, model message, phone installation or publication.
