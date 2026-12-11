using System.Security.Principal;
using NebulaCommander.Setup;

// NebulaCommanderSetup.exe [/quiet] [/migrate-legacy] [/service-msi <path>] [/log <path>]
//   /quiet            no UI; results via exit code (see ExitCodes)
//   /migrate-legacy   replace an older combined (0.9.x) installation without asking
//   /service-msi      install this service MSI instead of fetching one (offline installs)
//   /log              also write the log to this file
bool quiet = false, migrate = false;
string? serviceMsi = null, logPath = null;
for (var i = 0; i < args.Length; i++)
{
    switch (args[i].ToLowerInvariant())
    {
        case "/quiet": case "/q": case "/qn": case "-quiet": quiet = true; break;
        case "/migrate-legacy": migrate = true; break;
        case "/service-msi" when i + 1 < args.Length: serviceMsi = args[++i]; break;
        case "/log" when i + 1 < args.Length: logPath = args[++i]; break;
    }
}

logPath ??= Path.Combine(Path.GetTempPath(), "NebulaCommanderSetup.log");
void Log(string line)
{
    var text = $"{DateTime.Now:s} {line}";
    try { File.AppendAllText(logPath, text + Environment.NewLine); } catch (IOException) { }
    if (quiet) Console.Error.WriteLine(text);
}

using var identity = WindowsIdentity.GetCurrent();
if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
{
    Log("Administrator rights are required.");
    return ExitCodes.NotAdmin;
}

int rc;
try
{
    rc = await new Installer(new Options(quiet, migrate, serviceMsi, logPath), Log).RunAsync(CancellationToken.None);
}
catch (Exception e)
{
    Log($"Unexpected error: {e}");
    rc = ExitCodes.Failed;
}

if (!quiet)
{
    if (rc is ExitCodes.Ok or ExitCodes.RebootRequired) Ui.Info(rc == ExitCodes.RebootRequired ? "Nebula Commander is installed. Restart Windows to finish." : "Nebula Commander is installed.");
    else if (rc != ExitCodes.LegacyInstalled) Ui.Error($"Setup did not complete (code {rc}). Details: {logPath}");
}
return rc;
