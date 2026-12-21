# Разработка с агентом · Develop with an agent

[Главная / Home](Home.md) · [English](#english)

## Русский

Нужны Git, доступ к репозиторию и агент с терминалом. Откройте рабочую копию в агенте и сформулируйте задачу. Инструкции, команда установки инструментов, версии зависимостей и правила проверок уже лежат в репозитории.

> Прочитай AGENTS.md. Подготовь инструменты штатной командой проекта, собери тестовую версию и проверь изменение в изолированном окружении. Покажи результат проверок.

Сценарий `bootstrap` подбирает и устанавливает нужные инструменты для выбранной работы. Для UI-проверок используется `--ui`, для Windows Bridge и C# используется `--desktop`. Проект использует свои каталоги и зафиксированные версии. Рабочий Bridge обновляется отдельно по описанной процедуре.

```powershell
.\scripts\mobile.ps1 bootstrap --ui
.\scripts\mobile.ps1 doctor
node scripts/mobile.mjs validation plan
node scripts/mobile.mjs validation run --functional-only
```

Агент начинает с OpenSpec, контракта API и существующих тестов. План проверки выбирается по изменённым файлам. Присылайте pull request с описанием того, что изменилось и как это проверено. Идеи и замечания можно оставить в Issues. [AGENTS.md](https://github.com/kostazol/codex-mobile/blob/main/AGENTS.md) · [Инструменты](https://github.com/kostazol/codex-mobile/blob/main/docs/tooling.md) · [Проверки](https://github.com/kostazol/codex-mobile/blob/main/docs/test-validation.md) · [Issues](https://github.com/kostazol/codex-mobile/issues)

## English

Open a checkout in an agent with terminal access and describe the task. The repository provides agent instructions, a tool bootstrapper, locked tool versions, and a verification workflow.

> Read AGENTS.md, set up the tools with the project wrapper, build an isolated preview, and verify the change. List the checks that ran and their results.

Use the Windows or Linux project wrapper. Bootstrap prepares the tools for the selected work, including `--ui` for the emulator or `--desktop` for C# and Bridge. Start with OpenSpec, the API contract, and existing tests. The impact plan selects checks from the diff. Pull requests with reproducible checks and ideas in Issues are welcome. [AGENTS.md](https://github.com/kostazol/codex-mobile/blob/main/AGENTS.md) · [Tool registry](https://github.com/kostazol/codex-mobile/blob/main/docs/tooling.md) · [Validation](https://github.com/kostazol/codex-mobile/blob/main/docs/test-validation.md) · [Issues](https://github.com/kostazol/codex-mobile/issues)
