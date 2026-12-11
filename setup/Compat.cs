using System.Text.Json;

namespace NebulaCommander.Setup;

/// <summary>Service meta: version + the API range it serves.</summary>
public sealed record ServiceMeta(string Version, int ApiVersion, int MinAppApiVersion);

/// <summary>App meta: version + the API it speaks and the oldest service API it needs.</summary>
public sealed record AppMeta(string Version, int AppApiVersion, int RequiresServiceApi);

/// <summary>One downloadable service release from the manifest.</summary>
public sealed record ServiceRelease(ServiceMeta Meta, string Url, string Sha256);

/// <summary>Same rules as ncclient/core/components.py (nebula-commander-service).</summary>
public static class Compat
{
    public static bool Compatible(ServiceMeta service, AppMeta? app) =>
        app is null ||
        (service.MinAppApiVersion <= app.AppApiVersion &&
         app.AppApiVersion <= service.ApiVersion &&
         service.ApiVersion >= app.RequiresServiceApi);

    /// <summary>Stable X.Y.Z only; anything else (pre-release, build metadata) is null.</summary>
    public static Version? ParseVersion(string? v)
    {
        if (string.IsNullOrWhiteSpace(v)) return null;
        v = v.Trim();
        if (v.StartsWith('v')) v = v[1..];
        var parts = v.Split('.');
        if (parts.Length != 3 || !parts.All(p => p.Length > 0 && p.All(char.IsAsciiDigit))) return null;
        return new Version(int.Parse(parts[0]), int.Parse(parts[1]), int.Parse(parts[2]));
    }

    /// <summary>
    /// What to do about the service for this app.
    /// Keep: the installed service already works with the app. Install: this release
    /// (the newest compatible one). Fail: no compatible service is available.
    /// </summary>
    public sealed record Decision(string Action, ServiceRelease? Release, string? Reason)
    {
        public static Decision Keep() => new("keep", null, null);
        public static Decision Install(ServiceRelease r) => new("install", r, null);
        public static Decision Fail(string reason) => new("fail", null, reason);
    }

    public static Decision DecideService(ServiceMeta? installed, AppMeta app, IReadOnlyList<ServiceRelease> available)
    {
        if (installed is not null && Compatible(installed, app)) return Decision.Keep();

        var installedVersion = installed is null ? null : ParseVersion(installed.Version);
        var best = available
            .Select(r => (r, v: ParseVersion(r.Meta.Version)))
            .Where(x => x.v is not null && Compatible(x.r.Meta, app))
            .OrderByDescending(x => x.v)
            .FirstOrDefault();
        if (best.r is null)
            return Decision.Fail("No released service version is compatible with this app.");
        // The service MSI refuses downgrades, so a compatible-but-older release can't replace a newer
        // installed service that no longer supports this app.
        if (installedVersion is not null && best.v! <= installedVersion)
            return Decision.Fail($"The installed service ({installed!.Version}) no longer supports this app, " +
                                 "and no newer compatible service is available. Use a newer Nebula Commander setup.");
        return Decision.Install(best.r);
    }

    public static bool UrlAllowed(string url) =>
        !url.Contains("..", StringComparison.Ordinal) && AllowedPrefixes.Any(p => url.StartsWith(p, StringComparison.Ordinal));

    // Mirrors COMPONENT_ASSET_PREFIXES in ncclient/core/updates.py.
    public static readonly string[] AllowedPrefixes =
    {
        "https://github.com/nebula-commander/nebula-commander-distribution/releases/download/",
        "https://pkgs.nebulacommander.com/downloads/",
    };

    /// <summary>The service releases (newest entry + history) that ship the given asset key.</summary>
    public static List<ServiceRelease> ParseServiceReleases(JsonElement manifest, string assetKey)
    {
        var result = new List<ServiceRelease>();
        if (!manifest.TryGetProperty("components", out var comps) ||
            !comps.TryGetProperty("service", out var service)) return result;

        void Add(JsonElement e)
        {
            if (!e.TryGetProperty("assets", out var assets) || !assets.TryGetProperty(assetKey, out var asset)) return;
            var version = e.GetProperty("version").GetString() ?? "";
            if (ParseVersion(version) is null) return;
            var url = asset.GetProperty("url").GetString() ?? "";
            var sha = asset.GetProperty("sha256").GetString() ?? "";
            if (!UrlAllowed(url) || sha.Length != 64 || !sha.All(Uri.IsHexDigit)) return;
            result.Add(new ServiceRelease(
                new ServiceMeta(version, e.GetProperty("api_version").GetInt32(), e.GetProperty("min_app_api_version").GetInt32()),
                url, sha.ToLowerInvariant()));
        }

        Add(service);
        if (service.TryGetProperty("history", out var history) && history.ValueKind == JsonValueKind.Array)
            foreach (var h in history.EnumerateArray()) Add(h);
        return result;
    }
}
