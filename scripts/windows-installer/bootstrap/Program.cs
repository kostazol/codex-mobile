using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;

[assembly: AssemblyTitle("Codex Mobile Setup")]
[assembly: AssemblyProduct("Codex Mobile Setup")]

internal static class Program
{
    public static int Main(string[] args)
    {
        try
        {
            using (Stream payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("CodexMobileSetup.Payload.zip"))
            {
                if (payload == null) throw new InvalidOperationException("This Setup executable does not contain an installer payload.");
                string staging = Path.Combine(Path.GetTempPath(), "CodexMobileSetup-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(staging);
                try
                {
                    using (var archive = new ZipArchive(payload, ZipArchiveMode.Read)) archive.ExtractToDirectory(staging);
                    return RunInstaller(staging, args);
                }
                finally { CleanStaging(staging); }
            }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("Codex Mobile Setup failed: " + error.Message);
            return 1;
        }
    }

    private static int RunInstaller(string staging, string[] args)
    {
        string powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var arguments = new StringBuilder("-NoProfile -ExecutionPolicy Bypass -File ");
        arguments.Append(QuoteArgument(Path.Combine(staging, "install.ps1")));
        foreach (string argument in args) arguments.Append(' ').Append(QuoteArgument(argument));
        var command = new ProcessStartInfo(powershell, arguments.ToString()) { UseShellExecute = false };
        command.EnvironmentVariables.Remove("PSModulePath");
        using (Process installer = Process.Start(command))
        {
            if (installer == null) throw new InvalidOperationException("Windows PowerShell did not start.");
            installer.WaitForExit();
            return installer.ExitCode;
        }
    }

    // Windows argv parsing consumes backslashes before quotes. Preserve them and
    // the argument boundary, including in a path ending in a backslash.
    private static string QuoteArgument(string argument)
    {
        var value = new StringBuilder().Append('"');
        int slashes = 0;
        foreach (char character in argument)
        {
            if (character == '\\') { slashes++; continue; }
            value.Append('\\', character == '"' ? slashes * 2 + 1 : slashes).Append(character);
            slashes = 0;
        }
        return value.Append('\\', slashes * 2).Append('"').ToString();
    }

    private static void CleanStaging(string staging)
    {
        try { Directory.Delete(staging, true); }
        catch (IOException) { Console.Error.WriteLine("Setup could not remove temporary files at " + staging + "."); }
        catch (UnauthorizedAccessException) { Console.Error.WriteLine("Setup could not remove temporary files at " + staging + "."); }
    }
}
