using System.Globalization;
using CodexMobile.Host;

namespace CodexMobile.Bridge;

internal static class UiText
{
    private static bool Russian => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru";
    public static string Text(string english, string russian) => Russian ? russian : english;
    public static string RestartInSharedMode => Text("Restart in shared mode…", "Перезапустить в общем режиме…");
    public static string RestartBridge => Text("Restart Bridge", "Перезапустить Bridge");
    public static string RestartDesktop => Text("Restart Desktop…", "Перезапустить Desktop…");
    public static string UntestedAppServer(string version) => Text(
        $"App Server {version} has not been tested with this version of Bridge.",
        $"App Server {version} не тестировался с этой версией Bridge.");
    public static string CompatibilityUnknown => Text(
        "Shared-mode compatibility is unverified for these versions.",
        "Совместимость этих версий в общем режиме ещё не подтверждена.");
    public static string CompatibilityVerified(DateOnly date) => Text(
        $"Shared-mode compatibility verified on {date:d}.",
        $"Совместимость в общем режиме подтверждена {date:d}.");
    public static string CompatibilityIncompatible(string? fixedVersion) => fixedVersion is null
        ? Text("This shared configuration needs Bridge changes.", "Для этой связки в общем режиме нужны изменения Bridge.")
        : Text($"This shared configuration requires Bridge {fixedVersion}.", $"Для этой связки в общем режиме требуется Bridge {fixedVersion}.");
    public static string DesktopConnection(DesktopConnectionState state) => state.Mode switch
    {
        DesktopMode.Shared => Text($"Codex Desktop {state.Version} opened in shared mode.", $"Codex Desktop {state.Version} открыт в общем режиме."),
        DesktopMode.Ordinary when state.Updated => SharedDesktopUpdate(state.Version!),
        DesktopMode.Ordinary => Text($"Codex Desktop {state.Version} is running in ordinary mode. To use it from Mobile, finish Desktop work and choose Restart in shared mode.",
            $"Codex Desktop {state.Version} открыт в обычном режиме. Для работы с телефона завершите работу в Desktop и выберите «Перезапустить в общем режиме»."),
        _ when state.Running => Text("Desktop shared mode is unverified. The Start button is unavailable while Desktop is open in either mode.",
            "Общий режим Desktop не подтверждён. Кнопка запуска недоступна, пока Desktop открыт в любом режиме."),
        _ => Text("Desktop shared mode is unverified.", "Общий режим Desktop не подтверждён.")
    };
    public static string SharedDesktopUpdate(Version version) => Text(
        $"Codex Desktop {version} reopened outside shared mode. Finish work in Desktop, then choose Restart in shared mode in Bridge to restore Mobile sending.",
        $"Codex Desktop {version} открылся вне общего режима. Завершите работу в Desktop и выберите в Bridge «Перезапустить в общем режиме», чтобы восстановить отправку с телефона.");
    public static string Phase(BridgePhase phase, bool sharedProfile) => phase switch
    {
        BridgePhase.Ready when sharedProfile => Text("Bridge connected to App Server", "Bridge подключён к App Server"),
        BridgePhase.Ready => Text("Connected to ChatGPT Desktop", "Подключено к ChatGPT Desktop"),
        BridgePhase.Starting => Text("Starting bridge…", "Запуск подключения…"),
        BridgePhase.WaitingForCodex when sharedProfile => Text("Waiting for shared App Server", "Ожидание общего App Server"),
        BridgePhase.WaitingForCodex => Text("Waiting for ChatGPT Desktop", "Ожидание ChatGPT Desktop"),
        BridgePhase.Recovering => Text("Recovering bridge…", "Восстановление подключения…"),
        BridgePhase.Conflict => Text("Another bridge owns this port or state", "Порт или данные заняты другим сервером"),
        BridgePhase.Error => Text("Bridge needs attention", "Требуется проверка подключения"),
        _ => Text("Bridge is stopped", "Подключение остановлено")
    };
}
