using System.Globalization;
using CodexMobile.Host;

namespace CodexMobile.Bridge;

internal static class UiText
{
    private static bool Russian => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru";
    public static string Text(string english, string russian) => Russian ? russian : english;
    public static string Phase(BridgePhase phase) => phase switch
    {
        BridgePhase.Ready => Text("Connected to ChatGPT Desktop", "Подключено к ChatGPT Desktop"),
        BridgePhase.Starting => Text("Starting bridge…", "Запуск подключения…"),
        BridgePhase.WaitingForCodex => Text("Waiting for ChatGPT Desktop", "Ожидание ChatGPT Desktop"),
        BridgePhase.Recovering => Text("Recovering bridge…", "Восстановление подключения…"),
        BridgePhase.Conflict => Text("Another bridge owns this port or state", "Порт или данные заняты другим сервером"),
        BridgePhase.Error => Text("Bridge needs attention", "Требуется проверка подключения"),
        _ => Text("Bridge is stopped", "Подключение остановлено")
    };
}
