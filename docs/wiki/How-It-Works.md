# Как устроен Codex Mobile

[Главная](Home.md) · [Быстрый старт](Quick-Start.md) · [API-провайдеры](API-Providers.md) · [English](#english)

## Один чат на ПК и телефоне

**Android → HTTPS → Windows Bridge → Codex на ПК → провайдер модели.** Телефон обращается к Bridge по вашему адресу. На компьютере Bridge и Codex Desktop в общем режиме подключены к одному Codex App Server. Поэтому в Android можно открыть тот же чат, увидеть ход работы, ответить на вопрос или поставить сообщение в очередь. Файлы рабочего проекта остаются на ПК. Телефон получает данные открытых чатов и файлы, которые вы запросили.

Провайдер модели настраивается в Codex на ПК. Если выбран OpenAI, запросы к модели получает OpenAI. При подключении через совместимый API запросы идут через настроенного провайдера. Уведомления о завершении работы можно включить отдельно через Push-реле. [API-провайдеры](API-Providers.md) · [Фоновые уведомления](https://github.com/kostazol/codex-mobile/blob/main/docs/push-service.md)

## Привязка телефона относится к ПК

Bridge выдаёт короткоживущую одноразовую ссылку. После привязки Android сохраняет реквизиты подключения в защищённом хранилище. Доступ конкретному телефону можно отозвать в Bridge. На вашем HTTPS-адресе доступны запросы телефона, а служебное управление остаётся на ПК. [Настройка HTTPS](https://github.com/kostazol/codex-mobile/blob/main/docs/windows-installer.md#https-for-the-phone)

При смене аккаунта Codex сохраняет историю на компьютере, а Bridge сохраняет адрес и привязку телефона. Доступность чатов определяется текущим профилем и провайдером. Bridge сбрасывает временные данные прежнего профиля и приостанавливает восстановление отложенных сообщений до подтверждения пользователя. [Привязка и смена аккаунта](https://github.com/kostazol/codex-mobile/blob/main/docs/operations.md#signing-updates-and-rollback)

## На какие интерфейсы опирается Bridge

Codex App Server — открытый интерфейс, который OpenAI документирует для приложений с доступом к чатам, событиям, подтверждениям и отправке сообщений. Bridge работает с управляемым App Server, а Windows Setup подготавливает запуск обычного Codex Desktop в общем режиме. Codex Mobile — самостоятельный проект. Совместимость с конкретной версией Desktop и его локальными интерфейсами проверяется отдельно. [Документация App Server](https://learn.chatgpt.com/docs/app-server) · [Запуск Desktop через Bridge](https://github.com/kostazol/codex-mobile/blob/main/docs/windows-installer.md)

## Как проверяются обновления

- **Bridge сохраняет подключение.** В ходе совместимого обновления Setup проверяет установленный App Server, сохраняет состояние Bridge и привязки телефонов и оставляет предыдущий пакет для отката.
- **Видно, какие версии проверены.** Публичный каталог показывает точные сочетания версий Bridge, Codex Desktop и App Server. Bridge отмечает новое сочетание как непроверенное. Подтверждённая несовместимость отображается в приложении.
- **Чтение и отправку проверяют отдельно.** Помимо открытия истории проверяются реальная отправка, прохождение очереди и сохранение привязок в условиях соответствующей проверки. Набор работающих функций зависит от версии. Например, у встроенного Browser Use в общем режиме есть отдельные ограничения.

[Каталог совместимости](https://github.com/kostazol/codex-mobile/blob/main/compatibility/windows-shared.json) · [Что проверяют после обновления](https://github.com/kostazol/codex-mobile/blob/main/docs/desktop-compatibility.md) · [Обновление и восстановление Bridge](https://github.com/kostazol/codex-mobile/blob/main/docs/windows-installer.md#install-a-bridge-update)

## English

[Home](Home.md#english) · [Quick start](Quick-Start.md#english) · [API providers](API-Providers.md#english)

### One chat on your PC and phone

**Android → HTTPS → Windows Bridge → Codex on your PC → model provider.** The phone connects to Bridge at your address. In shared mode, Bridge and Codex Desktop use the same local Codex App Server. Open the same chat on Android to follow progress, answer a question, or queue a message. The project files stay on the PC. The phone receives the chat data and files you ask to open.

Codex on the PC uses the model provider you configure. If you choose OpenAI, OpenAI handles the model requests. A compatible API setup sends requests through its configured provider. You can set up a separate Push relay for background notifications. [API providers](API-Providers.md#english) · [Push setup](https://github.com/kostazol/codex-mobile/blob/main/docs/push-service.md)

### Pairing belongs to the PC

Bridge issues a short-lived, one-time pairing link. After pairing, Android keeps its connection credentials in protected storage. Bridge lets you revoke an individual phone's access. Your HTTPS address serves the phone, while Bridge administration stays on the PC. [HTTPS setup](https://github.com/kostazol/codex-mobile/blob/main/docs/windows-installer.md#https-for-the-phone)

Changing the Codex account leaves history on the PC and preserves the Bridge address and phone pairing. The active profile and provider determine which chats you can open. Bridge clears the previous profile's temporary data and pauses recovery of queued messages until the user confirms. [Pairing and account changes](https://github.com/kostazol/codex-mobile/blob/main/docs/operations.md#signing-updates-and-rollback)

### The interfaces Bridge uses

Codex App Server is the open interface OpenAI documents for applications that need conversations, events, approvals and message sending. Bridge uses the managed App Server, while Windows Setup prepares the standard Codex Desktop app to launch in shared mode. Codex Mobile is an independent project. Compatibility with each version of Desktop and its local interfaces is tested separately. [App Server documentation](https://learn.chatgpt.com/docs/app-server) · [Launching Desktop through Bridge](https://github.com/kostazol/codex-mobile/blob/main/docs/windows-installer.md)

### How updates are verified

- **Bridge preserves the connection.** During a compatible update, Setup checks the installed App Server, retains Bridge state and phone pairings, and keeps the previous package available for rollback.
- **You can see which versions are tested.** The public catalog records exact Bridge, Codex Desktop and App Server combinations. Bridge marks a new combination as unverified. Confirmed incompatibility appears in the app.
- **Reading and sending are checked separately.** The relevant checks cover opening history, sending a message, the queue actually running, and pairing continuity. Feature availability depends on the version. The built-in Browser Use host, for example, has separate shared-mode limits.

[Compatibility catalog](https://github.com/kostazol/codex-mobile/blob/main/compatibility/windows-shared.json) · [Checks after an update](https://github.com/kostazol/codex-mobile/blob/main/docs/desktop-compatibility.md) · [Bridge updates and recovery](https://github.com/kostazol/codex-mobile/blob/main/docs/windows-installer.md#install-a-bridge-update)
