# Помощь с подключением · Troubleshooting

[Главная / Home](Home.md) · [English](#english)

## Русский

| Что видно | Что проверить |
| --- | --- |
| Телефон не открывает адрес | Откройте свой HTTPS-адрес на телефоне в нужной сети. Проверьте DNS, доступность ПК и доверие к сертификату. Если Wi‑Fi работает, а мобильная сеть нет, проверьте внешний маршрут. |
| Ссылка не принимается | Сверьте адрес, создайте новую одноразовую ссылку в **Телефоны → Добавить** и вставьте её в приложение. Она действует пять минут. |
| История читается, а сообщение не отправляется | Посмотрите режим Desktop и совместимость App Server в Bridge. Чтение и отправка проверяются отдельно. Завершите активную работу перед переходом в общий режим. |
| Сменили аккаунт и изменился список чатов | Проверьте активный профиль Codex и провайдера на ПК. Привязка телефона сохраняется, а доступные чаты зависят от источника. |
| Не приходят фоновые уведомления | Проверьте настройку Push на Bridge, переключатель для этого ПК в приложении и разрешение Android. [Пошаговая настройка Push](Push-Notifications.md) |
| Телефон потерян | Отзовите устройство из списка телефонов в Bridge. |

Для сообщения об ошибке полезны версии Android APK, Windows Bridge, Desktop и App Server, короткое описание и шаг, на котором не удалось продолжить. Перед публикацией уберите ключи, одноразовые ссылки и текст частных чатов. [Сообщить об ошибке](https://github.com/kostazol/codex-mobile/issues/new) · [Полное руководство](https://github.com/kostazol/codex-mobile/blob/main/docs/operations.md)

## English

| What you see | What to check |
| --- | --- |
| Android cannot reach the address | Open the HTTPS address from the phone's network. Check DNS, reachability, and certificate trust. If Wi‑Fi works but mobile data does not, check the internet route. |
| Pairing link is rejected | Confirm the address and create a fresh one-time link under **Phones → Add**. It expires after five minutes. |
| History loads but sending fails | Check Desktop mode and App Server compatibility in Bridge. Sending and reading are verified separately. Finish active work before switching to shared mode. |
| Chat list changes after sign-in | Check the active Codex profile and provider on the PC. The phone stays paired. Available chats depend on the source. |
| Background notifications are missing | Check the Bridge Push setup, the setting for that PC in the app, and Android's notification permission. [Push setup](Push-Notifications.md#english) |
| A phone is lost | Revoke that device from the Phones list in Bridge. |

When reporting a problem, include the Android, Bridge, Desktop, and App Server versions and the smallest steps to reproduce it. Remove keys, pairing links, and private chat content. [Open an issue](https://github.com/kostazol/codex-mobile/issues/new) · [Operations guide](https://github.com/kostazol/codex-mobile/blob/main/docs/operations.md)
