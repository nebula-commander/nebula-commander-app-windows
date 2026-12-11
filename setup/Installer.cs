using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace NebulaCommander.Setup;

public static class ExitCodes
{
    public const int Ok = 0, Failed = 1, NotAdmin = 10, ManifestFailed = 11, LegacyInstalled = 12,
        NoCompatibleService = 13, DownloadFailed = 14, ServiceInstallFailed = 15, AppInstallFailed = 16,
        RebootRequired = 3010;
}

public sealed record Options(bool Quiet, bool MigrateLegacy, string? ServiceMsi, string? LogPath);

public sealed class Installer
{
    private const string AssetKey = "windows-amd64";
    private readonly Options _o;
    private readonly Action<string> _log;

    public Installer(Options o, Action<string> log) { _o = o; _log = log; }

    public static AppMeta LoadAppMeta()
    {
        var asm = typeof(Installer).Assembly;
        using var s = asm.GetManifestResourceStream("app-compat.json")
            ?? throw new InvalidOperationException("app-compat.json is not embedded");
        using var doc = JsonDocument.Parse(s);
        var version = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        version = version.Split('+')[0];
        return new AppMeta(version, doc.RootElement.GetProperty("app_api_version").GetInt32(),
                           doc.RootElement.GetProperty("requires_service_api").GetInt32());
    }

    public async Task<int> RunAsync(CancellationToken ct)
    {
        var app = LoadAppMeta();
        _log($"Nebula Commander setup (app {app.Version}, app API {app.AppApiVersion}, needs service API >= {app.RequiresServiceApi})");

        // 1. The combined installer of 0.9.x can't coexist with the split ones.
        var legacy = MsiInterop.RelatedProducts(MsiInterop.LegacyUpgradeCode);
        if (legacy.Count > 0)
        {
            if (!_o.MigrateLegacy)
            {
                _log("An older combined Nebula Commander installation was found. Re-run with /migrate-legacy to replace it " +
                     "(its settings and enrollment are kept).");
                if (_o.Quiet) return ExitCodes.LegacyInstalled;
                if (!Ui.Confirm("An older Nebula Commander installation was found.\n\nReplace it with the new service + app " +
                                "installation? Your settings and enrollment are kept.")) return ExitCodes.LegacyInstalled;
            }
            foreach (var pc in legacy)
            {
                _log($"Removing the combined installation {pc}");
                var rc = await RunMsiexecAsync(new[] { "/x", pc, "/qn", "/norestart" }, ct);
                if (rc is not (0 or 3010 or 1641)) { _log($"Removing it failed (msiexec {rc})."); return ExitCodes.ServiceInstallFailed; }
            }
        }

        // 2. The service.
        var installed = MsiInterop.InstalledService();
        _log(installed is null ? "Service: not installed" : $"Service: {installed.Version} (API {installed.ApiVersion}, serves apps >= {installed.MinAppApiVersion})");
        string? serviceMsi = _o.ServiceMsi;
        var reboot = false;
        if (serviceMsi is null)
        {
            if (installed is not null && Compat.Compatible(installed, app))
            {
                _log("The installed service works with this app.");
            }
            else
            {
                var rc = await InstallServiceFromManifestAsync(installed, app, ct);
                if (rc is ExitCodes.RebootRequired) reboot = true; else if (rc != 0) return rc;
            }
        }
        else
        {
            _log($"Installing the service from {serviceMsi}");
            var rc = await RunMsiexecAsync(MsiArgs(serviceMsi, "service"), ct);
            if (rc is not (0 or 3010 or 1641)) return ExitCodes.ServiceInstallFailed;
            reboot |= rc != 0;
        }

        // 3. The app, from the MSI embedded in this exe.
        var appMsi = ExtractAppMsi();
        if (appMsi is null) { _log("This is a development build: no app installer is embedded."); return ExitCodes.AppInstallFailed; }
        try
        {
            _log("Installing the app");
            var rc = await RunMsiexecAsync(MsiArgs(appMsi, "app"), ct);
            if (rc is not (0 or 3010 or 1641)) { _log($"The app installer failed (msiexec {rc})."); return ExitCodes.AppInstallFailed; }
            reboot |= rc != 0;
        }
        finally { TryDelete(appMsi); }

        _log("Done.");
        return reboot ? ExitCodes.RebootRequired : ExitCodes.Ok;
    }

    private async Task<int> InstallServiceFromManifestAsync(ServiceMeta? installed, AppMeta app, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("NebulaCommanderSetup/" + app.Version);
        Compat.Decision decision;
        try
        {
            var manifest = await Manifest.FetchAsync(http, Manifest.Url, UpdateKeys.Production, ct);
            decision = Compat.DecideService(installed, app, Compat.ParseServiceReleases(manifest, AssetKey));
        }
        catch (Exception e) when (e is HttpRequestException or InvalidDataException or JsonException or TaskCanceledException)
        {
            _log($"Could not read the signed update manifest: {e.Message}");
            return ExitCodes.ManifestFailed;
        }
        if (decision.Action == "keep") return 0;
        if (decision.Action == "fail") { _log(decision.Reason!); return ExitCodes.NoCompatibleService; }

        var release = decision.Release!;
        _log($"Downloading the service {release.Meta.Version}");
        var msi = Path.Combine(Path.GetTempPath(), $"NebulaCommanderService-{release.Meta.Version}.msi");
        try
        {
            await using (var src = await http.GetStreamAsync(release.Url, ct))
            await using (var dst = File.Create(msi)) await src.CopyToAsync(dst, ct);
            var sha = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(msi, ct))).ToLowerInvariant();
            if (sha != release.Sha256) { _log("The downloaded service installer does not match the signed manifest - discarded."); return ExitCodes.DownloadFailed; }
        }
        catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException)
        {
            _log($"Download failed: {e.Message}");
            TryDelete(msi);
            return ExitCodes.DownloadFailed;
        }
        try
        {
            var rc = await RunMsiexecAsync(MsiArgs(msi, "service"), ct);
            if (rc is 0) return 0;
            if (rc is 3010 or 1641) return ExitCodes.RebootRequired;
            _log($"The service installer failed (msiexec {rc}).");
            return ExitCodes.ServiceInstallFailed;
        }
        finally { TryDelete(msi); }
    }

    private string[] MsiArgs(string msi, string name)
    {
        var log = Path.Combine(Path.GetTempPath(), $"NebulaCommander-{name}-install.log");
        return new[] { "/i", msi, _o.Quiet ? "/qn" : "/qb", "/norestart", "/l*v", log };
    }

    private static string? ExtractAppMsi()
    {
        using var s = typeof(Installer).Assembly.GetManifestResourceStream("NebulaCommanderApp.msi");
        if (s is null) return null;
        var path = Path.Combine(Path.GetTempPath(), $"NebulaCommanderApp-{Guid.NewGuid():N}.msi");
        using var f = File.Create(path);
        s.CopyTo(f);
        return path;
    }

    private async Task<int> RunMsiexecAsync(IEnumerable<string> args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe")) { UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("msiexec did not start");
        await p.WaitForExitAsync(ct);
        return p.ExitCode;
    }

    private static void TryDelete(string path) { try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
}
