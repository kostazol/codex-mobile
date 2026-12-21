# API-провайдеры

[Главная](Home.md) · [Быстрый старт](Quick-Start.md) · [Как это работает](How-It-Works.md) · [English](#english)

## Через кого Codex обращается к модели

В обычной настройке можно войти в Codex через ChatGPT на ПК. Для работы через поддерживаемый API платная подписка ChatGPT не обязательна. Настройте провайдера на компьютере и привяжите телефон к Bridge как обычно. Набор моделей, лимиты и оплата зависят от доступа у выбранного провайдера. Для ключа OpenAI API оплата учитывается отдельно от ChatGPT. [Провайдеры в настройках Codex](https://learn.chatgpt.com/docs/config-file/config-advanced#custom-model-providers) · [Оплата OpenAI API](https://help.openai.com/en/articles/9039756-managing-billing-for-chatgpt-and-the-api-platform)

## Какие проекты помогают в настройке

- **Codex Custom Provider** — отдельная утилита для Windows. Она проверяет подключение к API-провайдеру и настраивает его в Codex Desktop. Утилита умеет работать с codex-lb. [Релизы Codex Custom Provider](https://github.com/kostazol/codex-custom-provider/releases/tag/v1.6.6)
- **codex-lb** — исходный открытый проект Soju06. Он предоставляет совместимый с OpenAI API, обновляет сведения о доступных моделях и показывает статистику использования. [Исходный проект](https://github.com/Soju06/codex-lb)
- **codexLB-up** — поддерживаемый Lok3rn3t форк codex-lb. Рекомендуем его как вариант с обновляемым каталогом моделей. Фактический набор моделей определяется возможностями настроенного провайдера и доступом к нему. [Релизы codexLB-up](https://github.com/Lok3rn3t/codexLB-up/releases)

### Первый запуск Codex Custom Provider 1.6.6

- **На новом ПК** введите адрес провайдера и API‑ключ вручную. В файле `connection.json` из ZIP адрес пустой.
- **На уже настроенном ПК** запустите утилиту под тем же пользователем Windows. Она подхватит адрес из локальных настроек или профиля и предложит использовать сохранённый ключ. Если оба параметра уже сохранены, вводить их повторно не нужно.

## Использование с Codex Mobile

1. Подготовьте совместимый API на ПК. Проверьте соединение и список моделей в Codex Desktop. Если нужен графический мастер настройки, используйте Codex Custom Provider.
2. Если у вас настроен `codex-lb` без входа в ChatGPT, используйте документированный режим Bridge для этой конфигурации. Он работает с чатами, использующими настроенный провайдер. Возможности ChatGPT, которым нужен вход, например отображение квоты ChatGPT и диктовка через её аккаунт, в этом режиме недоступны. [Настройка Bridge для локального провайдера](https://github.com/kostazol/codex-mobile/blob/main/docs/windows-installer.md#install-prerequisites-separately)
3. Привяжите Android к HTTPS-адресу Bridge. Ключ провайдера настраивается на ПК. Для телефона используется отдельная одноразовая ссылка Bridge. [Быстрый старт](Quick-Start.md)

## English

[Home](Home.md#english) · [Quick start](Quick-Start.md#english) · [How it works](How-It-Works.md#english)

### Which service answers model requests

In the default setup you can sign in to Codex with ChatGPT on your PC. A paid ChatGPT subscription is optional when using a supported API setup. Configure the provider on the PC and pair the phone with Bridge as usual. Models, limits and billing depend on the access your provider gives you. OpenAI API key usage is billed separately from ChatGPT. [Codex provider configuration](https://learn.chatgpt.com/docs/config-file/config-advanced#custom-model-providers) · [OpenAI API billing](https://help.openai.com/en/articles/9039756-managing-billing-for-chatgpt-and-the-api-platform)

### Projects that help you set it up

- **Codex Custom Provider** is a separate Windows utility. It checks the provider connection and configures it for Codex Desktop. It works with codex-lb. [Codex Custom Provider releases](https://github.com/kostazol/codex-custom-provider/releases/tag/v1.6.6)
- **codex-lb** is the original open-source project by Soju06. It offers an OpenAI-compatible API, updates model availability, and shows usage in a dashboard. [Upstream project](https://github.com/Soju06/codex-lb)
- **codexLB-up** is Lok3rn3t's maintained fork of codex-lb. We recommend it as an option with an updated model catalog. Actual model availability depends on the provider you configure and your access to it. [codexLB-up releases](https://github.com/Lok3rn3t/codexLB-up/releases)

### First launch of Codex Custom Provider 1.6.6

- **On a new PC**, enter the provider address and API key manually. The ZIP ships with a blank address in `connection.json`.
- **On a configured PC**, run the utility as the same Windows user. It loads the address from the local settings or profile and offers to reuse the saved API key. Both values can be reused when already saved.

### Using a provider with Codex Mobile

1. Set up a compatible API on the PC. Check the connection and model list in Codex Desktop. Use Codex Custom Provider if you want a graphical setup utility.
2. If you have configured `codex-lb` without a ChatGPT sign-in, follow the documented Bridge mode for that setup. It works with chats using the configured provider. ChatGPT account features, such as ChatGPT quota and account-based dictation, are unavailable in this mode. [Bridge setup for a local provider](https://github.com/kostazol/codex-mobile/blob/main/docs/windows-installer.md#install-prerequisites-separately)
3. Pair Android with Bridge at its HTTPS address. The provider key is configured on the PC. The phone uses a separate one-time Bridge link. [Quick start](Quick-Start.md#english)
