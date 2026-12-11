using System.Text.Json;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

namespace NebulaCommander.Setup;

public static class Manifest
{
    public const string Url = "https://pkgs.nebulacommander.com/updates/latest.json";
    private const int MaxBytes = 64 * 1024;

    /// <summary>Verifies the detached signature (base64 of a raw Ed25519 signature over the exact body)
    /// against any trusted key (base64 of 32 raw bytes) and returns the parsed manifest.</summary>
    public static JsonElement Verify(byte[] body, string signatureBase64, IEnumerable<string> trustedKeys)
    {
        if (body.Length > MaxBytes) throw new InvalidDataException("Manifest is too large.");
        byte[] sig;
        try { sig = Convert.FromBase64String(signatureBase64.Trim()); }
        catch (FormatException) { throw new InvalidDataException("Manifest signature is malformed."); }
        if (sig.Length != 64) throw new InvalidDataException("Manifest signature is malformed.");

        var ok = false;
        foreach (var key in trustedKeys)
        {
            var raw = Convert.FromBase64String(key);
            var signer = new Ed25519Signer();
            signer.Init(false, new Ed25519PublicKeyParameters(raw, 0));
            signer.BlockUpdate(body, 0, body.Length);
            if (signer.VerifySignature(sig)) { ok = true; break; }
        }
        if (!ok) throw new InvalidDataException("Manifest signature is not valid - refusing to use it.");

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement.Clone();
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("schema", out var schema) || schema.GetInt32() != 1)
            throw new InvalidDataException("Manifest has an unknown format.");
        return root;
    }

    public static async Task<JsonElement> FetchAsync(HttpClient http, string url, IEnumerable<string> keys, CancellationToken ct)
    {
        var body = await http.GetByteArrayAsync(url, ct);
        var sig = await http.GetStringAsync(url + ".sig", ct);
        return Verify(body, sig, keys);
    }
}
