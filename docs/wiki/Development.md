# Разработка с агентом · Develop with an agent

[Главная / Home](Home.md) · [English](#english)

## Русский

Нужны Git, доступ к репозиторию и агент с терминалом. Откройте корень рабочей копии в Codex или Antigravity и сформулируйте задачу. Оба агента автоматически читают `AGENTS.md`.

> Собери тестовую версию для Android.

Сценарий `bootstrap` подбирает и устанавливает нужные инструменты для выбранной работы. Для UI-проверок используется `--ui`, для Windows Bridge и C# используется `--desktop`. Проект использует свои каталоги и зафиксированные версии. Рабочий Bridge обновляется отдельно по описанной процедуре.

```powershell
.\scripts\mobile.ps1 bootstrap --ui
.\scripts\mobile.ps1 doctor
node scripts/mobile.mjs validation plan --summary
node scripts/mobile.mjs validation run --functional-only --summary
```

Агент начинает с OpenSpec, контракта API и существующих тестов. План проверки выбирается по изменённым файлам. Присылайте pull request с описанием того, что изменилось и как это проверено. Идеи и замечания можно оставить в Issues. [AGENTS.md](https://github.com/kostazol/codex-mobile/blob/main/AGENTS.md) · [Инструменты](https://github.com/kostazol/codex-mobile/blob/main/docs/tooling.md) · [Проверки](https://github.com/kostazol/codex-mobile/blob/main/docs/test-validation.md) · [Issues](https://github.com/kostazol/codex-mobile/issues)

## English

Open the repository root in [Codex](https://learn.chatgpt.com/docs/agent-configuration/agents-md) or [Antigravity](https://antigravity.google/docs/rules/) and describe the task. Both load the same `AGENTS.md` automatically. Keep project instructions there so a change applies to both agents.

> Build an Android preview.

The agent can set up local tools and run the relevant checks. Publishing a release requires a separate request. Tool permissions still apply. When switching agents, open the same checkout and describe what to continue. The next agent checks the diff and the project handoff before resuming.

Use the Windows or Linux project wrapper. Bootstrap prepares the tools for the selected work, including `--ui` for the emulator or `--desktop` for C# and Bridge. Start with OpenSpec, the API contract, and existing tests. The impact plan selects checks from the diff. Pull requests with reproducible checks and ideas in Issues are welcome. [AGENTS.md](https://github.com/kostazol/codex-mobile/blob/main/AGENTS.md) · [Tool registry](https://github.com/kostazol/codex-mobile/blob/main/docs/tooling.md) · [Validation](https://github.com/kostazol/codex-mobile/blob/main/docs/test-validation.md) · [Issues](https://github.com/kostazol/codex-mobile/issues)
