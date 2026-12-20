# Codex Mobile

[Read in English](README.md)

**Открывайте чаты Codex с Windows на Android.** С телефона можно следить за задачей, читать ответы, отправлять уточнения и сохранять файлы из чата. На компьютере остаётся тот же разговор.

[Скачать APK для Android](https://github.com/kostazol/codex-mobile/releases/download/v0.11.117-preview.1/codex-mobile-0.11.117.apk) · [Скачать установщик Bridge для Windows](https://github.com/kostazol/codex-mobile/releases/download/v0.11.97-preview.1/CodexMobileSetup.exe) · [Все релизы](https://github.com/kostazol/codex-mobile/releases)

## Как это работает

Телефон подключается по HTTPS **напрямую к Windows Bridge на вашем компьютере**. Для связи телефона с ПК серверы OpenAI не нужны. Codex работает на компьютере и отправляет запросы к модели через настроенного на нём провайдера. Пока вы пользуетесь приложением, компьютер должен быть включён.

Дома или через VPN используйте HTTPS-адрес, доступный телефону. Для подключения через интернет нужен доступный извне белый IP и HTTPS на роутере или прокси. Если белый IP меняется, DDNS даёт телефону постоянное имя. [Как настроить HTTPS](docs/windows-installer.md#https-for-the-phone)

## Как начать

Понадобится ПК с Windows x64, Codex Desktop и средами .NET 10. [Требования к установке](docs/windows-installer.md#install-prerequisites-separately)

1. **На Windows** запустите `CodexMobileSetup.exe`. Установщик добавит Bridge в меню «Пуск». Откройте **Codex Mobile Bridge** и нажмите **Запустить в общем режиме**. Если Codex Desktop уже открыт в обычном режиме, сохраните работу перед перезапуском в общем режиме. [Что нужно для установки](docs/windows-installer.md)
2. **В Bridge** откройте **Телефоны → Добавить**, проверьте HTTPS-адрес и скопируйте одноразовую ссылку для привязки.
3. **На Android** установите APK. Откройте Codex Mobile, нажмите **Вставить ссылку** и подтвердите привязку. Теперь можно открыть чат с компьютера.

## Короткое демо

- [Bridge на Windows (MP4)](docs/demo/windows-bridge.mp4) показывает окно Bridge и форму добавления телефона с примером настроек.
- [Codex Mobile на Android (MP4)](docs/demo/android.mp4) показывает экран привязки и открытие чата на эмуляторе Android.

В обоих роликах используются тестовые данные.

## Подписка, API и история чатов

**Платная подписка ChatGPT не обязательна.** Codex на ПК может работать со входом через ChatGPT или через поддерживаемый API. Например, Bridge работает с заранее настроенным API-провайдером `codex-lb` без входа в ChatGPT. Провайдер настраивается на компьютере, а телефон привязывается как обычно. Доступ к моделям и оплата зависят от провайдера. [Как подключить Bridge к API](docs/windows-installer.md#install-prerequisites-separately) · [Как оплачивается API OpenAI](https://help.openai.com/en/articles/9039756-managing-billing-for-chatgpt-and-the-api-platform)

**При смене аккаунта Codex телефон остаётся привязанным.** Адрес Bridge и проброс на роутере относятся к компьютеру, поэтому настраивать их заново не нужно. Смена входа сама по себе не стирает историю Codex на ПК. Какие чаты можно открыть, зависит от текущего профиля и провайдера. [Привязка телефона и смена аккаунта](docs/operations.md#signing-updates-and-rollback)

Если нужны фоновые уведомления, для них можно отдельно настроить Push-ретранслятор. [Как включить уведомления](docs/push-service.md#ask-an-agent-to-set-up-push)

[Документация проекта и инструкции для разработки](README.md#project-documentation)
