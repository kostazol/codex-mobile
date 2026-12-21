# Push-уведомления · Push notifications

[Главная / Home](Home.md) · [Быстрый старт / Quick start](Quick-Start.md) · [English](#english)

## Русский

Оставьте Codex работать на ПК и уберите телефон. Android сообщит, когда работа в чате завершится или Codex попросит ваш ответ. Уведомления приходят и при закрытом Codex Mobile. Нажмите на уведомление, чтобы открыть нужный чат на том ПК, откуда оно пришло.

### Что работает сразу после установки

- **Если на Bridge уже настроен Push**, привяжите телефон. Откройте **Настройки → Уведомления**, включите **Получать уведомления** для нужного ПК, разрешите уведомления в Android и нажмите **Проверка уведомлений**. Своих аккаунтов Firebase и Cloudflare для этого шага не требуется.
- **Если Push на Bridge ещё не настроен**, чат, история и файлы сразу доступны по вашему подключению к ПК. Чтобы добавить фоновые уведомления, один раз настройте реле по инструкции ниже. Тот же APK получит настройки Push от привязанного Bridge.

Windows Setup **v0.11.97-preview.1** из [быстрого старта](Quick-Start.md) подходит для обычного подключения, а для Push с текущим публичным APK нужен Bridge, который передаёт Android настройки Firebase. Если у вас эта версия Bridge, попросите агента собрать и установить Setup из актуальных исходников с сохранением привязок. [Релиз v0.11.97-preview.1](https://github.com/kostazol/codex-mobile/releases/tag/v0.11.97-preview.1) · [Сборка Windows Setup](https://github.com/kostazol/codex-mobile/blob/main/docs/windows-installer.md#build-and-test)

### Как уведомление доходит до телефона

**Bridge на ПК → Push-реле в Cloudflare → Firebase Cloud Messaging → Android.** Bridge шифрует данные уведомления, Android расшифровывает их после доставки. Cloudflare и Firebase обрабатывают зашифрованные данные и служебные идентификаторы для доставки. Текст переписки, файлы и ключи доступа в уведомление не передаются. При нажатии приложение загружает чат напрямую с вашего ПК по настроенному адресу. [Как устроено подключение](How-It-Works.md) · [Протокол Push](https://github.com/kostazol/codex-mobile/blob/main/docs/push-service.md#protocol-and-trust)

### Как подключить собственное реле

Собственное реле даёт вам контроль над облачными проектами, доступами и квотами. Оно работает в **вашем аккаунте Cloudflare** (Workers и D1) и отправляет уведомления из **вашего проекта Firebase**. Для реле подойдёт адрес `workers.dev` от Cloudflare. Арендовать отдельный сервер или покупать домен для реле не потребуется. [Адрес от Cloudflare](https://developers.cloudflare.com/workers/configuration/routing/workers-dev/)

Для первого развёртывания нужны **аккаунт Google** с правом настроить Firebase и отправку FCM в Google Cloud, а также **аккаунт Cloudflare** с правом создавать Worker и базу D1. Создайте аккаунты при необходимости. Откройте репозиторий Codex Mobile в агенте на том Windows-ПК, где работает Bridge, и отправьте ему этот запрос. Когда агент попросит, войдите в Google и Cloudflare в браузере и подтвердите доступ к нужным проектам. [Руководство по настройке](https://github.com/kostazol/codex-mobile/blob/main/docs/push-service.md#ask-an-agent-to-set-up-push)

```text
Настрой Push для моего Codex Mobile по docs/push-service.md. Проверь версию
установленного Bridge и моего APK. Если для Push нужен новый Bridge, собери
Windows Setup из актуальных исходников и обнови мой Bridge с сохранением
привязок. Используй моё существующее реле, если оно уже настроено. Иначе
разверни Firebase Cloud Messaging и Cloudflare Workers + D1 в моих аккаунтах
на бесплатных тарифах. Позови меня для входа или выбора проекта. Настрой
Bridge и проверь доставку и открытие нужного чата на отдельном эмуляторе Android.
```

### Бесплатные лимиты

| Сервис | Что входит |
| --- | --- |
| Cloudflare Workers Free | 100 000 запросов в сутки на аккаунт и 10 мс процессорного времени на вызов. [Лимиты Workers](https://developers.cloudflare.com/workers/platform/limits/) |
| Cloudflare D1 Free | 5 млн прочитанных и 100 000 записанных строк в сутки, 500 МБ на одну базу и 5 ГБ суммарно на аккаунт. [Тарифы D1](https://developers.cloudflare.com/d1/platform/pricing/) · [Лимиты D1](https://developers.cloudflare.com/d1/platform/limits/) |
| Firebase Cloud Messaging | Отправка бесплатна на тарифе Spark. Стандартная квота HTTP v1 составляет 600 000 сообщений в минуту на проект, также действуют ограничения на одно устройство. [Тарифы Firebase](https://firebase.google.com/docs/projects/billing/firebase-pricing-plans) · [Квоты FCM](https://firebase.google.com/docs/cloud-messaging/throttling-and-quotas) |

Реле тратит квоты на регистрацию телефонов, проверку статуса и доставку, поэтому число запросов и строк отличается от числа уведомлений. При исчерпании суточных лимитов Workers или D1 соответствующие операции останавливаются до сброса квоты. Использование модели оплачивается отдельно по условиям вашего [провайдера](API-Providers.md).

ПК должен быть включён и подключён к интернету. Для FCM нужны [сервисы Google Play](https://firebase.google.com/docs/cloud-messaging/android/get-started) на телефоне. Если Android принудительно остановил приложение, откройте его снова. Если уведомления видны, но не слышны, проверьте тихие часы и системные настройки уведомлений. Если уведомление пришло, а чат не открылся, проверьте доступ телефона к адресу Bridge или подключитесь к своему VPN. [Устранение неполадок](Troubleshooting.md)

## English

[Home](Home.md#english) · [Quick start](Quick-Start.md#english)

Leave Codex working on your PC and put your phone away. Android lets you know when work in a chat finishes or Codex needs a reply, even while Codex Mobile is closed. Tap the alert to open the right chat on the PC that sent it.

### What works out of the box

- **If your Bridge already has Push configured**, pair your phone. Open **Settings → Notifications**, turn on **Receive notifications** for that PC, grant Android notification permission, and send a **Test notification**. You can do this without your own Firebase or Cloudflare accounts.
- **If your Bridge has no Push setup yet**, chats, history, and files are available over your connection to the PC. Set up a relay once to add background alerts. The same APK receives Push settings from the paired Bridge.

Windows Setup **v0.11.97-preview.1** in the [quick start](Quick-Start.md#english) supports the basic connection. Push with the current public APK requires a Bridge that supplies Android with Firebase settings. If you have this Bridge version, ask your agent to build and install Setup from the current source while preserving your pairings. [v0.11.97-preview.1 release](https://github.com/kostazol/codex-mobile/releases/tag/v0.11.97-preview.1) · [Build Windows Setup](https://github.com/kostazol/codex-mobile/blob/main/docs/windows-installer.md#build-and-test)

### How alerts reach your phone

**Bridge on your PC → Cloudflare Push relay → Firebase Cloud Messaging → Android.** The Bridge encrypts the alert data and Android decrypts it on delivery. Cloudflare and Firebase handle the encrypted data and delivery identifiers. Message text, files, and access credentials stay outside the alert payload. Tapping the alert loads the chat directly from your PC at the address you configured. [How the connection works](How-It-Works.md#english) · [Push protocol](https://github.com/kostazol/codex-mobile/blob/main/docs/push-service.md#protocol-and-trust)

### Set up your own relay

Your own relay gives you control over the cloud projects, access, and quotas. It runs in **your Cloudflare account** using Workers and D1 and sends through **your Firebase project**. You can use the `workers.dev` address provided by Cloudflare. The relay needs no rented server or purchased domain. [Cloudflare relay address](https://developers.cloudflare.com/workers/configuration/routing/workers-dev/)

For a first deployment you need a **Google account** with permission to set up Firebase and FCM sending in Google Cloud, plus a **Cloudflare account** with permission to create a Worker and a D1 database. Create the accounts if needed. Open the Codex Mobile repository with your agent on the Windows PC running the Bridge and paste this request. When prompted, sign in to Google and Cloudflare in your browser and authorize access for the intended projects. [Setup guide](https://github.com/kostazol/codex-mobile/blob/main/docs/push-service.md#ask-an-agent-to-set-up-push)

```text
Set up Push for my Codex Mobile using docs/push-service.md. Check my installed
Bridge version and APK. If Push requires a newer Bridge, build Windows Setup
from the current source and update my Bridge while preserving its pairings.
Reuse my existing relay if configured. Otherwise deploy Firebase Cloud
Messaging and Cloudflare Workers with D1 in my accounts on their free plans.
Prompt me to sign in or choose a project. Configure the Bridge and verify
delivery and opening the right chat on a separate Android emulator.
```

### Free plan limits

| Service | Included usage |
| --- | --- |
| Cloudflare Workers Free | 100,000 requests per account per day and 10 ms of CPU time per invocation. [Workers limits](https://developers.cloudflare.com/workers/platform/limits/) |
| Cloudflare D1 Free | 5 million rows read and 100,000 rows written per day, 500 MB per database, and 5 GB of total storage per account. [D1 pricing](https://developers.cloudflare.com/d1/platform/pricing/) · [D1 limits](https://developers.cloudflare.com/d1/platform/limits/) |
| Firebase Cloud Messaging | Sending is free on the Spark plan. HTTP v1 defaults to 600,000 messages per project per minute, with separate per-device limits. [Firebase pricing](https://firebase.google.com/docs/projects/billing/firebase-pricing-plans) · [FCM quotas](https://firebase.google.com/docs/cloud-messaging/throttling-and-quotas) |

The relay uses quota for registration, status checks, and delivery, so request and row counts differ from the number of alerts. If you reach a Workers or D1 daily limit, the affected operations pause until the quota resets. Your [model provider](API-Providers.md#english) sets any separate charges for using the model.

Keep the PC on and connected to the internet. FCM requires [Google Play services](https://firebase.google.com/docs/cloud-messaging/android/get-started) on the phone. If Android force-stops the app, open it again. If alerts appear without sound, check quiet hours and Android's notification settings. If you get an alert but the chat fails to open, check that your phone can reach the Bridge address or connect to your VPN. [Troubleshooting](Troubleshooting.md#english)
