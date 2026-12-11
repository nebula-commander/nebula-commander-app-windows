using System.Text;
using System.Text.Json;
using NebulaCommander.Setup;
using Xunit;

public class CompatTests
{
    static ServiceMeta Svc(string v, int api, int min) => new(v, api, min);
    static AppMeta App(int api = 2, int requires = 2) => new("0.2.0", api, requires);
    static ServiceRelease Rel(string v, int api, int min) => new(Svc(v, api, min), "https://pkgs.nebulacommander.com/downloads/x.msi", new string('a', 64));

    [Fact] public void CompatibleServiceIsKept() =>
        Assert.Equal("keep", Compat.DecideService(Svc("0.10.0", 2, 1), App(), new[] { Rel("0.11.0", 3, 2) }).Action);

    [Fact] public void MissingServiceInstallsNewestCompatible()
    {
        var d = Compat.DecideService(null, App(), new[] { Rel("0.9.9", 1, 1), Rel("0.10.0", 2, 1), Rel("0.11.0", 3, 3) });
        Assert.Equal("install", d.Action);
        Assert.Equal("0.10.0", d.Release!.Meta.Version);   // 0.11.0 no longer serves app API 2
    }

    [Fact] public void OldIncompatibleServiceIsUpgraded()
    {
        var d = Compat.DecideService(Svc("0.9.9", 1, 1), App(), new[] { Rel("0.10.0", 2, 1) });
        Assert.Equal("install", d.Action);
    }

    [Fact] public void NoCompatibleReleaseFails() =>
        Assert.Equal("fail", Compat.DecideService(null, App(api: 5, requires: 5), new[] { Rel("0.10.0", 2, 1) }).Action);

    [Fact] public void NewerIncompatibleInstalledServiceIsNotDowngraded()
    {
        var d = Compat.DecideService(Svc("0.12.0", 4, 4), App(), new[] { Rel("0.10.0", 2, 1) });
        Assert.Equal("fail", d.Action);
    }

    [Theory]
    [InlineData("1.2.3", true)] [InlineData("v1.2.3", true)] [InlineData("1.2.3-rc1", false)]
    [InlineData("1.2", false)] [InlineData("", false)] [InlineData("1.2.x", false)]
    public void ParsesStableVersionsOnly(string v, bool ok) => Assert.Equal(ok, Compat.ParseVersion(v) is not null);

    [Theory]
    [InlineData("https://github.com/nebula-commander/nebula-commander-distribution/releases/download/service-v1/a.msi", true)]
    [InlineData("https://pkgs.nebulacommander.com/downloads/service/1/a.msi", true)]
    [InlineData("https://evil.example/a.msi", false)]
    [InlineData("https://pkgs.nebulacommander.com/downloads/../evil.msi", false)]
    public void UrlAllowlist(string url, bool ok) => Assert.Equal(ok, Compat.UrlAllowed(url));
}

public class ManifestTests
{
    static string F(string n) => Path.Combine(AppContext.BaseDirectory, "fixtures", n);
    static string Key => File.ReadAllText(F("pubkey.txt")).Trim();

    [Fact] public void PythonSignedManifestVerifies()
    {
        var m = Manifest.Verify(File.ReadAllBytes(F("latest.json")), File.ReadAllText(F("latest.json.sig")), new[] { Key });
        var rels = Compat.ParseServiceReleases(m, "windows-amd64");
        Assert.Equal(new[] { "0.11.0", "0.10.0", "0.9.9" }, rels.Select(r => r.Meta.Version).ToArray());
    }

    [Fact] public void TamperedBodyIsRejected()
    {
        var body = Encoding.UTF8.GetString(File.ReadAllBytes(F("latest.json"))).Replace("0.11.0", "0.99.0");
        Assert.Throws<InvalidDataException>(() => Manifest.Verify(Encoding.UTF8.GetBytes(body), File.ReadAllText(F("latest.json.sig")), new[] { Key }));
    }

    [Fact] public void ProductionKeyDoesNotAcceptTestSignature() =>
        Assert.Throws<InvalidDataException>(() => Manifest.Verify(File.ReadAllBytes(F("latest.json")), File.ReadAllText(F("latest.json.sig")), UpdateKeys.Production));

    [Fact] public void GarbageSignatureIsRejected() =>
        Assert.Throws<InvalidDataException>(() => Manifest.Verify(File.ReadAllBytes(F("latest.json")), "not base64!!", new[] { Key }));
}
