# Быстрый старт · Quick start

[Главная / Home](Home.md) · [English](#english)

## Русский

Понадобятся компьютер с Windows x64, Codex Desktop, среды .NET 10 и телефон с Android. [Требования к Windows](https://github.com/kostazol/codex-mobile/blob/main/docs/windows-installer.md#install-prerequisites-separately)

1. Скачайте стабильные версии [Windows Setup 0.11.150](https://github.com/kostazol/codex-mobile/releases/download/v0.11.150/CodexMobileSetup.exe) и [APK 0.11.150](https://github.com/kostazol/codex-mobile/releases/download/v0.11.150/codex-mobile-0.11.150.apk). Установите Bridge, откройте его из меню «Пуск» и выберите **Запустить в общем режиме**. Если Desktop уже работает, сохраните активную работу перед перезапуском. Установщик предложит настроить App Server, если его нет.
2. Установите APK и откройте Codex Mobile на телефоне. В Bridge откройте **Телефоны → Добавить** и проверьте HTTPS-адрес, доступный телефону.
3. Нажмите **Создать QR-код**. На телефоне выберите **Сканировать QR-код**, отсканируйте его и подтвердите адрес в течение пяти минут. Чтобы использовать ссылку или ввести код вручную, в Bridge выберите **Подключить без камеры**.

### Как выбрать адрес

- **Дома или в VPN.** Используйте HTTPS-адрес Bridge, доступный в этой сети. Android должен доверять сертификату.
- **Через интернет.** Настройте публично доступный HTTPS на своём роутере или прокси. При динамическом белом IP DDNS даёт постоянное имя. При CGNAT используйте доступный VPN или другой маршрут до ПК.
- **Границы доступа.** Публичному адресу нужны маршрут проверки состояния и API для телефона. Администрирование оставьте внутри ПК. [Настройка HTTPS](https://github.com/kostazol/codex-mobile/blob/main/docs/windows-installer.md#https-for-the-phone)

Пока вы пользуетесь приложением, ПК должен быть включён. [Настроить уведомления](Push-Notifications.md) · [Что делать, если подключение не получилось](Troubleshooting.md) · [Демо Windows и Android](https://github.com/kostazol/codex-mobile#see-it-in-action)

## English

You will need a Windows x64 PC, Codex Desktop, the .NET 10 runtimes, and an Android phone. [Windows requirements](https://github.com/kostazol/codex-mobile/blob/main/docs/windows-installer.md#install-prerequisites-separately)

1. Download the stable [Windows Setup 0.11.150](https://github.com/kostazol/codex-mobile/releases/download/v0.11.150/CodexMobileSetup.exe) and [Android APK 0.11.150](https://github.com/kostazol/codex-mobile/releases/download/v0.11.150/codex-mobile-0.11.150.apk). Install Bridge, open it from Start, and choose **Start in shared mode**. Save active Desktop work before restarting it. Setup offers to provision App Server if it is missing.
2. Install the APK and open Codex Mobile on your phone. In Bridge, open **Phones → Add** and check the HTTPS address your phone can reach.
3. Choose **Create QR code**. On your phone, tap **Scan QR code**, scan it and confirm the address within five minutes. To use a link or enter the code manually, choose **Connect without a camera** in Bridge.

Use trusted HTTPS on your LAN or VPN. For access over the internet, set up a reachable public HTTPS edge. A DDNS hostname gives a dynamic public IP a stable name. Keep PC administration private. [HTTPS setup](https://github.com/kostazol/codex-mobile/blob/main/docs/windows-installer.md#https-for-the-phone)

Keep the PC on while using the app. [Set up notifications](Push-Notifications.md#english) · [Connection troubleshooting](Troubleshooting.md) · [Windows and Android demos](https://github.com/kostazol/codex-mobile#see-it-in-action)
