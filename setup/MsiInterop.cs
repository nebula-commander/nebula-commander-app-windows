using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace NebulaCommander.Setup;

/// <summary>What is installed, from Windows Installer and the registry values the MSIs write.</summary>
public static class MsiInterop
{
    // Same UpgradeCodes as installer/windows/*.wxs in nebula-commander-distribution.
    public const string LegacyUpgradeCode = "{A7B8C9D0-E1F2-4A5B-8C9D-0E1F2A3B4C5D}";
    public const string ServiceUpgradeCode = "{3D9A6C1E-5B7F-4E28-9A41-6C0E8B2D7F13}";

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiEnumRelatedProductsW(string upgradeCode, uint reserved, uint index, StringBuilder productCode);

    public static List<string> RelatedProducts(string upgradeCode)
    {
        var list = new List<string>();
        var sb = new StringBuilder(39);
        for (uint i = 0; MsiEnumRelatedProductsW(upgradeCode, 0, i, sb) == 0; i++) list.Add(sb.ToString());
        return list;
    }

    /// <summary>The installed service (split layout), or null when not installed.</summary>
    public static ServiceMeta? InstalledService()
    {
        if (RelatedProducts(ServiceUpgradeCode).Count == 0) return null;
        using var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
            .OpenSubKey(@"Software\NebulaCommander\Service");
        if (key is null) return null;
        try
        {
            return new ServiceMeta(
                Convert.ToString(key.GetValue("ServiceVersion")) ?? "",
                Convert.ToInt32(key.GetValue("ApiVersion")),
                Convert.ToInt32(key.GetValue("MinAppApiVersion")));
        }
        catch (Exception e) when (e is FormatException or InvalidCastException or OverflowException) { return null; }
    }
}
