# Что даёт Codex Mobile · Why Codex Mobile

[Главная / Home](Home.md) · [English](#english)

## Русский

| Вам нужно | Как помогает Codex Mobile |
| --- | --- |
| Отойти от компьютера, пока агент работает | Откройте текущий чат на Android, посмотрите ход работы, ответьте на вопрос и отправьте следующее сообщение. |
| Узнать о результате, не открывая чат | Получите уведомление о завершении работы или запросе ответа. Нажатие откроет нужный чат. [Как включить Push](Push-Notifications.md) |
| Продолжить разговор без пересказа | Телефон и Desktop открывают один чат на вашем ПК. Проекты, история и доступные файлы приходят из Codex. |
| Забрать результат на телефон | Откройте файл из чата или сохраните его в выбранную папку. Видно размер файла, ход загрузки и результат. |
| Подключаться через свою сеть | Используйте локальную сеть, VPN или собственный HTTPS-адрес. Связь между телефоном и Bridge идёт напрямую. |
| Переключать рабочий и личный ПК | Сохраните несколько подключений и переключайтесь между ними. Данные и настройки подключения хранятся отдельно для каждого ПК. |
| Менять аккаунт или способ доступа к модели | Привязка телефона относится к ПК. Смена входа оставляет привязку и настройки сети на месте. Провайдера модели выбираете в Codex на ПК. |

### Чем отличается от codex-web

codex-web работает в браузере. Браузер загружает веб-интерфейс и держит связь с сервером codex-web через WebSocket. [Архитектура codex-web](https://github.com/0xcaff/codex-web/blob/92156d1ef9bec702cb76e2dc5275877f715eb987/ARCHITECTURE.md)

В нашей прежней установке codex-web после сна телефона порой приходилось ждать, пока браузер заново откроет интерфейс и восстановит связь с ПК. Фоновые уведомления тоже было сложнее настроить. Web Push зависел от разрешений и подписки в браузере. [Как загружалась прежняя веб-версия](https://github.com/kostazol/codex-mobile/blob/main/docs/reference/codex-web-local-integration-20261030.md#why-the-pwa-can-still-start-slowly) · [Как в ней работал Push](https://github.com/kostazol/codex-mobile/blob/main/docs/reference/push-transports-20261030.md#local-codex-web-fork-read-only-inspection)

- **Открываете установленное приложение.** Все экраны уже в APK. Если недавно открытый чат сохранился на телефоне, его можно читать, пока восстанавливается связь. Свежая история, отправка и файлы идут напрямую по HTTPS API Windows Bridge.
- **Уведомления приходят как в других приложениях Android.** Когда Push настроен на Bridge, Android может показать уведомление при закрытом чате. Нажатие открывает нужный разговор. [Как включить Push](Push-Notifications.md)

### Чем отличается от официального Remote

В официальном Remote соединение проходит через инфраструктуру OpenAI, а устройства входят в один аккаунт и рабочее пространство. В Codex Mobile вы сами задаёте маршрут до ПК и привязываете Android к Bridge. Это удобно, если вы уже пользуетесь своей сетью, VPN или API-провайдером. Нужно один раз настроить HTTPS-адрес, доступный телефону. [Как устроен официальный Remote](https://learn.chatgpt.com/docs/remote-connections) · [Как подключиться](Quick-Start.md)

### Где находится работа

Codex выполняет задачи в рабочей среде на ПК. На Android видны разрешённые для этого устройства чаты и файлы. Настроенный провайдер получает запросы к модели. Фоновые уведомления можно настроить отдельно. [Схема подключения](How-It-Works.md)

## English

| When you want to | Codex Mobile lets you |
| --- | --- |
| Step away while the agent is working | Check the current chat, answer a question, or send a follow-up on Android. |
| Know when the agent is done without opening the chat | Get an Android notification when Codex finishes or needs your input. Tap it to open the chat. [Enable Push](Push-Notifications.md#english) |
| Continue without repeating the context | Open the same PC chat from Android and Desktop, with its projects, history, and available files. |
| Take a result with you | Preview or save a chat file. See its confirmed size, download progress, and result. |
| Connect on your own terms | Reach Bridge directly over HTTPS through your LAN, VPN, or internet address. |
| Switch between work and personal PCs | Keep multiple PC connections with their own settings and saved state. |
| Change your sign-in or model provider | Keep the phone paired to its PC. Choose the supported model provider in Codex on that PC. |

### How it differs from codex-web

codex-web runs in a browser. The browser loads the web interface and connects to the codex-web host over WebSocket. [codex-web architecture](https://github.com/0xcaff/codex-web/blob/92156d1ef9bec702cb76e2dc5275877f715eb987/ARCHITECTURE.md)

In our earlier codex-web setup, returning after the phone had been asleep sometimes meant waiting for the browser to reload the interface and reconnect to the PC. Background alerts were also harder for us to set up because Web Push depended on the browser's permission and subscription. [How the previous web app loaded](https://github.com/kostazol/codex-mobile/blob/main/docs/reference/codex-web-local-integration-20261030.md#why-the-pwa-can-still-start-slowly) · [How its Push worked](https://github.com/kostazol/codex-mobile/blob/main/docs/reference/push-transports-20261030.md#local-codex-web-fork-read-only-inspection)

- **Open the installed app.** All screens ship in the APK. If the phone has a recent saved copy of the chat, you can read it while the app reconnects. Fresh history, messages, and files use the Windows Bridge HTTPS API directly.
- **Get regular Android notifications.** Once Push is set up on Bridge, Android can notify you with the chat closed. Tap the alert to open the conversation. [Enable Push](Push-Notifications.md#english)

### How it differs from official Remote

Official Remote uses OpenAI infrastructure and the same ChatGPT account and workspace across devices. Codex Mobile gives you an Android app paired to your own Bridge and lets you choose the route to your PC. This is useful with an existing VPN, your own HTTPS address, or a supported API setup. Set up an address the phone can reach once. [Official Remote](https://learn.chatgpt.com/docs/remote-connections) · [Connection guide](Quick-Start.md)

### Where the work happens

Codex runs tasks in your PC workspace. Your paired phone sees the chats and files it is authorized to access. Model requests go to the configured provider. Background notifications can be set up separately. [Connection diagram](How-It-Works.md)
