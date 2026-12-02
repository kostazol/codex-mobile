using CodexMobile.Server.Hosting;

if (args.Length > 0 && args[0] == CodexHookCommand.ObserveSwitch)
{
    Environment.ExitCode = await CodexHookCommand.ObserveAsync(args[1..], Console.OpenStandardInput);
    return;
}
if (args.Length > 0 && args[0] == CodexHookCommand.DefinitionSwitch)
{
    Environment.ExitCode = CodexHookCommand.WriteDefinition(args[1..], Environment.ProcessPath, Console.Out);
    return;
}
if (args.Length > 0 && args[0] == "--push-relay")
{
    await using var relay = PushRelayHost.Build(args[1..]); await relay.RunAsync(); return;
}
if (args.Length > 0 && args[0] == "--storage-backup")
{
    using var cancelled = new CancellationTokenSource();
    ConsoleCancelEventHandler cancel = (_, signal) => { signal.Cancel = true; cancelled.Cancel(); };
    Console.CancelKeyPress += cancel;
    try { Environment.ExitCode = await StateBackupCommand.RunAsync(args[1..], Console.Out, Console.Error, cancelled.Token); }
    finally { Console.CancelKeyPress -= cancel; }
    return;
}
await using var app = ServerApplication.Build(args);
await app.RunAsync();

public partial class Program;
