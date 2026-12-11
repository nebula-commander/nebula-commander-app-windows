namespace NebulaCommander.Setup;

/// <summary>
/// Public keys trusted to sign the update manifest. Must equal PUBLIC_KEYS in
/// ncclient/core/update_keys.py (nebula-commander-service): nebula-commander-distribution's
/// publish workflow fails if they differ.
/// </summary>
public static class UpdateKeys
{
    public static readonly string[] Production =
    {
        "aeAcNfwt16yUtKoHCU4PsJDwFvIMn2CoiNyfJ3p8VPk=", // 2026-10-01
    };
}
